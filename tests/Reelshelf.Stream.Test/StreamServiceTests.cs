using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Reelshelf.Stream.Test;

/// <summary>The service end to end, with the real ffmpeg reading the synthetic clip over HTTP.</summary>
public sealed class StreamServiceTests(MediaFixture media) : IClassFixture<MediaFixture>
{
    private static readonly TimeSpan EncodeTimeout = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task Playlist_IsTheCompleteSignedVodTimeline_AndRefusesBadSignatures()
    {
        await using StreamHost host = await StreamHost.StartAsync(media.BaseUrl);
        string url = host.Signed(media.ClipId, 1, "index.m3u8", StreamSignature.HlsPurpose);

        HttpResponseMessage response = await host.Client.GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/vnd.apple.mpegurl", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("private, no-store", CacheControl(response));
        string playlist = await response.Content.ReadAsStringAsync();
        Assert.Contains("#EXT-X-PLAYLIST-TYPE:VOD", playlist);
        Assert.EndsWith("#EXT-X-ENDLIST\n", playlist);
        string query = url[url.IndexOf('?')..];
        string[] segments = playlist.Split('\n').Where(line => line.StartsWith("seg_", StringComparison.Ordinal)).ToArray();
        Assert.Equal(13, segments.Length);
        Assert.Equal($"seg_00000.ts{query}", segments[0]);
        Assert.Equal($"seg_00012.ts{query}", segments[^1]);
        // Nothing is encoded for a playlist.
        Assert.False(File.Exists(host.Segment(media.ClipId, 1, 0)));

        string expired = host.Signed(media.ClipId, 1, "index.m3u8", StreamSignature.HlsPurpose, TimeSpan.FromSeconds(-5));
        string download = host.Signed(media.ClipId, 1, "index.m3u8", StreamSignature.DownloadPurpose);
        string otherVersion = host.Signed(media.ClipId, 2, "index.m3u8", StreamSignature.HlsPurpose)
            .Replace("/v2/", "/v1/", StringComparison.Ordinal);
        foreach (string refused in new[] { expired, download, otherVersion, $"/clips/{media.ClipId}/v1/index.m3u8" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.GetAsync(refused)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/health")).StatusCode);
    }

    [Fact]
    public async Task Segment_SeeksStraightToItsChunk_AndPrewarmsTheNextOnlyLateInTheChunk()
    {
        await using StreamHost host = await StreamHost.StartAsync(media.BaseUrl);
        EncodeRegistry encodes = host.Services.GetRequiredService<EncodeRegistry>();

        // Segment 7 is in the middle chunk (segments 5-9, 10-20 s), and early in it.
        HttpResponseMessage response = await host.Client.GetAsync(
            host.Signed(media.ClipId, 1, "seg_00007.ts", StreamSignature.HlsPurpose));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("video/mp2t", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("private, max-age=300", CacheControl(response));
        string saved = await Tools.SaveAsync(response, ".ts");
        try
        {
            JsonElement probe = await Tools.ProbeAsync(saved);
            JsonElement video = Tools.Stream(probe, "video");
            Assert.Equal("h264", video.GetProperty("codec_name").GetString());
            Assert.Equal(320, video.GetProperty("width").GetInt32());
            Assert.Equal(180, video.GetProperty("height").GetInt32());
            Assert.Equal("30/1", video.GetProperty("avg_frame_rate").GetString());
            Assert.Equal("aac", Tools.Stream(probe, "audio").GetProperty("codec_name").GetString());
            // On the clip's own timeline (14 s in, plus MPEG-TS's start offset), so chunks play as one.
            Assert.InRange(Tools.Seconds(probe.GetProperty("format"), "start_time"), 14, 16);
            Assert.InRange(Tools.Seconds(probe.GetProperty("format"), "duration"), 1.8, 2.2);
        }
        finally
        {
            File.Delete(saved);
        }

        await Tools.WaitUntilAsync(() => encodes.Active(new ChunkKey(new ClipVersion(media.ClipId, 1), 1)) is null,
            EncodeTimeout, "the middle chunk");
        Assert.All(Enumerable.Range(5, 5), index => Assert.True(File.Exists(host.Segment(media.ClipId, 1, index))));
        // The chunk before was never asked for, and the one after wasn't pre-warmed from 40% in.
        Assert.False(File.Exists(host.Segment(media.ClipId, 1, 0)));
        Assert.False(File.Exists(host.Segment(media.ClipId, 1, 10)));
        Assert.Null(encodes.Active(new ChunkKey(new ClipVersion(media.ClipId, 1), 2)));

        // A cached segment 80% into the chunk pre-warms the last chunk without being asked.
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync(
            host.Signed(media.ClipId, 1, "seg_00009.ts", StreamSignature.HlsPurpose))).StatusCode);
        await Tools.WaitUntilAsync(() => Enumerable.Range(10, 3).All(index => File.Exists(host.Segment(media.ClipId, 1, index))),
            EncodeTimeout, "the pre-warmed last chunk");

        // Past the end is not found.
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync(
            host.Signed(media.ClipId, 1, "seg_00013.ts", StreamSignature.HlsPurpose))).StatusCode);
    }

    [Fact]
    public async Task Download_RemuxesCachedSegments_EncodesOtherwise_AndWaitsForAFreeSlot()
    {
        await using StreamHost host = await StreamHost.StartAsync(media.BaseUrl, null, ("Stream:MaxConcurrentEncodes", "1"));
        EncodeRegistry encodes = host.Services.GetRequiredService<EncodeRegistry>();
        foreach (int index in new[] { 0, 5, 10 })
        {
            Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync(
                host.Signed(media.ClipId, 1, HlsPlaylist.SegmentName(index), StreamSignature.HlsPurpose))).StatusCode);
            await Tools.WaitUntilAsync(() => encodes.FreeSlots == 1, EncodeTimeout, "the chunk to finish");
        }

        // Take the only encode slot: version 1, all cached, still downloads (a remux needs none); version 2 can't yet.
        TaskCompletionSource hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await encodes.TryStartAsync(new ChunkKey(new ClipVersion(Guid.NewGuid(), 1), 0), "test", _ => hold.Task);

        HttpResponseMessage remuxed = await host.Client.GetAsync(
            host.Signed(media.ClipId, 1, "download.mp4", StreamSignature.DownloadPurpose) + "&filename=My%20clip%3F");
        Assert.Equal(HttpStatusCode.OK, remuxed.StatusCode);
        await AssertMp4Async(remuxed);

        HttpResponseMessage busy = await host.Client.GetAsync(
            host.Signed(media.ClipId, 2, "download.mp4", StreamSignature.DownloadPurpose));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, busy.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(2), busy.Headers.RetryAfter?.Delta);
        // A playlist signature doesn't open a download.
        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.GetAsync(
            host.Signed(media.ClipId, 2, "download.mp4", StreamSignature.HlsPurpose))).StatusCode);

        hold.SetResult();
        await Tools.WaitUntilAsync(() => encodes.FreeSlots == 1, EncodeTimeout, "the slot");
        HttpResponseMessage encoded = await host.Client.GetAsync(
            host.Signed(media.ClipId, 2, "download.mp4", StreamSignature.DownloadPurpose) + "&filename=My%20clip%3F");
        Assert.Equal(HttpStatusCode.OK, encoded.StatusCode);
        Assert.False(File.Exists(host.Segment(media.ClipId, 2, 0)));
        await AssertMp4Async(encoded);
    }

    [Fact]
    public async Task Purge_NeedsTheInternalSecret_StopsEncodes_AndDeletesEveryVersion()
    {
        await using StreamHost host = await StreamHost.StartAsync(media.BaseUrl);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync(
            host.Signed(media.ClipId, 1, "seg_00000.ts", StreamSignature.HlsPurpose))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync(
            host.Signed(media.ClipId, 2, "index.m3u8", StreamSignature.HlsPurpose))).StatusCode);
        string clipFolder = Path.Combine(host.CacheDirectory, media.ClipId.ToString("D"));
        Assert.True(Directory.Exists(Path.Combine(clipFolder, "v2")));

        foreach (string? secret in new[] { null, "wrong-secret-0123456789abcdef0123456789" })
        {
            using HttpRequestMessage refused = new(HttpMethod.Delete, $"/internal/clips/{media.ClipId}");
            if (secret is not null)
            {
                refused.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            }

            Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.SendAsync(refused)).StatusCode);
        }

        Assert.True(Directory.Exists(clipFolder));
        using HttpRequestMessage purge = new(HttpMethod.Delete, $"/internal/clips/{media.ClipId}");
        purge.Headers.Authorization = new AuthenticationHeaderValue("Bearer", MediaFixture.InternalSecret);
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.SendAsync(purge)).StatusCode);

        // The chunk that was still encoding is stopped too, so nothing comes back.
        Assert.False(Directory.Exists(clipFolder));
        Assert.Null(host.Services.GetRequiredService<EncodeRegistry>().Active(new ChunkKey(new ClipVersion(media.ClipId, 1), 0)));
        await Task.Delay(500);
        Assert.False(Directory.Exists(clipFolder));
    }

    [Fact]
    public async Task Startup_DeletesPartialEncodesLeftIdle_ButNotOnesStillBeingWritten()
    {
        string cache = Path.Combine(Path.GetTempPath(), $"reelshelf-stream-cache-{Guid.NewGuid():N}");
        string stale = Path.Combine(cache, StreamCache.TempFolderName, "old-c0");
        string fresh = Path.Combine(cache, StreamCache.TempFolderName, "running-c1");
        Directory.CreateDirectory(stale);
        Directory.CreateDirectory(fresh);
        string staleFile = Path.Combine(stale, "seg_00000.ts.tmp");
        await File.WriteAllTextAsync(staleFile, "partial");
        File.SetLastWriteTimeUtc(staleFile, DateTime.UtcNow.AddHours(-1));
        Directory.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddHours(-1));
        await File.WriteAllTextAsync(Path.Combine(fresh, "seg_00005.ts.tmp"), "partial");

        await using StreamHost host = await StreamHost.StartAsync(media.BaseUrl, cache);

        Assert.False(Directory.Exists(stale));
        Assert.True(Directory.Exists(fresh));
    }

    private static async Task AssertMp4Async(HttpResponseMessage response)
    {
        Assert.Equal("video/mp4", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("My clip.mp4", response.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.Equal("private, no-store", CacheControl(response));
        string saved = await Tools.SaveAsync(response, ".mp4");
        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(saved);
            int moov = IndexOf(bytes, "moov"u8);
            int mdat = IndexOf(bytes, "mdat"u8);
            Assert.True(moov >= 0 && moov < mdat, "faststart puts the moov atom before the media");
            JsonElement probe = await Tools.ProbeAsync(saved);
            Assert.Equal("h264", Tools.Stream(probe, "video").GetProperty("codec_name").GetString());
            Assert.Equal("aac", Tools.Stream(probe, "audio").GetProperty("codec_name").GetString());
            Assert.InRange(Tools.Seconds(probe.GetProperty("format"), "duration"), MediaFixture.DurationSeconds - 0.6,
                MediaFixture.DurationSeconds + 0.6);
            Assert.InRange(Tools.Seconds(probe.GetProperty("format"), "start_time"), -0.1, 0.1);
        }
        finally
        {
            File.Delete(saved);
        }
    }

    private static string CacheControl(HttpResponseMessage response) =>
        response.Headers.NonValidated["Cache-Control"].ToString();

    private static int IndexOf(byte[] haystack, ReadOnlySpan<byte> needle) => haystack.AsSpan().IndexOf(needle);
}
