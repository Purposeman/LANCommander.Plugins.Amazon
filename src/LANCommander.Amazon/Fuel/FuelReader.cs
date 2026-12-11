using System.Globalization;
using System.Text.Json;
using LANCommander.Amazon.Paths;

namespace LANCommander.Amazon.Fuel;

/// <summary>Reads <c>fuel.json</c>, which is JSON5 (single quotes, odd whitespace, trailing commas).</summary>
public static class FuelReader
{
    /// <summary>The file name, at the root of every game.</summary>
    public const string FileName = "fuel.json";

    /// <summary>Placeholder for the game's folder, used in registry values.</summary>
    public const string InstallPathPlaceholder = "%game.installpath%";

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private static readonly HashSet<string> KnownFields =
        new(StringComparer.OrdinalIgnoreCase) { "SchemaVersion", "Main", "PostInstall", "Registry" };

    /// <exception cref="FormatException">The file isn't valid JSON5, or a field has the wrong shape.</exception>
    public static FuelConfig Parse(string text)
    {
        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(Json5.ToJson(text), DocumentOptions);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"fuel.json could not be read: {ex.Message}", ex);
        }

        using (document)
        {
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
                throw new FormatException("fuel.json is not an object.");

            return new FuelConfig(
                SchemaVersion: Field(root, "SchemaVersion") is { } version ? AsText(version) : null,
                Main: Field(root, "Main") is { ValueKind: JsonValueKind.Object } main ? ReadMain(main) : null,
                PostInstall: Items(root, "PostInstall").Select(ReadPostInstall).ToList(),
                Registry: Items(root, "Registry").Select(ReadRegistry).ToList(),
                UnknownFields: root.EnumerateObject()
                    .Select(property => property.Name)
                    .Where(name => !KnownFields.Contains(name))
                    .ToList());
        }
    }

    /// <inheritdoc cref="Parse(string)"/>
    public static async Task<FuelConfig> ReadAsync(string path, CancellationToken cancellationToken = default) =>
        Parse(await File.ReadAllTextAsync(path, cancellationToken));

    private static FuelCommand ReadMain(JsonElement main)
    {
        var command = RequiredText(main, "Command", "Main");
        var workingDirectory = Field(main, "WorkingSubdirOverride") is { } dir ? AsText(dir) : null;

        return new FuelCommand(
            GamePath.Normalize(command),
            Strings(main, "Args"),
            string.IsNullOrWhiteSpace(workingDirectory) ? null : NullIfRoot(GamePath.Normalize(workingDirectory)));
    }

    private static FuelPostInstall ReadPostInstall(JsonElement step) =>
        new(GamePath.Normalize(RequiredText(step, "Command", "PostInstall")),
            Strings(step, "Args"),
            Items(step, "ValidReturns").Select(AsInt).ToList(),
            Field(step, "AlwaysRun") is { } always && AsBool(always));

    private static FuelRegistryEntry ReadRegistry(JsonElement entry)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (Field(entry, "SubKeyValues") is { ValueKind: JsonValueKind.Object } subKeyValues)
        {
            foreach (var value in subKeyValues.EnumerateObject())
                values[value.Name] = AsText(value.Value);
        }

        return new FuelRegistryEntry(
            RequiredText(entry, "Key", "Registry"),
            values,
            Field(entry, "Type") is { } type ? AsText(type).ToUpperInvariant() : "STRING",
            Field(entry, "Operation") is { } operation ? AsText(operation).ToUpperInvariant() : "WRITE");
    }

    // Field names are matched without regard to case; fuel.json files are hand-written.
    private static JsonElement? Field(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind != JsonValueKind.Null)
                return property.Value;
        }

        return null;
    }

    private static IEnumerable<JsonElement> Items(JsonElement element, string name) =>
        Field(element, name) switch
        {
            { ValueKind: JsonValueKind.Array } array => array.EnumerateArray(),
            null => [],
            { } other => throw new FormatException($"fuel.json: \"{name}\" should be a list, not {other.ValueKind}."),
        };

    private static List<string> Strings(JsonElement element, string name) =>
        Field(element, name) switch
        {
            { ValueKind: JsonValueKind.Array } array => array.EnumerateArray().Select(AsText).ToList(),
            // A single string is taken as one argument.
            { ValueKind: JsonValueKind.String } text => [text.GetString()!],
            null => [],
            { } other => throw new FormatException($"fuel.json: \"{name}\" should be a list, not {other.ValueKind}."),
        };

    private static string RequiredText(JsonElement element, string name, string section) =>
        Field(element, name) is { } value && AsText(value) is { Length: > 0 } text
            ? text
            : throw new FormatException($"fuel.json: {section} has no \"{name}\".");

    private static string AsText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => throw new FormatException($"fuel.json: expected text, found {value.ValueKind}."),
    };

    private static int AsInt(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number => value.GetInt32(),
        JsonValueKind.String when int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) => number,
        _ => throw new FormatException($"fuel.json: expected a number, found {value.GetRawText()}."),
    };

    private static bool AsBool(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => bool.TryParse(value.GetString(), out var flag) && flag,
        _ => false,
    };

    private static string? NullIfRoot(string path) => path.Length == 0 ? null : path;
}
