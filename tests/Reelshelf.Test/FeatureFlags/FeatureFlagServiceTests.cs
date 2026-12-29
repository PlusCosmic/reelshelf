using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Reelshelf.Auth;
using Reelshelf.Billing;
using Reelshelf.FeatureFlags;
using Xunit;

namespace Reelshelf.Test.FeatureFlags;

public class FeatureFlagServiceTests
{
    private static readonly AuthenticatedUser User = new(Guid.NewGuid(), "ada", null, null, null, true,
        UserRole.Editor, AccountTier.Pro, []);

    [Fact]
    public async Task EvaluatorAndGetEnabledAsync_ReturnKnownFlagsInOrderWithMixedOverrides()
    {
        FakeEvaluator evaluator = new()
        {
            Enabled = [FeatureFlagKeys.DesktopUploader, FeatureFlagKeys.OpsMonitor, "beta", "unknown-flag"]
        };
        Dictionary<string, bool> overrides = new(StringComparer.Ordinal)
        {
            [FeatureFlagKeys.PaidPlans] = true,
            [FeatureFlagKeys.DesktopUploader] = false
        };
        FeatureFlagService flags = Service(evaluator, overrides);

        Assert.True(await flags.IsEnabledAsync("beta", User));
        Assert.False(await flags.IsEnabledAsync("other", User));

        List<string> enabled = await flags.GetEnabledAsync(User);
        Assert.Equal([FeatureFlagKeys.PaidPlans, FeatureFlagKeys.OpsMonitor], enabled);
        // Overridden keys were not passed to the evaluator.
        List<string> evaluatedKeys = evaluator.Calls[^1].Keys;
        Assert.DoesNotContain(FeatureFlagKeys.PaidPlans, evaluatedKeys);
        Assert.DoesNotContain(FeatureFlagKeys.DesktopUploader, evaluatedKeys);
    }

    [Fact]
    public async Task Overrides_WinWithoutAskingEvaluatorOrResolvingSubject()
    {
        FakeEvaluator evaluator = new() { Enabled = ["off-here"] };
        FakeSubjects subjects = new();
        FeatureFlagService flags = Service(evaluator, new() { ["on-here"] = true, ["off-here"] = false }, subjects);

        Assert.True(await flags.IsEnabledAsync("on-here", User));
        Assert.False(await flags.IsEnabledAsync("off-here", User));
        Assert.Empty(evaluator.Calls);
        Assert.Equal(0, subjects.Lookups);
    }

    [Fact]
    public async Task Subject_IsCachedPerScope_CarriesProperties_AndMissingAccountIsOff()
    {
        FakeEvaluator evaluator = new() { Enabled = ["a", "beta"] };
        FakeSubjects subjects = new();
        FeatureFlagService flags = Service(evaluator, subjects: subjects);

        Assert.True(await flags.IsEnabledAsync("a", User));
        Assert.False(await flags.IsEnabledAsync("b", User));
        Assert.Equal(1, subjects.Lookups);

        FeatureFlagSubject subject = evaluator.Calls[0].Subject;
        Assert.Equal(User.Id.ToString(), subject.DistinctId);
        Assert.Equal(new Dictionary<string, object?>
        {
            ["role"] = "editor",
            ["tier"] = "pro",
            ["granted_tier"] = "pro"
        }, subject.PersonProperties());

        FeatureFlagSubject noGrant = new(Guid.NewGuid(), UserRole.Admin, AccountTier.Free, null);
        Assert.Equal("none", noGrant.PersonProperties()["granted_tier"]);
        Assert.Equal("admin", noGrant.PersonProperties()["role"]);

        // Missing account returns false without calling the evaluator.
        FakeEvaluator missingEvaluator = new() { Enabled = ["beta"] };
        FeatureFlagService missingFlags = Service(missingEvaluator, subjects: new FakeSubjects { Missing = true });
        Assert.False(await missingFlags.IsEnabledAsync("beta", Guid.NewGuid()));
        Assert.Empty(missingEvaluator.Calls);
    }

    [Fact]
    public async Task FailingEvaluator_KeepsOverridesLeavesOthersOff_AndPropagatesCancellation()
    {
        FeatureFlagService flags = Service(new FakeEvaluator { Throws = true },
            new() { [FeatureFlagKeys.PaidPlans] = true });

        Assert.False(await flags.IsEnabledAsync("beta", User));
        Assert.Equal([FeatureFlagKeys.PaidPlans], await flags.GetEnabledAsync(User));

        FeatureFlagService canceled = Service(new FakeEvaluator { ThrowsCanceled = true });
        await Assert.ThrowsAsync<OperationCanceledException>(() => canceled.IsEnabledAsync("beta", User));
    }

    [Fact]
    public async Task IsEnabledForAnonymousAsync_UsesAnonymousSubjectWithNoProperties_AndRespectsOverrides()
    {
        FakeEvaluator evaluator = new() { Enabled = [FeatureFlagKeys.AppleSignIn] };
        FakeSubjects subjects = new();
        FeatureFlagService flags = Service(evaluator, subjects: subjects);

        Assert.True(await flags.IsEnabledForAnonymousAsync(FeatureFlagKeys.AppleSignIn));
        Assert.False(await flags.IsEnabledForAnonymousAsync(FeatureFlagKeys.PaidPlans));
        Assert.Equal(0, subjects.Lookups);

        FeatureFlagSubject subject = evaluator.Calls[0].Subject;
        Assert.True(subject.IsAnonymous);
        Assert.Equal("anonymous", subject.DistinctId);
        Assert.Empty(subject.PersonProperties());

        FakeEvaluator overriddenEvaluator = new() { Enabled = [FeatureFlagKeys.AppleSignIn] };
        FeatureFlagService overridden = Service(overriddenEvaluator,
            new() { [FeatureFlagKeys.AppleSignIn] = false });
        Assert.False(await overridden.IsEnabledForAnonymousAsync(FeatureFlagKeys.AppleSignIn));
        Assert.Empty(overriddenEvaluator.Calls);

        FeatureFlagService failing = Service(new FakeEvaluator { Throws = true });
        Assert.False(await failing.IsEnabledForAnonymousAsync(FeatureFlagKeys.AppleSignIn));
    }

    internal static FeatureFlagService Service(IFeatureFlagEvaluator evaluator,
        Dictionary<string, bool>? overrides = null, IFeatureFlagSubjects? subjects = null,
        IFeatureFlagPreview? preview = null)
    {
        FeatureFlagOptions options = new() { Overrides = overrides ?? [] };
        return new FeatureFlagService(evaluator, subjects ?? new FakeSubjects(), preview ?? new NoPreview(),
            new StaticOptionsMonitor(options), NullLogger<FeatureFlagService>.Instance);
    }

    internal sealed class FakeEvaluator : IFeatureFlagEvaluator
    {
        public HashSet<string> Enabled { get; init; } = [];
        public bool Throws { get; init; }
        public bool ThrowsCanceled { get; init; }
        public List<(FeatureFlagSubject Subject, List<string> Keys)> Calls { get; } = [];

        public Task<IReadOnlySet<string>> GetEnabledAsync(FeatureFlagSubject subject,
            IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
        {
            Calls.Add((subject, keys.ToList()));
            if (ThrowsCanceled)
            {
                throw new OperationCanceledException();
            }

            if (Throws)
            {
                throw new HttpRequestException("PostHog is down");
            }

            return Task.FromResult<IReadOnlySet<string>>(keys.Where(Enabled.Contains).ToHashSet());
        }
    }

    internal sealed class FakeSubjects : IFeatureFlagSubjects
    {
        public bool Missing { get; init; }
        public int Lookups { get; private set; }

        public Task<FeatureFlagSubject> ForUser(AuthenticatedUser user)
        {
            Lookups++;
            return Task.FromResult(new FeatureFlagSubject(user.Id, user.Role, AccountTier.Pro, user.GrantedTier));
        }

        public Task<FeatureFlagSubject?> ForAccount(Guid accountId)
        {
            Lookups++;
            return Task.FromResult<FeatureFlagSubject?>(Missing
                ? null
                : new FeatureFlagSubject(accountId, UserRole.Editor, AccountTier.Free, null));
        }
    }

    internal sealed class NoPreview : IFeatureFlagPreview
    {
        public FeatureFlagPreviewState? Current => null;
    }

    private sealed class StaticOptionsMonitor(FeatureFlagOptions value) : IOptionsMonitor<FeatureFlagOptions>
    {
        public FeatureFlagOptions CurrentValue => value;
        public FeatureFlagOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<FeatureFlagOptions, string?> listener) => null;
    }
}
