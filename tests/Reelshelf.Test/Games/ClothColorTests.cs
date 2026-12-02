using System.Globalization;
using FFMpegCore;
using Reelshelf.Games;
using Xunit;

namespace Reelshelf.Test.Games;

public class ClothColorTests
{
    [Fact]
    public void FromRgb_MutesCoverHue_LetsSmallAccentWin_AndKeepsLightDarkAndGreyInBand()
    {
        // Pure red stays red but is pulled well back into muted bookcloth saturation.
        (int r, int g, int b) = Parse(ClothColor.FromRgb(Pixels((230, 30, 30), 100))!);
        Assert.True(r > g && r > b, "red cover should stay red");
        Assert.True(g > 40 && b > 40, "red cover should be muted");

        // Mostly grey with a small green logo accent picks up the green accent.
        byte[] accented = [.. Pixels((120, 120, 120), 85), .. Pixels((60, 200, 60), 15)];
        (int ar, int ag, int ab) = Parse(ClothColor.FromRgb(accented)!);
        Assert.True(ag > ar && ag > ab);

        // Pure grey produces a neutral grey cloth.
        (int gr, int gg, int gb) = Parse(ClothColor.FromRgb(Pixels((150, 150, 150), 100))!);
        Assert.Equal(gr, gg);
        Assert.Equal(gg, gb);

        // Pale and near-black covers stay inside the visible mid-tone cloth band.
        (int lr, int lg, int lb) = Parse(ClothColor.FromRgb(Pixels((200, 240, 255), 100))!);
        (int dr, int dg, int db) = Parse(ClothColor.FromRgb(Pixels((10, 20, 60), 100))!);
        Assert.True(Math.Max(lr, Math.Max(lg, lb)) < 200, "a pale cover still gets a mid-tone cloth");
        Assert.True(Math.Max(dr, Math.Max(dg, db)) > 40, "a near-black cover still gets a visible cloth");
    }

    [Fact]
    public void FromRgb_ReturnsNull_ForBlackWhiteOnlyOrEmpty_AndIgnoresTrailingBytes()
    {
        byte[] bw = [.. Pixels((0, 0, 0), 50), .. Pixels((255, 255, 255), 50)];
        Assert.Null(ClothColor.FromRgb(bw));
        Assert.Null(ClothColor.FromRgb([]));
        Assert.Null(ClothColor.FromRgb([200, 30]));

        // Trailing incomplete RGB triplet does not throw or corrupt a valid pixel buffer.
        byte[] withTrailing = [.. Pixels((230, 30, 30), 10), 12, 34];
        Assert.NotNull(ClothColor.FromRgb(withTrailing));
    }

    /// <summary>Runs the real ffmpeg, which CI installs, on generated cover images and rejects bad inputs.</summary>
    [Fact]
    public async Task FromImageAsync_ReadsJpgAndPngCovers_AndRejectsEmptyOrCorruptInput()
    {
        foreach (string extension in new[] { "jpg", "png" })
        {
            string path = Path.Combine(Path.GetTempPath(), $"cover-{Guid.NewGuid():N}.{extension}");
            try
            {
                await FFMpegArguments
                    .FromFileInput("color=c=0x2060c0:size=264x352", verifyExists: false, options => options.ForceFormat("lavfi"))
                    .OutputToFile(path, overwrite: true, options => options.WithCustomArgument("-frames:v 1"))
                    .ProcessAsynchronously();

                (int r, int g, int b) = Parse((await ClothColor.FromImageAsync(await File.ReadAllBytesAsync(path), CancellationToken.None))!);
                Assert.True(b > r && b > g);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        await Assert.ThrowsAsync<ArgumentException>(() => ClothColor.FromImageAsync([], CancellationToken.None));
        await Assert.ThrowsAnyAsync<Exception>(() => ClothColor.FromImageAsync("not an image"u8.ToArray(), CancellationToken.None));
    }

    [Fact]
    public void CanFetch_OnlyAllowsIgdbCoversOverHttps()
    {
        Assert.True(GameCoverColors.CanFetch("https://images.igdb.com/igdb/image/upload/t_cover_big/co9rk1.jpg"));
        foreach (string? bad in new string?[]
        {
            "http://images.igdb.com/igdb/image/upload/t_cover_big/co9rk1.jpg",
            "https://example.com/cover.jpg",
            "https://images.igdb.com.example.com/cover.jpg",
            "file:///etc/passwd",
            null
        })
        {
            Assert.False(GameCoverColors.CanFetch(bad));
        }
    }

    private static byte[] Pixels((byte R, byte G, byte B) colour, int count)
    {
        byte[] pixels = new byte[count * 3];
        for (int i = 0; i < count; i++)
        {
            pixels[i * 3] = colour.R;
            pixels[i * 3 + 1] = colour.G;
            pixels[i * 3 + 2] = colour.B;
        }

        return pixels;
    }

    private static (int R, int G, int B) Parse(string hex)
    {
        Assert.Matches("^#[0-9a-f]{6}$", hex);
        return (
            int.Parse(hex[1..3], NumberStyles.HexNumber),
            int.Parse(hex[3..5], NumberStyles.HexNumber),
            int.Parse(hex[5..7], NumberStyles.HexNumber));
    }
}
