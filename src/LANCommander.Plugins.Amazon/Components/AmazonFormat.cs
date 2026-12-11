using System.Globalization;
using LANCommander.Plugins.Amazon.Jobs;
using LANCommander.Server.UI.Controls;

namespace LANCommander.Plugins.Amazon.Components;

/// <summary>Formatting shared by the plugin's pages.</summary>
internal static class AmazonFormat
{
    public static string Bytes(double bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var unit = 0;

        while (bytes >= 1024 && unit < units.Length - 1)
        {
            bytes /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes:N0} {units[unit]}" : $"{bytes:N1} {units[unit]}";
    }

    public static string Duration(TimeSpan span)
        => span.TotalHours >= 1 ? $"{(int)span.TotalHours}h {span.Minutes}m"
            : span.TotalMinutes >= 1 ? $"{span.Minutes}m {span.Seconds}s"
            : $"{Math.Max(1, span.Seconds)}s";

    public static string StageLabel(AmazonImportStage stage) => stage switch
    {
        AmazonImportStage.Resolving => "Preparing",
        AmazonImportStage.Completed => "Imported",
        _ => stage.ToString(),
    };

    /// <summary>"4 minutes ago", for the middle of a sentence.</summary>
    public static string Ago(DateTimeOffset moment, TimeProvider? time = null)
    {
        var text = LocalTime.Describe((time ?? TimeProvider.System).GetUtcNow() - moment);

        return text.Length > 0 ? char.ToLowerInvariant(text[0]) + text[1..] : text;
    }

    /// <summary>
    /// Picks one of <paramref name="tones"/> for a key, the same on every page and across restarts
    /// (FNV-1a, since string hashes change between runs).
    /// </summary>
    public static int Tone(string? key, int tones)
    {
        var hash = 2166136261u;

        foreach (var c in key ?? "")
            hash = (hash ^ c) * 16777619u;

        return (int)(hash % (uint)tones);
    }

    /// <summary>"1 game", "3 games".</summary>
    public static string Count(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{count.ToString("N0", CultureInfo.CurrentCulture)} {many}";
}
