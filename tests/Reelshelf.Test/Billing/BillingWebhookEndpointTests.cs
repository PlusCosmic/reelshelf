using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Reelshelf.Auth;
using Reelshelf.Billing;
using Reelshelf.FeatureFlags;
using Reelshelf.Test.FeatureFlags;
using EventUtility = Stripe.EventUtility;
using Xunit;

namespace Reelshelf.Test.Billing;

/// <summary>The billing endpoints as mapped, served by Kestrel on a loopback port with a fake Stripe behind them.</summary>
public class BillingWebhookEndpointTests
{
    private const string WebhookSecret = "whsec_test_secret";

    private static readonly AuthenticatedUser User = new(Guid.NewGuid(), "harry", null, null, "harry@example.com", true,
        UserRole.Editor, null, []);

    private static string Payload(string type = "customer.subscription.updated") => $$$$"""
        {"id":"evt_1","type":"{{{{type}}}}","data":{"object":{"id":"sub_1","object":"subscription","customer":"cus_1"}}}
        """;

    private static string Sign(string payload, string secret = WebhookSecret, long? timestamp = null)
    {
        long ts = timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string signature = EventUtility.ComputeSignature(secret, ts.ToString(), payload);
        return $"t={ts},v1={signature}";
    }

    [Fact]
    public async Task Webhook_ValidatesSignaturesIncludingTolerance_AndRecordsValidDelivery()
    {
        await using Api api = await Api.StartAsync();
        string payload = Payload();

        // Missing, malformed, wrong-secret, and expired (>300s) signatures are all refused without recording anything.
        long expiredTimestamp = DateTimeOffset.UtcNow.AddSeconds(-301).ToUnixTimeSeconds();
        foreach (string? badSignature in new[]
                 {
                     null,
                     "t=1,v1=nonsense",
                     Sign(payload, "whsec_someone_else"),
                     Sign(payload, WebhookSecret, expiredTimestamp)
                 })
        {
            HttpResponseMessage refused = await api.PostWebhookAsync(payload, badSignature);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Empty(api.Store.Subscriptions);
        }

        HttpResponseMessage accepted = await api.PostWebhookAsync(payload, Sign(payload));
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal("active", Assert.Single(api.Store.Subscriptions).Status);
    }

    [Fact]
    public async Task Webhook_WhenBillingIsOff_Answers404()
    {
        await using Api api = await Api.StartAsync(billingOn: false);
        string payload = Payload();

        HttpResponseMessage response = await api.PostWebhookAsync(payload, Sign(payload));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Webhook_WhenHandlerThrows_Answers500SoStripeRetries()
    {
        await using Api api = await Api.StartAsync();
        api.Stripe.OnSubscriptionRead = _ => throw new InvalidOperationException("transient stripe outage");
        string payload = Payload();

        HttpResponseMessage response = await api.PostWebhookAsync(payload, Sign(payload));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(api.Store.Subscriptions);
    }

    [Fact]
    public async Task BillingEndpoints_GatePaidPlansFlag_AndMapServiceOutcomes()
    {
        await using Api api = await Api.StartAsync(paidPlansEnabled: false);
        foreach (BillingPlan plan in BillingPlans.All)
        {
            api.Stripe.Prices.Add(new StripePlanPrice(plan.LookupKey, 300, "gbp", $"price_{plan.LookupKey}"));
        }

        // With paid-plans off: /checkout and /plan answer 404, while /portal and DELETE /plan/scheduled stay open.
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.Client.PostAsJsonAsync("/api/billing/checkout", new StartCheckoutRequest("plus_monthly")))
            .StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.Client.PostAsJsonAsync("/api/billing/plan", new StartCheckoutRequest("pro_monthly")))
            .StatusCode);

        HttpResponseMessage portal = await api.Client.PostAsync("/api/billing/portal", null);
        Assert.Equal(HttpStatusCode.OK, portal.StatusCode);
        Assert.Equal(new BillingRedirect("https://portal.stripe.test/cus_1"),
            await portal.Content.ReadFromJsonAsync<BillingRedirect>());

        Assert.Equal(HttpStatusCode.NotFound,
            (await api.Client.DeleteAsync("/api/billing/plan/scheduled")).StatusCode);

        // Turn paid-plans on and verify endpoint outcome mapping.
        api.SetPaidPlans(true);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await api.Client.PostAsJsonAsync("/api/billing/checkout", new StartCheckoutRequest("free"))).StatusCode);

        api.Stripe.MissingPrices = true;
        Assert.Equal(HttpStatusCode.ServiceUnavailable,
            (await api.Client.PostAsJsonAsync("/api/billing/checkout", new StartCheckoutRequest("plus_monthly")))
            .StatusCode);
        api.Stripe.MissingPrices = false;

        HttpResponseMessage checkout =
            await api.Client.PostAsJsonAsync("/api/billing/checkout", new StartCheckoutRequest("plus_monthly"));
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        Assert.Equal(new BillingRedirect("https://checkout.stripe.test/1"),
            await checkout.Content.ReadFromJsonAsync<BillingRedirect>());

        // Not subscribed yet -> /plan answers 404; once subscribed -> /checkout answers 409 and /plan maps outcomes.
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.Client.PostAsJsonAsync("/api/billing/plan", new StartCheckoutRequest("pro_monthly")))
            .StatusCode);

        DateTimeOffset periodEnd = DateTimeOffset.Parse("2026-11-23T00:00:00Z");
        api.Stripe.Subscriptions["sub_1"] = new StripeSubscriptionState("sub_1", "cus_1", "active", "pro_monthly",
            periodEnd, false, null, null, User.Id, ItemId: "si_1");
        api.Store.Subscriptions.Add(new BillingSubscription("sub_1", User.Id, "active", "pro_monthly", AccountTier.Pro,
            periodEnd, false, null, null));

        Assert.Equal(HttpStatusCode.Conflict,
            (await api.Client.PostAsJsonAsync("/api/billing/checkout", new StartCheckoutRequest("plus_monthly")))
            .StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await api.Client.PostAsJsonAsync("/api/billing/plan", new StartCheckoutRequest("free"))).StatusCode);

        HttpResponseMessage upgrade =
            await api.Client.PostAsJsonAsync("/api/billing/plan", new StartCheckoutRequest("pro_yearly"));
        Assert.Equal(HttpStatusCode.OK, upgrade.StatusCode);
        Assert.Equal(new PlanChangeResponse("https://portal.stripe.test/confirm/1", null),
            await upgrade.Content.ReadFromJsonAsync<PlanChangeResponse>());

        HttpResponseMessage downgrade =
            await api.Client.PostAsJsonAsync("/api/billing/plan", new StartCheckoutRequest("plus_monthly"));
        Assert.Equal(HttpStatusCode.OK, downgrade.StatusCode);
        Assert.Equal(new PlanChangeResponse(null, periodEnd),
            await downgrade.Content.ReadFromJsonAsync<PlanChangeResponse>());

        // KeepPlan still works even when paid-plans is flipped back off.
        api.SetPaidPlans(false);
        Assert.Equal(HttpStatusCode.NoContent,
            (await api.Client.DeleteAsync("/api/billing/plan/scheduled")).StatusCode);
    }

    private sealed class Api : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly MutableFeatureFlagOptions _flagOptions;

        private Api(WebApplication app, HttpClient client, FakeStripe stripe, FakeStore store,
            MutableFeatureFlagOptions flagOptions)
        {
            _app = app;
            Client = client;
            Stripe = stripe;
            Store = store;
            _flagOptions = flagOptions;
        }

        public HttpClient Client { get; }
        public FakeStripe Stripe { get; }
        public FakeStore Store { get; }

        public void SetPaidPlans(bool enabled) => _flagOptions.Set(FeatureFlagKeys.PaidPlans, enabled);

        public static async Task<Api> StartAsync(bool billingOn = true, bool paidPlansEnabled = true)
        {
            FakeStripe stripe = new();
            stripe.Subscriptions["sub_1"] = new StripeSubscriptionState("sub_1", "cus_1", "active", "plus_monthly",
                null, false, null, null, null);
            FakeStore store = new();
            store.Users.Add(User.Id);
            store.Customers[User.Id] = "cus_1";
            MutableFeatureFlagOptions flagOptions = new(FeatureFlagKeys.PaidPlans, paidPlansEnabled);

            WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = "Testing"
            });
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Configuration["Billing:SessionsPerMinute"] = "100";
            builder.Logging.ClearProviders();
            builder.Services.AddAuthentication("Test")
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });
            // Billing is cookie-only; here the test scheme stands in for the cookie.
            builder.Services.AddAuthorizationBuilder().AddPolicy(Reelshelf.Auth.AuthorizationPolicies.CookieOnly,
                policy => policy.AddAuthenticationSchemes("Test").RequireAuthenticatedUser());
            builder.AddReelshelfRateLimiting();
            builder.Services.AddSingleton<IFeatureFlagEvaluator, NoFeatureFlagEvaluator>();
            builder.Services.AddSingleton<IFeatureFlagSubjects, StubSubjects>();
            builder.Services.AddSingleton<IOptionsMonitor<FeatureFlagOptions>>(flagOptions);
            builder.Services.AddSingleton<IFeatureFlagPreview, FeatureFlagServiceTests.NoPreview>();
            builder.Services.AddScoped<FeatureFlagService>();

            if (billingOn)
            {
                BillingOptions options = new()
                {
                    SecretKey = "rk_test",
                    WebhookSecret = WebhookSecret,
                    PlanChangePortalConfiguration = "bpc_change"
                };
                builder.Services.AddSingleton(options);
                builder.Services.AddSingleton(new BillingService(stripe, store, options,
                    new MemoryCache(new MemoryCacheOptions()), new NoPlanEndingNotifier(),
                    NullLogger<BillingService>.Instance));
            }

            WebApplication app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseRateLimiter();
            app.MapGroup("/api").MapBillingEndpoints();
            await app.StartAsync();

            string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!
                .Addresses.First();
            return new Api(app, new HttpClient { BaseAddress = new Uri(address) }, stripe, store, flagOptions);
        }

        public async Task<HttpResponseMessage> PostWebhookAsync(string payload, string? signature)
        {
            HttpRequestMessage request = new(HttpMethod.Post, "/api/billing/webhook")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            if (signature is not null)
            {
                request.Headers.Add("Stripe-Signature", signature);
            }

            return await Client.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.DisposeAsync();
        }
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            Context.Items[AuthenticatedUser.HttpContextKey] = User;
            ClaimsIdentity identity = new([new Claim(ClaimTypes.NameIdentifier, User.Id.ToString())], "Test");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "Test")));
        }
    }

    private sealed class StubSubjects : IFeatureFlagSubjects
    {
        public Task<FeatureFlagSubject> ForUser(AuthenticatedUser user) =>
            Task.FromResult(new FeatureFlagSubject(user.Id, user.Role, AccountTier.Free, user.GrantedTier));

        public Task<FeatureFlagSubject?> ForAccount(Guid accountId) =>
            Task.FromResult<FeatureFlagSubject?>(new FeatureFlagSubject(accountId, UserRole.Editor, AccountTier.Free, null));
    }

    private sealed class MutableFeatureFlagOptions : IOptionsMonitor<FeatureFlagOptions>
    {
        private FeatureFlagOptions _current;

        public MutableFeatureFlagOptions(string key, bool enabled)
        {
            _current = new FeatureFlagOptions
            {
                Overrides = new Dictionary<string, bool>(StringComparer.Ordinal) { [key] = enabled }
            };
        }

        public FeatureFlagOptions CurrentValue => _current;
        public FeatureFlagOptions Get(string? name) => _current;
        public IDisposable? OnChange(Action<FeatureFlagOptions, string?> listener) => null;

        public void Set(string key, bool enabled)
        {
            _current = new FeatureFlagOptions
            {
                Overrides = new Dictionary<string, bool>(StringComparer.Ordinal) { [key] = enabled }
            };
        }
    }
}
