using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.HttpResults;
using Reelshelf.Auth;
using Reelshelf.Auth.Apple;
using Reelshelf.Billing;
using Reelshelf.FeatureFlags;
using Reelshelf.Test.FeatureFlags;
using Reelshelf.Users;
using Xunit;

namespace Reelshelf.Test.Auth.Apple;

/// <summary>Verifies Sign in with Apple stays hidden and returns 404 until both configured and flagged on.</summary>
public class AppleFeatureFlagTests
{
    private static readonly AuthenticatedUser Editor = new(Guid.NewGuid(), "ada", null, null, null, true,
        UserRole.Editor, AccountTier.Free, []);

    [Fact]
    public async Task GetProviders_IncludesAppleOnlyWhenConfiguredAndAnonymousFlagIsOn()
    {
        AppleConfiguration enabledApple = new FakeApple().Configuration;
        AppleConfiguration disabledApple = AppleConfiguration.Disabled;

        FeatureFlagService flagOn = FeatureFlagServiceTests.Service(
            new FeatureFlagServiceTests.FakeEvaluator { Enabled = [FeatureFlagKeys.AppleSignIn] });
        FeatureFlagService flagOff = FeatureFlagServiceTests.Service(new FeatureFlagServiceTests.FakeEvaluator());

        Ok<AuthProvidersResponse> unconfigured = await AuthEndpoints.GetProviders(disabledApple, flagOn,
            CancellationToken.None);
        Assert.Equal([AuthProvider.Discord, AuthProvider.Twitch, AuthProvider.Google], unconfigured.Value!.Providers);

        Ok<AuthProvidersResponse> configuredFlagOff = await AuthEndpoints.GetProviders(enabledApple, flagOff,
            CancellationToken.None);
        Assert.Equal([AuthProvider.Discord, AuthProvider.Twitch, AuthProvider.Google],
            configuredFlagOff.Value!.Providers);

        Ok<AuthProvidersResponse> configuredFlagOn = await AuthEndpoints.GetProviders(enabledApple, flagOn,
            CancellationToken.None);
        Assert.Equal([AuthProvider.Discord, AuthProvider.Twitch, AuthProvider.Google, AuthProvider.Apple],
            configuredFlagOn.Value!.Providers);
    }

    [Fact]
    public async Task Login_GatesAppleOnAnonymousFlag_WithoutAffectingOtherProviders()
    {
        IAuthenticationSchemeProvider schemes = new StubSchemeProvider(AuthProvider.Discord, AuthProvider.Apple);
        FeatureFlagService flagOff = FeatureFlagServiceTests.Service(new FeatureFlagServiceTests.FakeEvaluator());
        FeatureFlagService flagOn = FeatureFlagServiceTests.Service(
            new FeatureFlagServiceTests.FakeEvaluator { Enabled = [FeatureFlagKeys.AppleSignIn] });

        Results<ChallengeHttpResult, NotFound> appleOff = await AuthEndpoints.Login("apple", null, schemes, flagOff,
            CancellationToken.None);
        Assert.IsType<NotFound>(appleOff.Result);

        Results<ChallengeHttpResult, NotFound> appleOn = await AuthEndpoints.Login("apple", null, schemes, flagOn,
            CancellationToken.None);
        ChallengeHttpResult appleChallenge = Assert.IsType<ChallengeHttpResult>(appleOn.Result);
        Assert.Equal([AuthProvider.Apple], appleChallenge.AuthenticationSchemes);

        Results<ChallengeHttpResult, NotFound> discord = await AuthEndpoints.Login("discord", null, schemes, flagOff,
            CancellationToken.None);
        ChallengeHttpResult discordChallenge = Assert.IsType<ChallengeHttpResult>(discord.Result);
        Assert.Equal([AuthProvider.Discord], discordChallenge.AuthenticationSchemes);
    }

    [Fact]
    public async Task Link_GatesAppleOnSignedInUsersFlag_AllowingPerUserRolloutBeforeAnonymousLaunch()
    {
        IAuthenticationSchemeProvider schemes = new StubSchemeProvider(AuthProvider.Discord, AuthProvider.Apple);
        ClaimsPrincipal principal = new(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, Editor.Id.ToString())], "cookie"));

        // Simulates a PostHog flag targeted to signed-in staff/admins: anonymous is off, the signed-in user is on.
        FeatureFlagService targeted = FeatureFlagServiceTests.Service(new NonAnonymousAppleEvaluator());
        FeatureFlagService flagOff = FeatureFlagServiceTests.Service(new FeatureFlagServiceTests.FakeEvaluator());

        Results<ChallengeHttpResult, NotFound, UnauthorizedHttpResult> appleOff =
            await AuthEndpoints.Link("apple", null, principal, schemes, flagOff, CancellationToken.None);
        Assert.IsType<NotFound>(appleOff.Result);

        Results<ChallengeHttpResult, NotFound, UnauthorizedHttpResult> appleTargeted =
            await AuthEndpoints.Link("apple", null, principal, schemes, targeted, CancellationToken.None);
        ChallengeHttpResult appleChallenge = Assert.IsType<ChallengeHttpResult>(appleTargeted.Result);
        Assert.Equal([AuthProvider.Apple], appleChallenge.AuthenticationSchemes);

        // The same targeted rollout keeps anonymous sign-in closed.
        Results<ChallengeHttpResult, NotFound> anonLogin = await AuthEndpoints.Login("apple", null, schemes, targeted,
            CancellationToken.None);
        Assert.IsType<NotFound>(anonLogin.Result);

        Results<ChallengeHttpResult, NotFound, UnauthorizedHttpResult> discord =
            await AuthEndpoints.Link("discord", null, principal, schemes, flagOff, CancellationToken.None);
        Assert.IsType<ChallengeHttpResult>(discord.Result);
    }

    [Fact]
    public async Task GetFeatures_OmitsAppleSignInWhenAppleIsNotConfigured()
    {
        FeatureFlagService flagOn = FeatureFlagServiceTests.Service(
            new FeatureFlagServiceTests.FakeEvaluator
            {
                Enabled = [FeatureFlagKeys.AppleSignIn, FeatureFlagKeys.DesktopUploader]
            });

        Ok<FeatureFlagsResponse> unconfigured = await UserEndpoints.GetFeatures(Editor, flagOn,
            AppleConfiguration.Disabled, CancellationToken.None);
        Assert.DoesNotContain(FeatureFlagKeys.AppleSignIn, unconfigured.Value!.Enabled);
        Assert.Contains(FeatureFlagKeys.DesktopUploader, unconfigured.Value.Enabled);

        Ok<FeatureFlagsResponse> configured = await UserEndpoints.GetFeatures(Editor, flagOn,
            new FakeApple().Configuration, CancellationToken.None);
        Assert.Contains(FeatureFlagKeys.AppleSignIn, configured.Value!.Enabled);
    }

    private sealed class NonAnonymousAppleEvaluator : IFeatureFlagEvaluator
    {
        public Task<IReadOnlySet<string>> GetEnabledAsync(FeatureFlagSubject subject, IReadOnlyCollection<string> keys,
            CancellationToken cancellationToken)
        {
            IReadOnlySet<string> result = !subject.IsAnonymous && keys.Contains(FeatureFlagKeys.AppleSignIn)
                ? new HashSet<string> { FeatureFlagKeys.AppleSignIn }
                : new HashSet<string>();
            return Task.FromResult(result);
        }
    }

    private sealed class StubSchemeProvider(params string[] registered) : IAuthenticationSchemeProvider
    {
        private readonly HashSet<string> _schemes = registered.ToHashSet(StringComparer.Ordinal);

        public Task<AuthenticationScheme?> GetSchemeAsync(string name) =>
            Task.FromResult(_schemes.Contains(name)
                ? new AuthenticationScheme(name, name, typeof(AppleAuthenticationHandler))
                : null);

        public Task<IEnumerable<AuthenticationScheme>> GetAllSchemesAsync() => throw new NotSupportedException();
        public Task<AuthenticationScheme?> GetDefaultAuthenticateSchemeAsync() => throw new NotSupportedException();
        public Task<AuthenticationScheme?> GetDefaultChallengeSchemeAsync() => throw new NotSupportedException();
        public Task<AuthenticationScheme?> GetDefaultForbidSchemeAsync() => throw new NotSupportedException();
        public Task<AuthenticationScheme?> GetDefaultSignInSchemeAsync() => throw new NotSupportedException();
        public Task<AuthenticationScheme?> GetDefaultSignOutSchemeAsync() => throw new NotSupportedException();
        public Task<IEnumerable<AuthenticationScheme>> GetRequestHandlerSchemesAsync() => throw new NotSupportedException();
        public void AddScheme(AuthenticationScheme scheme) => throw new NotSupportedException();
        public void RemoveScheme(string name) => throw new NotSupportedException();
    }
}
