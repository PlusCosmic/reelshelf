using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Reelshelf.Worker;

/// <summary>
/// A local loopback HTTP/1.1 <c>Range</c> server that presents an in-progress S3 multipart upload as one seekable
/// file at <see cref="Url"/> so <c>ffprobe</c> and <c>ffmpeg</c> can read it while parts are still arriving.
/// <para>
/// Each part (<c>1..partCount</c>) is downloaded once on demand through S3 <c>GetPart</c> (via presigned URLs fetched
/// in batches from the API) and cached under <c>workDirectory/parts/</c>. When a requested part has not landed yet
/// (HTTP 404), the proxy blocks and retries with short backoff until it arrives or <see cref="partWaitTimeout"/>
/// expires. If <c>CompleteMultipartUpload</c> finishes mid-stream and <c>GetPart</c> reports <c>NoSuchUpload</c>, the
/// proxy falls back to byte-range reads on the job's completed <c>SourceUrl</c>.
/// </para>
/// </summary>
public sealed class StreamingSourceProxy : IAsyncDisposable
{
    private const int UrlBatchSize = 16;
    private const int BufferSize = 256 * 1024;
    private const int MaxHeaderBytes = 16 * 1024;
    private static readonly TimeSpan UrlRefreshMargin = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MaxPollDelay = TimeSpan.FromSeconds(2);

    private readonly WorkerJob job;
    private readonly long partSize;
    private readonly int partCount;
    private readonly long totalSize;
    private readonly string partsDirectory;
    private readonly WorkerApiClient api;
    private readonly IHttpClientFactory httpClientFactory;
    private readonly TimeSpan partWaitTimeout;
    private readonly TimeSpan partPollInterval;
    private readonly ILogger logger;

    private readonly TcpListener listener;
    private readonly CancellationTokenSource stop = new();
    private readonly CancellationTokenSource fatalCts;
    private readonly Task acceptLoop;
    private readonly ConcurrentDictionary<int, Task<string>> partDownloads = new();
    private readonly SemaphoreSlim urlLock = new(1, 1);
    private readonly Dictionary<int, (string Url, DateTimeOffset ExpiresAt)> presignedUrls = new();

    private int sourceCompleted;
    private Exception? fatalError;

    public StreamingSourceProxy(
        WorkerJob job,
        long partSize,
        int partCount,
        long totalSize,
        string workDirectory,
        WorkerApiClient api,
        IHttpClientFactory httpClientFactory,
        TimeSpan partWaitTimeout,
        TimeSpan partPollInterval,
        ILogger logger,
        CancellationToken jobCancellation)
    {
        this.job = job;
        this.partSize = partSize;
        this.partCount = partCount;
        this.totalSize = totalSize;
        this.api = api;
        this.httpClientFactory = httpClientFactory;
        this.partWaitTimeout = partWaitTimeout;
        this.partPollInterval = partPollInterval;
        this.logger = logger;

        partsDirectory = Path.Combine(workDirectory, "parts");
        Directory.CreateDirectory(partsDirectory);

        fatalCts = CancellationTokenSource.CreateLinkedTokenSource(jobCancellation, stop.Token);

        listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Url = $"http://127.0.0.1:{port}/source";

        acceptLoop = Task.Run(AcceptLoopAsync);
    }

    /// <summary>The loopback URL to pass to <c>ffprobe</c> and <c>ffmpeg</c>.</summary>
    public string Url { get; }

    /// <summary>Cancelled when either the job is cancelled or a fatal streaming error occurs.</summary>
    public CancellationToken Token => fatalCts.Token;

    /// <summary>The root-cause exception (e.g. part timeout, upload aborted, lease lost) if streaming failed fatally.</summary>
    public Exception? FatalError => Volatile.Read(ref fatalError);

    /// <summary>Expected byte length of 1-based <paramref name="partNumber"/>.</summary>
    internal long ExpectedPartSize(int partNumber)
    {
        long start = (partNumber - 1L) * partSize;
        return Math.Min(partSize, totalSize - start);
    }

    private async Task AcceptLoopAsync()
    {
        while (!fatalCts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(fatalCts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }

            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            client.NoDelay = true;
            await using NetworkStream stream = client.GetStream();
            try
            {
                HttpRequestInfo? request = await ReadRequestAsync(stream, fatalCts.Token);
                if (request is null)
                {
                    return;
                }

                if (request.Method is not ("GET" or "HEAD") || request.Path != "/source")
                {
                    await WriteStatusAsync(stream, 404, "Not Found", fatalCts.Token);
                    return;
                }

                if (!TryParseRange(request.RangeHeader, totalSize, out long start, out long end, out bool isPartial))
                {
                    await WriteResponseHeaderAsync(stream,
                        $"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{totalSize}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",
                        fatalCts.Token);
                    return;
                }

                long length = end - start + 1;
                if (request.Method == "HEAD")
                {
                    await WriteRangeHeadersAsync(stream, isPartial, start, end, length, fatalCts.Token);
                    return;
                }

                // Wait for the first needed part before sending 200/206 headers so an immediate fatal error can be
                // surfaced cleanly as 503.
                int firstPart = (int)(start / partSize) + 1;
                int lastPart = (int)(end / partSize) + 1;
                string firstPath = await GetPartFileAsync(firstPart);

                await WriteRangeHeadersAsync(stream, isPartial, start, end, length, fatalCts.Token);

                byte[] buffer = new byte[BufferSize];
                for (int partNumber = firstPart; partNumber <= lastPart; partNumber++)
                {
                    string partPath = partNumber == firstPart ? firstPath : await GetPartFileAsync(partNumber);
                    long partStartOffset = (partNumber - 1L) * partSize;
                    long sliceStart = Math.Max(0, start - partStartOffset);
                    long sliceEndExclusive = Math.Min(ExpectedPartSize(partNumber), end - partStartOffset + 1);
                    long remaining = sliceEndExclusive - sliceStart;

                    await using FileStream file = new(partPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                        BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    file.Seek(sliceStart, SeekOrigin.Begin);
                    while (remaining > 0)
                    {
                        int toRead = (int)Math.Min(buffer.Length, remaining);
                        int read = await file.ReadAsync(buffer.AsMemory(0, toRead), fatalCts.Token);
                        if (read <= 0)
                        {
                            throw new IOException($"Cached part {partNumber} ended unexpectedly");
                        }

                        await stream.WriteAsync(buffer.AsMemory(0, read), fatalCts.Token);
                        remaining -= read;
                    }
                }

                await stream.FlushAsync(fatalCts.Token);
            }
            catch (Exception error) when (IsClientDisconnect(error))
            {
                // FFmpeg routinely closes an HTTP connection early when seeking to moov or finishing a probe.
            }
            catch (OperationCanceledException)
            {
                // Proxy shutting down or job cancelled.
            }
            catch (Exception error)
            {
                RecordFatal(error);
                try
                {
                    await WriteStatusAsync(stream, 503, "Service Unavailable", CancellationToken.None);
                }
                catch
                {
                    // Connection already closed or headers already written.
                }
            }
        }
    }

    private Task<string> GetPartFileAsync(int partNumber)
    {
        // Coalesce concurrent requests for the same part onto one download task tied to the proxy's lifecycle,
        // so a single client disconnect never cancels an in-flight S3 download another request needs.
        return partDownloads.GetOrAdd(partNumber, number => Task.Run(() => DownloadPartAsync(number), fatalCts.Token));
    }

    private async Task<string> DownloadPartAsync(int partNumber)
    {
        long expectedSize = ExpectedPartSize(partNumber);
        string finalPath = Path.Combine(partsDirectory, $"part-{partNumber:D5}.bin");
        if (File.Exists(finalPath) && new FileInfo(finalPath).Length == expectedSize)
        {
            return finalPath;
        }

        DateTimeOffset deadline = DateTimeOffset.UtcNow + partWaitTimeout;
        TimeSpan pollDelay = partPollInterval;
        bool refreshedUrl = false;
        HttpClient http = httpClientFactory.CreateClient(MediaTransfer.HttpClientName);

        for (;;)
        {
            fatalCts.Token.ThrowIfCancellationRequested();

            if (Volatile.Read(ref sourceCompleted) == 1)
            {
                return await DownloadPartFromCompletedSourceAsync(http, partNumber, expectedSize, finalPath);
            }

            string url = await GetPartUrlAsync(partNumber, forceRefresh: refreshedUrl);
            try
            {
                using HttpResponseMessage response =
                    await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, fatalCts.Token);

                if (response.IsSuccessStatusCode)
                {
                    return await SaveStreamToPartFileAsync(response, partNumber, expectedSize, finalPath);
                }

                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    string body = await ReadErrorSnippetAsync(response, fatalCts.Token);
                    if (body.Contains("NoSuchUpload", StringComparison.OrdinalIgnoreCase))
                    {
                        // Upload either completed or was aborted; check the completed object via SourceUrl.
                        string? fromCompleted =
                            await TryDownloadPartFromCompletedSourceAsync(http, partNumber, expectedSize, finalPath);
                        if (fromCompleted is not null)
                        {
                            Volatile.Write(ref sourceCompleted, 1);
                            return fromCompleted;
                        }

                        throw new JobFailedException("The multipart upload was aborted before streaming finished",
                            retryable: false);
                    }

                    // Part has not landed in S3 yet; wait until it arrives or the part-wait timeout expires.
                    if (DateTimeOffset.UtcNow >= deadline)
                    {
                        throw new JobFailedException(
                            $"Timed out waiting {partWaitTimeout.TotalSeconds:0}s for upload part {partNumber} of {partCount}",
                            retryable: false);
                    }

                    await Task.Delay(pollDelay, fatalCts.Token);
                    pollDelay = NextPollDelay(pollDelay);
                    continue;
                }

                if (response.StatusCode == HttpStatusCode.Forbidden && !refreshedUrl)
                {
                    refreshedUrl = true;
                    continue;
                }

                int status = (int)response.StatusCode;
                if (status >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    if (DateTimeOffset.UtcNow >= deadline)
                    {
                        throw new JobFailedException($"Reading upload part {partNumber} failed with {status}",
                            retryable: false);
                    }

                    await Task.Delay(pollDelay, fatalCts.Token);
                    pollDelay = NextPollDelay(pollDelay);
                    continue;
                }

                throw new JobFailedException(
                    $"Reading upload part {partNumber} via S3 GetPart failed with {status}",
                    retryable: false);
            }
            catch (Exception error) when (error is HttpRequestException or IOException &&
                                          !fatalCts.IsCancellationRequested)
            {
                if (DateTimeOffset.UtcNow >= deadline)
                {
                    throw new JobFailedException(
                        $"Could not read upload part {partNumber}: {error.Message}",
                        retryable: false, error);
                }

                logger.LogWarning("Transient error reading part {Part} for job {RunId}, retrying: {Error}",
                    partNumber, job.RunId, error.Message);
                await Task.Delay(pollDelay, fatalCts.Token);
                pollDelay = NextPollDelay(pollDelay);
            }
        }
    }

    private async Task<string> DownloadPartFromCompletedSourceAsync(
        HttpClient http, int partNumber, long expectedSize, string finalPath)
    {
        return await TryDownloadPartFromCompletedSourceAsync(http, partNumber, expectedSize, finalPath)
               ?? throw new JobFailedException("The uploaded source is no longer in storage (404)", retryable: false);
    }

    private async Task<string?> TryDownloadPartFromCompletedSourceAsync(
        HttpClient http, int partNumber, long expectedSize, string finalPath)
    {
        if (string.IsNullOrEmpty(job.SourceUrl))
        {
            return null;
        }

        long rangeStart = (partNumber - 1L) * partSize;
        long rangeEnd = rangeStart + expectedSize - 1;
        using HttpRequestMessage request = new(HttpMethod.Get, job.SourceUrl);
        request.Headers.Range = new RangeHeaderValue(rangeStart, rangeEnd);

        using HttpResponseMessage response =
            await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, fatalCts.Token);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new JobFailedException(
                $"Reading completed source range for part {partNumber} failed with {(int)response.StatusCode}",
                retryable: false);
        }

        return await SaveStreamToPartFileAsync(response, partNumber, expectedSize, finalPath);
    }

    private async Task<string> SaveStreamToPartFileAsync(
        HttpResponseMessage response, int partNumber, long expectedSize, string finalPath)
    {
        string tempPath = $"{finalPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using Stream body = await response.Content.ReadAsStreamAsync(fatalCts.Token);
            long written = 0;
            await using (FileStream file = new(tempPath, FileMode.Create, FileAccess.Write, FileShare.None,
                             BufferSize, FileOptions.Asynchronous))
            {
                byte[] buffer = new byte[BufferSize];
                int read;
                while ((read = await body.ReadAsync(buffer, fatalCts.Token)) > 0)
                {
                    written += read;
                    if (written > expectedSize)
                    {
                        throw new JobFailedException(
                            $"Upload part {partNumber} exceeded expected size of {expectedSize} bytes",
                            retryable: false);
                    }

                    await file.WriteAsync(buffer.AsMemory(0, read), fatalCts.Token);
                }
            }

            if (written != expectedSize)
            {
                throw new JobFailedException(
                    $"Upload part {partNumber} was {written} bytes, expected {expectedSize}",
                    retryable: false);
            }

            File.Move(tempPath, finalPath, overwrite: true);
            return finalPath;
        }
        catch
        {
            try
            {
                File.Delete(tempPath);
            }
            catch
            {
                // Best effort.
            }

            throw;
        }
    }

    private async Task<string> GetPartUrlAsync(int partNumber, bool forceRefresh)
    {
        await urlLock.WaitAsync(fatalCts.Token);
        try
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (!forceRefresh && presignedUrls.TryGetValue(partNumber, out var cached) &&
                cached.ExpiresAt - now > UrlRefreshMargin)
            {
                return cached.Url;
            }

            List<int> batch = [partNumber];
            for (int candidate = partNumber + 1; candidate <= partCount && batch.Count < UrlBatchSize; candidate++)
            {
                if (partDownloads.ContainsKey(candidate))
                {
                    continue;
                }

                if (presignedUrls.TryGetValue(candidate, out var existing) &&
                    existing.ExpiresAt - now > UrlRefreshMargin)
                {
                    continue;
                }

                batch.Add(candidate);
            }

            PresignedSourcePartsResponse response =
                await api.PresignSourcePartsAsync(job, batch, fatalCts.Token);
            foreach (PresignedSourcePart part in response.Parts)
            {
                presignedUrls[part.PartNumber] = (part.Url, response.ExpiresAt);
            }

            if (!presignedUrls.TryGetValue(partNumber, out var fresh))
            {
                throw new JobFailedException($"API did not return a GetPart URL for part {partNumber}",
                    retryable: false);
            }

            return fresh.Url;
        }
        finally
        {
            urlLock.Release();
        }
    }

    private void RecordFatal(Exception error)
    {
        if (Interlocked.CompareExchange(ref fatalError, error, null) is null)
        {
            try
            {
                fatalCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed.
            }
        }
    }

    private static TimeSpan NextPollDelay(TimeSpan current)
    {
        TimeSpan doubled = TimeSpan.FromMilliseconds(current.TotalMilliseconds * 1.5);
        return doubled > MaxPollDelay ? MaxPollDelay : doubled;
    }

    private static async Task<string> ReadErrorSnippetAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            string text = await response.Content.ReadAsStringAsync(cancellationToken);
            return text.Length > 4096 ? text[..4096] : text;
        }
        catch
        {
            return "";
        }
    }

    private sealed record HttpRequestInfo(string Method, string Path, string? RangeHeader);

    private static async Task<HttpRequestInfo?> ReadRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[MaxHeaderBytes];
        int total = 0;
        int headerEnd = -1;
        while (total < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken);
            if (read == 0)
            {
                return null;
            }

            total += read;
            headerEnd = FindHeaderEnd(buffer.AsSpan(0, total));
            if (headerEnd >= 0)
            {
                break;
            }
        }

        if (headerEnd < 0)
        {
            return null;
        }

        string text = Encoding.ASCII.GetString(buffer, 0, headerEnd);
        string[] lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
        {
            return null;
        }

        string[] requestLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (requestLine.Length < 2)
        {
            return null;
        }

        string method = requestLine[0].ToUpperInvariant();
        string rawTarget = requestLine[1];
        int queryIndex = rawTarget.IndexOf('?');
        string path = queryIndex >= 0 ? rawTarget[..queryIndex] : rawTarget;

        string? range = null;
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon > 0 && lines[i][..colon].Trim().Equals("Range", StringComparison.OrdinalIgnoreCase))
            {
                range = lines[i][(colon + 1)..].Trim();
                break;
            }
        }

        return new HttpRequestInfo(method, path, range);
    }

    private static int FindHeaderEnd(ReadOnlySpan<byte> data)
    {
        for (int i = 0; i <= data.Length - 4; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
            {
                return i;
            }
        }

        return -1;
    }

    internal static bool TryParseRange(string? header, long totalSize, out long start, out long end, out bool isPartial)
    {
        if (string.IsNullOrWhiteSpace(header))
        {
            start = 0;
            end = totalSize - 1;
            isPartial = false;
            return totalSize > 0;
        }

        isPartial = true;
        start = 0;
        end = totalSize - 1;
        if (!header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string spec = header["bytes=".Length..].Trim();
        // Only single-range requests are served; FFmpeg never asks for multipart byte ranges.
        int comma = spec.IndexOf(',');
        if (comma >= 0)
        {
            spec = spec[..comma].Trim();
        }

        int dash = spec.IndexOf('-');
        if (dash < 0)
        {
            return false;
        }

        string left = spec[..dash].Trim();
        string right = spec[(dash + 1)..].Trim();
        if (left.Length == 0)
        {
            if (!long.TryParse(right, NumberStyles.Integer, CultureInfo.InvariantCulture, out long suffix) || suffix <= 0)
            {
                return false;
            }

            start = Math.Max(0, totalSize - suffix);
            end = totalSize - 1;
            return start <= end;
        }

        if (!long.TryParse(left, NumberStyles.Integer, CultureInfo.InvariantCulture, out start) || start < 0 ||
            start >= totalSize)
        {
            return false;
        }

        if (right.Length == 0)
        {
            end = totalSize - 1;
            return true;
        }

        if (!long.TryParse(right, NumberStyles.Integer, CultureInfo.InvariantCulture, out end) || end < start)
        {
            return false;
        }

        end = Math.Min(end, totalSize - 1);
        return true;
    }

    private Task WriteRangeHeadersAsync(NetworkStream stream, bool isPartial, long start, long end, long length,
        CancellationToken cancellationToken)
    {
        string headers = isPartial
            ? $"HTTP/1.1 206 Partial Content\r\nContent-Type: application/octet-stream\r\nAccept-Ranges: bytes\r\nContent-Range: bytes {start}-{end}/{totalSize}\r\nContent-Length: {length}\r\nConnection: close\r\n\r\n"
            : $"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nAccept-Ranges: bytes\r\nContent-Length: {length}\r\nConnection: close\r\n\r\n";
        return WriteResponseHeaderAsync(stream, headers, cancellationToken);
    }

    private static Task WriteStatusAsync(NetworkStream stream, int code, string reason, CancellationToken cancellationToken) =>
        WriteResponseHeaderAsync(stream,
            $"HTTP/1.1 {code} {reason}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", cancellationToken);

    private static async Task WriteResponseHeaderAsync(NetworkStream stream, string headers, CancellationToken cancellationToken)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(headers);
        await stream.WriteAsync(bytes, cancellationToken);
    }

    private static bool IsClientDisconnect(Exception error) =>
        error is IOException { InnerException: SocketException } or SocketException;

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        try
        {
            listener.Stop();
        }
        catch
        {
            // Already stopped.
        }

        try
        {
            await acceptLoop;
        }
        catch
        {
            // Stopped.
        }

        // Wait briefly for any in-flight part download tasks to observe cancellation so files aren't held open when
        // WorkerLoop deletes the work directory.
        try
        {
            await Task.WhenAll(partDownloads.Values).WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch
        {
            // Cancelled or timed out.
        }

        urlLock.Dispose();
        fatalCts.Dispose();
        stop.Dispose();
    }
}
