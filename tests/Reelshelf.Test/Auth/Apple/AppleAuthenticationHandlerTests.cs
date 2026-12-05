using System.Net;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Reelshelf.Auth;
using Reelshelf.Auth.Apple;
using Reelshelf.Users;
using Xunit;

namespace Reelshelf.Test.Auth.Apple;

/// <summary>Runs the web's Sign in with Apple round-trip through the real handler, against a fake Apple.</summary>
public class AppleAuthenticationHandlerTests
{
    private const string PostLoginRedirect = "/auth/post-login-redirect?returnUrl=https%3A%2F%2Freelshelf.example%2Fsign-in";

    [Fact]
    public async Task Challenge_RedirectsToAppleWithFormPost_AndSetsACrossSiteCorrelationCookie()
    {
        FakeApple apple = new();
        IServiceProvider services = BuildServices(apple);

        (Dictionary<string, string> query, string correlationCookie, string setCookie) = await Challenge(services);

        Assert.Equal(FakeApple.ServicesId, query["client_id"]);
        Assert.Equal("https://reelshelf.example/auth/apple/callback", query["redirect_uri"]);
        Assert.Equal(("code", "form_post", "name email"), (query["response_type"], query["response_mode"], query["scope"]));
        Assert.False(string.IsNullOrEmpty(query["nonce"]));
        Assert.False(string.IsNullOrEmpty(query["state"]));
        Assert.StartsWith(".AspNetCore.Correlation.", correlationCookie);
        Assert.Contains("samesite=none", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", setCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Callback_ExchangesTheCode_ReadsTheFirstAuthorisationsName_AndKeepsTheRefreshToken()
    {
        FakeApple apple = new();
        IServiceProvider services = BuildServices(apple);
        (Dictionary<string, string> query, string correlationCookie, _) = await Challenge(services);
        apple.Http.Responses.Enqueue((HttpStatusCode.OK, TokenResponse(apple, query["nonce"])));

        HttpContext callback = await Callback(services, correlationCookie, new Dictionary<string, string>
        {
            ["state"] = query["state"],
            ["code"] = "code-1",
            ["user"] = """{"name":{"firstName":"Harry","lastName":"Smith"},"email":"abc@privaterelay.appleid.com"}"""
        });

        Assert.Equal(StatusCodes.Status302Found, callback.Response.StatusCode);
        Assert.Equal(PostLoginRedirect, callback.Response.Headers.Location.ToString());
        Assert.Equal("code-1", Assert.Single(apple.Http.Requests).Form["code"]);

        ExternalIdentity identity = await ReadExternalIdentity(services, callback);
        Assert.Equal(new ExternalIdentity(AuthProvider.Apple, "001234.abcdef.0987", "abc@privaterelay.appleid.com",
            "Harry Smith", null, "abc@privaterelay.appleid.com", identity.Tokens), identity);
        Assert.Equal(("apple-access", "apple-refresh"), (identity.Tokens?.AccessToken, identity.Tokens?.RefreshToken));
    }

    [Fact]
    public async Task Callback_OnARepeatSignIn_HasNoName_AndNoEmailWhenAppleSendsNone()
    {
        FakeApple apple = new();
        IServiceProvider services = BuildServices(apple);
        (Dictionary<string, string> query, string correlationCookie, _) = await Challenge(services);
        apple.Http.Responses.Enqueue((HttpStatusCode.OK, TokenResponse(apple, query["nonce"], email: null)));

        HttpContext callback = await Callback(services, correlationCookie,
            new Dictionary<string, string> { ["state"] = query["state"], ["code"] = "code-2" });

        ExternalIdentity identity = await ReadExternalIdentity(services, callback);
        Assert.Equal(("001234.abcdef.0987", (string?)null, (string?)null),
            (identity.Username, identity.DisplayName, identity.Email));
    }

    [Fact]
    public async Task Callback_WithoutTheCorrelationCookie_OrCancelled_OrAWrongNonce_LandsBackOnTheApp()
    {
        FakeApple apple = new();
        IServiceProvider services = BuildServices(apple);

        (Dictionary<string, string> query, _, _) = await Challenge(services);
        HttpContext noCookie = await Callback(services, correlationCookie: null,
            new Dictionary<string, string> { ["state"] = query["state"], ["code"] = "code" });
        Assert.Contains("auth_error=provider_failed", noCookie.Response.Headers.Location.ToString());
        Assert.Empty(apple.Http.Requests);

        (query, string cookie, _) = await Challenge(services);
        HttpContext cancelled = await Callback(services, cookie,
            new Dictionary<string, string> { ["state"] = query["state"], ["error"] = "user_cancelled_authorize" });
        Assert.Contains("auth_error=provider_failed", cancelled.Response.Headers.Location.ToString());

        (query, cookie, _) = await Challenge(services);
        apple.Http.Responses.Enqueue((HttpStatusCode.OK, TokenResponse(apple, nonce: "replayed")));
        HttpContext wrongNonce = await Callback(services, cookie,
            new Dictionary<string, string> { ["state"] = query["state"], ["code"] = "code" });
        Assert.Contains("auth_error=provider_failed", wrongNonce.Response.Headers.Location.ToString());
        Assert.DoesNotContain(wrongNonce.Response.Headers.SetCookie, value => value!.StartsWith("ext="));
    }

    [Theory]
    [InlineData("""{"name":{"firstName":"Harry","lastName":"Smith"}}""", "Harry Smith")]
    [InlineData("""{"name":{"firstName":" Harry "}}""", "Harry")]
    [InlineData("""{"name":{}}""", null)]
    [InlineData("""{"email":"a@b.c"}""", null)]
    [InlineData("not json", null)]
    [InlineData("", null)]
    public void ReadName_TakesTheFirstAuthorisationsNameDefensively(string userJson, string? expected)
    {
        Assert.Equal(expected, AppleAuthenticationHandler.ReadName(userJson));
    }

    private static IServiceProvider BuildServices(FakeApple apple)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        services.AddSingleton(apple.Service);
        services.TryAddEnumerable(ServiceDescriptor
            .Singleton<IPostConfigureOptions<AppleAuthenticationOptions>, AppleAuthenticationPostConfigure>());
        services.AddAuthentication()
            .AddCookie(AuthenticationSetup.ExternalScheme, options => options.Cookie.Name = "ext")
            .AddRemoteScheme<AppleAuthenticationOptions, AppleAuthenticationHandler>(AuthProvider.Apple, "Apple", options =>
            {
                options.SignInScheme = AuthenticationSetup.ExternalScheme;
                options.Events = new RemoteAuthenticationEvents
                {
                    OnRemoteFailure = AuthenticationSetup.RedirectAfterRemoteFailure
                };
            });
        return services.BuildServiceProvider();
    }

    private static async Task<(Dictionary<string, string> Query, string CorrelationCookie, string SetCookie)> Challenge(
        IServiceProvider services)
    {
        HttpContext context = NewContext(services, HttpMethods.Get, "/auth/apple/login");
        AuthenticationProperties properties = new() { RedirectUri = PostLoginRedirect };
        properties.Items[AuthenticationSetup.ProviderItem] = AuthProvider.Apple;
        await context.ChallengeAsync(AuthProvider.Apple, properties);

        Uri location = new(context.Response.Headers.Location.ToString());
        Assert.Equal(AppleAuthService.AuthorizationEndpoint, location.GetLeftPart(UriPartial.Path));
        Dictionary<string, string> query = QueryHelpers.ParseQuery(location.Query)
            .ToDictionary(pair => pair.Key, pair => pair.Value.ToString());
        string setCookie = context.Response.Headers.SetCookie.Single(value => value!.StartsWith(".AspNetCore.Correlation."))!;
        return (query, setCookie.Split(';')[0], setCookie);
    }

    private static async Task<HttpContext> Callback(IServiceProvider services, string? correlationCookie,
        Dictionary<string, string> form)
    {
        HttpContext context = NewContext(services, HttpMethods.Post, "/auth/apple/callback");
        if (correlationCookie is not null)
        {
            context.Request.Headers.Cookie = correlationCookie;
        }

        context.Request.ContentType = "application/x-www-form-urlencoded";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(
            string.Join('&', form.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}"))));

        IAuthenticationHandler? handler = await context.RequestServices.GetRequiredService<IAuthenticationHandlerProvider>()
            .GetHandlerAsync(context, AuthProvider.Apple);
        Assert.True(await ((IAuthenticationRequestHandler)handler!).HandleRequestAsync());
        return context;
    }

    private static async Task<ExternalIdentity> ReadExternalIdentity(IServiceProvider services, HttpContext callback)
    {
        string cookie = callback.Response.Headers.SetCookie.Single(value => value!.StartsWith("ext="))!.Split(';')[0];
        HttpContext next = NewContext(services, HttpMethods.Get, "/auth/post-login-redirect");
        next.Request.Headers.Cookie = cookie;
        AuthenticateResult external = await next.AuthenticateAsync(AuthenticationSetup.ExternalScheme);
        Assert.True(external.Succeeded);
        Assert.Equal(AuthProvider.Apple, external.Properties!.GetString(AuthenticationSetup.ProviderItem));
        return AuthenticationSetup.ReadExternalIdentity(AuthProvider.Apple, external.Principal!, external.Properties)!;
    }

    private static string TokenResponse(FakeApple apple, string nonce, string? email = "abc@privaterelay.appleid.com")
    {
        Dictionary<string, object> claims = new() { ["nonce"] = nonce };
        if (email is not null)
        {
            claims["email"] = email;
            claims["email_verified"] = true;
            claims["is_private_email"] = "true";
        }

        string idToken = apple.Sign(claims);
        return $$"""{"access_token":"apple-access","token_type":"Bearer","expires_in":3600,"refresh_token":"apple-refresh","id_token":"{{idToken}}"}""";
    }

    private static HttpContext NewContext(IServiceProvider services, string method, string path)
    {
        // A scope per request, as in the app: the handler provider caches one handler per scheme for its scope.
        DefaultHttpContext context = new() { RequestServices = services.CreateScope().ServiceProvider };
        context.Request.Method = method;
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("reelshelf.example");
        context.Request.Path = path;
        context.Response.Body = new MemoryStream();
        return context;
    }
}
