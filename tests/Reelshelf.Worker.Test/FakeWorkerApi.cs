using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Reelshelf.Worker.Test;

/// <summary>
/// The API's worker endpoints and a storage bucket on one loopback <see cref="HttpListener"/>: it hands out queued
/// jobs, records every report and stores PUT uploads with their headers. Events are kept in arrival order, so a test
/// can check that frames were uploaded before thumbnails were reported ready.
/// </summary>
public sealed class FakeWorkerApi : IAsyncDisposable
{
    public const string Secret = "worker-secret-0123456789abcdef-0123456789";

    private readonly HttpListener listener = new();
    private readonly ConcurrentQueue<WorkerJob> jobs = new();
    private readonly Task serving;
    private readonly string storageDirectory;

    public FakeWorkerApi(string storageDirectory)
    {
        this.storageDirectory = storageDirectory;
        Directory.CreateDirectory(storageDirectory);
        int port = FreePort();
        BaseUrl = $"http://127.0.0.1:{port}/";
        listener.Prefixes.Add(BaseUrl);
        listener.Start();
        serving = Task.Run(ServeAsync);
    }

    public string BaseUrl { get; }

    /// <summary>Progress reports answer 409, as when the job was reclaimed by another worker.</summary>
    public bool LoseLeaseOnProgress { get; set; }

    /// <summary>Last <c>X-Reelshelf-Worker-Capabilities</c> header sent on <c>POST /api/worker/claim</c>.</summary>
    public string? LastClaimCapabilities { get; private set; }

    /// <summary>Parts available via <c>/storage/parts/{n}</c> for streaming transcode tests.</summary>
    public ConcurrentDictionary<int, byte[]> StreamParts { get; } = new();

    /// <summary>When true, <c>/storage/parts/{n}</c> answers 404 <c>NoSuchUpload</c> (simulating a completed/aborted upload).</summary>
    public bool SimulateNoSuchUploadForMissingParts { get; set; }

    /// <summary>Signalled the first time a progress report arrives with <c>cover_ready: true</c>.</summary>
    public TaskCompletionSource CoverReported { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>"progress", "complete", "fail", "release" or "upload:{name}", in order.</summary>
    public ConcurrentQueue<string> Events { get; } = new();

    public ConcurrentQueue<JsonElement> Progress { get; } = new();

    public JsonElement? Completion { get; private set; }

    public JsonElement? Failure { get; private set; }

    public JsonElement? Release { get; private set; }

    public ConcurrentDictionary<string, Upload> Uploads { get; } = new();

    /// <summary>Requests to the worker API without the secret.</summary>
    public int Unauthorized { get; private set; }

    /// <summary>How many claims were made, empty ones included (they aren't in <see cref="Events"/>).</summary>
    public int Claims { get; private set; }

    public sealed record Upload(string Path, string? ContentType, string? CacheControl, long Length);

    /// <summary>Queues a job whose source is <paramref name="sourcePath"/> and with an upload URL per file name.</summary>
    public WorkerJob Enqueue(string type, string sourcePath, IEnumerable<string> outputs, string inputJson = "{}")
    {
        File.Copy(sourcePath, Path.Combine(storageDirectory, "source"), overwrite: true);
        using JsonDocument input = JsonDocument.Parse(inputJson);
        WorkerJob job = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), type, 1, 1, input.RootElement.Clone(),
            $"{BaseUrl}storage/source?X-Amz-Signature=abc",
            outputs.ToDictionary(name => name, name => $"{BaseUrl}storage/out/{name}?X-Amz-Signature=def"));
        jobs.Enqueue(job);
        return job;
    }

    /// <summary>
    /// Queues a <c>stream_transcode</c> job without writing <c>/storage/source</c> unless <paramref name="completeSourcePath"/>
    /// is provided (simulating an upload that completes mid-stream).
    /// </summary>
    public WorkerJob EnqueueStreaming(
        long partSize,
        int partCount,
        long declaredSize,
        IEnumerable<string> outputs,
        int? maxDurationSeconds = null,
        string? completeSourcePath = null)
    {
        string sourceFile = Path.Combine(storageDirectory, "source");
        if (completeSourcePath is not null)
        {
            File.Copy(completeSourcePath, sourceFile, overwrite: true);
        }
        else if (File.Exists(sourceFile))
        {
            File.Delete(sourceFile);
        }

        string inputJson = JsonSerializer.Serialize(new
        {
            source_key = "uploads/stream",
            upload_id = "upload-stream-1",
            part_size = partSize,
            part_count = partCount,
            declared_size = declaredSize,
            max_duration_seconds = maxDurationSeconds
        });
        using JsonDocument input = JsonDocument.Parse(inputJson);
        WorkerJob job = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), JobTypes.StreamTranscode, 1, 1,
            input.RootElement.Clone(),
            $"{BaseUrl}storage/source?X-Amz-Signature=abc",
            outputs.ToDictionary(name => name, name => $"{BaseUrl}storage/out/{name}?X-Amz-Signature=def"));
        jobs.Enqueue(job);
        return job;
    }

    private async Task ServeAsync()
    {
        while (listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync();
            }
            catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException)
            {
                return;
            }

            try
            {
                await HandleAsync(context);
            }
            catch (Exception)
            {
                context.Response.StatusCode = 500;
            }
            finally
            {
                context.Response.Close();
            }
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        HttpListenerRequest request = context.Request;
        HttpListenerResponse response = context.Response;
        string path = request.Url!.AbsolutePath;

        if (path.StartsWith("/storage/", StringComparison.Ordinal))
        {
            if (request.Headers["Authorization"] is not null)
            {
                // Storage must never see the worker secret.
                response.StatusCode = 400;
                return;
            }

            if (request.HttpMethod == "GET" && path == "/storage/source")
            {
                string sourceFile = Path.Combine(storageDirectory, "source");
                if (!File.Exists(sourceFile))
                {
                    response.StatusCode = 404;
                    return;
                }

                await using FileStream source = File.OpenRead(sourceFile);
                string? rangeHeader = request.Headers["Range"];
                if (!string.IsNullOrEmpty(rangeHeader) &&
                    StreamingSourceProxy.TryParseRange(rangeHeader, source.Length, out long start, out long end, out _))
                {
                    long len = end - start + 1;
                    source.Seek(start, SeekOrigin.Begin);
                    byte[] slice = new byte[len];
                    await source.ReadExactlyAsync(slice);
                    response.StatusCode = 206;
                    response.Headers["Content-Range"] = $"bytes {start}-{end}/{source.Length}";
                    response.ContentLength64 = len;
                    await response.OutputStream.WriteAsync(slice);
                    return;
                }

                response.ContentLength64 = source.Length;
                await source.CopyToAsync(response.OutputStream);
                return;
            }

            if (request.HttpMethod == "GET" && path.StartsWith("/storage/parts/", StringComparison.Ordinal))
            {
                if (int.TryParse(path["/storage/parts/".Length..], out int partNumber) &&
                    StreamParts.TryGetValue(partNumber, out byte[]? data))
                {
                    response.StatusCode = 200;
                    response.ContentLength64 = data.Length;
                    await response.OutputStream.WriteAsync(data);
                    return;
                }

                response.StatusCode = 404;
                string errorXml = SimulateNoSuchUploadForMissingParts
                    ? "<Error><Code>NoSuchUpload</Code></Error>"
                    : "<Error><Code>NoSuchPart</Code></Error>";
                byte[] errBytes = Encoding.UTF8.GetBytes(errorXml);
                response.ContentLength64 = errBytes.Length;
                await response.OutputStream.WriteAsync(errBytes);
                return;
            }

            if (request.HttpMethod == "PUT" && path.StartsWith("/storage/out/", StringComparison.Ordinal))
            {
                string name = path["/storage/out/".Length..];
                string target = Path.Combine(storageDirectory, "out-" + name);
                await using (FileStream file = File.Create(target))
                {
                    await request.InputStream.CopyToAsync(file);
                }

                Uploads[name] = new Upload(target, request.Headers["Content-Type"], request.Headers["Cache-Control"],
                    new FileInfo(target).Length);
                Events.Enqueue($"upload:{name}");
                response.StatusCode = 200;
                return;
            }

            response.StatusCode = 404;
            return;
        }

        if (request.Headers["Authorization"] != $"Bearer {Secret}")
        {
            Unauthorized++;
            response.StatusCode = 401;
            return;
        }

        if (path == "/api/worker/claim")
        {
            Claims++;
            LastClaimCapabilities = request.Headers[WorkerApiClient.CapabilitiesHeader];
            if (jobs.TryDequeue(out WorkerJob? job))
            {
                byte[] body = JsonSerializer.SerializeToUtf8Bytes(job, WorkerApiClient.JsonOptions);
                response.ContentType = "application/json";
                response.ContentLength64 = body.Length;
                await response.OutputStream.WriteAsync(body);
                return;
            }

            response.StatusCode = 204;
            return;
        }

        string report = path[(path.LastIndexOf('/') + 1)..];
        JsonElement json;
        using (StreamReader reader = new(request.InputStream, Encoding.UTF8))
        using (JsonDocument document = JsonDocument.Parse(await reader.ReadToEndAsync()))
        {
            json = document.RootElement.Clone();
        }

        if (report == "source-parts")
        {
            List<object> parts = [];
            foreach (JsonElement num in json.GetProperty("part_numbers").EnumerateArray())
            {
                int n = num.GetInt32();
                parts.Add(new { part_number = n, url = $"{BaseUrl}storage/parts/{n}?X-Amz-Signature=part{n}" });
            }

            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(
                new { parts, expires_at = DateTimeOffset.UtcNow.AddHours(1) },
                WorkerApiClient.JsonOptions);
            response.StatusCode = 200;
            response.ContentType = "application/json";
            response.ContentLength64 = payload.Length;
            await response.OutputStream.WriteAsync(payload);
            return;
        }

        Events.Enqueue(report);
        switch (report)
        {
            case "progress":
                Progress.Enqueue(json);
                if (json.TryGetProperty("cover_ready", out JsonElement cover) && cover.ValueKind == JsonValueKind.True)
                {
                    CoverReported.TrySetResult();
                }

                response.StatusCode = LoseLeaseOnProgress ? 409 : 204;
                return;
            case "complete":
                Completion = json;
                break;
            case "fail":
                Failure = json;
                break;
            case "release":
                Release = json;
                break;
        }

        response.StatusCode = 204;
    }

    private static int FreePort()
    {
        using TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    public async ValueTask DisposeAsync()
    {
        listener.Stop();
        listener.Close();
        await serving;
    }
}
