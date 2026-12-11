using LANCommander.Amazon.Library;

namespace LANCommander.Amazon.Tests;

public class EntitlementReaderTests
{
    [Fact]
    public void Reads_niles_library()
    {
        var games = EntitlementReader.Games(EntitlementReader.ReadList(Fixture.Text("library.json")));

        Assert.Equal(5, games.Count);
        Assert.All(games, game => Assert.Equal("Sonic:Game", game.Product.ProductLine));

        var escape = Assert.Single(games, game => game.Product.Id == Fixture.EscapeMonkey);
        Assert.Equal("Escape from Monkey Island", escape.Product.Title);
        Assert.False(string.IsNullOrEmpty(escape.Id));
        Assert.NotNull(escape.EntitledOn);
        Assert.NotNull(escape.Product.Details?.ReleaseDate);
    }

    [Fact]
    public void Finds_steam_app_ids()
    {
        var games = EntitlementReader.ReadList(Fixture.Text("library.json"));

        // Websites keys are in capitals in the real data.
        Assert.Contains(games, game => game.Product.Details?.SteamAppId is > 0);
        Assert.Contains(games, game => game.Product.Details?.SteamAppId is null);
    }

    [Fact]
    public void Reads_an_api_page_and_drops_duplicates()
    {
        const string json = """
            {
              "entitlements": [
                { "id": "e1", "state": "LIVE", "product": { "id": "p1", "title": "B" } },
                { "id": "e2", "state": "LIVE", "product": { "id": "p1", "title": "B" } },
                { "id": "e3", "state": "LIVE", "product": { "id": "p2", "title": "a",
                  "productDetail": { "details": { "websites": { "STEAM": "https://store.steampowered.com/app/31170/" } } } } },
                { "id": "e4", "state": "REVOKED", "product": { "id": "p3", "title": "C" } }
              ],
              "nextToken": "abc"
            }
            """;

        var page = EntitlementReader.ReadPage(json);
        var games = EntitlementReader.Games(page.Entitlements);

        Assert.Equal("abc", page.NextToken);
        Assert.Equal(["p2", "p1"], games.Select(game => game.Product.Id));
        Assert.Equal(31170, games[0].Product.Details!.SteamAppId);
    }
}
