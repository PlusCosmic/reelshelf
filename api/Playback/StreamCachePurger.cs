using System.Net.Http.Headers;
using Microsoft.Extensions.Options;

namespace Reelshelf.Playback;

/// <summary>
/// Deletes a clip's cached H.264 segments from the stream service and stops any encode of it
/// (<c>DELETE {Stream:InternalUrl}/internal/clips/{clipId}</c>).
/// </summary>
public interface IStreamCachePurger
{
    /// <summary>Purges every cached version of the clip; does nothing while the service isn't configured. Throws when the service refuses or can't be reached.</summary>
    Task PurgeClipAsync(Guid clipId, CancellationToken cancellationToken);
}

public sealed class HttpStreamCachePurger(IHttpClientFactory httpClientFactory, IOptions<StreamOptions> options)
    : IStreamCachePurger
{
    public const string HttpClientName = "stream-purge";

    public async Task PurgeClipAsync(Guid clipId, CancellationToken cancellationToken)
    {
        StreamOptions current = options.Value;
        if (!current.IsPurgeConfigured)
        {
            return;
        }

        using HttpRequestMessage request = new(HttpMethod.Delete,
            $"{current.InternalUrl!.Trim().TrimEnd('/')}/internal/clips/{clipId:D}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", current.InternalSecret);
        using HttpResponseMessage response =
            await httpClientFactory.CreateClient(HttpClientName).SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"The stream service refused to purge clip {clipId} ({(int)response.StatusCode})", null,
                response.StatusCode);
        }
    }
}
