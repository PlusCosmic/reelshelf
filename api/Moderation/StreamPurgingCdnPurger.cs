using Reelshelf.Playback;

namespace Reelshelf.Moderation;

/// <summary>
/// A CDN purge that also purges the stream service's cached H.264 segments of the clip, so a removed clip stops
/// playing there at once too (step 1 of <see cref="ClipEvidenceProcessor"/>, during quarantine). The CDN goes first; a
/// stream purge that fails throws, and the evidence processor retries both, which is harmless.
/// </summary>
public sealed class StreamPurgingCdnPurger(ICdnPurger inner, IStreamCachePurger stream) : ICdnPurger
{
    public ICdnPurger Inner => inner;

    public async Task<string> PurgeClipAsync(Guid clipId, int maxVersion, CancellationToken cancellationToken)
    {
        string result = await inner.PurgeClipAsync(clipId, maxVersion, cancellationToken);
        await stream.PurgeClipAsync(clipId, cancellationToken);
        return result;
    }
}
