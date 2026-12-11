using System.Net;
using LANCommander.Amazon.Api;
using LANCommander.Amazon.Auth;
using LANCommander.Amazon.Download;
using LANCommander.Amazon.Manifests;

namespace LANCommander.Amazon.Tests;

public class DistributionTests
{
    // Hardware hash checked against Python: hashlib.sha256(serial).hexdigest().upper()
    private const string Serial = "0123456789ABCDEF0123456789ABCDEF";
    private const string HardwareHash = "CD6C1F7D1DC6717D6371D2647910CA71BA3BF0B611083D322466B8843B4285B6";

    private static readonly AmazonCredentials Credentials =
        new("u", null, Serial, "Atna|token", "r", DateTimeOffset.MaxValue);

    [Fact]
    public async Task Reads_every_page_of_the_library()
    {
        var fake = new FakeHttp(request => (string?)request.Json["nextToken"] switch
        {
            null => FakeHttp.Json("""
                { "entitlements": [
                    { "id": "e1", "state": "LIVE", "product": { "id": "p1", "title": "Zork" } },
                    { "id": "e2", "state": "LIVE", "product": { "id": "p2", "title": "Alpha" } } ],
                  "nextToken": "page2" }
                """),
            "page2" => FakeHttp.Json("""
                { "entitlements": [ { "id": "e3", "state": "LIVE", "product": { "id": "p1", "title": "Zork" } } ] }
                """),
            _ => new HttpResponseMessage(HttpStatusCode.BadRequest),
        });

        var games = await new AmazonDistributionClient(fake.Client()).GetEntitlementsAsync(Credentials);

        Assert.Equal(["Alpha", "Zork"], games.Select(game => game.Product.Title));
        Assert.Equal(2, fake.Sent.Count);

        var first = fake.Sent[0];
        Assert.Equal(AmazonDistributionClient.EntitlementsUrl, first.Uri.ToString());
        Assert.Equal("com.amazon.animusdistributionservice.entitlement.AnimusEntitlementsService.GetEntitlements", first.Header("X-Amz-Target"));
        Assert.Equal("Atna|token", first.Header("x-amzn-token"));
        Assert.Equal("amz-1.0", first.Header("Content-Encoding"));
        Assert.Equal(HardwareHash, (string?)first.Json["hardwareHash"]);
        Assert.Equal("Sonic", (string?)first.Json["clientId"]);
        Assert.Equal(50, (int?)first.Json["maxResults"]);
    }

    [Fact]
    public async Task Gets_the_download_and_builds_file_addresses()
    {
        var fake = new FakeHttp(_ => FakeHttp.Json("""
            { "downloadUrl": "https://download.amazon.example/game/abc?sig=x%2By", "versionId": "v1" }
            """));

        var download = await new AmazonDistributionClient(fake.Client()).GetGameDownloadAsync(Credentials, "e1");

        var sent = Assert.Single(fake.Sent);
        Assert.Equal(AmazonDistributionClient.DistributionUrl, sent.Uri.ToString());
        Assert.EndsWith(".AnimusDistributionService.GetGameDownload", sent.Header("X-Amz-Target"));
        Assert.Equal("e1", (string?)sent.Json["entitlementId"]);

        Assert.Equal("v1", download.VersionId);
        Assert.Equal("https://download.amazon.example/game/abc/manifest.proto?sig=x%2By", download.ManifestUrl.AbsoluteUri);
        Assert.Equal("https://download.amazon.example/game/abc/files/00ff?sig=x%2By", download.FileUrl("00ff").AbsoluteUri);
    }

    [Fact]
    public async Task Reads_live_versions()
    {
        var fake = new FakeHttp(_ => FakeHttp.Json("""
            { "adgProductIdToVersionIdMap": { "p1": "v2", "p2": null } }
            """));

        var versions = await new AmazonDistributionClient(fake.Client()).GetLiveVersionIdsAsync(Credentials, ["p1", "p2", "p1"]);

        Assert.Equal(new Dictionary<string, string> { ["p1"] = "v2" }, versions);
        Assert.Equal(["p1", "p2"], Assert.Single(fake.Sent).Json["adgProductIds"]!.AsArray().Select(node => (string)node!));
    }

    [Fact]
    public async Task Downloads_and_checks_the_manifest()
    {
        var fake = new FakeHttp(_ => FakeHttp.Bytes(Fixture.Manifest(Fixture.CurseMonkey)));

        var manifest = await new AmazonDistributionClient(fake.Client())
            .GetManifestAsync(new GameDownload("https://cdn.example/g", "v"));

        Assert.Equal(60, manifest.Files.Count);
        Assert.Equal("https://cdn.example/g/manifest.proto", Assert.Single(fake.Sent).Uri.ToString());
    }

    [Fact]
    public async Task Unauthorized_is_reported_as_such()
    {
        var fake = new FakeHttp(_ => FakeHttp.Json("{}", HttpStatusCode.Unauthorized));

        var error = await Assert.ThrowsAsync<AmazonApiException>(() =>
            new AmazonDistributionClient(fake.Client()).GetEntitlementsAsync(Credentials));

        Assert.True(error.IsUnauthorized);
    }
}

public class DownloaderTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("amazon-dl-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static (ManifestFile File, byte[] Content) MakeFile(string path, string text)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        return (new ManifestFile(path, bytes.Length, sha, "required"), bytes);
    }

    [Fact]
    public async Task Downloads_checks_and_resumes()
    {
        var a = MakeFile("bin/Game.exe", "game");
        var b = MakeFile("data/a.pak", new string('x', 200_000));
        var byHash = new[] { a, b }.ToDictionary(item => item.File.Sha256, item => item.Content);

        var fake = new FakeHttp(request => FakeHttp.Bytes(byHash[request.Uri.AbsolutePath.Split('/')[^1]]));
        var downloader = new AmazonDownloader(fake.Client());
        var download = new GameDownload("https://cdn.example/g", "v");
        var items = new[] { new DownloadItem(a.File, "bin/Game.exe"), new DownloadItem(b.File, "Data/a.pak") };
        var reports = new List<DownloadProgress>();

        await downloader.DownloadAsync(download, items, _folder, progress: new SyncProgress(reports.Add));

        Assert.Equal("game", File.ReadAllText(Path.Combine(_folder, "bin", "Game.exe")));
        Assert.Equal(200_000, new FileInfo(Path.Combine(_folder, "Data", "a.pak")).Length);
        Assert.Empty(Directory.GetFiles(_folder, "*.part", SearchOption.AllDirectories));
        Assert.Equal(2, fake.Sent.Count);
        Assert.Contains(reports, report => report is { BytesDone: 200_004, BytesTotal: 200_004, FilesDone: 2, FilesTotal: 2 });

        // Second run: everything is in place, nothing is fetched.
        await downloader.DownloadAsync(download, items, _folder);
        Assert.Equal(2, fake.Sent.Count);
    }

    [Fact]
    public async Task Retries_a_damaged_file_then_gives_up()
    {
        var a = MakeFile("a.txt", "right");
        var fake = new FakeHttp(_ => FakeHttp.Bytes("wrong"u8.ToArray()));

        await Assert.ThrowsAsync<InvalidDataException>(() => new AmazonDownloader(fake.Client()).DownloadAsync(
            new GameDownload("https://cdn.example/g", "v"),
            [new DownloadItem(a.File, "a.txt")],
            _folder,
            new DownloadOptions { Attempts = 2 }));

        Assert.Equal(2, fake.Sent.Count);
        Assert.False(File.Exists(Path.Combine(_folder, "a.txt")));
        Assert.False(File.Exists(Path.Combine(_folder, "a.txt.part")));
    }

    [Fact]
    public async Task Refuses_paths_outside_the_folder()
    {
        var a = MakeFile("x", "x");
        var fake = new FakeHttp(_ => FakeHttp.Bytes("x"u8.ToArray()));

        await Assert.ThrowsAsync<InvalidOperationException>(() => new AmazonDownloader(fake.Client()).DownloadAsync(
            new GameDownload("https://cdn.example/g", "v"),
            [new DownloadItem(a.File, "../escape.txt")],
            _folder));
    }

    // Progress<T> posts to the thread pool; this reports in place so the test can read it right after.
    private sealed class SyncProgress(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value)
        {
            lock (this) report(value);
        }
    }
}
