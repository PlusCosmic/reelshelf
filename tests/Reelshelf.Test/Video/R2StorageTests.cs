using System.Web;
using Microsoft.Extensions.Logging.Abstractions;
using Reelshelf.Video.R2;
using Reelshelf.Video.Transcoding;
using Xunit;

namespace Reelshelf.Test.Video;

/// <summary>
/// The R2 object layout, presigning, server-side multipart upload error handling, and deletion. Presigning signs with
/// the key alone, so none of this touches the network.
/// </summary>
public class R2StorageTests
{
    private static readonly Guid ClipId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private static readonly R2Options Options = new()
    {
        AccountId = "0123456789abcdef",
        AccessKeyId = "test-access-key",
        SecretAccessKey = "test-secret-key",
        Bucket = "reelshelf-dev",
        MediaBaseUrl = "https://media-dev.example"
    };

    private static readonly string[] Thumbnails =
        ["thumbnail.jpg", "thumbnail_1.jpg", "thumbnail_2.jpg", "thumbnail_3.jpg", "thumbnail_4.jpg", "thumbnail_5.jpg"];

    [Fact]
    public void KeysAndJobOutputs_FollowTheLayout()
    {
        Assert.Equal($"uploads/{ClipId}", R2ObjectKeys.Upload(ClipId));
        Assert.Equal($"clips/{ClipId}/", R2ObjectKeys.ClipPrefix(ClipId));
        Assert.Equal($"clips/{ClipId}/v3", R2ObjectKeys.VersionFolder(ClipId, 3));
        Assert.Equal($"clips/{ClipId}/v1/av1.mp4", R2ObjectKeys.Output(ClipId, 1, R2ObjectKeys.Av1));
        Assert.Throws<ArgumentOutOfRangeException>(() => R2ObjectKeys.VersionFolder(ClipId, 0));

        Assert.Equal(["av1.mp4", .. Thumbnails, "preview.mp4"], R2ObjectKeys.OutputsFor(TranscodeRunTypes.Transcode));
        Assert.Equal(["av1.mp4", .. Thumbnails, "preview.mp4"], R2ObjectKeys.OutputsFor(TranscodeRunTypes.StreamTranscode));
        Assert.Equal(Thumbnails, R2ObjectKeys.OutputsFor(TranscodeRunTypes.Thumbnails));
        Assert.Equal(["av1.mp4", .. Thumbnails], R2ObjectKeys.OutputsFor(TranscodeRunTypes.Trim));
        Assert.Equal(["av1.mp4", .. Thumbnails], R2ObjectKeys.OutputsFor(TranscodeRunTypes.Audio));
        Assert.Empty(R2ObjectKeys.OutputsFor(TranscodeRunTypes.Fallback));
        Assert.Equal("video/mp4", R2ObjectKeys.ContentType("preview.mp4"));
        Assert.Equal("image/jpeg", R2ObjectKeys.ContentType("thumbnail_3.jpg"));
    }

    [Fact]
    public void Presigning_SignsPutGetPartAndClampsLifetimeToSevenDays()
    {
        using R2Storage storage = new(Options, NullLogger<R2Storage>.Instance);

        Uri put = new(storage.PresignPut($"clips/{ClipId}/v1/av1.mp4", "video/mp4", R2ObjectKeys.ImmutableCacheControl,
            TimeSpan.FromHours(2)));
        Assert.Equal("https", put.Scheme);
        Assert.Equal("0123456789abcdef.r2.cloudflarestorage.com", put.Host);
        Assert.Equal($"/reelshelf-dev/clips/{ClipId}/v1/av1.mp4", put.AbsolutePath);
        var putQuery = HttpUtility.ParseQueryString(put.Query);
        Assert.Equal("7200", putQuery["X-Amz-Expires"]);
        Assert.EndsWith("/auto/s3/aws4_request", putQuery["X-Amz-Credential"]);
        Assert.StartsWith("test-access-key/", putQuery["X-Amz-Credential"]);
        Assert.Equal(["cache-control", "content-type", "host"], Sorted(putQuery["X-Amz-SignedHeaders"]!.Split(';')));
        Assert.False(string.IsNullOrEmpty(putQuery["X-Amz-Signature"]));
        Assert.DoesNotContain("test-secret-key", put.ToString());

        Uri getPart = new(storage.PresignGetPart(R2ObjectKeys.Upload(ClipId), "upload-xyz", 3, TimeSpan.FromMinutes(30)));
        Assert.Equal("https", getPart.Scheme);
        Assert.Equal($"/reelshelf-dev/uploads/{ClipId}", getPart.AbsolutePath);
        var partQuery = HttpUtility.ParseQueryString(getPart.Query);
        Assert.Equal("upload-xyz", partQuery["uploadId"]);
        Assert.Equal("3", partQuery["partNumber"]);
        Assert.Equal("1800", partQuery["X-Amz-Expires"]);
        Assert.False(string.IsNullOrEmpty(partQuery["X-Amz-Signature"]));
        Assert.DoesNotContain("test-secret-key", getPart.ToString());

        Uri clamped = new(storage.PresignGet(R2ObjectKeys.Upload(ClipId), TimeSpan.FromDays(30)));
        Assert.Equal("604800", HttpUtility.ParseQueryString(clamped.Query)["X-Amz-Expires"]);
    }

    [Fact]
    public void UrlsFor_PresignsSourceAndOutputsForEveryJobType()
    {
        using R2Storage storage = new(Options, NullLogger<R2Storage>.Instance);
        TimeSpan lifetime = TimeSpan.FromHours(2);

        // Transcode and StreamTranscode read uploads/{clipId} and write every output under v1.
        foreach (string type in new[] { TranscodeRunTypes.Transcode, TranscodeRunTypes.StreamTranscode })
        {
            TranscodeJobUrls urls = storage.UrlsFor(ClipId, type, 1, 1, lifetime);
            Assert.Equal($"/reelshelf-dev/uploads/{ClipId}", new Uri(urls.SourceUrl!).AbsolutePath);
            IReadOnlyDictionary<string, string> uploads = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string>>(urls.UploadUrls);
            Assert.Equal(Sorted(["av1.mp4", .. Thumbnails, "preview.mp4"]), Sorted(uploads.Keys));
            foreach ((string fileName, string url) in uploads)
            {
                Assert.Equal($"/reelshelf-dev/clips/{ClipId}/v1/{fileName}", new Uri(url).AbsolutePath);
            }
        }

        // Trim and Audio read the current version (v2) and write the next version (v3) without preview.
        foreach (string type in new[] { TranscodeRunTypes.Trim, TranscodeRunTypes.Audio })
        {
            TranscodeJobUrls urls = storage.UrlsFor(ClipId, type, 3, 2, lifetime);
            Assert.Equal($"/reelshelf-dev/clips/{ClipId}/v2/av1.mp4", new Uri(urls.SourceUrl!).AbsolutePath);
            Assert.Equal(Sorted(["av1.mp4", .. Thumbnails]), Sorted(urls.UploadUrls!.Keys));
            Assert.Equal($"/reelshelf-dev/clips/{ClipId}/v3/av1.mp4", new Uri(urls.UploadUrls["av1.mp4"]).AbsolutePath);
        }

        // Thumbnails reads and rewrites the same version's six frames.
        TranscodeJobUrls thumbs = storage.UrlsFor(ClipId, TranscodeRunTypes.Thumbnails, 2, 2, lifetime);
        Assert.Equal($"/reelshelf-dev/clips/{ClipId}/v2/av1.mp4", new Uri(thumbs.SourceUrl!).AbsolutePath);
        Assert.Equal(Sorted(Thumbnails), Sorted(thumbs.UploadUrls!.Keys));

        // Fallback has no source or upload URLs.
        Assert.Equal(TranscodeJobUrls.None, storage.UrlsFor(ClipId, TranscodeRunTypes.Fallback, 1, 1, lifetime));
    }

    [Fact]
    public void JobInput_UsesTheKeysTheWorkerReads()
    {
        Assert.Equal("""{"trim_start_seconds":1.5,"trim_end_seconds":9,"frame_accurate":true}""",
            new TranscodeRunInput(TrimStartSeconds: 1.5, TrimEndSeconds: 9, FrameAccurate: true).ToJson());
        Assert.Equal("""{"source_key":"uploads/x"}""", new TranscodeRunInput("uploads/x").ToJson());
    }

    [Theory]
    [InlineData(" av01.0.08M.08 , opus ", "av01.0.08M.08,opus")]
    [InlineData("av01\"; x=\"y", null)]
    [InlineData("av01,,opus", null)]
    public void Codecs_AreKeptOnlyWhenTheyAreAnRfc6381List(string reported, string? expected)
    {
        Assert.Equal(expected, TranscodeOutputs.NormalizeCodecs(reported));
        Assert.Null(TranscodeOutputs.NormalizeCodecs(""));
    }

    [Fact]
    public async Task DeleteAllVersions_KeepsTheUploadAndOtherClips()
    {
        FakeR2Client r2 = new();
        Guid other = Guid.NewGuid();
        string[] keys = [$"clips/{ClipId}/v1/av1.mp4", $"clips/{ClipId}/v2/thumbnail_5.jpg", $"uploads/{ClipId}", $"clips/{other}/v1/av1.mp4"];
        foreach (string key in keys)
        {
            r2.Objects[key] = 1;
        }

        using R2Storage storage = r2.Storage();
        await storage.DeleteAllVersionsAsync(ClipId);
        Assert.Equal(Sorted([$"uploads/{ClipId}", $"clips/{other}/v1/av1.mp4"]), Sorted(r2.Objects.Keys));
    }

    [Fact]
    public async Task UploadAsync_AbortsMultipartUploadOnStreamFailure()
    {
        FakeR2Client r2 = new();
        using R2Storage storage = r2.Storage();
        using FailingAfterFirstPartStream broken = new(R2Storage.PartSize);

        await Assert.ThrowsAsync<IOException>(() =>
            storage.UploadAsync(R2ObjectKeys.Upload(ClipId), broken, "video/mp4", CancellationToken.None));

        Assert.Single(r2.Aborted);
        Assert.Empty(r2.Uploads);
        Assert.Empty(r2.Objects);
    }

    private static string[] Sorted(IEnumerable<string> values) => values.Order(StringComparer.Ordinal).ToArray();

    /// <summary>Delivers one full multipart chunk so multipart upload starts, then fails with IOException.</summary>
    private sealed class FailingAfterFirstPartStream(int bytesBeforeFailure) : Stream
    {
        private int _remaining = bytesBeforeFailure;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_remaining <= 0)
            {
                throw new IOException("upstream stream failed mid-upload");
            }

            int count = Math.Min(buffer.Length, _remaining);
            buffer[..count].Span.Fill(1);
            _remaining -= count;
            return ValueTask.FromResult(count);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
