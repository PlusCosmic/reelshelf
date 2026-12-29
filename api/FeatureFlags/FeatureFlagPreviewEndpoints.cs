using Microsoft.AspNetCore.Http.HttpResults;
using Reelshelf.Auth;
using Reelshelf.Exceptions;

namespace Reelshelf.FeatureFlags;

/// <summary>What this browser previews. Inactive, with nothing else set, for everyone an admin hasn't set one up for.</summary>
public sealed record FlagPreviewResponse(
    bool Active,
    string? Device,
    Dictionary<string, bool> Overrides,
    DateTimeOffset? ExpiresAt);

/// <param name="Overrides">The flags to fix on or off; any left out follow their rollout.</param>
/// <param name="Device">A short name for this browser, sent as <c>preview_device</c> with its signed-out flag checks.</param>
public sealed record SetFlagPreviewRequest(Dictionary<string, bool> Overrides, string? Device);

/// <summary>
/// Previewing flags in one browser, signed in or out, without rolling them out (<see cref="FeatureFlagPreviewCookie"/>).
/// Only an admin can start or change a preview; anyone holding one can see and end it, as they may have signed out.
/// </summary>
public static class FeatureFlagPreviewEndpoints
{
    public const int MaxDeviceLength = 40;

    public static void MapFeatureFlagPreviewEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("flag-preview", GetPreview).WithName("GetFlagPreview").AllowAnonymous();
        app.MapDelete("flag-preview", ClearPreview).WithName("ClearFlagPreview").AllowAnonymous();
        app.MapPut("admin/flag-preview", SetPreview).WithName("SetFlagPreview")
            .RequireAuthorization(AuthorizationPolicies.CookieOnly)
            .RequirePermission(Permissions.AdminUsers);
    }

    public static Ok<FlagPreviewResponse> GetPreview(IFeatureFlagPreview preview, HttpContext httpContext)
    {
        NeverCache(httpContext.Response);
        return TypedResults.Ok(ToResponse(preview.Current));
    }

    public static NoContent ClearPreview(HttpContext httpContext)
    {
        NeverCache(httpContext.Response);
        FeatureFlagPreviewCookie.Clear(httpContext.Response);
        return TypedResults.NoContent();
    }

    /// <summary>Replaces the preview. With no flags fixed and no device name there is nothing to preview, so it ends.</summary>
    public static Ok<FlagPreviewResponse> SetPreview(
        SetFlagPreviewRequest request,
        IFeatureFlagPreview preview,
        FeatureFlagPreviewCookie cookie,
        HttpContext httpContext)
    {
        Dictionary<string, bool> overrides = request.Overrides ?? [];
        if (overrides.Keys.FirstOrDefault(key => !FeatureFlagKeys.IsKnown(key)) is { } unknown)
        {
            throw new BadRequestException($"There is no flag called '{unknown}'.");
        }

        string? device = string.IsNullOrWhiteSpace(request.Device) ? null : request.Device.Trim();
        if (device?.Length > MaxDeviceLength)
        {
            throw new BadRequestException($"The device name can be up to {MaxDeviceLength} characters.");
        }

        NeverCache(httpContext.Response);
        if (overrides.Count == 0 && device is null)
        {
            FeatureFlagPreviewCookie.Clear(httpContext.Response);
            return TypedResults.Ok(ToResponse(null));
        }

        Guid deviceId = preview.Current?.DeviceId ?? Guid.NewGuid();
        return TypedResults.Ok(ToResponse(cookie.Write(httpContext.Response, deviceId, device, overrides)));
    }

    private static FlagPreviewResponse ToResponse(FeatureFlagPreviewState? preview) => preview is null
        ? new FlagPreviewResponse(false, null, [], null)
        : new FlagPreviewResponse(true, preview.Device, new Dictionary<string, bool>(preview.Overrides),
            preview.ExpiresAt);

    private static void NeverCache(HttpResponse response) => response.Headers.CacheControl = "private, no-store";
}
