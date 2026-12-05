using Microsoft.IdentityModel.Tokens;

namespace Reelshelf.Auth.Apple;

/// <summary>The public keys Apple signs its ID tokens and server-to-server notifications with.</summary>
public interface IAppleSigningKeys
{
    /// <summary>
    /// The current keys. <paramref name="refresh"/> asks for a fresh copy after a token named a key the cached set
    /// doesn't hold, as happens when Apple rotates its keys.
    /// </summary>
    Task<IReadOnlyCollection<SecurityKey>> GetAsync(bool refresh, CancellationToken cancellationToken);
}

/// <summary>
/// Apple's JWKS (<see cref="KeysUrl"/>), cached for a day. A refresh asked for within a few minutes of the last
/// fetch is served from the cache, so tokens naming unknown keys can't make every request call Apple.
/// </summary>
public sealed class AppleSigningKeys(IHttpClientFactory httpClientFactory, TimeProvider timeProvider) : IAppleSigningKeys
{
    public const string HttpClientName = "AppleSigningKeys";
    public const string KeysUrl = "https://appleid.apple.com/auth/keys";

    private static readonly TimeSpan CacheFor = TimeSpan.FromHours(24);
    private static readonly TimeSpan MinRefreshInterval = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _lock = new(1, 1);
    private IReadOnlyCollection<SecurityKey> _keys = [];
    private DateTimeOffset _fetchedAt = DateTimeOffset.MinValue;

    public async Task<IReadOnlyCollection<SecurityKey>> GetAsync(bool refresh, CancellationToken cancellationToken)
    {
        if (IsFresh(refresh))
        {
            return _keys;
        }

        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (IsFresh(refresh))
            {
                return _keys;
            }

            HttpClient client = httpClientFactory.CreateClient(HttpClientName);
            string json = await client.GetStringAsync(KeysUrl, cancellationToken);
            _keys = new JsonWebKeySet(json).GetSigningKeys().ToList();
            _fetchedAt = timeProvider.GetUtcNow();
            return _keys;
        }
        finally
        {
            _lock.Release();
        }
    }

    private bool IsFresh(bool refresh)
    {
        TimeSpan age = timeProvider.GetUtcNow() - _fetchedAt;
        return _keys.Count > 0 && age < (refresh ? MinRefreshInterval : CacheFor);
    }
}
