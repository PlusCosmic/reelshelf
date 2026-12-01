using Reelshelf.Games;
using Xunit;

namespace Reelshelf.Test.Games;

public class GameArtTests
{
    private static readonly Guid Category = Guid.Parse("6f1c1f9e-4b9a-4a59-9a43-0d1c8f1e2a3b");
    private const string Cover = "https://images.igdb.com/igdb/image/upload/t_cover_big/co1wj6.jpg";
    private const string KeyArt = "https://images.igdb.com/igdb/image/upload/t_1080p/sc5xyz.webp";
    private const string Logo = "https://images.igdb.com/igdb/image/upload/t_1080p/ar2x9z.png";

    [Fact]
    public void Keys_AndContentTypes_MatchOnlyValidIgdbImages()
    {
        string coverKey = GameArtKeys.For(Category, GameArtKind.Cover, Cover)!;
        string keyArtKey = GameArtKeys.For(Category, GameArtKind.KeyArt, KeyArt)!;
        string logoKey = GameArtKeys.For(Category, GameArtKind.Logo, Logo)!;

        Assert.Equal($"game-art/{Category}/cover/t_cover_big/co1wj6.jpg", coverKey);
        Assert.Equal($"game-art/{Category}/key-art/t_1080p/sc5xyz.webp", keyArtKey);
        Assert.Equal($"game-art/{Category}/logo/t_1080p/ar2x9z.png", logoKey);

        Assert.Equal("image/jpeg", GameArtKeys.ContentType(coverKey));
        Assert.Equal("image/webp", GameArtKeys.ContentType(keyArtKey));
        Assert.Equal("image/png", GameArtKeys.ContentType(logoKey));
        Assert.Throws<ArgumentOutOfRangeException>(() => GameArtKeys.ContentType("game-art/x/cover/a.gif"));

        foreach (string? invalid in new string?[]
        {
            null,
            "https://example.com/igdb/image/upload/t_cover_big/co1wj6.jpg",
            "http://images.igdb.com/igdb/image/upload/t_cover_big/co1wj6.jpg",
            "https://images.igdb.com/igdb/image/upload/t_cover_big/../co1wj6.jpg",
            "https://images.igdb.com/igdb/image/upload/t_cover_big/co1wj6.gif",
            "https://images.igdb.com/somewhere/else.jpg"
        })
        {
            Assert.Null(GameArtKeys.For(Category, GameArtKind.Cover, invalid));
        }
    }

    [Fact]
    public void TheCopy_IsServed_OnlyWhileR2IsConfiguredAndMatchesTheCurrentSource()
    {
        GameArtUrls urls = new("https://media.reelshelf.app/");
        string key = GameArtKeys.For(Category, GameArtKind.Cover, Cover)!;

        Assert.Equal($"https://media.reelshelf.app/{key}", urls.Serve(Category, GameArtKind.Cover, Cover, key));
        // Not copied yet.
        Assert.Equal(Cover, urls.Serve(Category, GameArtKind.Cover, Cover, null));
        // IGDB's cover changed and the new one isn't copied yet: the old copy isn't the cover any more.
        const string newCover = "https://images.igdb.com/igdb/image/upload/t_cover_big/co9zzz.jpg";
        Assert.Equal(newCover, urls.Serve(Category, GameArtKind.Cover, newCover, key));
        // A custom category's own URL is served as it is, and missing art stays null.
        Assert.Equal("https://example.com/c.png", urls.Serve(Category, GameArtKind.Cover, "https://example.com/c.png", null));
        Assert.Null(urls.Serve(Category, GameArtKind.KeyArt, null, null));
        // Without R2 configured, the source URL is always served directly.
        Assert.Equal(Cover, new GameArtUrls(null).Serve(Category, GameArtKind.Cover, Cover, key));
    }
}
