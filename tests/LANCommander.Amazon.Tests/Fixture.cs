namespace LANCommander.Amazon.Tests;

/// <summary>Files from a real account (nile v1.2.0, December 2026), under Fixtures/.</summary>
internal static class Fixture
{
    public const string Caravan = "amzn1.adg.product.1d092246-e48f-40f6-83fd-924af905ca9b";
    public const string EscapeMonkey = "amzn1.adg.product.5fe86d64-2c5a-4ddf-a574-6e32ca7a0031";
    public const string Squirrel = "amzn1.adg.product.cd30d5a5-1a36-4888-be23-f87e0a488431";
    public const string CurseMonkey = "amzn1.adg.product.fe83dbda-6966-4ba6-b252-33faa24034e4";

    public static string PathOf(params string[] parts) =>
        Path.Combine([AppContext.BaseDirectory, "Fixtures", .. parts]);

    public static byte[] Manifest(string productId) => File.ReadAllBytes(PathOf("manifests", $"{productId}.raw"));

    public static string Fuel(string name) => File.ReadAllText(PathOf("fuel", $"{name}.json"));

    public static string Text(string name) => File.ReadAllText(PathOf(name));
}
