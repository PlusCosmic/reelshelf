using FeatBit.Sdk.Server;
using Microsoft.Extensions.Logging.Abstractions;
using Reelshelf.Auth;
using Reelshelf.Billing;
using Reelshelf.FeatureFlags;
using Xunit;
using static Reelshelf.Test.FeatureFlags.FeatBitTestData;

namespace Reelshelf.Test.FeatureFlags;

public class FeatBitFeatureFlagEvaluatorTests
{
    private static readonly FeatureFlagSubject Subject =
        new(Guid.NewGuid(), UserRole.Admin, AccountTier.Pro, AccountTier.Pro);

    [Fact]
    public async Task GetEnabledAsync_TargetsEachSubjectProperty_AndFiltersToAskedEnabledFlags()
    {
        IFbClient client = OfflineClient(
            Flag("by-role", property: "role", value: "admin"),
            Flag("by-tier", property: "tier", value: "pro"),
            Flag("by-grant", property: "granted_tier", value: "pro"),
            Flag("by-no-grant", property: "granted_tier", value: "none"),
            Flag("by-account", property: "keyId", value: Subject.DistinctId),
            Flag("by-device", property: "preview_device", value: "laptop"),
            Flag("everyone", rollout: 1),
            Flag("nobody"),
            Flag("disabled", rollout: 1, isEnabled: false),
            Flag("archived", rollout: 1, isArchived: true),
            Flag("not-asked", rollout: 1));
        string[] keys =
        [
            "by-role", "by-tier", "by-grant", "by-no-grant", "by-account", "by-device", "everyone", "nobody",
            "disabled", "archived", "unknown"
        ];

        Assert.Equal(["by-account", "by-grant", "by-role", "by-tier", "everyone"],
            await Enabled(client, Subject, keys));
        Assert.Equal(["by-no-grant", "everyone"], await Enabled(client,
            new FeatureFlagSubject(Guid.NewGuid(), UserRole.Viewer, AccountTier.Free, null), keys));
        // Signed out: only a global rollout, or one to the browser's preview device.
        Assert.Equal(["everyone"], await Enabled(client, FeatureFlagSubject.Anonymous, keys));
        Assert.Equal(["by-device", "everyone"], await Enabled(client,
            FeatureFlagSubject.Anonymous with { PreviewDeviceId = Guid.NewGuid(), PreviewDevice = "laptop" }, keys));
    }

    [Fact]
    public async Task GetEnabledAsync_PercentageRollout_SplitsAccountsAndKeepsEachOnItsSide()
    {
        IFbClient client = OfflineClient(Flag("half", rollout: 0.5));
        List<FeatureFlagSubject> accounts = Enumerable.Range(1, 400)
            .Select(i => Subject with { AccountId = new Guid(i, 0, 0, new byte[8]) })
            .ToList();

        List<bool> first = [];
        List<bool> second = [];
        foreach (FeatureFlagSubject account in accounts)
        {
            first.Add((await Enabled(client, account, ["half"])).Length == 1);
            second.Add((await Enabled(client, account, ["half"])).Length == 1);
        }

        Assert.InRange(first.Count(on => on), 150, 250);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task GetEnabledAsync_UsesTheSnapshotOnlyUntilTheFirstSync_AndNothingWithoutOne()
    {
        using SnapshotDirectory directory = new();
        directory.Write(Json(Flag("saved", rollout: 1)));
        FakeFbClient online = FakeFbClient.With(FbClientStatus.NotReady, initialized: false,
            OfflineClient(Flag("live", rollout: 1)));
        FeatBitFeatureFlagEvaluator evaluator = new(online.Client, Store(directory.File));

        Assert.Equal(["saved"], await Enabled(evaluator, Subject, ["saved", "live"]));

        (online.Initialized, online.Status) = (true, FbClientStatus.Ready);
        Assert.Equal(["live"], await Enabled(evaluator, Subject, ["saved", "live"]));

        FeatBitFeatureFlagEvaluator withoutSnapshot = new(
            FakeFbClient.With(FbClientStatus.NotReady, initialized: false).Client, Store(path: null));
        Assert.Empty(await Enabled(withoutSnapshot, Subject, ["saved", "live"]));
    }

    private static Task<string[]> Enabled(IFbClient synced, FeatureFlagSubject subject, string[] keys) =>
        Enabled(new FeatBitFeatureFlagEvaluator(synced, Store(path: null)), subject, keys);

    private static async Task<string[]> Enabled(FeatBitFeatureFlagEvaluator evaluator, FeatureFlagSubject subject,
        string[] keys) =>
        (await evaluator.GetEnabledAsync(subject, keys, CancellationToken.None)).Order(StringComparer.Ordinal).ToArray();

    private static FeatBitSnapshotStore Store(string? path) =>
        new(Settings(path), NullLogger<FeatBitSnapshotStore>.Instance);
}
