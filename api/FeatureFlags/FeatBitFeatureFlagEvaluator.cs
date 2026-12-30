using FeatBit.Sdk.Server;
using FeatBit.Sdk.Server.Model;

namespace Reelshelf.FeatureFlags;

/// <summary>
/// Evaluates flags in-process from what the FeatBit client keeps in memory over its WebSocket, so a check never makes a
/// network call and nothing about the account leaves the API. Until the client's first sync the last saved snapshot
/// answers instead, and without one every flag is off. Once synced, the client keeps its flags through an outage.
/// </summary>
public sealed class FeatBitFeatureFlagEvaluator(IFbClient online, FeatBitSnapshotStore snapshots)
    : IFeatureFlagEvaluator
{
    public Task<IReadOnlySet<string>> GetEnabledAsync(FeatureFlagSubject subject, IReadOnlyCollection<string> keys,
        CancellationToken cancellationToken)
    {
        HashSet<string> enabled = new(StringComparer.Ordinal);
        IFbClient? client = online.Initialized ? online : snapshots.Client;
        if (client is not null)
        {
            FbUser user = User(subject);
            enabled.UnionWith(keys.Where(key => client.BoolVariation(key, user, defaultValue: false)));
        }

        return Task.FromResult<IReadOnlySet<string>>(enabled);
    }

    private static FbUser User(FeatureFlagSubject subject)
    {
        IFbUserBuilder user = FbUser.Builder(subject.DistinctId);
        foreach ((string name, object? value) in subject.PersonProperties())
        {
            user.Custom(name, value?.ToString() ?? "");
        }

        return user.Build();
    }
}
