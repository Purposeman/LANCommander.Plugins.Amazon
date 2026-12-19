using System.Globalization;
using LANCommander.Amazon.Library;
using LANCommander.Amazon.Paths;
using LANCommander.SDK.Enums;
using LANCommander.SDK.Helpers;
using Sdk = LANCommander.SDK.Models.Manifest;

namespace LANCommander.Amazon.Packaging;

/// <summary>A redistributable on the server for the game to be linked to.</summary>
public sealed record RedistributableLink(Guid Id, string Name);

/// <summary>Builds the LANCommander game manifest from the entitlement and the plan.</summary>
public static class GameManifestMapper
{
    /// <summary>Provider name recorded against the Amazon product id.</summary>
    public const string ExternalIdProvider = "Amazon";

    /// <summary>Provider name recorded against the Steam app id, when Amazon gives one.</summary>
    public const string SteamProvider = "Steam";

    public static Sdk.Game Map(Entitlement game, string versionId, PackagePlan plan, IEnumerable<RedistributableLink> redistributables, PackageOptions? options = null)
    {
        options ??= new PackageOptions();
        var product = game.Product;
        var details = product.Details;
        var title = (product.Title ?? product.Id).Trim();

        var manifest = new Sdk.Game
        {
            Id = Guid.NewGuid(),
            ManifestVersion = VersionHelper.GetCurrentVersion().ToString(),
            Title = title,
            SortTitle = ToSortTitle(title),
            Version = versionId,
            DirectoryName = DirectoryName(title),
            Description = FirstText(product.Description, details?.ShortDescription),
            Notes = options.ReportInNotes ? plan.Report : options.Notes,
            ReleasedOn = details?.ReleaseDate?.UtcDateTime ?? default,
            Singleplayer = details?.GameModes.Any(mode => mode.Contains("single", StringComparison.OrdinalIgnoreCase)) ?? false,
            Type = GameType.MainGame,
        };

        manifest.Platforms.Add(new Sdk.Platform { Name = string.IsNullOrWhiteSpace(options.Platform) ? "Windows" : options.Platform.Trim() });
        manifest.ExternalIds.Add(new Sdk.GameExternalId { Provider = ExternalIdProvider, ExternalId = product.Id });

        if (details?.SteamAppId is { } steamAppId)
            manifest.ExternalIds.Add(new Sdk.GameExternalId { Provider = SteamProvider, ExternalId = steamAppId.ToString(CultureInfo.InvariantCulture) });

        if (!string.IsNullOrWhiteSpace(details?.Developer))
            manifest.Developers.Add(new Sdk.Company { Name = details.Developer.Trim() });

        if (!string.IsNullOrWhiteSpace(details?.Publisher))
            manifest.Publishers.Add(new Sdk.Company { Name = details.Publisher.Trim() });

        foreach (var genre in details?.Genres.Where(genre => !string.IsNullOrWhiteSpace(genre)).Distinct(StringComparer.OrdinalIgnoreCase) ?? [])
            manifest.Genres.Add(new Sdk.Genre { Name = genre.Trim() });

        manifest.Actions.Add(new Sdk.Action
        {
            Name = title,
            // Forward slashes: the Linux launcher only translates those.
            Path = "{InstallDir}/" + plan.Files.FirstOrDefault(item => string.Equals(item.File.Path, plan.Main.Command, StringComparison.OrdinalIgnoreCase))?.TargetPath
                   ?? "{InstallDir}/" + plan.Main.Command,
            Arguments = string.Join(' ', plan.Main.Args.Select(QuoteArgument)),
            WorkingDirectory = plan.Main.WorkingSubdirOverride is { } folder ? "{InstallDir}/" + folder : "{InstallDir}",
            Type = ActionType.Primary,
            SortOrder = 0,
            Platforms = RuntimePlatform.Windows,
        });

        foreach (var redistributable in redistributables)
            manifest.Redistributables.Add(new Sdk.Redistributable { Id = redistributable.Id, Name = redistributable.Name });

        return manifest;
    }

    /// <summary>Moves a leading article to the end so titles sort as a reader expects.</summary>
    public static string ToSortTitle(string title)
    {
        foreach (var article in (string[])["The ", "A ", "An "])
        {
            if (title.StartsWith(article, StringComparison.OrdinalIgnoreCase))
                return $"{title[article.Length..]}, {title[..(article.Length - 1)]}";
        }

        return title;
    }

    /// <summary>A folder name from the title: characters Windows forbids removed, spaces kept.</summary>
    public static string DirectoryName(string title)
    {
        var invalid = new HashSet<char>("<>:\"/\\|?*™®©");
        var name = new string(title.Where(c => !invalid.Contains(c) && !char.IsControl(c)).ToArray());
        name = string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim('.', ' ');

        return name.Length > 0 ? name : "Game";
    }

    private static string QuoteArgument(string argument) =>
        argument.Length == 0 || argument.Any(char.IsWhiteSpace) ? $"\"{argument.Replace("\"", "\\\"")}\"" : argument;

    private static string FirstText(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? "";
}
