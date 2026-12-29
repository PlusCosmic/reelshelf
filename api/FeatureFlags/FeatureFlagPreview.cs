using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace Reelshelf.FeatureFlags;

/// <summary>
/// What an admin set this browser to preview: flags fixed on or off, and optionally a name for the browser, which a
/// flag's conditions can target while it is signed out.
/// </summary>
/// <param name="DeviceId">Made up when the preview is first set, and kept when it is changed.</param>
public sealed record FeatureFlagPreviewState(
    Guid DeviceId,
    string? Device,
    IReadOnlyDictionary<string, bool> Overrides,
    DateTimeOffset ExpiresAt);

/// <summary>The preview the current request carries.</summary>
public interface IFeatureFlagPreview
{
    /// <summary>Null without a valid preview cookie, and outside a request. Never throws.</summary>
    FeatureFlagPreviewState? Current { get; }
}

/// <summary>Scoped, so a request reads its cookie once however many flags it checks.</summary>
public sealed class FeatureFlagPreview(IHttpContextAccessor accessor, FeatureFlagPreviewCookie cookie)
    : IFeatureFlagPreview
{
    private bool _read;
    private FeatureFlagPreviewState? _current;

    public FeatureFlagPreviewState? Current
    {
        get
        {
            // A background service has no request, and so no preview.
            if (!_read && accessor.HttpContext is { } context)
            {
                _current = cookie.Read(context.Request);
                _read = true;
            }

            return _current;
        }
    }
}

/// <summary>
/// The <c>rs_flag_preview</c> cookie: a data-protection payload, so only the API can make one, and it does so only for
/// an admin (<c>PUT /api/admin/flag-preview</c>). It is separate from the session and signing out leaves it, since what
/// it is for is previewing the pages shown to someone signed out.
/// </summary>
public sealed class FeatureFlagPreviewCookie(IDataProtectionProvider dataProtection, TimeProvider timeProvider)
{
    public const string Name = "rs_flag_preview";

    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    private readonly ITimeLimitedDataProtector _protector = dataProtection
        .CreateProtector("Reelshelf.FeatureFlags.Preview.v1")
        .ToTimeLimitedDataProtector();

    /// <summary>Whether the request carries the cookie at all, readable or not.</summary>
    public static bool IsPresent(HttpRequest request) => request.Cookies.ContainsKey(Name);

    /// <summary>Null when the cookie is absent, malformed, tampered with or expired; flags this build lacks are dropped.</summary>
    public FeatureFlagPreviewState? Read(HttpRequest request)
    {
        if (!request.Cookies.TryGetValue(Name, out string? value) || string.IsNullOrEmpty(value))
        {
            return null;
        }

        try
        {
            string json = _protector.Unprotect(value, out DateTimeOffset expiresAt);
            // The protector checks expiry against the wall clock; check again so an injected clock is honoured.
            if (expiresAt <= timeProvider.GetUtcNow() ||
                JsonSerializer.Deserialize<Payload>(json) is not { } payload)
            {
                return null;
            }

            return new FeatureFlagPreviewState(payload.DeviceId, payload.Device,
                KnownOnly(payload.Overrides ?? []), expiresAt);
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }

    /// <summary>Sets the cookie on the response, good for <see cref="Lifetime"/> from now.</summary>
    public FeatureFlagPreviewState Write(HttpResponse response, Guid deviceId, string? device,
        IReadOnlyDictionary<string, bool> overrides)
    {
        DateTimeOffset expiresAt = timeProvider.GetUtcNow() + Lifetime;
        string json = JsonSerializer.Serialize(new Payload(deviceId, device, new Dictionary<string, bool>(overrides)));

        CookieOptions options = Options();
        options.Expires = expiresAt;
        response.Cookies.Append(Name, _protector.Protect(json, expiresAt), options);
        return new FeatureFlagPreviewState(deviceId, device, overrides, expiresAt);
    }

    public static void Clear(HttpResponse response) => response.Cookies.Delete(Name, Options());

    private static Dictionary<string, bool> KnownOnly(Dictionary<string, bool> overrides) =>
        overrides.Where(pair => FeatureFlagKeys.IsKnown(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

    /// <summary>The same rules as the session cookie (<see cref="Reelshelf.Auth.AuthenticationSetup"/>).</summary>
    private static CookieOptions Options() => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Lax,
        Path = "/"
    };

    private sealed record Payload(Guid DeviceId, string? Device, Dictionary<string, bool>? Overrides);
}
