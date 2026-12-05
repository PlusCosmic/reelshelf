using Xunit;

namespace Reelshelf.Stream.Test;

public sealed class HlsPlaylistTests
{
    [Theory]
    [InlineData(26.0, 13, 2.0)]
    [InlineData(25.0, 13, 1.0)]
    [InlineData(60.03, 30, 2.03)]
    [InlineData(1.2, 1, 1.2)]
    [InlineData(0.01, 1, 0.01)]
    public void SegmentCount_EndsOnTheExactRemainder(double duration, int count, double last)
    {
        Assert.Equal(count, HlsPlaylist.SegmentCount(duration, 2));
        Assert.Equal(last, HlsPlaylist.SegmentLength(count - 1, duration, 2), 3);
        if (count > 1)
        {
            Assert.Equal(2.0, HlsPlaylist.SegmentLength(0, duration, 2));
        }
    }

    [Fact]
    public void Build_IsACompleteVodPlaylistCarryingTheSignature()
    {
        string playlist = HlsPlaylist.Build(5.5, 2, "?exp=123&sig=abc");
        Assert.Equal(
            """
            #EXTM3U
            #EXT-X-VERSION:3
            #EXT-X-PLAYLIST-TYPE:VOD
            #EXT-X-INDEPENDENT-SEGMENTS
            #EXT-X-TARGETDURATION:2
            #EXT-X-MEDIA-SEQUENCE:0
            #EXTINF:2.000,
            seg_00000.ts?exp=123&sig=abc
            #EXTINF:2.000,
            seg_00001.ts?exp=123&sig=abc
            #EXTINF:1.500,
            seg_00002.ts?exp=123&sig=abc
            #EXT-X-ENDLIST

            """.ReplaceLineEndings("\n"), playlist);

        // A tail too short for a segment of its own joins the last one, which still rounds to the target.
        Assert.Contains("#EXTINF:2.030,\nseg_00029.ts\n#EXT-X-ENDLIST", HlsPlaylist.Build(60.03, 2, ""));
        Assert.Contains("#EXT-X-TARGETDURATION:2\n", HlsPlaylist.Build(60.03, 2, ""));
    }

    [Fact]
    public void EncodeArguments_FitIn720pAtUpTo30FpsWithTwoSecondKeyframes()
    {
        SourceInfo sixty = new(130, "60/1", true);
        IReadOnlyList<string> chunk = EncodeArguments.Chunk("https://media.example/a.mp4", "/tmp/out", sixty, 60, 60, 30, 2);
        string joined = string.Join(' ', chunk);
        Assert.Contains("-ss 60 -t 60 -i https://media.example/a.mp4", joined);
        Assert.Contains("fps=30,scale=w='if(gte(iw,ih),min(1280,iw),min(720,iw))'", joined);
        Assert.Contains("-c:v libx264 -preset veryfast -crf 23 -maxrate 3M -bufsize 6M", joined);
        Assert.Contains("-g 60 -keyint_min 60 -sc_threshold 0 -force_key_frames expr:gte(t,n_forced*2)", joined);
        Assert.Contains("-output_ts_offset 60", joined);
        Assert.Contains("-hls_flags temp_file -start_number 30", joined);

        // The first chunk doesn't seek; the last runs to the end; an NTSC rate is kept exactly.
        string last = string.Join(' ', EncodeArguments.Chunk("in", "/tmp/out", new SourceInfo(130, "30000/1001", false), 0, null, 0, 2));
        Assert.DoesNotContain("-ss", last);
        Assert.DoesNotContain(" -t ", last);
        Assert.Contains("fps=30000/1001,", last);
        Assert.Equal(30, new SourceInfo(10, null, false).OutputFrameRateValue);
        Assert.Equal(24, new SourceInfo(10, "24/1", false).OutputFrameRateValue);
    }

    [Theory]
    [InlineData("My clip", "My clip.mp4")]
    [InlineData("a/b\\c:d?.mp4", "a b c d.mp4")]
    [InlineData("  ..  ", "6f1d8a52-3c1b-4c55-9a1f-2a2b3c4d5e6f.mp4")]
    [InlineData(null, "6f1d8a52-3c1b-4c55-9a1f-2a2b3c4d5e6f.mp4")]
    public void DownloadFileName_IsSafeOnAnySystem(string? requested, string expected)
    {
        Assert.Equal(expected, DownloadFileName.Sanitize(requested, Guid.Parse("6f1d8a52-3c1b-4c55-9a1f-2a2b3c4d5e6f")));
    }
}
