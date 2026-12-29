using Reelshelf.Auth;
using Reelshelf.Billing;

namespace Reelshelf.FeatureFlags;

/// <summary>
/// Who a flag is checked for: the account id PostHog knows it by, and the properties a flag's conditions can target.
/// Nothing else about the account is sent (ADR-0009), and these are worked out from the database on every check, so a
/// role or granted tier changed at <c>/admin/accounts</c> applies on the account's next request.
/// </summary>
public sealed record FeatureFlagSubject(
    Guid AccountId,
    UserRole Role,
    AccountTier Tier,
    AccountTier? GrantedTier,
    bool IsAnonymous = false,
    Guid? PreviewDeviceId = null,
    string? PreviewDevice = null)
{
    /// <summary>
    /// Subject for flags evaluated before sign-in (such as showing a new sign-in provider). Carries no person
    /// properties, so per-user or role-targeted PostHog flags evaluate to false while a global rollout evaluates true.
    /// </summary>
    public static readonly FeatureFlagSubject Anonymous =
        new(Guid.Empty, UserRole.Viewer, AccountTier.Free, GrantedTier: null, IsAnonymous: true);

    /// <summary>
    /// A signed-out browser an admin set up to preview flags, which conditions can target by <c>preview_device</c>.
    /// Every other visitor is <see cref="Anonymous"/>.
    /// </summary>
    public static FeatureFlagSubject ForPreview(FeatureFlagPreviewState preview) =>
        Anonymous with { PreviewDeviceId = preview.DeviceId, PreviewDevice = preview.Device };

    public string DistinctId => !IsAnonymous ? AccountId.ToString()
        : PreviewDeviceId is { } deviceId ? $"preview:{deviceId}"
        : "anonymous";

    /// <summary>The person properties PostHog evaluates conditions against, in lower case like the rest of the API.</summary>
    public Dictionary<string, object?> PersonProperties()
    {
        if (IsAnonymous)
        {
            Dictionary<string, object?> anonymous = new(StringComparer.Ordinal);
            if (PreviewDevice is not null)
            {
                anonymous["preview_device"] = PreviewDevice;
            }

            return anonymous;
        }

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["role"] = Role.ToString().ToLowerInvariant(),
            ["tier"] = Tier.ToString().ToLowerInvariant(),
            ["granted_tier"] = GrantedTier is { } granted ? GrantedTiers.Name(granted) : "none"
        };
    }
}

public interface IFeatureFlagSubjects
{
    Task<FeatureFlagSubject> ForUser(AuthenticatedUser user);

    /// <summary>For work outside a request; null when the account no longer exists.</summary>
    Task<FeatureFlagSubject?> ForAccount(Guid accountId);
}

public sealed class FeatureFlagSubjects(AccountTierService tiers, IAccountAccessStore access) : IFeatureFlagSubjects
{
    public async Task<FeatureFlagSubject> ForUser(AuthenticatedUser user)
    {
        return new FeatureFlagSubject(user.Id, user.Role, await tiers.GetTier(user), user.GrantedTier);
    }

    public async Task<FeatureFlagSubject?> ForAccount(Guid accountId)
    {
        AccountAccessRow? account = await access.GetAccount(accountId);
        if (account is null)
        {
            return null;
        }

        return new FeatureFlagSubject(account.Id, account.Role, await tiers.GetTier(accountId), account.GrantedTier);
    }
}
