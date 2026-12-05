using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Reelshelf.Worker.Test;

/// <summary>
/// The worker end to end against <see cref="FakeWorkerApi"/>: claim, download, encode with the real ffmpeg on clips
/// generated with <c>lavfi</c>, upload, progress, completion, shutdown and preemption.
/// </summary>
public sealed partial class WorkerLoopTests : IAsyncLifetime
{
    private static readonly string[] TranscodeOutputs =
        [OutputFiles.Video, .. OutputFiles.Frames, OutputFiles.Preview];

    private static readonly string[] TrimOutputs = [OutputFiles.Video, .. OutputFiles.Frames];

    private readonly string root = Path.Combine(Path.GetTempPath(), "reelshelf-worker-test-" + Guid.NewGuid().ToString("N"));
    private FakeWorkerApi api = null!;
    private ServiceProvider services = null!;

    private string WorkDirectory => Path.Combine(root, "work");

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(root);
        api = new FakeWorkerApi(Path.Combine(root, "storage"));
        services = BuildServices();
        return Task.CompletedTask;
    }

    /// <summary>
    /// The worker's services against the fake API, with <paramref name="overrides"/> on top of the test settings and
    /// <paramref name="configure"/> after the worker's own registrations.
    /// </summary>
    private ServiceProvider BuildServices(Dictionary<string, string?>? overrides = null,
        Action<ServiceCollection>? configure = null)
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(Settings(overrides)).Build();
        ServiceCollection collection = new();
        collection.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Debug));
        collection.AddTranscodeWorker(configuration);
        configure?.Invoke(collection);
        return collection.BuildServiceProvider();
    }

    /// <summary>The test settings, with <paramref name="overrides"/> on top.</summary>
    private Dictionary<string, string?> Settings(Dictionary<string, string?>? overrides = null)
    {
        Dictionary<string, string?> settings = new()
        {
            ["Worker:ApiBaseUrl"] = api.BaseUrl,
            ["Worker:Secret"] = FakeWorkerApi.Secret,
            ["Worker:Preset"] = "12",
            ["Worker:LogicalProcessors"] = "2",
            ["Worker:TargetBitrateKbps"] = "1000",
            ["Worker:Niceness"] = "5",
            ["Worker:WorkDirectory"] = WorkDirectory,
            ["Worker:ShutdownGrace"] = "00:00:00.200"
        };
        foreach ((string key, string? value) in overrides ?? [])
        {
            settings[key] = value;
        }

        return settings;
    }

    /// <summary>
    /// Runs the worker with ffmpeg replaced by a script that runs <paramref name="before"/> (sh) when its arguments
    /// contain <paramref name="match"/>, then the real ffmpeg, and with the given shutdown grace.
    /// </summary>
    private async Task UseFfmpegWrapperAsync(string match, string before, TimeSpan shutdownGrace)
    {
        string script = Path.Combine(root, "ffmpeg-wrapper.sh");
        await File.WriteAllTextAsync(script, $$"""
            #!/bin/sh
            case " $* " in
              *" {{match}} "*) {{before}} ;;
            esac
            exec ffmpeg "$@"

            """);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await services.DisposeAsync();
        services = BuildServices(new Dictionary<string, string?>
        {
            ["Worker:FfmpegPath"] = script,
            ["Worker:ShutdownGrace"] = shutdownGrace.ToString("c")
        });
    }

    public async Task DisposeAsync()
    {
        await services.DisposeAsync();
        await api.DisposeAsync();
        Directory.Delete(root, recursive: true);
    }

    [SvtAv1Fact]
    public async Task Transcode_EncodesTrimmed120FpsSource_CappedAt60Fps_CleansStaleWorkdir_AndCompletes()
    {
        // A stale job directory left by a crashed worker must be removed on StartAsync().
        string staleDir = Path.Combine(WorkDirectory, "stale-job");
        Directory.CreateDirectory(staleDir);
        await File.WriteAllTextAsync(Path.Combine(staleDir, "leftover.tmp"), "stale");

        string source = await GenerateAsync("source-120.mp4", "testsrc2=size=1280x720:rate=120:duration=4", audio: true,
            "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac");
        api.Enqueue(JobTypes.Transcode, source, TranscodeOutputs,
            """{"source_key": "uploads/x", "trim_start_seconds": 0.5, "trim_end_seconds": 3.5}""");

        Assert.True(await RunOnceAsync());

        Assert.False(Directory.Exists(staleDir));
        Assert.Null(api.Failure);
        JsonElement completion = Assert.IsType<JsonElement>(api.Completion);
        Assert.InRange(completion.GetProperty("length_seconds").GetDouble(), 2.9, 3.1);
        Assert.Equal(api.Uploads[OutputFiles.Video].Length, completion.GetProperty("size_bytes").GetInt64());
        JsonElement outputs = completion.GetProperty("outputs");
        Assert.Matches(Av1WithAac(), outputs.GetProperty("codecs").GetString());
        Assert.Equal(1280, outputs.GetProperty("width").GetInt32());
        Assert.Equal(720, outputs.GetProperty("height").GetInt32());
        // A 120 fps source is capped at 60, and the reported rate is the output's, rounded.
        Assert.Equal(60, outputs.GetProperty("fps").GetInt32());
        Assert.Equal(TranscodeOutputs.Order(), outputs.GetProperty("files").EnumerateArray().Select(file => file.GetString()).Order());

        AssertUploadHeaders(TranscodeOutputs);
        AssertFramesReportedAfterUpload();

        MediaInfo video = await ProbeAsync(api.Uploads[OutputFiles.Video].Path);
        Assert.Equal("av1", video.Video!.Codec);
        Assert.Equal("aac", video.Audio!.Codec);
        Assert.Equal(outputs.GetProperty("codecs").GetString(), Codecs.For(video));
        // The 120 fps source is capped at 60 fps, with a keyframe every second (60 frames).
        Assert.Equal("60/1", await FrameRateAsync(api.Uploads[OutputFiles.Video].Path));
        AssertKeyframesAboutASecondApart(await KeyframeTimesAsync(api.Uploads[OutputFiles.Video].Path));

        MediaInfo preview = await ProbeAsync(api.Uploads[OutputFiles.Preview].Path);
        Assert.Equal("av1", preview.Video!.Codec);
        Assert.Null(preview.Audio);
        Assert.Equal(640, preview.Video.Width);
        Assert.InRange(preview.DurationSeconds, 2.5, 3.2);
        Assert.Equal("15/1", await FrameRateAsync(api.Uploads[OutputFiles.Preview].Path));

        MediaInfo thumbnail = await ProbeAsync(api.Uploads[OutputFiles.Thumbnail].Path);
        Assert.Equal(1280, thumbnail.Video!.Width);

        Assert.Empty(Directory.EnumerateFileSystemEntries(WorkDirectory));
        Assert.Equal(0, api.Unauthorized);
    }

    [SvtAv1Fact]
    public async Task Transcode_FitsLargeSourcesInside1080p_AndToneMapsHdr()
    {
        // 10-bit, tagged PQ/BT.2020 like an HDR10 capture. The tags go on the frames with setparams, since ffmpeg 8
        // no longer lets -color_trc and -color_primaries override what the frames carry.
        string source = await GenerateAsync("hdr.mkv", "testsrc2=size=2560x1440:rate=30:duration=1", audio: false,
            "-vf", "format=yuv420p10le,setparams=color_trc=smpte2084:color_primaries=bt2020:colorspace=bt2020nc",
            "-c:v", "libsvtav1", "-preset", "12");
        api.Enqueue(JobTypes.Transcode, source, TranscodeOutputs);

        Assert.True(await RunOnceAsync());

        Assert.Null(api.Failure);
        JsonElement outputs = api.Completion!.Value.GetProperty("outputs");
        Assert.Equal(1920, outputs.GetProperty("width").GetInt32());
        Assert.Equal(1080, outputs.GetProperty("height").GetInt32());
        Assert.True(outputs.GetProperty("tone_mapped").GetBoolean());
        // No audio in the source, so none in the codecs.
        Assert.Matches(@"^av01\.0\.\d\dM\.08$", outputs.GetProperty("codecs").GetString());

        MediaInfo video = await ProbeAsync(api.Uploads[OutputFiles.Video].Path);
        Assert.Equal("bt709", video.Video!.ColorTransfer);
        Assert.Equal(8, video.Video.BitDepth);
        Assert.Equal(1920, (await ProbeAsync(api.Uploads[OutputFiles.Thumbnail].Path)).Video!.Width);
    }

    [SvtAv1Fact]
    public async Task Trim_StreamCopiesTheOutput_AndTakesNewFrames()
    {
        string source = await Av1SourceAsync();
        api.Enqueue(JobTypes.Trim, source, TrimOutputs, """{"trim_start_seconds": 1, "trim_end_seconds": 3}""");

        Assert.True(await RunOnceAsync());

        Assert.Null(api.Failure);
        JsonElement completion = api.Completion!.Value;
        // The cut starts on a keyframe, at most a second early.
        Assert.InRange(completion.GetProperty("length_seconds").GetDouble(), 1.9, 3.1);
        // The source is an output from before AAC, so its Opus audio is re-encoded on the way.
        Assert.Matches(Av1WithAac(), completion.GetProperty("outputs").GetProperty("codecs").GetString());
        Assert.Equal(TrimOutputs.Order(), api.Uploads.Keys.Order());
        AssertUploadHeaders(TrimOutputs);
        AssertFramesReportedAfterUpload();
    }

    [SvtAv1Fact]
    public async Task Audio_CopiesTheVideo_ReencodesOpusAsAac_AndTakesNewFrames()
    {
        string source = await Av1SourceAsync();
        api.Enqueue(JobTypes.Audio, source, TrimOutputs);

        Assert.True(await RunOnceAsync());

        Assert.Null(api.Failure);
        JsonElement completion = api.Completion!.Value;
        MediaInfo before = await ProbeAsync(source);
        Assert.InRange(completion.GetProperty("length_seconds").GetDouble(), before.DurationSeconds - 0.1,
            before.DurationSeconds + 0.1);
        Assert.Matches(Av1WithAac(), completion.GetProperty("outputs").GetProperty("codecs").GetString());
        Assert.Equal(TrimOutputs.Order(), api.Uploads.Keys.Order());
        AssertUploadHeaders(TrimOutputs);
        AssertFramesReportedAfterUpload();

        MediaInfo after = await ProbeAsync(api.Uploads[OutputFiles.Video].Path);
        Assert.Equal("aac", after.Audio!.Codec);
        // The picture is copied as it was, not re-encoded.
        Assert.Equal(before.Video!.Codec, after.Video!.Codec);
        Assert.Equal(before.Video.Width, after.Video.Width);
        Assert.Equal(before.Video.Level, after.Video.Level);
        Assert.Equal(await KeyframeTimesAsync(source), await KeyframeTimesAsync(api.Uploads[OutputFiles.Video].Path));
    }

    [SvtAv1Fact]
    public async Task FrameAccurateTrim_ReencodesExactRange_AndKeepsInputFrameRate()
    {
        string source = await GenerateAsync("av1-60.mp4", "testsrc2=size=640x360:rate=60:duration=4", audio: true,
            "-c:v", "libsvtav1", "-preset", "12", "-g", "60", "-pix_fmt", "yuv420p", "-c:a", "libopus",
            "-movflags", "+faststart");
        api.Enqueue(JobTypes.Trim, source, TrimOutputs,
            """{"trim_start_seconds": 0.5, "trim_end_seconds": 3, "frame_accurate": true}""");

        Assert.True(await RunOnceAsync());

        Assert.Null(api.Failure);
        Assert.InRange(api.Completion!.Value.GetProperty("length_seconds").GetDouble(), 2.4, 2.6);
        Assert.Equal("60/1", await FrameRateAsync(api.Uploads[OutputFiles.Video].Path));
        AssertKeyframesAboutASecondApart(await KeyframeTimesAsync(api.Uploads[OutputFiles.Video].Path));
    }

    [SvtAv1Fact]
    public async Task Thumbnails_RegeneratesTheFrames_AndLeavesTheVideo()
    {
        string source = await Av1SourceAsync();
        api.Enqueue(JobTypes.Thumbnails, source, OutputFiles.Frames);

        Assert.True(await RunOnceAsync());

        Assert.Null(api.Failure);
        JsonElement completion = api.Completion!.Value;
        Assert.Equal(new FileInfo(source).Length, completion.GetProperty("size_bytes").GetInt64());
        Assert.Equal(OutputFiles.Frames.Order(), api.Uploads.Keys.Order());
        Assert.Equal(OutputFiles.Frames, completion.GetProperty("outputs").GetProperty("files").EnumerateArray()
            .Select(file => file.GetString()!));
        AssertFramesReportedAfterUpload();
    }

    [SvtAv1Fact]
    public async Task ALostLease_DropsTheJob_WithoutReporting()
    {
        api.LoseLeaseOnProgress = true;
        string source = await Av1SourceAsync();
        api.Enqueue(JobTypes.Transcode, source, TranscodeOutputs);

        Assert.True(await RunOnceAsync());

        Assert.Null(api.Completion);
        Assert.Null(api.Failure);
        Assert.False(api.Uploads.ContainsKey(OutputFiles.Video));
        Assert.Empty(Directory.EnumerateFileSystemEntries(WorkDirectory));
    }

    [SvtAv1Fact]
    public async Task Shutdown_StopsAnEncodePastTheGrace_AndReleasesTheJob()
    {
        string source = await GenerateAsync("long.mp4", "testsrc2=size=1280x720:rate=30:duration=60", audio: false,
            "-c:v", "libx264", "-preset", "ultrafast");
        WorkerJob job = api.Enqueue(JobTypes.Transcode, source, TranscodeOutputs);

        WorkerLoop loop = services.GetRequiredService<WorkerLoop>();
        await loop.StartAsync();
        using CancellationTokenSource stopping = new();
        Task<bool> run = loop.RunOnceAsync(stopping.Token);
        // Shut down once the encode is under way.
        while (api.Progress.IsEmpty && !run.IsCompleted)
        {
            await Task.Delay(50);
        }

        await stopping.CancelAsync();
        Assert.True(await run.WaitAsync(TimeSpan.FromSeconds(30)));

        // Handed back, not failed, so the job keeps its attempts.
        Assert.Null(api.Completion);
        Assert.Null(api.Failure);
        JsonElement release = Assert.IsType<JsonElement>(api.Release);
        Assert.Equal(job.LeaseId, release.GetProperty("lease_id").GetGuid());
        Assert.Equal("release", api.Events.Last());
        Assert.Empty(Directory.EnumerateFileSystemEntries(WorkDirectory));
    }

    [SvtAv1Fact]
    public async Task Shutdown_WithinGrace_CompletesJobInsteadOfReleasing()
    {
        string started = Path.Combine(root, "encode-started");
        await UseFfmpegWrapperAsync("-progress", $"touch '{started}'", TimeSpan.FromMinutes(1));
        string source = await GenerateAsync("short.mp4", "testsrc2=size=320x240:rate=30:duration=1", audio: false,
            "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p");
        api.Enqueue(JobTypes.Transcode, source, TranscodeOutputs);

        WorkerLoop loop = services.GetRequiredService<WorkerLoop>();
        await loop.StartAsync();
        using CancellationTokenSource stopping = new();
        Task<bool> run = loop.RunOnceAsync(stopping.Token);
        while (!File.Exists(started) && !run.IsCompleted)
        {
            await Task.Delay(20);
        }

        await stopping.CancelAsync();
        Assert.True(await run.WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.NotNull(api.Completion);
        Assert.Null(api.Release);
        Assert.Null(api.Failure);
        Assert.Empty(Directory.EnumerateFileSystemEntries(WorkDirectory));
    }

    [SvtAv1Fact]
    public async Task Shutdown_BeforeTheEncode_ReleasesTheJobAtOnce()
    {
        // Frames take 30 s and the grace is a minute: only an immediate release finishes quickly.
        await UseFfmpegWrapperAsync("-frames:v", "sleep 30", TimeSpan.FromMinutes(1));
        string source = await Av1SourceAsync();
        api.Enqueue(JobTypes.Transcode, source, TranscodeOutputs);

        WorkerLoop loop = services.GetRequiredService<WorkerLoop>();
        await loop.StartAsync();
        using CancellationTokenSource stopping = new();
        Task<bool> run = loop.RunOnceAsync(stopping.Token);
        await Task.Delay(TimeSpan.FromSeconds(1));
        Stopwatch elapsed = Stopwatch.StartNew();
        await stopping.CancelAsync();
        Assert.True(await run.WaitAsync(TimeSpan.FromSeconds(20)));

        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(15), $"The release took {elapsed.Elapsed}");
        Assert.Null(api.Failure);
        Assert.NotNull(api.Release);
        Assert.False(api.Uploads.ContainsKey(OutputFiles.Video));
    }

    [SvtAv1Fact]
    public async Task ACrashDuringTheShutdownGrace_FailsAsRetryable_AndIsNotReleased()
    {
        // The encode crashes a second after it starts, while the shutdown's minute of grace is still running.
        string started = Path.Combine(root, "encode-started");
        await UseFfmpegWrapperAsync("-progress", $"touch '{started}'; sleep 1; kill -SEGV $$", TimeSpan.FromMinutes(1));
        string source = await Av1SourceAsync();
        api.Enqueue(JobTypes.Transcode, source, TranscodeOutputs);

        WorkerLoop loop = services.GetRequiredService<WorkerLoop>();
        await loop.StartAsync();
        using CancellationTokenSource stopping = new();
        Task<bool> run = loop.RunOnceAsync(stopping.Token);
        while (!File.Exists(started) && !run.IsCompleted)
        {
            await Task.Delay(20);
        }

        await stopping.CancelAsync();
        Assert.True(await run.WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.True(File.Exists(started));
        Assert.Null(api.Completion);
        Assert.Null(api.Release);
        JsonElement failure = Assert.IsType<JsonElement>(api.Failure);
        Assert.True(failure.GetProperty("retryable").GetBoolean());
        Assert.Contains("SIGSEGV", failure.GetProperty("error").GetString());
        Assert.Empty(Directory.EnumerateFileSystemEntries(WorkDirectory));
    }

    [SvtAv1Fact]
    public async Task Preemption_DuringTheEncode_ReleasesTheJobAtOnce_WithoutTheGrace()
    {
        ManualPreemption preemption = new();
        await services.DisposeAsync();
        services = BuildServices(new Dictionary<string, string?> { ["Worker:ShutdownGrace"] = "00:01:00" },
            collection => collection.AddSingleton<IPreemptionNotice>(preemption));
        string source = await GenerateAsync("long.mp4", "testsrc2=size=1280x720:rate=30:duration=60", audio: false,
            "-c:v", "libx264", "-preset", "ultrafast");
        WorkerJob job = api.Enqueue(JobTypes.Transcode, source, TranscodeOutputs);

        WorkerLoop loop = services.GetRequiredService<WorkerLoop>();
        await loop.StartAsync();
        Task<bool> run = loop.RunOnceAsync(CancellationToken.None);
        while (api.Progress.IsEmpty && !run.IsCompleted)
        {
            await Task.Delay(50);
        }

        Stopwatch elapsed = Stopwatch.StartNew();
        preemption.Preempt();
        Assert.True(await run.WaitAsync(TimeSpan.FromSeconds(20)));

        // The minute's grace isn't waited out: a preempted VM has seconds left.
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(10), $"The release took {elapsed.Elapsed}");
        Assert.Null(api.Completion);
        Assert.Null(api.Failure);
        JsonElement release = Assert.IsType<JsonElement>(api.Release);
        Assert.Equal(job.LeaseId, release.GetProperty("lease_id").GetGuid());
        Assert.Empty(Directory.EnumerateFileSystemEntries(WorkDirectory));

        // And nothing more is claimed.
        api.Enqueue(JobTypes.Transcode, source, TranscodeOutputs);
        int claims = api.Claims;
        Assert.False(await loop.RunOnceAsync(CancellationToken.None));
        Assert.Equal(claims, api.Claims);
    }

    [SvtAv1Fact]
    public async Task UnreadableInput_FailsAsNotRetryable()
    {
        string source = Path.Combine(root, "garbage.mp4");
        await File.WriteAllBytesAsync(source, new byte[4096]);
        api.Enqueue(JobTypes.Transcode, source, TranscodeOutputs);

        Assert.True(await RunOnceAsync());

        Assert.Null(api.Completion);
        JsonElement failure = Assert.IsType<JsonElement>(api.Failure);
        Assert.False(failure.GetProperty("retryable").GetBoolean());
        Assert.Contains("readable", failure.GetProperty("error").GetString());
    }

    [SvtAv1Fact]
    public async Task ExitWhenIdleAfter_FinishesTheJob_ThenStopsTheHostOnceIdle()
    {
        string source = await Av1SourceAsync();
        api.Enqueue(JobTypes.Thumbnails, source, OutputFiles.Frames);
        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(Settings(new Dictionary<string, string?>
        {
            ["Worker:ExitWhenIdleAfter"] = "00:00:01",
            ["Worker:IdlePollInterval"] = "00:00:00.100",
            ["Worker:MaxIdlePollInterval"] = "00:00:00.400"
        }));
        builder.Services.AddTranscodeWorker(builder.Configuration);
        using IHost host = builder.Build();

        // The host stops by itself: nothing here ever asks it to.
        Stopwatch elapsed = Stopwatch.StartNew();
        await host.RunAsync().WaitAsync(TimeSpan.FromMinutes(2));

        Assert.NotNull(api.Completion);
        Assert.Null(api.Failure);
        Assert.Equal(0, Environment.ExitCode);
        // A second of idling after the job, with the last wait cut short at the limit.
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(60), $"The worker took {elapsed.Elapsed} to exit");
        // The job's claim, then empty ones until the limit.
        Assert.True(api.Claims >= 3, $"Only {api.Claims} claims");
    }

    [SvtAv1Fact]
    public async Task StreamTranscode_EncodesNonFaststartMp4_WhileMiddlePartsArrive_AndReportsCoverEarly()
    {
        // Non-faststart MP4: moov sits at the very end (part 5), matching ShadowPlay / OBS recordings.
        string source = await GenerateAsync("non-faststart.mp4", "testsrc2=size=640x360:rate=30:duration=4", audio: true,
            "-c:v", "libx264", "-b:v", "1500k", "-pix_fmt", "yuv420p", "-c:a", "aac");
        byte[] allBytes = await File.ReadAllBytesAsync(source);
        int partCount = 5;
        long partSize = (allBytes.Length + partCount - 1) / partCount;
        // Ensure every part except possibly the last is exactly partSize.
        byte[][] chunks = Enumerable.Range(0, partCount).Select(i =>
        {
            int offset = (int)(i * partSize);
            int len = (int)Math.Min(partSize, allBytes.Length - offset);
            return allBytes[offset..(offset + len)];
        }).ToArray();

        // Start with ONLY part 1 and part 5 (ftyp + start of mdat + trailing moov) uploaded.
        api.StreamParts[1] = chunks[0];
        api.StreamParts[partCount] = chunks[partCount - 1];

        api.EnqueueStreaming(partSize, partCount, allBytes.Length, TranscodeOutputs, maxDurationSeconds: 60);
        await services.DisposeAsync();
        services = BuildServices(new Dictionary<string, string?>
        {
            ["Worker:StreamingPartWaitTimeout"] = "00:00:15",
            ["Worker:StreamingPartPollInterval"] = "00:00:00.050"
        });

        // Release middle parts 2..4 ONLY AFTER cover_ready has been reported from part 1 + part 5!
        Task<bool> runTask = RunOnceAsync();
        await api.CoverReported.Task.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.True(api.Uploads.ContainsKey(OutputFiles.Thumbnail), "thumbnail.jpg should be uploaded before middle parts arrive");
        Assert.False(api.Uploads.ContainsKey(OutputFiles.Video), "av1.mp4 cannot finish before middle parts arrive");
        Assert.Contains(api.Progress, report =>
            report.GetProperty("cover_ready").GetBoolean() && !report.GetProperty("thumbnails_ready").GetBoolean());

        for (int p = 2; p < partCount; p++)
        {
            await Task.Delay(50);
            api.StreamParts[p] = chunks[p - 1];
        }

        Assert.True(await runTask);
        Assert.Null(api.Failure);
        Assert.Equal(JobTypes.StreamTranscode, api.LastClaimCapabilities);

        JsonElement completion = Assert.IsType<JsonElement>(api.Completion);
        Assert.InRange(completion.GetProperty("length_seconds").GetDouble(), 3.8, 4.2);
        Assert.Equal(api.Uploads[OutputFiles.Video].Length, completion.GetProperty("size_bytes").GetInt64());
        foreach (string expected in TranscodeOutputs)
        {
            Assert.True(api.Uploads.ContainsKey(expected), $"missing output {expected}");
        }

        Assert.Contains(api.Progress, report => report.GetProperty("thumbnails_ready").GetBoolean());
        MediaInfo encoded = await ProbeAsync(api.Uploads[OutputFiles.Video].Path);
        Assert.Equal("av1", encoded.Video!.Codec);
    }

    [SvtAv1Fact]
    public async Task StreamTranscode_TimesOutWaitingForMissingPart_AndFailsCleanly()
    {
        string source = await GenerateAsync("stalled.mp4", "testsrc2=size=320x240:rate=30:duration=4", audio: false,
            "-c:v", "libx264", "-b:v", "1200k", "-pix_fmt", "yuv420p");
        byte[] allBytes = await File.ReadAllBytesAsync(source);
        int partCount = 4;
        long partSize = (allBytes.Length + partCount - 1) / partCount;

        // Upload part 1 and part 4, never upload parts 2..3.
        api.StreamParts[1] = allBytes[..(int)partSize];
        int lastStart = (int)((partCount - 1) * partSize);
        api.StreamParts[partCount] = allBytes[lastStart..];

        api.EnqueueStreaming(partSize, partCount, allBytes.Length, TranscodeOutputs);
        await services.DisposeAsync();
        services = BuildServices(new Dictionary<string, string?>
        {
            ["Worker:StreamingPartWaitTimeout"] = "00:00:00.400",
            ["Worker:StreamingPartPollInterval"] = "00:00:00.050"
        });

        Assert.True(await RunOnceAsync());
        Assert.Null(api.Completion);
        JsonElement failure = Assert.IsType<JsonElement>(api.Failure);
        Assert.False(failure.GetProperty("retryable").GetBoolean());
        Assert.Contains("Timed out waiting", failure.GetProperty("error").GetString());
    }

    [SvtAv1Fact]
    public async Task StreamTranscode_FallsBackToCompletedSource_WhenGetPartReturnsNoSuchUpload()
    {
        string source = await GenerateAsync("completed-midstream.mp4", "testsrc2=size=320x240:rate=30:duration=2", audio: false,
            "-c:v", "libx264", "-b:v", "800k", "-pix_fmt", "yuv420p");
        byte[] allBytes = await File.ReadAllBytesAsync(source);
        int partCount = 4;
        long partSize = (allBytes.Length + partCount - 1) / partCount;

        // Only part 1 & 4 exist in StreamParts; missing parts return NoSuchUpload, while /storage/source has the
        // completed object (simulating CompleteMultipartUpload finishing mid-encode).
        api.StreamParts[1] = allBytes[..(int)partSize];
        api.StreamParts[partCount] = allBytes[(int)((partCount - 1) * partSize)..];
        api.SimulateNoSuchUploadForMissingParts = true;

        api.EnqueueStreaming(partSize, partCount, allBytes.Length, TranscodeOutputs, completeSourcePath: source);

        Assert.True(await RunOnceAsync());
        Assert.Null(api.Failure);
        Assert.NotNull(api.Completion);
        Assert.True(api.Uploads.ContainsKey(OutputFiles.Video));
    }

    [SvtAv1Fact]
    public async Task StreamTranscode_RejectsSourceOverMaxDuration_WithoutEncoding()
    {
        string source = await GenerateAsync("too-long.mp4", "testsrc2=size=320x240:rate=30:duration=4", audio: false,
            "-c:v", "libx264", "-pix_fmt", "yuv420p");
        byte[] allBytes = await File.ReadAllBytesAsync(source);
        int partCount = 4;
        long partSize = (allBytes.Length + partCount - 1) / partCount;
        for (int p = 1; p <= partCount; p++)
        {
            int offset = (int)((p - 1) * partSize);
            int len = (int)Math.Min(partSize, allBytes.Length - offset);
            api.StreamParts[p] = allBytes[offset..(offset + len)];
        }

        api.EnqueueStreaming(partSize, partCount, allBytes.Length, TranscodeOutputs, maxDurationSeconds: 2);

        Assert.True(await RunOnceAsync());
        Assert.Null(api.Completion);
        Assert.False(api.Uploads.ContainsKey(OutputFiles.Video));
        JsonElement failure = Assert.IsType<JsonElement>(api.Failure);
        Assert.Contains("exceeds the plan limit", failure.GetProperty("error").GetString());
    }

    [Fact]
    public async Task StreamTranscode_AbortedUpload_FailsCleanlyWithoutEncoding()
    {
        // GetPart returns 404 NoSuchUpload and no completed object exists at /storage/source.
        api.SimulateNoSuchUploadForMissingParts = true;
        api.EnqueueStreaming(partSize: 1024 * 1024, partCount: 4, declaredSize: 4 * 1024 * 1024, TranscodeOutputs);

        Assert.True(await RunOnceAsync());

        Assert.Null(api.Completion);
        Assert.False(api.Uploads.ContainsKey(OutputFiles.Video));
        JsonElement failure = Assert.IsType<JsonElement>(api.Failure);
        Assert.False(failure.GetProperty("retryable").GetBoolean());
        Assert.Contains("aborted", failure.GetProperty("error").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.EnumerateFileSystemEntries(WorkDirectory));
    }

    [Fact]
    public async Task AnEmptyQueue_ClaimsNothing_AndOverflowWorkerOmitsStreamingCapability()
    {
        Assert.False(await RunOnceAsync());
        Assert.Empty(api.Events);
        Assert.Equal(JobTypes.StreamTranscode, api.LastClaimCapabilities);

        await services.DisposeAsync();
        services = BuildServices(new Dictionary<string, string?>
        {
            ["Worker:ExitWhenIdleAfter"] = "00:01:00"
        });

        Assert.False(await RunOnceAsync());
        Assert.Empty(api.Events);
        Assert.Null(api.LastClaimCapabilities);
    }

    private async Task<bool> RunOnceAsync()
    {
        WorkerLoop loop = services.GetRequiredService<WorkerLoop>();
        await loop.StartAsync();
        using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(3));
        return await loop.RunOnceAsync(timeout.Token);
    }

    private void AssertUploadHeaders(IEnumerable<string> names)
    {
        foreach (string name in names)
        {
            FakeWorkerApi.Upload upload = api.Uploads[name];
            Assert.Equal(OutputFiles.ContentType(name), upload.ContentType);
            Assert.Equal("public, max-age=31536000, immutable", upload.CacheControl);
            Assert.True(upload.Length > 0, $"{name} is empty");
        }
    }

    /// <summary>The first report with thumbnails_ready comes after all six frames are uploaded, and before av1.mp4.</summary>
    private void AssertFramesReportedAfterUpload()
    {
        List<string> events = api.Events.ToList();
        int ready = api.Progress.ToList().FindIndex(report => report.GetProperty("thumbnails_ready").GetBoolean());
        Assert.True(ready >= 0, "thumbnails_ready was never reported");
        int readyEvent = events.Select((name, index) => (name, index)).Where(pair => pair.name == "progress")
            .ElementAt(ready).index;
        foreach (string frame in OutputFiles.Frames)
        {
            Assert.True(events.IndexOf($"upload:{frame}") < readyEvent, $"{frame} was uploaded after thumbnails_ready");
        }

        int video = events.IndexOf($"upload:{OutputFiles.Video}");
        Assert.True(video < 0 || video > readyEvent, "av1.mp4 was uploaded before thumbnails_ready");
        Assert.Equal("complete", events[^1]);
    }

    private async Task<string> Av1SourceAsync() =>
        await GenerateAsync("av1.mp4", "testsrc2=size=640x360:rate=30:duration=4", audio: true,
            "-c:v", "libsvtav1", "-preset", "12", "-g", "30", "-pix_fmt", "yuv420p", "-c:a", "libopus",
            "-movflags", "+faststart");

    private async Task<string> GenerateAsync(string name, string video, bool audio, params string[] encode)
    {
        string output = Path.Combine(root, name);
        List<string> args = ["-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", video];
        if (audio)
        {
            args.AddRange(["-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000", "-shortest"]);
        }

        args.AddRange(encode);
        args.Add(output);
        await RunAsync("ffmpeg", args);
        return output;
    }

    private async Task<MediaInfo> ProbeAsync(string path) =>
        await services.GetRequiredService<FfmpegRunner>().ProbeAsync(path, CancellationToken.None);

    private static async Task<string> FrameRateAsync(string path) =>
        (await RunAsync("ffprobe", ["-v", "error", "-select_streams", "v:0", "-show_entries", "stream=r_frame_rate",
            "-of", "default=noprint_wrappers=1:nokey=1", path])).Trim();

    /// <summary>The presentation times of the video's keyframes, in seconds.</summary>
    private static async Task<List<double>> KeyframeTimesAsync(string path) =>
        (await RunAsync("ffprobe", ["-v", "error", "-select_streams", "v:0", "-skip_frame", "nokey",
            "-show_entries", "frame=pts_time", "-of", "csv=p=0", path]))
        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(line => double.Parse(line.TrimEnd(','), System.Globalization.CultureInfo.InvariantCulture))
        .ToList();

    /// <summary>A keyframe at the start and then one about every second, which stream-copied trims rely on.</summary>
    private static void AssertKeyframesAboutASecondApart(List<double> keyframes)
    {
        Assert.True(keyframes.Count >= 2, $"only {keyframes.Count} keyframe(s)");
        Assert.InRange(keyframes[0], 0, 0.05);
        foreach ((double previous, double next) in keyframes.Zip(keyframes.Skip(1)))
        {
            Assert.InRange(next - previous, 0.9, 1.1);
        }
    }

    private static async Task<string> RunAsync(string tool, IEnumerable<string> args)
    {
        ProcessStartInfo start = new(tool) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(start)!;
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        string stdout = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"{tool} failed: {await stderr}");
        return stdout;
    }

    [GeneratedRegex(@"^av01\.0\.\d\dM\.08,mp4a\.40\.2$")]
    private static partial Regex Av1WithAac();

    private sealed class ManualPreemption : IPreemptionNotice
    {
        private readonly CancellationTokenSource source = new();

        public CancellationToken Preempted => source.Token;

        public void Preempt() => source.Cancel();
    }
}
