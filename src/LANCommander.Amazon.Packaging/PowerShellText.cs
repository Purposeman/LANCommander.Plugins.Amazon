namespace LANCommander.Amazon.Packaging;

/// <summary>Writes values into generated PowerShell so that they can't run as code.</summary>
internal static class PowerShellText
{
    /// <summary>A single-quoted literal: nothing in it is expanded.</summary>
    public static string Literal(string? value) => "'" + (value ?? "").Replace("'", "''") + "'";

    /// <summary><c>@('a', 'b')</c>, or <c>@()</c>.</summary>
    public static string Array(IEnumerable<string> values) => "@(" + string.Join(", ", values.Select(Literal)) + ")";

    /// <summary><c>@(0, 5100)</c>; 0 alone when the list is empty, as fuel.json means.</summary>
    public static string ExitCodes(IReadOnlyList<int> codes) =>
        "@(" + string.Join(", ", (codes.Count == 0 ? [0] : codes).Distinct()) + ")";

    /// <summary>Text for a comment line: line breaks removed.</summary>
    public static string Comment(string value) => value.ReplaceLineEndings(" ");
}
