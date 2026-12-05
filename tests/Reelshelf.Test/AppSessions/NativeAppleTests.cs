using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Reelshelf.AppSessions;
using Reelshelf.Auth.Apple;
using Reelshelf.Test.Auth.Apple;
using Reelshelf.Test.Devices;
using Xunit;
using static Reelshelf.Test.AppSessions.AppSessionApi;

namespace Reelshelf.Test.AppSessions;

/// <summary>
/// Native Sign in with Apple from the iOS app (<c>POST /api/app/sessions/apple</c> and <c>/api/app/links/apple</c>),
/// against <see cref="FakeApple"/>: the ID token must be for the app's bundle id and carry the nonce's hash, and the
/// authorisation code is exchanged under the bundle id for the refresh token kept for revocation.
/// </summary>
public class NativeAppleTests
{
    private const string Nonce = "c2lnbi1pbi13aXRoLWFwcGxlLW5vbmNl";
    private const string Subject = "001234.abcdef.0987";

    [PostgresFact]
    public async Task SignIn_CreatesTheAccountAndAnIosSession_KeepingTheRefreshTokenEncrypted()
    {
        FakeApple apple = new();
        MobileAppFlag flag = new();
        await using DeviceApi api = await StartAsync(apple, flag);

        EnqueueExchange(apple);
        using HttpResponseMessage response = await SignInAsync(api, IdToken(apple), fullName: "  Harry Leach ");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        SessionJson session = (await response.Content.ReadFromJsonAsync<SessionJson>())!;
        Assert.StartsWith("rsa_", session.token);
        Assert.Equal("ios", session.client);

        (string providerUserId, string? refreshToken, string? displayName, string? email) = await api.Connection
            .QuerySingleAsync<(string, string?, string?, string?)>(
                "SELECT provider_user_id, refresh_token, display_name, email FROM user_identity WHERE provider = 'apple'");
        Assert.Equal((Subject, "Harry Leach", "harry@example.test"), (providerUserId, displayName, email));
        Assert.False(string.IsNullOrEmpty(refreshToken));
        Assert.NotEqual("refresh-1", refreshToken);

        // The code was exchanged as the iOS app, which has no redirect URI.
        (string url, Dictionary<string, string> form) = Assert.Single(apple.Http.Requests);
        Assert.Equal(AppleAuthService.TokenEndpoint, url);
        Assert.Equal(FakeApple.BundleId, form["client_id"]);
        Assert.Equal("auth-code", form["code"]);
        Assert.False(form.ContainsKey("redirect_uri"));

        // Signing in again lands in the same account.
        EnqueueExchange(apple);
        using HttpResponseMessage again = await SignInAsync(api, IdToken(apple));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(1, await api.Connection.ExecuteScalarAsync<int>("SELECT count(*) FROM app_user"));
        Assert.Equal(2, await api.Connection.ExecuteScalarAsync<int>("SELECT count(*) FROM app_session"));

        // While the app isn't available to the account, no session.
        flag.OffForEveryone = true;
        EnqueueExchange(apple);
        using HttpResponseMessage unavailable = await SignInAsync(api, IdToken(apple));
        Assert.Equal(HttpStatusCode.Forbidden, unavailable.StatusCode);
        Assert.Equal("mobile_app_unavailable", await ErrorAsync(unavailable));
    }

    [PostgresFact]
    public async Task SignIn_RefusesTokensForTheWrongNonceAudienceOrAppleId()
    {
        FakeApple apple = new();
        await using DeviceApi api = await StartAsync(apple, new MobileAppFlag());

        using (HttpResponseMessage wrongNonce = await SignInAsync(api, IdToken(apple, nonce: "another-nonce")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, wrongNonce.StatusCode);
            Assert.Equal("invalid_apple_token", await ErrorAsync(wrongNonce));
        }

        // The raw nonce in the token isn't enough: Apple must have been given its hash.
        using (HttpResponseMessage rawNonce = await SignInAsync(api,
                   apple.Sign(new Dictionary<string, object> { ["nonce"] = Nonce }, audience: FakeApple.BundleId)))
        {
            Assert.Equal(HttpStatusCode.BadRequest, rawNonce.StatusCode);
        }

        // A token for the website's services id isn't the app's.
        using (HttpResponseMessage webAudience = await SignInAsync(api, IdToken(apple, audience: FakeApple.ServicesId)))
        {
            Assert.Equal(HttpStatusCode.BadRequest, webAudience.StatusCode);
        }

        Assert.Empty(apple.Http.Requests);

        // An authorisation code for someone else's Apple id.
        EnqueueExchange(apple, subject: "999999.other.0000");
        using (HttpResponseMessage otherSubject = await SignInAsync(api, IdToken(apple)))
        {
            Assert.Equal(HttpStatusCode.BadRequest, otherSubject.StatusCode);
        }

        // Apple refusing the code.
        apple.Http.Responses.Enqueue((HttpStatusCode.BadRequest, """{"error":"invalid_grant"}"""));
        using (HttpResponseMessage refused = await SignInAsync(api, IdToken(apple)))
        {
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        using (HttpResponseMessage missing = await api.SendAsync(HttpMethod.Post, "/api/app/sessions/apple",
                   json: new { identity_token = IdToken(apple), authorization_code = "auth-code", device_name = "iPhone" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
            Assert.Equal("invalid_request", await ErrorAsync(missing));
        }

        Assert.Equal(0, await api.Connection.ExecuteScalarAsync<int>("SELECT count(*) FROM app_user"));
    }

    [PostgresFact]
    public async Task Link_AttachesAppleToTheSignedInAccount_AndMailsTheOwner()
    {
        FakeApple apple = new();
        RecordingEmailSender mail = new();
        await using DeviceApi api = await StartAsync(apple, new MobileAppFlag(), mail);
        Guid user = await api.AddUserAsync();
        string token = (await SignInAppAsync(api, user)).token;

        Assert.Equal(HttpStatusCode.Unauthorized, (await api.SendAsync(HttpMethod.Post, "/api/app/links/apple",
            cookieUser: user, json: LinkBody(IdToken(apple)))).StatusCode);

        EnqueueExchange(apple);
        using HttpResponseMessage linked = await api.SendAsync(HttpMethod.Post, "/api/app/links/apple",
            deviceToken: token, json: LinkBody(IdToken(apple)));
        Assert.Equal(HttpStatusCode.OK, linked.StatusCode);
        Assert.Equal(new LinkJson("apple", "linked"), await linked.Content.ReadFromJsonAsync<LinkJson>());
        Assert.Equal(user, await api.Connection.QuerySingleAsync<Guid>(
            "SELECT user_id FROM user_identity WHERE provider = 'apple'"));
        Assert.Contains("Apple", Assert.Single(mail.Sent).Text);

        using HttpResponseMessage wrongNonce = await api.SendAsync(HttpMethod.Post, "/api/app/links/apple",
            deviceToken: token, json: LinkBody(IdToken(apple, nonce: "other")));
        Assert.Equal(HttpStatusCode.BadRequest, wrongNonce.StatusCode);
    }

    [PostgresFact]
    public async Task WithoutAppleConfigured_TheNativeEndpointsAreNotFound()
    {
        await using DeviceApi api = await AppSessionApi.StartAsync(new MobileAppFlag());
        Guid user = await api.AddUserAsync();
        string token = (await SignInAppAsync(api, user)).token;

        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Post, "/api/app/sessions/apple",
            json: new
            {
                identity_token = "x", authorization_code = "y", nonce = Nonce, device_name = "iPhone"
            })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Post, "/api/app/links/apple",
            deviceToken: token, json: LinkBody("x"))).StatusCode);
    }

    private static Task<DeviceApi> StartAsync(FakeApple apple, MobileAppFlag flag, RecordingEmailSender? mail = null) =>
        AppSessionApi.StartAsync(flag, mail, configure: services =>
        {
            services.AddSingleton(apple.Configuration);
            services.AddSingleton(apple.Service);
        });

    private static string IdToken(FakeApple apple, string nonce = Nonce, string audience = FakeApple.BundleId) =>
        apple.Sign(new Dictionary<string, object>
        {
            ["nonce"] = AppSessionCodes.AppleNonceClaim(nonce),
            ["email"] = "harry@example.test",
            ["email_verified"] = "true"
        }, audience: audience);

    private static void EnqueueExchange(FakeApple apple, string subject = Subject)
    {
        string idToken = apple.Sign(new Dictionary<string, object> { ["sub"] = subject }, audience: FakeApple.BundleId);
        apple.Http.Responses.Enqueue((HttpStatusCode.OK, JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["id_token"] = idToken,
            ["access_token"] = "access-1",
            ["refresh_token"] = "refresh-1",
            ["expires_in"] = 3600
        })));
    }

    private static Task<HttpResponseMessage> SignInAsync(DeviceApi api, string identityToken, string? fullName = null) =>
        api.SendAsync(HttpMethod.Post, "/api/app/sessions/apple", json: new
        {
            identity_token = identityToken,
            authorization_code = "auth-code",
            nonce = Nonce,
            full_name = fullName,
            device_name = "Harry's iPhone"
        });

    private static object LinkBody(string identityToken) => new
    {
        identity_token = identityToken,
        authorization_code = "auth-code",
        nonce = Nonce
    };
}
