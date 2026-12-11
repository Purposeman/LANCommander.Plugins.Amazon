using LANCommander.Amazon.Manifests;

namespace LANCommander.Amazon.Tests;

public class ManifestReaderTests
{
    // Expected values come from nile's own reader (Python) on the same files.
    [Theory]
    [InlineData(Fixture.Caravan, 145, 3_268_445_776L, 27)]
    [InlineData(Fixture.EscapeMonkey, 737, 1_300_229_692L, 15)]
    [InlineData(Fixture.Squirrel, 200, 3_572_617_539L, 15)]
    [InlineData(Fixture.CurseMonkey, 60, 1_100_444_143L, 13)]
    public void Reads_real_manifests(string productId, int files, long totalSize, int directories)
    {
        var manifest = AmazonManifestReader.Read(Fixture.Manifest(productId));

        Assert.Equal(files, manifest.Files.Count);
        Assert.Equal(totalSize, manifest.TotalSize);
        Assert.Equal(directories, manifest.Directories.Count);
        Assert.Equal(["required"], manifest.Packages);
    }

    [Fact]
    public void Normalizes_mixed_separators_and_keeps_hashes()
    {
        var manifest = AmazonManifestReader.Read(Fixture.Manifest(Fixture.EscapeMonkey));
        var first = manifest.Files[0];

        // Amazon writes it as Textures\spago\C/3130.m4b
        Assert.Equal("Textures/spago/C/3130.m4b", first.Path);
        Assert.Equal(2_059_038, first.Size);
        Assert.Equal("3c77b3196a6ee3ff07789aa3061106a9ae9369b48d427378edcc0c2d335ec7d3", first.Sha256);
        Assert.DoesNotContain(manifest.Files, file => file.Path.Contains('\\'));
    }

    [Theory]
    [InlineData(Fixture.Caravan, "52ad4c79b94c2085cc53d213a6654cfbc521e5ed8352027cc1ef9f3120ee7c5f")]
    [InlineData(Fixture.EscapeMonkey, "09b8c210dead78f8fc971f5898624033c2aa7e2fa28d0c5e33b72d2d94c63407")]
    public void Finds_fuel_json(string productId, string sha256)
    {
        var manifest = AmazonManifestReader.Read(Fixture.Manifest(productId));

        var fuel = Assert.Single(manifest.Files, file => file.Path == "fuel.json");
        Assert.Equal(sha256, fuel.Sha256);
    }

    [Fact]
    public void Rejects_a_changed_body()
    {
        var bytes = Fixture.Manifest(Fixture.CurseMonkey);
        bytes[bytes.Length / 2] ^= 0xFF;

        Assert.Throws<ManifestFormatException>(() => AmazonManifestReader.Read(bytes));
    }

    [Fact]
    public void Rejects_a_truncated_file()
    {
        var bytes = Fixture.Manifest(Fixture.CurseMonkey)[..100];

        Assert.Throws<ManifestFormatException>(() => AmazonManifestReader.Read(bytes));
    }
}
