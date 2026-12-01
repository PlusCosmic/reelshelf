using Xunit;

namespace Reelshelf.Worker.Test;

public class EncodeArgumentsTests
{
    private static readonly WorkerSettings Settings = new()
    {
        Preset = 7, LogicalProcessors = 4, TargetBitrateKbps = 4000, HighFrameRateBitrateKbps = 6000
    };

    private static readonly FrameRate Thirty = new(30, 1);

    private static readonly TrimRange Whole = new(0, 60, false);

    [Fact]
    public void Transcode_BuildsBaseLpTrimAndToneMapArguments()
    {
        IReadOnlyList<string> args = EncodeArguments.Transcode("in", "out.mp4", Settings, Whole, toneMap: false, Thirty);

        AssertOption(args, "-c:v", "libsvtav1");
        AssertOption(args, "-preset", "7");
        AssertOption(args, "-b:v", "4000k");
        AssertOption(args, "-g", "30");
        AssertOption(args, "-svtav1-params", "lp=4");
        AssertOption(args, "-fps_mode", "cfr");
        AssertOption(args, "-movflags", "+faststart");
        AssertOption(args, "-c:a", "aac");
        AssertOption(args, "-b:a", "192k");
        AssertOption(args, "-ac", "2");
        AssertOption(args, "-map_metadata", "-1");
        AssertOption(args, "-progress", "pipe:1");
        Assert.Equal("out.mp4", args[^1]);

        string filter = Option(args, "-vf");
        Assert.StartsWith("fps=30,scale=", filter);
        Assert.EndsWith(",format=yuv420p", filter);
        Assert.DoesNotContain("zscale", filter);
        Assert.DoesNotContain("-ss", args);
        Assert.DoesNotContain("-t", args);
        Assert.DoesNotContain("-color_trc", args);

        // Unset LogicalProcessors leaves lp to SVT-AV1 and uses the default preset.
        IReadOnlyList<string> defaults = EncodeArguments.Transcode("in", "out.mp4", new WorkerSettings(), Whole, toneMap: false, Thirty);
        Assert.DoesNotContain("-svtav1-params", defaults);
        AssertOption(defaults, "-preset", "8");

        // Trim options come before -i so the re-encode is frame-accurate.
        IReadOnlyList<string> trimmed = EncodeArguments.Transcode("in", "out.mp4", Settings, new TrimRange(12.5, 30.25, true),
            toneMap: false, Thirty);
        int input = trimmed.ToList().IndexOf("-i");
        AssertOption(trimmed, "-ss", "12.5");
        AssertOption(trimmed, "-t", "30.25");
        Assert.True(trimmed.ToList().IndexOf("-ss") < input);
        Assert.True(trimmed.ToList().IndexOf("-t") < input);

        // HDR tone-mapping inserts the zscale/hable filter and tags the output BT.709.
        IReadOnlyList<string> hdr = EncodeArguments.Transcode("in", "out.mp4", Settings, Whole, toneMap: true, Thirty);
        Assert.Contains(EncodeArguments.ToneMapFilter, Option(hdr, "-vf"));
        AssertOption(hdr, "-color_primaries", "bt709");
        AssertOption(hdr, "-color_trc", "bt709");
        AssertOption(hdr, "-colorspace", "bt709");
    }

    [Fact]
    public void Transcode_PreservesFrameRateAndAppliesHighFrameRateBitrateAbove32Fps()
    {
        IReadOnlyList<string> sixty = EncodeArguments.Transcode("in", "out.mp4", Settings, Whole, toneMap: false,
            new FrameRate(60, 1));
        Assert.StartsWith("fps=60,scale=", Option(sixty, "-vf"));
        AssertOption(sixty, "-fps_mode", "cfr");
        AssertOption(sixty, "-g", "60");
        AssertOption(sixty, "-b:v", "6000k");

        IReadOnlyList<string> ntsc60 = EncodeArguments.Transcode("in", "out.mp4", Settings, Whole, toneMap: false,
            new FrameRate(60000, 1001));
        Assert.StartsWith("fps=60000/1001,", Option(ntsc60, "-vf"));
        AssertOption(ntsc60, "-g", "60");
        AssertOption(ntsc60, "-b:v", "6000k");

        IReadOnlyList<string> ntsc30 = EncodeArguments.Transcode("in", "out.mp4", Settings, Whole, toneMap: false,
            new FrameRate(30000, 1001));
        Assert.StartsWith("fps=30000/1001,", Option(ntsc30, "-vf"));
        AssertOption(ntsc30, "-g", "30");
        AssertOption(ntsc30, "-b:v", "4000k");

        // Exact boundary: 32 fps uses TargetBitrateKbps; 33 fps crosses HighFrameRateAbove and uses HighFrameRateBitrateKbps.
        IReadOnlyList<string> atThreshold = EncodeArguments.Transcode("in", "out.mp4", Settings, Whole, toneMap: false,
            new FrameRate(32, 1));
        AssertOption(atThreshold, "-b:v", "4000k");
        AssertOption(atThreshold, "-g", "32");

        IReadOnlyList<string> aboveThreshold = EncodeArguments.Transcode("in", "out.mp4", Settings, Whole, toneMap: false,
            new FrameRate(33, 1));
        AssertOption(aboveThreshold, "-b:v", "6000k");
        AssertOption(aboveThreshold, "-g", "33");
    }

    [Theory]
    [InlineData("60000/1001", "60000/1001", "60000/1001", 60)]
    [InlineData("144/1", "0/0", "60", 60)]
    [InlineData("2987/100", "30/1", "2987/100", 30)]
    [InlineData("0/0", "25/1", "25", 25)]
    [InlineData("-30/1", "30/0", "30", 30)]
    [InlineData("nonsense", "1/2", "30", 30)]
    public void TargetFrameRate_KeepsTheSourceRate_CappedAt60_Else30(
        string? average,
        string? real,
        string expected,
        int expectedKeyframeInterval)
    {
        FrameRate rate = FrameRate.Target(average, real);
        Assert.Equal(expected, rate.ToString());
        Assert.Equal(expectedKeyframeInterval, rate.KeyframeInterval);
    }

    [Fact]
    public void MediaInfo_ReadsTheTargetFrameRate_FromAvgFrameRate_ElseRFrameRate()
    {
        static MediaInfo Parse(string rates) => MediaInfo.Parse(
            """{"streams": [{"codec_type": "video", "codec_name": "h264", "width": 1920, "height": 1080, """ + rates +
            """}], "format": {"duration": "10"}}""");

        Assert.Equal(new FrameRate(60000, 1001),
            Parse("\"avg_frame_rate\": \"60000/1001\", \"r_frame_rate\": \"60000/1001\"").Video!.TargetFrameRate);
        Assert.Equal(new FrameRate(60, 1),
            Parse("\"avg_frame_rate\": \"0/0\", \"r_frame_rate\": \"144/1\"").Video!.TargetFrameRate);
        Assert.Equal(FrameRate.Default, Parse("\"codec_tag\": \"0\"").Video!.TargetFrameRate);
    }

    [Fact]
    public void TrimCopy_CopiesVideo_WithOptionalTrimAndAacReencode()
    {
        IReadOnlyList<string> cut = EncodeArguments.TrimCopy("in.mp4", "out.mp4", new TrimRange(5, 10, true));
        AssertOption(cut, "-c", "copy");
        AssertOption(cut, "-ss", "5");
        AssertOption(cut, "-t", "10");
        AssertOption(cut, "-avoid_negative_ts", "make_zero");
        AssertOption(cut, "-movflags", "+faststart");
        Assert.DoesNotContain("-vf", cut);
        Assert.DoesNotContain("libsvtav1", cut);

        IReadOnlyList<string> aac = EncodeArguments.TrimCopy("in.mp4", "out.mp4", Whole, Settings);
        AssertOption(aac, "-c:v", "copy");
        AssertOption(aac, "-c:a", "aac");
        AssertOption(aac, "-b:a", "192k");
        Assert.DoesNotContain("-c", aac);
        Assert.DoesNotContain("-ss", aac);
        Assert.DoesNotContain("-t", aac);
        Assert.DoesNotContain("-avoid_negative_ts", aac);
        Assert.DoesNotContain("libsvtav1", aac);
    }

    [Fact]
    public void Frame_ScalesInside1080p_ToneMapsHdr_AndOutputsFullRangeJpeg()
    {
        Assert.Equal(
            "scale=w='if(gte(iw,ih),min(1920,iw),min(1080,iw))':h='if(gte(iw,ih),min(1080,ih),min(1920,ih))'" +
            ":force_original_aspect_ratio=decrease:force_divisible_by=2",
            EncodeArguments.ScaleFilter());

        IReadOnlyList<string> sdr = EncodeArguments.Frame("in", "thumbnail_3.jpg", 30.1234, toneMap: false);
        AssertOption(sdr, "-ss", "30.123");
        AssertOption(sdr, "-frames:v", "1");
        Assert.Equal($"{EncodeArguments.ScaleFilter()},{EncodeArguments.JpegFilter}", Option(sdr, "-vf"));
        AssertOption(sdr, "-color_range", "pc");
        Assert.Equal("thumbnail_3.jpg", sdr[^1]);

        IReadOnlyList<string> hdr = EncodeArguments.Frame("in", "thumbnail.jpg", 0, toneMap: true);
        Assert.EndsWith($"{EncodeArguments.ToneMapFilter},{EncodeArguments.JpegFilter}", Option(hdr, "-vf"));
    }

    [Fact]
    public void Preview_IsShortSilentSmall_AndToneMapsHdr()
    {
        IReadOnlyList<string> sdr = EncodeArguments.Preview("in", "preview.mp4", 20, 60, toneMap: false);
        AssertOption(sdr, "-ss", "20");
        AssertOption(sdr, "-t", "3");
        Assert.Contains("-an", sdr);
        AssertOption(sdr, "-c:v", "libsvtav1");
        Assert.Contains("min(640,iw)", Option(sdr, "-vf"));
        Assert.StartsWith("fps=15,", Option(sdr, "-vf"));
        Assert.DoesNotContain("zscale", Option(sdr, "-vf"));

        Assert.Equal("1.5", Option(EncodeArguments.Preview("in", "preview.mp4", 0, 1.5, toneMap: false), "-t"));

        IReadOnlyList<string> hdr = EncodeArguments.Preview("in", "preview.mp4", 5, 10, toneMap: true);
        Assert.Contains(EncodeArguments.ToneMapFilter, Option(hdr, "-vf"));
        Assert.EndsWith(",format=yuv420p", Option(hdr, "-vf"));
    }

    private static string Option(IReadOnlyList<string> args, string name)
    {
        int index = args.ToList().IndexOf(name);
        Assert.True(index >= 0 && index + 1 < args.Count, $"{name} is missing");
        return args[index + 1];
    }

    private static void AssertOption(IReadOnlyList<string> args, string name, string value)
    {
        Assert.Equal(value, Option(args, name));
    }
}
