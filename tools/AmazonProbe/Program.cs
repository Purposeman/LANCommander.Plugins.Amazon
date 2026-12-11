using System.Text.Json;
using LANCommander.Amazon.Api;
using LANCommander.Amazon.Auth;
using LANCommander.Amazon.Download;
using LANCommander.Amazon.Fuel;
using LANCommander.Amazon.Library;

// amazon-probe: tries the LANCommander.Amazon library against the real Amazon service.

var configDir = Path.Combine(
    Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg
        ? xdg
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
    "amazon-probe");
var credentialsFile = Path.Combine(configDir, "credentials.json");
var json = new JsonSerializerOptions { WriteIndented = true };

using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
var auth = new AmazonAuthClient(http);
var api = new AmazonDistributionClient(http);

try
{
    return args switch
    {
        ["login"] => await Login(),
        ["status"] => await Status(),
        ["refresh"] => await Refresh(),
        ["library"] => await Library(),
        ["versions"] => await Versions(),
        ["info", var game] => await Info(game),
        ["download", var game, var folder] => await DownloadGame(game, folder),
        ["survey", var folder] => await Survey(folder),
        ["package", var game, var output] => await Package(game, output, null, true),
        ["package", var game, var output, "--from", var source] => await Package(game, output, source, true),
        ["package", var game, var output, "--no-runtime-pack"] => await Package(game, output, null, false),
        ["package", var game, var output, "--from", var source, "--no-runtime-pack"] => await Package(game, output, source, false),
        ["logout"] => await Logout(),
        _ => Usage(),
    };
}
catch (AmazonApiException ex)
{
    Console.Error.WriteLine($"FEL: {ex.Message}");
    if (ex.Body is { Length: > 0 }) Console.Error.WriteLine(ex.Body);
    if (ex.IsUnauthorized) Console.Error.WriteLine("Inloggningen gäller inte längre – kör 'login' igen.");
    return 1;
}
catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or InvalidOperationException)
{
    Console.Error.WriteLine($"FEL: {ex.Message}");
    return 1;
}

int Usage()
{
    Console.WriteLine("""
        amazon-probe – testar Amazon-biblioteket mot riktiga Amazon

          login                  logga in (registrerar en enhet på kontot)
          status                 visa inloggningen
          refresh                förnya inloggningen nu
          library                lista biblioteket
          versions               aktuell version för varje spel
          info <spel>            nedladdningsinfo, manifest och fuel.json (laddar bara ner fuel.json)
          download <spel> <mapp> ladda ner hela spelet
          survey <mapp>          spara manifest + fuel.json för alla spel och en sammanfattning
          package <spel> <fil.lcx> [--from <mapp>] [--no-runtime-pack]
                                 bygg ett LCX-paket. Med --from används ett redan nedladdat spel
                                 (t.ex. nile:s mapp); annars laddas filerna ner först.
          logout                 avregistrera enheten och glöm inloggningen

        <spel> = produkt-ID eller en del av titeln.
        """);
    return 2;
}

async Task<int> Login()
{
    var login = AmazonLogin.Create();

    Console.WriteLine("1. Öppna den här adressen och logga in:\n");
    Console.WriteLine(login.Url);
    Console.WriteLine("\n2. Du hamnar på amazon.com. Kopiera hela adressen och klistra in den här:");
    Console.Write("> ");

    var code = AmazonLogin.ParseCode(Console.ReadLine());

    if (code is null)
    {
        Console.Error.WriteLine("Hittade ingen kod i det du klistrade in (openid.oa2.authorization_code saknas).");
        return 1;
    }

    var credentials = await auth.RegisterAsync(login, code);
    Save(credentials);

    Console.WriteLine($"\nInloggad som {credentials.Name ?? credentials.UserId}.");
    Console.WriteLine($"Enhetens serienummer: {credentials.DeviceSerial}");
    Console.WriteLine($"Sparat i {credentialsFile}");
    return 0;
}

async Task<int> Status()
{
    var credentials = Load();
    Console.WriteLine($"Konto:        {credentials.Name} ({credentials.UserId})");
    Console.WriteLine($"Enhet:        {credentials.DeviceSerial}");
    Console.WriteLine($"Token går ut: {credentials.ExpiresOn.ToLocalTime():yyyy-MM-dd HH:mm} {(credentials.IsExpired(DateTimeOffset.UtcNow) ? "(utgången – förnyas vid nästa anrop)" : "")}");
    return await Task.FromResult(0);
}

async Task<int> Refresh()
{
    var before = Load();
    var after = await auth.RefreshAsync(before);
    Save(after);
    Console.WriteLine($"Förnyad. Ny token går ut {after.ExpiresOn.ToLocalTime():yyyy-MM-dd HH:mm}. Token ändrad: {before.AccessToken != after.AccessToken}");
    return 0;
}

async Task<int> Library()
{
    var games = await api.GetEntitlementsAsync(await Fresh());

    foreach (var game in games)
    {
        var steam = game.Product.Details?.SteamAppId is { } id ? $"steam {id}" : "";
        Console.WriteLine($"{game.Product.Title,-50} {game.Product.Id}  {steam}");
    }

    var lines = games.GroupBy(game => game.Product.ProductLine ?? "?").Select(group => $"{group.Key}: {group.Count()}");
    Console.WriteLine($"\n{games.Count} spel ({string.Join(", ", lines)})");
    return 0;
}

async Task<int> Versions()
{
    var credentials = await Fresh();
    var games = await api.GetEntitlementsAsync(credentials);
    var versions = await api.GetLiveVersionIdsAsync(credentials, games.Select(game => game.Product.Id));

    foreach (var game in games)
        Console.WriteLine($"{game.Product.Title,-50} {(versions.TryGetValue(game.Product.Id, out var version) ? version : "–")}");

    Console.WriteLine($"\n{versions.Count} av {games.Count} spel har en version.");
    return 0;
}

async Task<int> Info(string query)
{
    var credentials = await Fresh();
    var game = await Find(credentials, query);
    var download = await api.GetGameDownloadAsync(credentials, game.Id);
    var manifest = await api.GetManifestAsync(download);

    Console.WriteLine($"Spel:      {game.Product.Title}");
    Console.WriteLine($"Produkt:   {game.Product.Id}");
    Console.WriteLine($"Version:   {download.VersionId}");
    Console.WriteLine($"Manifest:  {manifest.Files.Count} filer, {manifest.TotalSize / 1024d / 1024 / 1024:0.00} GB, paket: {string.Join(", ", manifest.Packages)}");

    var top = manifest.Files
        .GroupBy(file => file.Path.Split('/')[0])
        .OrderByDescending(group => group.Sum(file => file.Size))
        .Take(8);
    foreach (var group in top)
        Console.WriteLine($"           {group.Key,-40} {group.Count(),5} filer {group.Sum(file => file.Size) / 1024d / 1024:0} MB");

    var fuelFile = manifest.Files.FirstOrDefault(file => file.Path.Equals(FuelReader.FileName, StringComparison.OrdinalIgnoreCase));

    if (fuelFile is null)
    {
        Console.WriteLine("\nIngen fuel.json i manifestet.");
        return 0;
    }

    var temp = Directory.CreateTempSubdirectory("amazon-probe-").FullName;

    try
    {
        await new AmazonDownloader(http).DownloadAsync(download, [new DownloadItem(fuelFile, "fuel.json")], temp);
        var text = await File.ReadAllTextAsync(Path.Combine(temp, "fuel.json"));
        var fuel = FuelReader.Parse(text);

        Console.WriteLine($"\nfuel.json (schema {fuel.SchemaVersion}):");
        Console.WriteLine($"  Start:       {fuel.Main?.Command} {string.Join(' ', fuel.Main?.Args ?? [])}" +
                          (fuel.Main?.WorkingSubdirOverride is { } dir ? $"  (i {dir})" : ""));
        foreach (var step in fuel.PostInstall)
            Console.WriteLine($"  PostInstall: {step.Command} {string.Join(' ', step.Args)}" +
                              (step.ValidReturns.Count > 0 ? $"  ok: {string.Join(',', step.ValidReturns)}" : ""));
        foreach (var entry in fuel.Registry)
            Console.WriteLine($"  Register:    {entry.Key} ({entry.Type}, {entry.Values.Count} värden)");
        if (fuel.UnknownFields.Count > 0)
            Console.WriteLine($"  Okända fält: {string.Join(", ", fuel.UnknownFields)}");
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }

    return 0;
}

async Task<int> DownloadGame(string query, string folder)
{
    var credentials = await Fresh();
    var game = await Find(credentials, query);
    var download = await api.GetGameDownloadAsync(credentials, game.Id);
    var manifest = await api.GetManifestAsync(download);
    var items = manifest.Files.Select(file => new DownloadItem(file, file.Path)).ToList();

    Console.WriteLine($"Laddar ner {game.Product.Title} ({manifest.Files.Count} filer, {manifest.TotalSize / 1024d / 1024 / 1024:0.00} GB) till {Path.GetFullPath(folder)}");

    var started = DateTime.UtcNow;
    var last = DateTime.MinValue;
    var progress = new Progress<DownloadProgress>(p =>
    {
        if ((DateTime.UtcNow - last).TotalMilliseconds < 500 && p.FilesDone < p.FilesTotal) return;
        last = DateTime.UtcNow;
        var seconds = Math.Max(1, (DateTime.UtcNow - started).TotalSeconds);
        Console.Write($"\r  {p.BytesDone * 100d / Math.Max(1, p.BytesTotal),5:0.0} %  {p.FilesDone}/{p.FilesTotal} filer  {p.BytesDone / seconds / 1024 / 1024,6:0.0} MB/s   ");
    });

    await new AmazonDownloader(http).DownloadAsync(download, items, folder, progress: progress);

    Console.WriteLine($"\nKlart på {(DateTime.UtcNow - started):hh\\:mm\\:ss}. Alla filer stämmer mot sina SHA-256.");
    return 0;
}

async Task<int> Survey(string folder)
{
    var credentials = await Fresh();
    var games = await api.GetEntitlementsAsync(credentials);
    var root = Path.GetFullPath(folder);
    Directory.CreateDirectory(Path.Combine(root, "manifests"));
    Directory.CreateDirectory(Path.Combine(root, "fuel"));

    var sdkPattern = new System.Text.RegularExpressions.Regex(@"fuel|amazongames|ags[_.]|twitch|gfwl|xlive|steam_api|uplay|eossdk|origin", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    var results = new List<object>();
    var done = 0;

    foreach (var game in games)
    {
        var name = game.Product.Title ?? game.Product.Id;
        Console.Write($"\r{++done,3}/{games.Count} {name,-60}");

        try
        {
            credentials = await Fresh();
            var download = await api.GetGameDownloadAsync(credentials, game.Id);

            using var request = new HttpRequestMessage(HttpMethod.Get, download.ManifestUrl);
            using var response = await http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            var raw = await response.Content.ReadAsByteArrayAsync();
            var safe = string.Concat(game.Product.Id.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            await File.WriteAllBytesAsync(Path.Combine(root, "manifests", $"{safe}.raw"), raw);

            var manifest = LANCommander.Amazon.Manifests.AmazonManifestReader.Read(raw);
            var fuelFile = manifest.Files.FirstOrDefault(file => file.Path.Equals(FuelReader.FileName, StringComparison.OrdinalIgnoreCase));
            string? fuelError = null;
            FuelConfig? fuel = null;

            if (fuelFile is not null)
            {
                var temp = Directory.CreateTempSubdirectory("amazon-probe-").FullName;
                try
                {
                    await new AmazonDownloader(http).DownloadAsync(download, [new DownloadItem(fuelFile, "fuel.json")], temp);
                    var text = await File.ReadAllTextAsync(Path.Combine(temp, "fuel.json"));
                    await File.WriteAllTextAsync(Path.Combine(root, "fuel", $"{safe}.json"), text);
                    try { fuel = FuelReader.Parse(text); }
                    catch (FormatException ex) { fuelError = ex.Message; }
                }
                finally
                {
                    Directory.Delete(temp, recursive: true);
                }
            }

            var caseMerger = new LANCommander.Amazon.Paths.CaseMerger();
            foreach (var file in manifest.Files) caseMerger.Merge(file.Path);

            results.Add(new
            {
                title = name,
                productId = game.Product.Id,
                version = download.VersionId,
                steamAppId = game.Product.Details?.SteamAppId,
                files = manifest.Files.Count,
                bytes = manifest.TotalSize,
                packages = manifest.Packages,
                hasFuel = fuelFile is not null,
                fuelError,
                main = fuel?.Main,
                postInstall = fuel?.PostInstall,
                registryEntries = fuel?.Registry.Count ?? 0,
                unknownFuelFields = fuel?.UnknownFields,
                exeFiles = manifest.Files.Where(file => file.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).Select(file => file.Path).Take(15),
                sdkLikeFiles = manifest.Files.Where(file => sdkPattern.IsMatch(Path.GetFileName(file.Path))).Select(file => file.Path).Take(15),
                caseConflicts = caseMerger.Conflicts,
                topFolders = manifest.Files.GroupBy(file => file.Path.Split('/')[0]).OrderByDescending(group => group.Sum(file => file.Size)).Take(6)
                    .Select(group => new { name = group.Key, files = group.Count(), bytes = group.Sum(file => file.Size) }),
            });
        }
        catch (Exception ex) when (ex is AmazonApiException or HttpRequestException or LANCommander.Amazon.Manifests.ManifestFormatException or IOException)
        {
            results.Add(new { title = name, productId = game.Product.Id, error = ex.Message });
        }
    }

    await File.WriteAllTextAsync(Path.Combine(root, "survey.json"), JsonSerializer.Serialize(results, json));

    var failed = results.Count(result => result.GetType().GetProperty("error") is not null);
    Console.WriteLine($"\n\nKlart: {results.Count} spel, {failed} fel. Sparat i {root}");
    Console.WriteLine($"Packa ihop:  tar czf survey.tgz -C {Path.GetDirectoryName(root)} {Path.GetFileName(root)}");
    return 0;
}

async Task<int> Package(string query, string output, string? from, bool runtimePack)
{
    var credentials = await Fresh();
    var game = await Find(credentials, query);
    var download = await api.GetGameDownloadAsync(credentials, game.Id);
    var manifest = await api.GetManifestAsync(download);
    var options = new LANCommander.Amazon.Packaging.PackageOptions { RuntimePackLinked = runtimePack };

    var work = from is null
        ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, $".{Path.GetFileNameWithoutExtension(output)}-files")
        : Path.GetFullPath(from);

    // fuel.json and the PostInstall batch files first: the plan needs them.
    var fuelFile = manifest.Files.FirstOrDefault(file => file.Path.Equals(FuelReader.FileName, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException("Spelet har ingen fuel.json.");

    if (from is null)
        await new AmazonDownloader(http).DownloadAsync(download, [new DownloadItem(fuelFile, fuelFile.Path)], work);

    var fuel = FuelReader.Parse(await File.ReadAllTextAsync(Path.Combine(work, fuelFile.Path)));
    var input = new LANCommander.Amazon.Packaging.PackageInput(game, download.VersionId, manifest, fuel, new Dictionary<string, string>());
    var toRead = LANCommander.Amazon.Packaging.PackagePlanner.FilesToRead(input);

    if (from is null && toRead.Count > 0)
        await new AmazonDownloader(http).DownloadAsync(download, toRead.Select(file => new DownloadItem(file, file.Path)).ToList(), work);

    var texts = toRead
        .Where(file => File.Exists(Path.Combine(work, file.Path)))
        .ToDictionary(file => file.Path, file => File.ReadAllText(Path.Combine(work, file.Path)));
    input = input with { TextFiles = texts };

    var plan = LANCommander.Amazon.Packaging.PackagePlanner.Plan(input, options);

    Console.WriteLine($"{game.Product.Title}: {plan.Files.Count} filer ({plan.TotalSize / 1024d / 1024 / 1024:0.00} GB), " +
                      $"{plan.Excluded.Count} utelämnade ({plan.ExcludedSize / 1024d / 1024:0} MB), {plan.Scripts.Count} skript");

    if (from is null)
    {
        // Files go where the plan says (merged folder names), as the plugin will do it.
        var started = DateTime.UtcNow;
        var progress = new Progress<DownloadProgress>(p =>
            Console.Write($"\r  laddar ner {p.BytesDone * 100d / Math.Max(1, p.BytesTotal),5:0.0} %  {p.FilesDone}/{p.FilesTotal} filer   "));
        await new AmazonDownloader(http).DownloadAsync(download, plan.Files, work, progress: progress);
        Console.WriteLine($"\n  nedladdat på {(DateTime.UtcNow - started):hh\\:mm\\:ss}");
    }
    else
    {
        // A tree from elsewhere: check that it is this version before packaging it.
        var wrong = plan.Files
            .Where(item => new FileInfo(Path.Combine(work, item.File.Path)) is var info && (!info.Exists || info.Length != item.File.Size))
            .Select(item => item.File.Path)
            .ToList();

        if (wrong.Count > 0)
            throw new InvalidDataException($"{wrong.Count} filer i {work} saknas eller har fel storlek (t.ex. {wrong[0]}). " +
                                           "Mappen är kanske en annan version – kör utan --from för att ladda ner.");
    }

    var packaging = new Progress<LANCommander.Amazon.Packaging.PackagingProgress>(p =>
        Console.Write($"\r  packar {p.BytesDone * 100d / Math.Max(1, p.BytesTotal),5:0.0} %  {p.FilesDone}/{p.FilesTotal} filer   "));

    var result = await LANCommander.Amazon.Packaging.AmazonPackageBuilder.BuildAsync(
        input, plan, work, output, [], options,
        sourcePath: from is null ? null : item => item.File.Path,
        progress: packaging);

    Console.WriteLine($"\n\nSkrev {Path.GetFullPath(output)} ({new FileInfo(output).Length / 1024d / 1024:0} MB)\n");
    Console.WriteLine(plan.Report);

    if (plan.Warnings.Count > 0)
    {
        Console.WriteLine("\nVarningar:");
        foreach (var warning in plan.Warnings)
            Console.WriteLine($"  - {warning}");
    }

    foreach (var script in plan.Scripts)
    {
        Console.WriteLine($"\n--- {script.Type} ({(script.Platforms == 0 ? "alla plattformar" : script.Platforms.ToString())}{(script.RequiresAdmin ? ", admin" : "")}) ---");
        Console.WriteLine(script.Contents);
    }

    if (from is null)
        Directory.Delete(work, recursive: true);

    Console.WriteLine("Obs: paketet är inte kopplat till något Runtime Pack – koppla det i LANCommander efter importen.");
    return 0;
}

async Task<int> Logout()
{
    var credentials = await Fresh();
    await auth.DeregisterAsync(credentials);
    File.Delete(credentialsFile);
    Console.WriteLine("Enheten är avregistrerad och inloggningen borttagen.");
    return 0;
}

async Task<Entitlement> Find(AmazonCredentials credentials, string query)
{
    var games = await api.GetEntitlementsAsync(credentials);
    var exact = games.FirstOrDefault(game => game.Product.Id == query);

    if (exact is not null)
        return exact;

    var hits = games.Where(game => game.Product.Title?.Contains(query, StringComparison.OrdinalIgnoreCase) == true).ToList();

    return hits.Count switch
    {
        1 => hits[0],
        0 => throw new InvalidOperationException($"Inget spel matchar '{query}'."),
        _ => throw new InvalidOperationException($"'{query}' matchar flera spel: {string.Join(", ", hits.Select(hit => hit.Product.Title))}"),
    };
}

async Task<AmazonCredentials> Fresh()
{
    var credentials = Load();
    var fresh = await auth.EnsureFreshAsync(credentials);

    if (!ReferenceEquals(fresh, credentials))
    {
        Save(fresh);
        Console.Error.WriteLine("(inloggningen förnyades)");
    }

    return fresh;
}

AmazonCredentials Load() =>
    File.Exists(credentialsFile)
        ? JsonSerializer.Deserialize<AmazonCredentials>(File.ReadAllText(credentialsFile))
          ?? throw new InvalidDataException("credentials.json kunde inte läsas.")
        : throw new InvalidOperationException("Inte inloggad – kör 'login' först.");

void Save(AmazonCredentials credentials)
{
    Directory.CreateDirectory(configDir);
    File.WriteAllText(credentialsFile, JsonSerializer.Serialize(credentials, json));

    if (!OperatingSystem.IsWindows())
        File.SetUnixFileMode(credentialsFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
}
