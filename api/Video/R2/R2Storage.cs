using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Reelshelf.Video.Transcoding;

namespace Reelshelf.Video.R2;

/// <summary>
/// The media bucket, on R2 or AWS S3 (<see cref="R2Options"/>), through AWSSDK.S3 and only calls both answer alike, so
/// moving between them is a copy job and new settings. Presigning needs no network: it signs with the key alone.
/// Payload signing and the SDK's default checksums are off because R2 accepts neither the streaming signature nor
/// every checksum the SDK would send; S3 accepts the plain requests too, and the SDK still adds the checksums an
/// operation requires (DeleteObjects' CRC32).
/// </summary>
public sealed class R2Storage : ITranscodeStorage, IDisposable
{
    /// <summary>
    /// The size of each part of a server-side multipart upload. R2 wants every part but the last the same size,
    /// and at least 5 MiB.
    /// </summary>
    public const int PartSize = 8 * 1024 * 1024;

    /// <summary>The longest a SigV4 presigned URL may live.</summary>
    public static readonly TimeSpan MaxPresignLifetime = TimeSpan.FromDays(7);

    private readonly R2Options _options;
    private readonly AmazonS3Client _client;
    private readonly ILogger<R2Storage> _logger;

    public R2Storage(R2Options options, ILogger<R2Storage> logger)
        : this(options, new AmazonS3Client(Credentials(options), ClientConfig(options)), logger)
    {
    }

    /// <summary>With a client of the caller's, which tests use to stand in for R2.</summary>
    internal R2Storage(R2Options options, AmazonS3Client client, ILogger<R2Storage> logger)
    {
        _options = options;
        _logger = logger;
        _client = client;
    }

    internal static AWSCredentials Credentials(R2Options options) =>
        new BasicAWSCredentials(options.AccessKeyId, options.SecretAccessKey);

    /// <summary>
    /// An S3-compatible endpoint is called at its URL, path-style and signed for its region (R2's is <c>auto</c>);
    /// AWS S3 is reached from the region alone, virtual-hosted style, which the SDK picks. Either way the endpoint
    /// comes from <see cref="R2Options"/> alone, never from <c>AWS_ENDPOINT_URL*</c> or a shared config file's
    /// <c>endpoint_url</c>.
    /// </summary>
    internal static AmazonS3Config ClientConfig(R2Options options)
    {
        AmazonS3Config config = new()
        {
            IgnoreConfiguredEndpointUrls = true,
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
        };
        if (options.ServiceUrl is { } serviceUrl)
        {
            config.ServiceURL = serviceUrl;
            config.AuthenticationRegion = options.SigningRegion;
            config.ForcePathStyle = true;
        }
        else
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(options.Region);
        }

        return config;
    }

    /// <summary>
    /// A GET for <paramref name="key"/>. With <paramref name="contentDisposition"/>, the store answers with that
    /// <c>Content-Disposition</c> (the signed <c>response-content-disposition</c> parameter), which is how a download
    /// gets its file name.
    /// </summary>
    public string PresignGet(string key, TimeSpan lifetime, string? contentDisposition = null)
    {
        GetPreSignedUrlRequest request = new()
        {
            BucketName = _options.Bucket,
            Key = key,
            Verb = HttpVerb.GET,
            Protocol = Protocol.HTTPS,
            Expires = ExpiresAt(lifetime)
        };
        if (contentDisposition is not null)
        {
            request.ResponseHeaderOverrides.ContentDisposition = contentDisposition;
        }

        return _client.GetPreSignedURL(request);
    }

    /// <summary>
    /// A PUT for <paramref name="key"/> that signs its <c>Content-Type</c> and <c>Cache-Control</c>, so the object is
    /// stored with exactly those and an upload sending anything else is refused.
    /// </summary>
    public string PresignPut(string key, string contentType, string cacheControl, TimeSpan lifetime)
    {
        GetPreSignedUrlRequest request = new()
        {
            BucketName = _options.Bucket,
            Key = key,
            Verb = HttpVerb.PUT,
            Protocol = Protocol.HTTPS,
            ContentType = contentType,
            Expires = ExpiresAt(lifetime)
        };
        request.Headers.CacheControl = cacheControl;
        return _client.GetPreSignedURL(request);
    }

    public TranscodeJobUrls UrlsFor(Guid clipId, string jobType, int videoVersion, int currentVersion, TimeSpan lifetime)
    {
        string? sourceKey = jobType switch
        {
            TranscodeRunTypes.Transcode or TranscodeRunTypes.StreamTranscode => R2ObjectKeys.Upload(clipId),
            TranscodeRunTypes.Thumbnails => R2ObjectKeys.Output(clipId, videoVersion, R2ObjectKeys.Av1),
            TranscodeRunTypes.Trim or TranscodeRunTypes.Audio => R2ObjectKeys.Output(clipId, currentVersion, R2ObjectKeys.Av1),
            _ => null
        };
        if (sourceKey is null)
        {
            return TranscodeJobUrls.None;
        }

        Dictionary<string, string> uploads = R2ObjectKeys.OutputsFor(jobType).ToDictionary(
            fileName => fileName,
            fileName => PresignPut(R2ObjectKeys.Output(clipId, videoVersion, fileName),
                R2ObjectKeys.ContentType(fileName), R2ObjectKeys.ImmutableCacheControl, lifetime));
        return new TranscodeJobUrls(sourceKey is null ? null : PresignGet(sourceKey, lifetime), uploads);
    }

    /// <summary>
    /// Streams <paramref name="content"/> into <paramref name="key"/> without knowing its length: one PUT when it fits
    /// in a part, else a multipart upload of <see cref="PartSize"/> parts, aborted if anything fails (and, failing
    /// that, by the bucket's lifecycle rule a day later).
    /// </summary>
    public async Task UploadAsync(string key, Stream content, string contentType, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[PartSize];
        int read = await content.ReadAtLeastAsync(buffer, PartSize, throwOnEndOfStream: false, cancellationToken);
        if (read < PartSize)
        {
            using MemoryStream body = new(buffer, 0, read, writable: false);
            await _client.PutObjectAsync(new PutObjectRequest
            {
                BucketName = _options.Bucket,
                Key = key,
                InputStream = body,
                ContentType = contentType,
                DisablePayloadSigning = true,
                AutoCloseStream = false
            }, cancellationToken);
            return;
        }

        InitiateMultipartUploadResponse upload = await _client.InitiateMultipartUploadAsync(
            new InitiateMultipartUploadRequest { BucketName = _options.Bucket, Key = key, ContentType = contentType },
            cancellationToken);
        try
        {
            List<PartETag> parts = [];
            while (read > 0)
            {
                using MemoryStream part = new(buffer, 0, read, writable: false);
                UploadPartResponse uploaded = await _client.UploadPartAsync(new UploadPartRequest
                {
                    BucketName = _options.Bucket,
                    Key = key,
                    UploadId = upload.UploadId,
                    PartNumber = parts.Count + 1,
                    InputStream = part,
                    PartSize = read,
                    DisablePayloadSigning = true
                }, cancellationToken);
                parts.Add(new PartETag(parts.Count + 1, uploaded.ETag));

                read = await content.ReadAtLeastAsync(buffer, PartSize, throwOnEndOfStream: false, cancellationToken);
            }

            await _client.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
            {
                BucketName = _options.Bucket,
                Key = key,
                UploadId = upload.UploadId,
                PartETags = parts
            }, cancellationToken);
        }
        catch
        {
            try
            {
                await _client.AbortMultipartUploadAsync(new AbortMultipartUploadRequest
                {
                    BucketName = _options.Bucket, Key = key, UploadId = upload.UploadId
                }, CancellationToken.None);
            }
            catch (Exception abortError)
            {
                _logger.LogWarning(abortError, "Could not abort the multipart upload of {Key}; the lifecycle rule will", key);
            }

            throw;
        }
    }

    /// <summary>Puts a small object in one request, with the given <c>Content-Type</c> and <c>Cache-Control</c>.</summary>
    public async Task PutAsync(string key, byte[] content, string contentType, string cacheControl,
        CancellationToken cancellationToken)
    {
        using MemoryStream body = new(content, writable: false);
        PutObjectRequest request = new()
        {
            BucketName = _options.Bucket,
            Key = key,
            InputStream = body,
            ContentType = contentType,
            DisablePayloadSigning = true,
            AutoCloseStream = false
        };
        request.Headers.CacheControl = cacheControl;
        await _client.PutObjectAsync(request, cancellationToken);
    }

    /// <summary>Starts a multipart upload into <paramref name="key"/> for the browser to fill, and returns its id.</summary>
    public async Task<string> StartMultipartUploadAsync(string key, string contentType, CancellationToken cancellationToken)
    {
        InitiateMultipartUploadResponse upload = await _client.InitiateMultipartUploadAsync(
            new InitiateMultipartUploadRequest { BucketName = _options.Bucket, Key = key, ContentType = contentType },
            cancellationToken);
        return upload.UploadId;
    }

    /// <summary>
    /// A PUT of part <paramref name="partNumber"/> of upload <paramref name="uploadId"/>. It signs no headers beyond
    /// the host, so the browser sends the bytes alone; the store refuses it for any other key or upload.
    /// </summary>
    public string PresignUploadPart(string key, string uploadId, int partNumber, TimeSpan lifetime)
    {
        return _client.GetPreSignedURL(new GetPreSignedUrlRequest
        {
            BucketName = _options.Bucket,
            Key = key,
            Verb = HttpVerb.PUT,
            Protocol = Protocol.HTTPS,
            UploadId = uploadId,
            PartNumber = partNumber,
            Expires = ExpiresAt(lifetime)
        });
    }

    /// <summary>
    /// An S3 <c>GetPart</c> GET for part <paramref name="partNumber"/> of upload <paramref name="uploadId"/>, readable
    /// both while the upload is in progress (requiring <c>s3:GetIncompleteUpload</c> alongside <c>s3:GetObject</c>)
    /// and after it completes.
    /// </summary>
    public string PresignGetPart(string key, string uploadId, int partNumber, TimeSpan lifetime)
    {
        return _client.GetPreSignedURL(new GetPreSignedUrlRequest
        {
            BucketName = _options.Bucket,
            Key = key,
            Verb = HttpVerb.GET,
            Protocol = Protocol.HTTPS,
            UploadId = uploadId,
            PartNumber = partNumber,
            Expires = ExpiresAt(lifetime)
        });
    }

    string ITranscodeStorage.PresignGetPart(Guid clipId, string uploadId, int partNumber, TimeSpan lifetime) =>
        PresignGetPart(R2ObjectKeys.Upload(clipId), uploadId, partNumber, lifetime);

    /// <summary>The parts uploaded so far, in order, or null when there is no such upload (completed or aborted).</summary>
    public async Task<List<UploadedPart>?> ListPartsAsync(string key, string uploadId, CancellationToken cancellationToken)
    {
        List<UploadedPart> parts = [];
        int? marker = null;
        try
        {
            do
            {
                ListPartsResponse page = await _client.ListPartsAsync(new ListPartsRequest
                {
                    BucketName = _options.Bucket,
                    Key = key,
                    UploadId = uploadId,
                    PartNumberMarker = marker?.ToString()
                }, cancellationToken);
                parts.AddRange((page.Parts ?? []).Select(part =>
                    new UploadedPart(part.PartNumber ?? 0, part.ETag, part.Size ?? 0)));
                marker = page.IsTruncated == true ? page.NextPartNumberMarker : null;
            } while (marker is not null);
        }
        catch (AmazonS3Exception error) when (IsNoSuchUpload(error))
        {
            return null;
        }

        return parts.OrderBy(part => part.PartNumber).ToList();
    }

    /// <summary>
    /// Joins <paramref name="parts"/> into the object. False when there is no such upload, which is also what a
    /// repeated completion sees once the first one has gone through.
    /// </summary>
    public async Task<bool> CompleteMultipartUploadAsync(string key, string uploadId,
        IReadOnlyList<CompletedUploadPart> parts, CancellationToken cancellationToken)
    {
        try
        {
            await _client.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
            {
                BucketName = _options.Bucket,
                Key = key,
                UploadId = uploadId,
                PartETags = parts.Select(part => new PartETag(part.PartNumber, part.Etag)).ToList()
            }, cancellationToken);
            return true;
        }
        catch (AmazonS3Exception error) when (IsNoSuchUpload(error))
        {
            return false;
        }
    }

    /// <summary>Every object under <paramref name="prefix"/>, with its size.</summary>
    public async Task<List<(string Key, long Size)>> ListAsync(string prefix)
    {
        List<(string Key, long Size)> objects = [];
        string? continuationToken = null;
        do
        {
            ListObjectsV2Response page = await _client.ListObjectsV2Async(new ListObjectsV2Request
            {
                BucketName = _options.Bucket, Prefix = prefix, ContinuationToken = continuationToken
            });
            objects.AddRange((page.S3Objects ?? []).Select(item => (item.Key, item.Size ?? 0)));
            continuationToken = page.IsTruncated == true ? page.NextContinuationToken : null;
        } while (continuationToken is not null);

        return objects;
    }

    /// <summary>The largest object S3's CopyObject copies in one request; larger ones are copied in parts.</summary>
    public const long MaxSingleCopyBytes = 5L * 1024 * 1024 * 1024;

    private const long CopyPartSize = 1L * 1024 * 1024 * 1024;

    /// <summary>
    /// Copies an object of <paramref name="size"/> bytes to another key in the bucket, server side, keeping its
    /// <c>Content-Type</c> and <c>Cache-Control</c>.
    /// </summary>
    public async Task CopyAsync(string sourceKey, long size, string destinationKey, CancellationToken cancellationToken)
    {
        if (size <= MaxSingleCopyBytes)
        {
            await _client.CopyObjectAsync(new CopyObjectRequest
            {
                SourceBucket = _options.Bucket,
                SourceKey = sourceKey,
                DestinationBucket = _options.Bucket,
                DestinationKey = destinationKey
            }, cancellationToken);
            return;
        }

        GetObjectMetadataResponse metadata = await _client.GetObjectMetadataAsync(
            new GetObjectMetadataRequest { BucketName = _options.Bucket, Key = sourceKey }, cancellationToken);
        InitiateMultipartUploadRequest start = new()
        {
            BucketName = _options.Bucket, Key = destinationKey, ContentType = metadata.Headers.ContentType
        };
        start.Headers.CacheControl = metadata.Headers.CacheControl;
        InitiateMultipartUploadResponse upload = await _client.InitiateMultipartUploadAsync(start, cancellationToken);
        try
        {
            List<PartETag> parts = [];
            for (long first = 0; first < size; first += CopyPartSize)
            {
                CopyPartResponse copied = await _client.CopyPartAsync(new CopyPartRequest
                {
                    SourceBucket = _options.Bucket,
                    SourceKey = sourceKey,
                    DestinationBucket = _options.Bucket,
                    DestinationKey = destinationKey,
                    UploadId = upload.UploadId,
                    PartNumber = parts.Count + 1,
                    FirstByte = first,
                    LastByte = Math.Min(first + CopyPartSize, size) - 1
                }, cancellationToken);
                parts.Add(new PartETag(parts.Count + 1, copied.ETag));
            }

            await _client.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
            {
                BucketName = _options.Bucket, Key = destinationKey, UploadId = upload.UploadId, PartETags = parts
            }, cancellationToken);
        }
        catch
        {
            await AbortMultipartUploadsAsync(destinationKey);
            throw;
        }
    }

    /// <summary>Reads an object, or null when there is no such object.</summary>
    public async Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            GetObjectResponse response = await _client.GetObjectAsync(
                new GetObjectRequest { BucketName = _options.Bucket, Key = key }, cancellationToken);
            return response.ResponseStream;
        }
        catch (AmazonS3Exception error) when (error.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <summary>The object's size in bytes, or null when there is no such object.</summary>
    public async Task<long?> GetObjectSizeAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            GetObjectMetadataResponse metadata = await _client.GetObjectMetadataAsync(
                new GetObjectMetadataRequest { BucketName = _options.Bucket, Key = key }, cancellationToken);
            return metadata.ContentLength;
        }
        catch (AmazonS3Exception error) when (error.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <summary>
    /// Aborts every unfinished multipart upload into exactly <paramref name="key"/>, which frees the parts already
    /// stored. Idempotent: an upload that is already gone counts as aborted.
    /// </summary>
    public async Task AbortMultipartUploadsAsync(string key)
    {
        ListMultipartUploadsResponse open = await _client.ListMultipartUploadsAsync(
            new ListMultipartUploadsRequest { BucketName = _options.Bucket, Prefix = key });
        // A clip has one upload at a time, so a single page always holds them all.
        foreach (MultipartUpload upload in (open.MultipartUploads ?? []).Where(upload => upload.Key == key))
        {
            try
            {
                await _client.AbortMultipartUploadAsync(new AbortMultipartUploadRequest
                {
                    BucketName = _options.Bucket, Key = key, UploadId = upload.UploadId
                });
            }
            catch (AmazonS3Exception error) when (IsNoSuchUpload(error))
            {
            }
        }
    }

    /// <summary>Deletes each key. Idempotent: S3 reports success for a key that doesn't exist.</summary>
    public async Task DeleteObjectsAsync(IEnumerable<string> keys)
    {
        // One request per key rather than DeleteObjects, whose required checksum R2 has not always accepted; a clip
        // has a dozen objects at most.
        foreach (string key in keys)
        {
            await _client.DeleteObjectAsync(_options.Bucket, key);
        }
    }

    /// <summary>Deletes every object under <paramref name="prefix"/>, or only those <paramref name="where"/> picks.</summary>
    public async Task DeletePrefixAsync(string prefix, Func<string, bool>? where = null)
    {
        string? continuationToken = null;
        do
        {
            ListObjectsV2Response page = await _client.ListObjectsV2Async(new ListObjectsV2Request
            {
                BucketName = _options.Bucket, Prefix = prefix, ContinuationToken = continuationToken
            });
            await DeleteObjectsAsync((page.S3Objects ?? []).Select(item => item.Key).Where(key => where?.Invoke(key) ?? true));
            continuationToken = page.IsTruncated == true ? page.NextContinuationToken : null;
        } while (continuationToken is not null);
    }

    public Task AbortSourceUploadAsync(Guid clipId) => AbortMultipartUploadsAsync(R2ObjectKeys.Upload(clipId));

    public Task DeleteSourceAsync(Guid clipId) => DeleteObjectsAsync([R2ObjectKeys.Upload(clipId)]);

    public Task DeleteVersionAsync(Guid clipId, int videoVersion) =>
        DeletePrefixAsync(R2ObjectKeys.VersionFolder(clipId, videoVersion) + "/");

    public Task DeleteAllVersionsAsync(Guid clipId) => DeletePrefixAsync(R2ObjectKeys.ClipPrefix(clipId));

    public void Dispose() => _client.Dispose();

    private static bool IsNoSuchUpload(AmazonS3Exception error) =>
        error.ErrorCode == "NoSuchUpload" || error.StatusCode == System.Net.HttpStatusCode.NotFound;

    private static DateTime ExpiresAt(TimeSpan lifetime)
    {
        TimeSpan clamped = lifetime > MaxPresignLifetime ? MaxPresignLifetime : lifetime;
        return DateTime.UtcNow + clamped;
    }
}
