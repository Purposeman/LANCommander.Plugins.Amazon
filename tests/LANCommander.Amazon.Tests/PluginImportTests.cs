using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Google.Protobuf;
using LANCommander.Amazon.Api;
using LANCommander.Amazon.Auth;
using LANCommander.Amazon.Download;
using LANCommander.Plugins.Amazon.Api;
using LANCommander.Plugins.Amazon.Jobs;
using LANCommander.Plugins.Amazon.Storage;
using LANCommander.SDK.Enums;
using LANCommander.SDK.Helpers;
using LANCommander.Server.Plugins;
using Microsoft.Extensions.Logging.Abstractions;
using Proto = LANCommander.Amazon.Manifests.Proto;
using Sdk = LANCommander.SDK.Models.Manifest;

namespace LANCommander.Amazon.Tests;

/// <summary>The plugin's import, end to end, against a made-up game on a fake Amazon.</summary>
public class PluginImportTests : IDisposable
{
    private const string ProductId = "amzn1.adg.product.test-0001";
    private static readonly Guid RuntimePack = Guid.NewGuid();
    private static readonly Guid Umu = Guid.NewGuid();

    private readonly string _root = Directory.CreateTempSubdirectory("amazon-plugin-").FullName;
    private readonly Dictionary<string, byte[]> _files = new();
    private readonly Dictionary<string, byte[]> _byHash = new();
    private string _version = "version-1";

    public void Dispose() => Directory.Delete(_root, recursive: true);

    public PluginImportTests()
    {
        AddFile("fuel.json", """
            {
              "SchemaVersion": "2",
              "PostInstall": [ { "Command": "dependencies\\DirectX\\DXSETUP.exe", "Args": ["/silent"] } ],
              "Registry": [ { "Key": "HKEY_CURRENT_USER\\SOFTWARE\\Test", "SubKeyValues": { "Path": "%game.installpath%" }, "Type": "STRING", "Operation": "WRITE" } ],
              "Main": { "Command": "Bin\\Game.exe", "Args": ['-store', 'amazon'] }
            }
            """);
        AddFile("Bin/Game.exe", "native game");
        AddFile("Data\\level1.pak", new string('x', 100_000));
        AddFile("data/level2.pak", "second level");      // differs from Data/ only in case
        AddFile("dependencies\\DirectX/DXSETUP.exe", "dx");
        AddFile("dependencies/DirectX/Jun2010_d3dx9_43_x86.cab", "cab");
        AddFile("._junk", "mac");
    }

    private void AddFile(string path, string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        _files[path] = bytes;
        _byHash[Convert.ToHexStringLower(SHA256.HashData(bytes))] = bytes;
    }

    private byte[] ManifestBytes()
    {
        var package = new Proto.Package { Name = "required" };

        foreach (var (path, bytes) in _files)
        {
            package.Files.Add(new Proto.File
            {
                Path = path,
                Size = bytes.Length,
                Mode = 0x1FF,
                Hash = new Proto.Hash { Algorithm = Proto.HashAlgorithm.Sha256, Value = ByteString.CopyFrom(SHA256.HashData(bytes)) },
            });
        }

        var body = new Proto.Manifest { Packages = { package } }.ToByteArray();
        var header = new Proto.ManifestHeader
        {
            Compression = new Proto.CompressionSettings { Algorithm = Proto.CompressionAlgorithm.None },
            Hash = new Proto.Hash { Algorithm = Proto.HashAlgorithm.Sha256, Value = ByteString.CopyFrom(SHA256.HashData(body)) },
        }.ToByteArray();

        var length = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(length, (uint)header.Length);

        return [.. length, .. header, .. body];
    }

    private HttpResponseMessage Amazon(SentRequest request)
    {
        if (request.Header("X-Amz-Target")?.EndsWith(".GetGameDownload") == true)
            return FakeHttp.Json($$"""{ "downloadUrl": "https://cdn.example/{{_version}}", "versionId": "{{_version}}" }""");

        var path = request.Uri.AbsolutePath;

        if (path.EndsWith("/manifest.proto"))
            return FakeHttp.Bytes(ManifestBytes());

        if (path.Contains("/files/") && _byHash.TryGetValue(path.Split('/')[^1], out var bytes))
            return FakeHttp.Bytes(bytes);

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private sealed class FakeImporter(string copyTo) : IPackageImporter
    {
        public Guid GameId { get; private set; }
        public List<string> Packages { get; } = [];

        public Task<PackageImportResult> ImportFileAsync(string packagePath, Guid? storageLocationId = null, ManifestType? manifestType = null, CancellationToken cancellationToken = default)
        {
            var copy = Path.Combine(copyTo, $"imported-{Packages.Count}.lcx");
            File.Copy(packagePath, copy);
            Packages.Add(copy);

            using var zip = ZipFile.OpenRead(packagePath);
            var game = ManifestHelper.Deserialize<Sdk.Game>(new StreamReader(zip.GetEntry("Manifest.yml")!.Open()).ReadToEnd());
            GameId = game.Id;

            return Task.FromResult(new PackageImportResult(game.Id, ManifestType.Game, 1));
        }

        public Task<PackageImportResult> ImportStreamAsync(Stream package, Guid? storageLocationId = null, ManifestType? manifestType = null, IProgress<long>? copyProgress = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class FakeRedistributables : IRedistributableProvider
    {
        public Task<IReadOnlyList<RedistributableInfo>> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<RedistributableInfo>>(
            [
                new RedistributableInfo { Id = RuntimePack, Name = "Runtime Pack" },
                new RedistributableInfo { Id = Umu, Name = "umu-launcher" },
            ]);

        public Task<RedistributableInfo?> GetAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<RedistributableInfo?> FindAsync(string name, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<RedistributableInfo> AddAsync(RedistributableInfo redistributable, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<RedistributableInfo> UpdateAsync(RedistributableInfo redistributable, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>The server's games: only reading one is needed, for the notes an update keeps.</summary>
    public class FakeGames : System.Reflection.DispatchProxy
    {
        public static readonly Dictionary<Guid, string> Notes = new();

        public static IGameProvider Create() => Create<IGameProvider, FakeGames>();

        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            if (method?.Name == nameof(IGameProvider.GetAsync) && args?.Length == 2 && args[0] is Guid id)
                return Task.FromResult<GameInfo?>(Notes.TryGetValue(id, out var notes) ? new GameInfo { Id = id, Notes = notes } : null);

            throw new NotSupportedException(method?.Name);
        }
    }

    private sealed class Reporter : IAmazonImportReporter
    {
        public List<AmazonImportStage> Stages { get; } = [];
        public List<string> Warnings { get; } = [];
        public string? Version { get; private set; }

        public void Stage(AmazonImportStage stage, string? message = null) => Stages.Add(stage);
        public void Progress(long completed, long total, string? message = null) { }
        void IAmazonImportReporter.Version(string versionId) => Version = versionId;
        public void Warning(string warning) => Warnings.Add(warning);
    }

    [Fact]
    public async Task Imports_a_game_and_updates_it_in_place()
    {
        var paths = new AmazonPluginPaths(Path.Combine(_root, "plugin"));
        var settings = new AmazonSettingsStore(paths);
        settings.Save(new AmazonPluginSettings { RuntimePackId = RuntimePack, Redistributables = [Umu] });

        var accounts = new AmazonAccountStore(paths);
        var (account, _) = accounts.Link(new AmazonCredentials("amzn1.account.TEST", "Kaktus", "SERIAL", "Atna|token", "Atnr|refresh", DateTimeOffset.UtcNow.AddHours(1)));

        var http = new FakeHttp(Amazon).Client();
        var imports = new AmazonImportMapStore(paths);
        var importer = new FakeImporter(_root);

        var executor = new AmazonImportExecutor(
            new AmazonDistributionClient(http) { VerifyManifestSignature = false },
            new AmazonDownloader(http),
            new AmazonSessionManager(accounts, new AmazonAuthClient(http), NullLogger<AmazonSessionManager>.Instance),
            new AmazonLibraryCache(),
            settings,
            imports,
            importer,
            new FakeRedistributables(),
            FakeGames.Create(),
            NullLogger<AmazonImportExecutor>.Instance);

        var job = new AmazonImportJobSnapshot { Id = Guid.NewGuid(), AccountId = account.Id, ProductId = ProductId, EntitlementId = "ent-1", Title = "Test Game" };
        var reporter = new Reporter();

        var outcome = await executor.ExecuteAsync(job, reporter, CancellationToken.None);

        Assert.Equal([AmazonImportStage.Downloading, AmazonImportStage.Packaging, AmazonImportStage.Importing], reporter.Stages);
        Assert.Equal("version-1", reporter.Version);
        Assert.Equal(importer.GameId, outcome.GameId);
        Assert.Equal("version-1", imports.Get(ProductId)?.Version);

        // The package: files without the DirectX installer and the Mac junk, one spelling of data/.
        using (var zip = ZipFile.OpenRead(importer.Packages[0]))
        {
            var game = ManifestHelper.Deserialize<Sdk.Game>(new StreamReader(zip.GetEntry("Manifest.yml")!.Open()).ReadToEnd());

            Assert.Equal("{InstallDir}/Bin/Game.exe", game.Actions.Single().Path);
            Assert.Equal("-store amazon", game.Actions.Single().Arguments);
            Assert.Equal(["Runtime Pack", "umu-launcher"], game.Redistributables.Select(r => r.Name));
            Assert.Equal([ScriptType.BeforeStart], game.Scripts.Select(s => s.Type));
            Assert.Contains(game.ExternalIds, id => id is { Provider: "Amazon", ExternalId: ProductId });
            Assert.Null(game.Notes);
            Assert.Equal("PC (Microsoft Windows)", Assert.Single(game.Platforms).Name);

            using var archive = new ZipArchive(zip.GetEntry($"Archives/{game.Archives.Single().Id}")!.Open());
            Assert.Equal(
                ["Amazon-import.txt", "Bin/Game.exe", "Data/level1.pak", "Data/level2.pak", "fuel.json"],
                archive.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));

            var report = new StreamReader(archive.GetEntry("Amazon-import.txt")!.Open()).ReadToEnd();
            Assert.StartsWith("Imported from Amazon Games", report);
            Assert.Contains("\r\n", report);
        }

        // Work files are gone after a successful import.
        Assert.False(Directory.Exists(Path.Combine(settings.WorkDirectory, ProductId)));

        // A new version on Amazon: importing again writes into the same game.
        _version = "version-2";
        AddFile("Data/level3.pak", "new level");

        FakeGames.Notes[outcome.GameId] = "My own notes";

        var update = await executor.ExecuteAsync(job with { Id = Guid.NewGuid() }, new Reporter(), CancellationToken.None);

        Assert.Equal(outcome.GameId, update.GameId);
        Assert.Equal("version-2", imports.Get(ProductId)?.Version);

        // The update keeps the notes the game has on the server.
        using (var zip = ZipFile.OpenRead(importer.Packages[1]))
        {
            var game = ManifestHelper.Deserialize<Sdk.Game>(new StreamReader(zip.GetEntry("Manifest.yml")!.Open()).ReadToEnd());
            Assert.Equal("My own notes", game.Notes);
        }
    }

    [Fact]
    public void Worker_explains_failures()
    {
        Assert.Contains("link it again", AmazonImportWorker.Describe(new AmazonApiException("x", HttpStatusCode.Unauthorized)), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("fuel.json", AmazonImportWorker.Describe(new FormatException("bad")));
    }
}

public class PluginServicesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("amazon-di-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Every_service_the_pages_and_worker_use_resolves()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        Microsoft.Extensions.DependencyInjection.LoggingServiceCollectionExtensions.AddLogging(services);

        // What the server provides.
        Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<IPackageImporter>(services, new ThrowingImporter());

        LANCommander.Plugins.Amazon.AmazonPlugin.AddAmazonServices(services, _ => new AmazonPluginPaths(_root));

        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services, validateScopes: true);
        using var scope = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.CreateScope(provider);
        var get = (Type type) => Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService(scope.ServiceProvider, type);

        foreach (var type in new[]
        {
            typeof(AmazonSettingsStore), typeof(AmazonAccountStore), typeof(AmazonImportMapStore), typeof(AmazonImportJobService),
            typeof(AmazonLibraryCache), typeof(AmazonPendingLogins), typeof(AmazonSessionManager), typeof(AmazonLibraryService),
            typeof(AmazonAccountLinker), typeof(AmazonAuthClient), typeof(AmazonDistributionClient), typeof(AmazonDownloader),
        })
        {
            Assert.NotNull(get(type));
        }

        // The executor also needs the server's redistributables; everything of its own resolves.
        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IAmazonImportExecutor));
    }

    private sealed class ThrowingImporter : IPackageImporter
    {
        public Task<PackageImportResult> ImportFileAsync(string packagePath, Guid? storageLocationId = null, ManifestType? manifestType = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<PackageImportResult> ImportStreamAsync(Stream package, Guid? storageLocationId = null, ManifestType? manifestType = null, IProgress<long>? copyProgress = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
