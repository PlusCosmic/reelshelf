using System.Text.Json;
using Xunit;

namespace Reelshelf.Worker.Test;

/// <summary>Frame timing, trim input, codecs strings, ffprobe parsing, settings, backoff and range parsing.</summary>
public class JobDataTests
{
    [Fact]
    public void FrameTimings_AndOutputFiles_MatchTheContract()
    {
        Assert.Equal([0, 10, 20, 30, 40, 50], FrameTimings.For(60));
        Assert.Equal([0, 0.5, 1, 1.5, 2, 2.5], FrameTimings.For(3));
        Assert.Equal([0, 0, 0, 0, 0, 0], FrameTimings.For(0));
        Assert.Equal(OutputFiles.Frames.Count, FrameTimings.For(12.3).Count);

        Assert.Equal(20, FrameTimings.PreviewStart(60, 3));
        Assert.Equal(1, FrameTimings.PreviewStart(4, 3));
        Assert.Equal(0, FrameTimings.PreviewStart(2, 3));

        Assert.Equal(
            ["thumbnail.jpg", "thumbnail_1.jpg", "thumbnail_2.jpg", "thumbnail_3.jpg", "thumbnail_4.jpg", "thumbnail_5.jpg"],
            OutputFiles.Frames);
        Assert.Equal("image/jpeg", OutputFiles.ContentType("thumbnail_2.jpg"));
        Assert.Equal("video/mp4", OutputFiles.ContentType("av1.mp4"));
        Assert.Equal("video/mp4", OutputFiles.ContentType("preview.mp4"));
    }

    [Fact]
    public void JobInput_ParsesClampsAndValidatesTrim()
    {
        JobInput input = JobInput.Parse(Json("""
            {"source_key": "uploads/x", "trim_start_seconds": 2.5, "trim_end_seconds": 9, "frame_accurate": true, "x": 1}
            """));

        Assert.Equal(new JobInput(2.5, 9, true), input);
        Assert.Equal(new TrimRange(2.5, 6.5, true), input.Resolve(30));

        JobInput none = JobInput.Parse(Json("""{"source_key": "uploads/x"}"""));
        Assert.False(none.HasTrim);
        Assert.Equal(new TrimRange(0, 30, false), none.Resolve(30));
        Assert.False(JobInput.Parse(Json("null")).HasTrim);

        // Clamping to the source duration, and rejecting trims that keep nothing.
        Assert.Equal(new TrimRange(10, 20, true), new JobInput(10, 99, false).Resolve(30));
        Assert.Equal(new TrimRange(0, 30, false), new JobInput(-1, 30, false).Resolve(30));

        JobFailedException failure = Assert.Throws<JobFailedException>(() => new JobInput(40, null, false).Resolve(30));
        Assert.False(failure.Retryable);
        Assert.Throws<JobFailedException>(() => new JobInput(10, 5, false).Resolve(30));
    }

    [Fact]
    public void JobInput_ParsesStreamingMetadata_AndRequiresPositiveFields()
    {
        JobInput input = JobInput.Parse(Json(
            """{"upload_id": "up-1", "part_size": 8388608, "part_count": 5, "declared_size": 36000000, "max_duration_seconds": 60}"""));

        Assert.True(input.HasStreamingSource);
        Assert.Equal("up-1", input.UploadId);
        Assert.Equal(8_388_608, input.PartSize);
        Assert.Equal(5, input.PartCount);
        Assert.Equal(36_000_000, input.DeclaredSize);
        Assert.Equal(60, input.MaxDurationSeconds);

        Assert.False((input with { UploadId = "   " }).HasStreamingSource);
        Assert.False((input with { PartSize = 0 }).HasStreamingSource);
        Assert.False((input with { PartCount = 0 }).HasStreamingSource);
        Assert.False((input with { DeclaredSize = -1 }).HasStreamingSource);
    }

    [Theory]
    [InlineData("Main", -99, "yuv420p", 426, 240, "av01.0.00M.08", 0, 1)]
    [InlineData("Main", 5, "yuv420p", 1280, 720, "av01.0.05M.08", 5, 8)]
    [InlineData("Main", null, "yuv420p10le", 1080, 1920, "av01.0.08M.10", 8, 9)]
    [InlineData("High", 12, "yuv444p", 3840, 2160, "av01.1.12M.08", 12, 13)]
    public void Codecs_DescribeAv1Streams_AndComputeLevelsFor30And60Fps(
        string profile,
        int? level,
        string pixelFormat,
        int width,
        int height,
        string expectedVideo,
        int expectedLevel30,
        int expectedLevel60)
    {
        VideoStreamInfo video = new("av1", profile, level, width, height, pixelFormat, "bt709", "bt709", FrameRate.Default);

        Assert.Equal(expectedVideo, Codecs.Video(video));
        Assert.Equal(expectedLevel30, Codecs.Av1Level(width, height, 30));
        Assert.Equal(expectedLevel60, Codecs.Av1Level(width, height, 60));
    }

    [Fact]
    public void Codecs_AppendAudio_AndRejectNonAv1()
    {
        VideoStreamInfo video = new("av1", "Main", 8, 1920, 1080, "yuv420p", null, null, FrameRate.Default);

        Assert.Equal("av01.0.08M.08,opus", Codecs.For(new MediaInfo(10, 1, video, new AudioStreamInfo("opus", null))));
        Assert.Equal("av01.0.08M.08", Codecs.For(new MediaInfo(10, 1, video, null)));
        Assert.Throws<InvalidOperationException>(() => Codecs.Video(video with { Codec = "h264" }));
    }

    [Fact]
    public void MediaInfo_ReadsFfprobeJson_AndFallsBackToLongestStream()
    {
        MediaInfo media = MediaInfo.Parse("""
            {
              "streams": [
                {"codec_type": "video", "codec_name": "mjpeg", "width": 300, "height": 300, "disposition": {"attached_pic": 1}},
                {"codec_type": "video", "codec_name": "hevc", "profile": "Main 10", "level": 153, "width": 3840,
                 "height": 2160, "pix_fmt": "yuv420p10le", "color_transfer": "smpte2084", "color_primaries": "bt2020",
                 "duration": "12.480000"},
                {"codec_type": "audio", "codec_name": "aac", "profile": "LC", "duration": "12.500000"}
              ],
              "format": {"duration": "12.500000", "size": "48213004"}
            }
            """);

        Assert.Equal(12.5, media.DurationSeconds);
        Assert.Equal(48_213_004, media.SizeBytes);
        Assert.Equal("hevc", media.Video!.Codec);
        Assert.Equal(3840, media.Video.Width);
        Assert.True(media.Video.IsHdr);
        Assert.Equal(10, media.Video.BitDepth);
        Assert.Equal("aac", media.Audio!.Codec);
        Assert.Equal("mp4a.40.2", Codecs.Audio(media.Audio));

        MediaInfo audioOnly = MediaInfo.Parse("""
            {"streams": [{"codec_type": "audio", "codec_name": "opus", "duration": "3.2"}], "format": {}}
            """);
        Assert.Equal(3.2, audioOnly.DurationSeconds);
        Assert.Null(audioOnly.Video);
        Assert.True(new VideoStreamInfo("h264", null, null, 1, 1, "yuv420p", "arib-std-b67", null, FrameRate.Default).IsHdr);
        Assert.False(new VideoStreamInfo("h264", null, null, 1, 1, "yuv420p", "bt709", null, FrameRate.Default).IsHdr);
    }

    [Fact]
    public void WorkerSettings_ValidatesAllFields_AndDefaultsStreamingToAlwaysOn()
    {
        static WorkerSettings Settings(Action<WorkerSettings>? configure = null)
        {
            WorkerSettings settings = new() { ApiBaseUrl = "https://reelshelf.example", Secret = new string('s', 32) };
            configure?.Invoke(settings);
            return settings;
        }

        Assert.Null(Settings().Problem());
        Assert.Null(Settings(s =>
        {
            s.ExitWhenIdleAfter = TimeSpan.FromMinutes(10);
            s.PreemptionNotice = "gce";
        }).Problem());

        Assert.NotNull(new WorkerSettings { Secret = new string('s', 32) }.Problem());
        Assert.NotNull(new WorkerSettings { ApiBaseUrl = "https://reelshelf.example", Secret = "short" }.Problem());
        Assert.NotNull(new WorkerSettings { ApiBaseUrl = "ftp://x", Secret = new string('s', 32) }.Problem());
        Assert.NotNull(Settings(s => s.Preset = 14).Problem());
        Assert.NotNull(Settings(s => s.Niceness = 20).Problem());
        Assert.NotNull(Settings(s => s.HighFrameRateBitrateKbps = 0).Problem());
        Assert.NotNull(Settings(s => s.ExitWhenIdleAfter = TimeSpan.Zero).Problem());
        Assert.NotNull(Settings(s => s.ExitWhenIdleAfter = TimeSpan.FromMinutes(-1)).Problem());
        Assert.NotNull(Settings(s => s.StreamingPartWaitTimeout = TimeSpan.Zero).Problem());
        Assert.NotNull(Settings(s => s.StreamingPartPollInterval = TimeSpan.Zero).Problem());
        Assert.Equal("Worker:PreemptionNotice must be empty or gce", Settings(s => s.PreemptionNotice = "aws").Problem());

        WorkerSettings alwaysOn = Settings();
        Assert.True(alwaysOn.EffectiveEnableStreaming);

        WorkerSettings overflow = Settings(s => s.ExitWhenIdleAfter = TimeSpan.FromMinutes(2));
        Assert.False(overflow.EffectiveEnableStreaming);

        overflow.EnableStreaming = true;
        Assert.True(overflow.EffectiveEnableStreaming);
    }

    [Fact]
    public void Backoff_DoublesUpToTheCeiling_AndResets()
    {
        Backoff backoff = new(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), new Random(1));

        double[] delays = Enumerable.Range(0, 6).Select(_ => backoff.Next().TotalSeconds).ToArray();
        double[] expected = [5, 10, 20, 30, 30, 30];
        for (int index = 0; index < delays.Length; index++)
        {
            Assert.InRange(delays[index], expected[index] * 0.8, expected[index] * 1.2);
        }

        backoff.Reset();
        Assert.InRange(backoff.Next().TotalSeconds, 4, 6);
    }

    [Fact]
    public void StreamingSourceProxy_ParsesHttpRanges()
    {
        Assert.True(StreamingSourceProxy.TryParseRange(null, 100, out long s, out long e, out bool partial));
        Assert.Equal((0, 99, false), (s, e, partial));

        Assert.True(StreamingSourceProxy.TryParseRange("bytes=0-", 100, out s, out e, out partial));
        Assert.Equal((0, 99, true), (s, e, partial));

        Assert.True(StreamingSourceProxy.TryParseRange("bytes=0-0", 100, out s, out e, out partial));
        Assert.Equal((0, 0, true), (s, e, partial));

        Assert.True(StreamingSourceProxy.TryParseRange("bytes=10-25", 100, out s, out e, out partial));
        Assert.Equal((10, 25, true), (s, e, partial));

        Assert.True(StreamingSourceProxy.TryParseRange("bytes=90-999", 100, out s, out e, out partial));
        Assert.Equal((90, 99, true), (s, e, partial));

        Assert.True(StreamingSourceProxy.TryParseRange("bytes=-16", 100, out s, out e, out partial));
        Assert.Equal((84, 99, true), (s, e, partial));

        Assert.True(StreamingSourceProxy.TryParseRange("bytes=-200", 100, out s, out e, out partial));
        Assert.Equal((0, 99, true), (s, e, partial));

        // Multi-range requests serve the first range.
        Assert.True(StreamingSourceProxy.TryParseRange("bytes=0-5, 10-15", 100, out s, out e, out partial));
        Assert.Equal((0, 5, true), (s, e, partial));

        Assert.False(StreamingSourceProxy.TryParseRange(null, 0, out _, out _, out _));
        Assert.False(StreamingSourceProxy.TryParseRange("bytes=0-0", 0, out _, out _, out _));
        Assert.False(StreamingSourceProxy.TryParseRange("bytes=-0", 100, out _, out _, out _));
        Assert.False(StreamingSourceProxy.TryParseRange("bytes=100-", 100, out _, out _, out _));
        Assert.False(StreamingSourceProxy.TryParseRange("bytes=30-20", 100, out _, out _, out _));
        Assert.False(StreamingSourceProxy.TryParseRange("bytes=abc-10", 100, out _, out _, out _));
        Assert.False(StreamingSourceProxy.TryParseRange("bytes=0-xyz", 100, out _, out _, out _));
        Assert.False(StreamingSourceProxy.TryParseRange("items=0-1", 100, out _, out _, out _));
    }

    private static JsonElement Json(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
