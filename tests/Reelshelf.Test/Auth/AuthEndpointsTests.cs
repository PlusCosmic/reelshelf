using System.Security.Claims;
using Dapper;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Reelshelf.Auth;
using Reelshelf.Billing;
using Reelshelf.Users;
using Xunit;

namespace Reelshelf.Test.Auth;

public class AuthEndpointsTests
{
    [Fact]
    public void SessionsArePersistent_AndExpireByTheCookieScheme()
    {
        AuthenticationProperties properties = AuthEndpoints.SessionProperties();

        Assert.True(properties.IsPersistent);
        Assert.Null(properties.ExpiresUtc);
    }

    [Fact]
    public void AFailedProviderRoundTrip_StartedByAnApp_ReturnsToTheAppsCallback()
    {
        AuthenticationProperties app = new() { RedirectUri = "/auth/post-login-redirect" };
        app.Items["reelshelf.app_client"] = "android";
        app.Items["reelshelf.app_code_challenge"] = new string('a', 43);
        app.Items["reelshelf.app_intent"] = "link";

        Uri appRedirect = new(AuthEndpoints.BuildFailureRedirect(app, linking: false));
        Assert.Equal("/auth/app/callback", appRedirect.AbsolutePath);
        Assert.Equal("?error=provider_failed", appRedirect.Query);

        Uri website = new(AuthEndpoints.BuildFailureRedirect(new AuthenticationProperties(), linking: false));
        Assert.Equal("?auth_error=provider_failed", website.Query);

        // Distinct AuthRedirectOptions instances stay isolated (no shared static origin state).
        AuthRedirectOptions testHost = new("https://reelshelf.test");
        AuthRedirectOptions localHost = new("http://localhost:5173");
        Assert.StartsWith("https://reelshelf.test/auth/app/callback?",
            AuthEndpoints.BuildFailureRedirect(app, linking: false, testHost));
        Assert.StartsWith("http://localhost:5173/auth/app/callback?",
            AuthEndpoints.BuildFailureRedirect(app, linking: false, localHost));
        Assert.Equal("https://reelshelf.test/games", testHost.ResolveReturnUrl("https://reelshelf.test/games"));
        Assert.Null(testHost.ResolveReturnUrl("http://localhost:5173/games"));
    }

    [PostgresFact]
    public async Task AuthenticatedUserMiddleware_ResolvesActive_SignsOutSuspended_AndSkipsBypassOrLegacy()
    {
        DefaultTypeMap.MatchNamesWithUnderscores = true;
        string schema = $"auth_mw_test_{Guid.NewGuid():N}";
        await using NpgsqlConnection connection =
            new($"{PostgresFactAttribute.ConnectionString};Search Path={schema}");
        await connection.OpenAsync();
        await connection.ExecuteAsync($"CREATE SCHEMA {schema}");
        try
        {
            await connection.ExecuteAsync("""
                CREATE TABLE app_user (
                    id uuid PRIMARY KEY,
                    username text NOT NULL,
                    username_chosen_at timestamptz,
                    global_name text,
                    avatar_url text,
                    email text,
                    role text NOT NULL DEFAULT 'Editor',
                    granted_tier text,
                    suspended_at timestamptz,
                    deletion_requested_at timestamptz
                );
                CREATE TABLE user_identity (
                    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                    user_id uuid NOT NULL REFERENCES app_user(id) ON DELETE CASCADE,
                    provider text NOT NULL,
                    provider_user_id text NOT NULL,
                    username text NOT NULL,
                    display_name text,
                    avatar_url text,
                    email text,
                    linked_at timestamptz NOT NULL DEFAULT clock_timestamp()
                );
                """);

            Guid activeId = Guid.NewGuid();
            Guid suspendedId = Guid.NewGuid();
            Guid deletingId = Guid.NewGuid();
            await connection.ExecuteAsync("""
                INSERT INTO app_user (id, username, username_chosen_at, role, granted_tier, suspended_at, deletion_requested_at)
                VALUES (@activeId, 'ada', now(), 'Admin', 'pro', NULL, NULL),
                       (@suspendedId, 'bob', NULL, 'Editor', NULL, now(), NULL),
                       (@deletingId, 'carol', NULL, 'Editor', NULL, NULL, now());
                INSERT INTO user_identity (user_id, provider, provider_user_id, username)
                VALUES (@activeId, 'discord', '1001', 'ada_d');
                """, new { activeId, suspendedId, deletingId });

            FakeAuthenticationService authService = new();
            ServiceCollection services = new();
            services.AddSingleton<IAuthenticationService>(authService);
            services.AddSingleton(new UserStatements(connection,
                new ProviderTokenProtector(new EphemeralDataProtectionProvider())));
            await using ServiceProvider provider = services.BuildServiceProvider();

            int nextCalls = 0;
            AuthenticatedUserMiddleware middleware = new(_ =>
            {
                nextCalls++;
                return Task.CompletedTask;
            });

            DefaultHttpContext Context(string path, string? nameIdentifier, IServiceProvider? requestServices = null)
            {
                DefaultHttpContext ctx = new() { RequestServices = requestServices ?? provider };
                ctx.Request.Path = path;
                if (nameIdentifier is not null)
                {
                    ctx.User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, nameIdentifier)],
                        CookieAuthenticationDefaults.AuthenticationScheme));
                }

                return ctx;
            }

            // Bypass paths (/health, /auth) never touch UserStatements or populate AuthenticatedUser.
            ServiceProvider emptyServices = new ServiceCollection().BuildServiceProvider();
            foreach (string bypass in new[] { "/health", "/auth/discord/login" })
            {
                DefaultHttpContext bypassCtx = Context(bypass, activeId.ToString(), emptyServices);
                await middleware.InvokeAsync(bypassCtx);
                Assert.False(bypassCtx.Items.ContainsKey(AuthenticatedUser.HttpContextKey));
            }

            // Unauthenticated or legacy non-GUID cookies are ignored without touching UserStatements.
            foreach (string? subject in new string?[] { null, "201311542791241728" })
            {
                DefaultHttpContext ignoredCtx = Context("/api/me", subject, emptyServices);
                await middleware.InvokeAsync(ignoredCtx);
                Assert.False(ignoredCtx.Items.ContainsKey(AuthenticatedUser.HttpContextKey));
            }

            // Active user resolves with role, granted tier, and identities.
            DefaultHttpContext activeCtx = Context("/api/me", activeId.ToString());
            await middleware.InvokeAsync(activeCtx);
            AuthenticatedUser resolved = Assert.IsType<AuthenticatedUser>(
                activeCtx.Items[AuthenticatedUser.HttpContextKey]);
            Assert.Equal((activeId, "ada", UserRole.Admin, AccountTier.Pro, true),
                (resolved.Id, resolved.Username, resolved.Role, resolved.GrantedTier, resolved.UsernameChosen));
            Assert.Equal("discord", Assert.Single(resolved.Identities).Provider);
            Assert.Empty(authService.SignedOutSchemes);

            // Suspended user signs out the cookie scheme and leaves AuthenticatedUser unset.
            DefaultHttpContext suspendedCtx = Context("/api/me", suspendedId.ToString());
            await middleware.InvokeAsync(suspendedCtx);
            Assert.False(suspendedCtx.Items.ContainsKey(AuthenticatedUser.HttpContextKey));
            Assert.Equal([CookieAuthenticationDefaults.AuthenticationScheme], authService.SignedOutSchemes);

            // Account being deleted resolves to nothing without calling SignOutAsync.
            DefaultHttpContext deletingCtx = Context("/api/me", deletingId.ToString());
            await middleware.InvokeAsync(deletingCtx);
            Assert.False(deletingCtx.Items.ContainsKey(AuthenticatedUser.HttpContextKey));
            Assert.Single(authService.SignedOutSchemes);
            Assert.Equal(7, nextCalls);
        }
        finally
        {
            await connection.ExecuteAsync($"DROP SCHEMA {schema} CASCADE");
        }
    }

    private sealed class FakeAuthenticationService : IAuthenticationService
    {
        public List<string?> SignedOutSchemes { get; } = [];

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
            throw new NotSupportedException();

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
            throw new NotSupportedException();

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
            throw new NotSupportedException();

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal,
            AuthenticationProperties? properties) => throw new NotSupportedException();

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
        {
            SignedOutSchemes.Add(scheme);
            return Task.CompletedTask;
        }
    }
}
