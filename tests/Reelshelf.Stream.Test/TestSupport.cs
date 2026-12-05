using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Reelshelf.Stream.Test;

/// <summary>
/// A media domain for the tests: a synthetic 26 s AV1 clip shaped like the worker's outputs (1 s GOP, <c>+faststart</c>,
/// AAC audio) at 60 fps, served over real HTTP with range requests from <c>clips/{clipId}/v{1,2}/av1.mp4</c>.
/// </summary>
public sealed class MediaFixture : IAsyncLifetime
{
    public const double DurationSeconds = 26;
    public const string SigningKey = "test-signing-key-0123456789abcdef0123";
    public const string InternalSecret = "test-internal-secret-0123456789abcdef";

    private WebApplication? _server;

    public Guid ClipId { get; } = Guid.NewGuid();

    public string Root { get; } = Path.Combine(Path.GetTempPath(), $"reelshelf-stream-media-{Guid.NewGuid():N}");

    public string BaseUrl { get; private set; } = "";

    public async Task InitializeAsync()
    {
        string v1 = Path.Combine(Root, "clips", ClipId.ToString("D"), "v1");
        Directory.CreateDirectory(v1);
        string source = Path.Combine(v1, "av1.mp4");
        await Tools.RunAsync("ffmpeg", "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
            "-f", "lavfi", "-i", $"testsrc2=size=320x180:rate=60:duration={DurationSeconds.ToString(CultureInfo.InvariantCulture)}",
            "-f", "lavfi", "-i", $"sine=frequency=440:duration={DurationSeconds.ToString(CultureInfo.InvariantCulture)}",
            "-c:v", "libsvtav1", "-preset", "12", "-g", "60", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-ac", "2", "-movflags", "+faststart", source);
        string v2 = Path.Combine(Root, "clips", ClipId.ToString("D"), "v2");
        Directory.CreateDirectory(v2);
        File.Copy(source, Path.Combine(v2, "av1.mp4"));

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _server = builder.Build();
        _server.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(Root) });
        await _server.StartAsync();
        BaseUrl = _server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
    }

    public async Task DisposeAsync()
    {
        if (_server is not null)
        {
            await _server.DisposeAsync();
        }

        Directory.Delete(Root, recursive: true);
    }
}

/// <summary>The stream service in memory, over a cache folder of its own.</summary>
public sealed class StreamHost : IAsyncDisposable
{
    private readonly WebApplication _app;

    private StreamHost(WebApplication app, string cacheDirectory)
    {
        _app = app;
        CacheDirectory = cacheDirectory;
        Client = app.GetTestClient();
    }

    public HttpClient Client { get; }

    public string CacheDirectory { get; }

    public IServiceProvider Services => _app.Services;

    public static async Task<StreamHost> StartAsync(string mediaBaseUrl, string? cacheDirectory = null,
        params (string Key, string Value)[] settings)
    {
        cacheDirectory ??= Path.Combine(Path.GetTempPath(), $"reelshelf-stream-cache-{Guid.NewGuid():N}");
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Test" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Stream:MediaBaseUrl"] = mediaBaseUrl,
            ["Stream:SigningKey"] = MediaFixture.SigningKey,
            ["Stream:InternalSecret"] = MediaFixture.InternalSecret,
            ["Stream:CacheDirectory"] = cacheDirectory,
            // Short chunks keep the tests quick: 5 segments of 2 s, so the 26 s clip is chunks of 10, 10 and 6 s.
            ["Stream:ChunkDurationSeconds"] = "10",
            ["Stream:SegmentDurationSeconds"] = "2"
        });
        builder.Configuration.AddInMemoryCollection(
            settings.Select(setting => new KeyValuePair<string, string?>(setting.Key, setting.Value)));
        builder.AddStream();
        WebApplication app = builder.Build();
        app.MapStream();
        await app.StartAsync();
        return new StreamHost(app, cacheDirectory);
    }

    public string Signed(Guid clipId, int version, string file, string purpose, TimeSpan? lifetime = null)
    {
        long expires = (DateTimeOffset.UtcNow + (lifetime ?? TimeSpan.FromHours(6))).ToUnixTimeSeconds();
        string signature = StreamSignature.Compute(MediaFixture.SigningKey, purpose, clipId, version, expires);
        return $"/clips/{clipId:D}/v{version}/{file}?exp={expires}&sig={signature}";
    }

    public string Segment(Guid clipId, int version, int index) =>
        Path.Combine(CacheDirectory, clipId.ToString("D"), $"v{version}", HlsPlaylist.SegmentName(index));

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        if (Directory.Exists(CacheDirectory))
        {
            Directory.Delete(CacheDirectory, recursive: true);
        }
    }
}

public static class Tools
{
    public static async Task<string> RunAsync(string fileName, params string[] arguments)
    {
        ProcessStartInfo start = new(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"{fileName} failed: {await error}");
        return await output;
    }

    /// <summary>ffprobe's streams and format of a file, as JSON.</summary>
    public static async Task<JsonElement> ProbeAsync(string path)
    {
        string json = await RunAsync("ffprobe", "-v", "error", "-print_format", "json", "-show_format", "-show_streams", path);
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    public static JsonElement Stream(JsonElement probe, string type) =>
        probe.GetProperty("streams").EnumerateArray().First(stream => stream.GetProperty("codec_type").GetString() == type);

    public static double Seconds(JsonElement element, string name) =>
        double.Parse(element.GetProperty(name).GetString()!, CultureInfo.InvariantCulture);

    public static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, string what)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {what}");
            await Task.Delay(100);
        }
    }

    public static async Task<string> SaveAsync(HttpResponseMessage response, string extension)
    {
        string path = Path.Combine(Path.GetTempPath(), $"reelshelf-stream-{Guid.NewGuid():N}{extension}");
        await File.WriteAllBytesAsync(path, await response.Content.ReadAsByteArrayAsync());
        return path;
    }
}

/// <summary>A clock the test moves by hand.</summary>
public sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

public sealed class StubLifetime : IHostApplicationLifetime
{
    public CancellationToken ApplicationStarted => CancellationToken.None;
    public CancellationToken ApplicationStopping => CancellationToken.None;
    public CancellationToken ApplicationStopped => CancellationToken.None;

    public void StopApplication()
    {
    }
}
