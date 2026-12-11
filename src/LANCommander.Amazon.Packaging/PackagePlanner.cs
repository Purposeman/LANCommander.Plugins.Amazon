using System.Text;
using System.Text.RegularExpressions;
using LANCommander.Amazon.Download;
using LANCommander.Amazon.Manifests;
using LANCommander.Amazon.Paths;

namespace LANCommander.Amazon.Packaging;

/// <summary>
/// Decides what a game's package holds, from its manifest and fuel.json alone, so that files left
/// out are never downloaded.
/// </summary>
public static partial class PackagePlanner
{
    /// <summary>The PostInstall batch files the planner wants to read before deciding.</summary>
    public static IReadOnlyList<ManifestFile> FilesToRead(PackageInput input) =>
        input.Fuel.PostInstall
            .Where(step => BatchPattern().IsMatch(step.Command))
            .Select(step => Find(input, step.Command))
            .OfType<ManifestFile>()
            .Where(file => file.Size <= 1024 * 1024)
            .ToList();

    /// <summary>
    /// The program fuel.json starts, when it is small enough to fetch first and look into (for .NET).
    /// Large ones are native game executables anyway.
    /// </summary>
    public static ManifestFile? MainExecutableToRead(PackageInput input) =>
        input.Fuel.Main is { } main && Find(input, main.Command) is { Size: <= 8 * 1024 * 1024 } file ? file : null;

    private static ManifestFile? Find(PackageInput input, string path) =>
        input.Manifest.Files.FirstOrDefault(file => string.Equals(file.Path, path, StringComparison.OrdinalIgnoreCase));

    public static PackagePlan Plan(PackageInput input, PackageOptions? options = null)
    {
        options ??= new PackageOptions();

        var warnings = new List<string>();
        var title = input.Game.Product.Title ?? input.Game.Product.Id;
        var main = input.Fuel.Main ?? throw new InvalidOperationException($"{title}: fuel.json says nothing about how the game starts.");

        var steps = input.Fuel.PostInstall
            .Select(step => DependencyClassifier.Classify(step, path => ReadText(input, path)))
            .ToList();

        // Where each step runs.
        var everywhere = new List<ClassifiedStep>();     // Before Start, both platforms
        var linuxOnly = new List<ClassifiedStep>();      // Before Start, Linux
        var windowsAdmin = new List<ClassifiedStep>();   // Install, Windows, as administrator
        var covered = new List<ClassifiedStep>();        // by the Runtime Pack on Windows, nothing on Linux

        foreach (var step in steps)
        {
            switch (step.Kind)
            {
                case DependencyKind.Unknown:
                    everywhere.Add(step);
                    break;

                case DependencyKind.CompatibilityDatabase:
                    windowsAdmin.Add(step);
                    break;

                case DependencyKind.OpenAL:
                    linuxOnly.Add(step);
                    if (!options.RuntimePackLinked)
                        windowsAdmin.Add(step);
                    break;

                default:
                    if (options.RuntimePackLinked)
                        covered.Add(step);
                    else
                        windowsAdmin.Add(step);
                    break;
            }
        }

        // Files left out: Mac resource forks always; runtime installers when nothing will run them.
        var needed = everywhere.Concat(linuxOnly).Concat(windowsAdmin)
            .Select(step => step.Step.Command)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var coveredFolders = covered
            .Where(step => step.Kind == DependencyKind.DirectX)
            .Select(step => GamePath.GetDirectory(step.Step.Command))
            .Where(folder => folder.Length > 0)
            .ToList();

        var coveredFiles = covered
            .Select(step => step.Step.Command)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var included = new List<ManifestFile>();
        var excluded = new List<ExcludedFile>();

        foreach (var file in input.Manifest.Files)
        {
            var reason = file switch
            {
                _ when IsMacJunk(file.Path) => "macOS metadata",
                _ when needed.Contains(file.Path) => null,
                _ when coveredFiles.Contains(file.Path) => "runtime installer (Runtime Pack on Windows, built into Proton on Linux)",
                _ when coveredFolders.Any(folder => IsUnder(file.Path, folder)) => "DirectX installer files (Runtime Pack on Windows, built into Proton on Linux)",
                _ => null,
            };

            if (reason is null)
                included.Add(file);
            else
                excluded.Add(new ExcludedFile(file, reason));
        }

        // One spelling per folder, for Linux.
        var merger = new CaseMerger();
        var items = included.Select(file => new DownloadItem(file, merger.Merge(file.Path))).ToList();

        if (!input.Manifest.Files.Any(file => string.Equals(file.Path, main.Command, StringComparison.OrdinalIgnoreCase)))
            warnings.Add($"fuel.json starts {main.Command}, which isn't in the download. Check the play action.");

        // Scripts.
        var scripts = new List<PlannedScript>();

        if (ScriptComposer.BeforeStart(title, input.Fuel.Registry, everywhere, linuxOnly, warnings) is { } beforeStart)
            scripts.Add(beforeStart);

        if (ScriptComposer.WindowsInstall(title, windowsAdmin) is { } install)
            scripts.Add(install);

        // Warnings, most important first.
        var sdkFiles = input.Manifest.Files.Where(file => AmazonSdkPattern().IsMatch(Path.GetFileName(file.Path))).ToList();
        if (sdkFiles.Count > 0)
            warnings.Insert(0, $"The game ships Amazon Games SDK files ({string.Join(", ", sdkFiles.Take(3).Select(file => Path.GetFileName(file.Path)))}). It may need the Amazon Games app to start.");

        foreach (var step in everywhere)
            warnings.Add($"PostInstall: {Describe(step.Step)} is not a known redistributable. It runs before the first start, on both platforms. Check the game after installing.");

        foreach (var step in windowsAdmin.Where(step => step.Kind == DependencyKind.CompatibilityDatabase))
            warnings.Add($"PostInstall: {step.Step.Command} only installs a Windows compatibility database (sdbinst). It runs on Windows only, as administrator, and is skipped on Linux.");

        if (!options.RuntimePackLinked && steps.Any(step => step.IsCommonRuntime || step.Kind == DependencyKind.OpenAL))
            warnings.Add("No Runtime Pack is linked, so the game's own runtime installers run on Windows, as administrator.");

        var dotNet = input.MainExecutable is { } executable ? DotNetDetector.RuntimeVersion(executable) : null;

        if (DotNetDetector.NeedsFramework35(dotNet) && !options.RuntimePackLinked)
            warnings.Add($"{main.Command} is a .NET program for runtime {dotNet}. Windows needs .NET Framework 3.5 for it, and no Runtime Pack is linked to install it.");

        foreach (var conflict in merger.Conflicts)
            warnings.Add($"Folders that differ only in letter case were merged as \"{Join(conflict.Parent, conflict.Chosen)}\" ({string.Join(", ", conflict.Merged)}).");

        var report = Report(input, main, dotNet, steps, covered, everywhere, linuxOnly, windowsAdmin, items, excluded, merger.Conflicts, options);

        return new PackagePlan(items, excluded, main, steps, scripts, warnings, merger.Conflicts, report);
    }

    private static string Report(
        PackageInput input,
        LANCommander.Amazon.Fuel.FuelCommand main,
        string? dotNet,
        IReadOnlyList<ClassifiedStep> steps,
        IReadOnlyList<ClassifiedStep> covered,
        IReadOnlyList<ClassifiedStep> everywhere,
        IReadOnlyList<ClassifiedStep> linuxOnly,
        IReadOnlyList<ClassifiedStep> windowsAdmin,
        IReadOnlyList<DownloadItem> items,
        IReadOnlyList<ExcludedFile> excluded,
        IReadOnlyList<CaseConflict> conflicts,
        PackageOptions options)
    {
        var text = new StringBuilder();

        text.AppendLine($"Imported from Amazon Games by the LANCommander Amazon plugin on {DateTime.UtcNow:yyyy-MM-dd}.")
            .AppendLine($"Product {input.Game.Product.Id}, version {input.VersionId}.")
            .AppendLine($"Files: {items.Count} ({Size(items.Sum(item => item.File.Size))}).")
            .AppendLine($"Starts: {main.Command}{(main.Args.Count > 0 ? " " + string.Join(' ', main.Args) : "")}" +
                        $"{(main.WorkingSubdirOverride is { } dir ? $" in {dir}" : "")}");

        if (dotNet is { Length: > 0 })
            text.AppendLine(DotNetDetector.NeedsFramework35(dotNet)
                ? $".NET: {main.Command} is built for runtime {dotNet}, so Windows needs .NET Framework 3.5 (the Runtime Pack installs it; Wine Mono covers Linux)."
                : $".NET: {main.Command} is built for runtime {dotNet}.");

        if (input.Fuel.Registry.Count > 0)
            text.AppendLine($"Registry: {input.Fuel.Registry.Sum(entry => entry.Values.Count)} values, written by the Before Start script on both platforms.");

        if (steps.Count > 0)
        {
            text.AppendLine("PostInstall:");

            foreach (var step in steps)
            {
                var where = step switch
                {
                    _ when covered.Contains(step) => "left to the Runtime Pack on Windows; not needed on Linux",
                    _ when everywhere.Contains(step) => "runs before the first start on both platforms",
                    _ when linuxOnly.Contains(step) && windowsAdmin.Contains(step) => "Install script on Windows; before the first start on Linux",
                    _ when linuxOnly.Contains(step) => "runs before the first start on Linux; the Runtime Pack covers Windows",
                    _ when windowsAdmin.Contains(step) => "Install script on Windows, as administrator; skipped on Linux",
                    _ => "not run",
                };

                text.AppendLine($"  {Describe(step.Step)} ({step.Kind}): {where}");
            }
        }

        if (excluded.Count > 0)
        {
            text.AppendLine($"Left out: {excluded.Count} files ({Size(excluded.Sum(file => file.File.Size))}):");

            foreach (var group in excluded.GroupBy(file => file.Reason))
                text.AppendLine($"  {group.Count()} × {group.Key}, e.g. {group.First().File.Path}");
        }

        foreach (var conflict in conflicts)
            text.AppendLine($"Merged folders: {Join(conflict.Parent, conflict.Chosen)} ← {string.Join(", ", conflict.Merged)}");

        if (!options.RuntimePackLinked)
            text.AppendLine("No Runtime Pack was linked.");

        return text.ToString().TrimEnd();
    }

    private static string? ReadText(PackageInput input, string path) =>
        input.TextFiles.FirstOrDefault(pair => string.Equals(pair.Key, path, StringComparison.OrdinalIgnoreCase)).Value;

    private static string Describe(LANCommander.Amazon.Fuel.FuelPostInstall step) =>
        step.Args.Count > 0 ? $"{step.Command} {string.Join(' ', step.Args)}" : step.Command;

    private static bool IsUnder(string path, string folder) =>
        path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

    private static bool IsMacJunk(string path) =>
        Path.GetFileName(path).StartsWith("._", StringComparison.Ordinal)
        || path.Split('/').Any(segment => segment is "__MACOSX" || segment == ".DS_Store");

    private static string Join(string parent, string name) => parent.Length == 0 ? name : $"{parent}/{name}";

    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.00} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0} MB",
        _ => $"{bytes / 1024d:0} kB",
    };

    [GeneratedRegex(@"\.(bat|cmd)$", RegexOptions.IgnoreCase)]
    private static partial Regex BatchPattern();

    [GeneratedRegex(@"^(fuelsdk|fuelpump|amazongamessdk|ags_?sdk|amazon\.games)", RegexOptions.IgnoreCase)]
    private static partial Regex AmazonSdkPattern();
}
