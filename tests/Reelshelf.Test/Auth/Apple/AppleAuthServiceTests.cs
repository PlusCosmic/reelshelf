using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Reelshelf.Auth.Apple;
using Xunit;

namespace Reelshelf.Test.Auth.Apple;

public class AppleAuthServiceTests
{
    [Theory]
    [InlineData(FakeApple.ServicesId)]
    [InlineData(FakeApple.BundleId)]
    public async Task CreateClientSecret_IsAnEs256JwtFromTheTeamForEitherClientId(string clientId)
    {
        FakeApple apple = new();

        string secret = apple.Service.CreateClientSecret(clientId);

        JsonWebToken token = new(secret);
        Assert.Equal(("ES256", FakeApple.KeyId), (token.Alg, token.Kid));
        Assert.Equal((FakeApple.TeamId, clientId), (token.Issuer, token.Subject));
        Assert.Equal([AppleAuthService.Issuer], token.Audiences);
        Assert.True(token.ValidTo > token.IssuedAt && token.ValidTo - token.IssuedAt <= TimeSpan.FromDays(180));

        // Signed with the team's .p8 key.
        TokenValidationResult result = await new JsonWebTokenHandler().ValidateTokenAsync(secret, new TokenValidationParameters
        {
            ValidIssuer = FakeApple.TeamId,
            ValidAudience = AppleAuthService.Issuer,
            IssuerSigningKey = new ECDsaSecurityKey(ECDsa.Create(apple.TeamKey.ExportParameters(false)))
        });
        Assert.True(result.IsValid, result.Exception?.Message);
    }

    [Fact]
    public void CreateClientSecret_RefusesOtherClientIds_AndADisabledConfiguration()
    {
        FakeApple apple = new();
        Assert.Throws<ArgumentException>(() => apple.Service.CreateClientSecret("com.example.other"));

        AppleAuthService disabled = new(AppleConfiguration.Disabled, apple.Keys, apple.Http, apple.Time,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AppleAuthService>.Instance);
        Assert.False(disabled.IsEnabled);
        Assert.Throws<InvalidOperationException>(() => disabled.CreateClientSecret(FakeApple.ServicesId));
    }

    [Theory]
    [InlineData(FakeApple.ServicesId)]
    [InlineData(FakeApple.BundleId)]
    public async Task ValidateIdToken_AcceptsEitherAudience_AndReadsAppleClaims(string audience)
    {
        FakeApple apple = new();
        string idToken = apple.Sign(new Dictionary<string, object>
        {
            ["email"] = "abc@privaterelay.appleid.com",
            ["email_verified"] = "true",
            ["is_private_email"] = true,
            ["nonce"] = "nonce-1"
        }, audience);

        AppleIdToken token = await apple.Service.ValidateIdTokenAsync(idToken, nonce: "nonce-1");

        Assert.Equal(new AppleIdToken("001234.abcdef.0987", "abc@privaterelay.appleid.com", true, true, audience), token);
    }

    [Fact]
    public async Task ValidateIdToken_RejectsForeignAudienceIssuerKeyNonceOrExpiry()
    {
        FakeApple apple = new();

        await Assert.ThrowsAsync<AppleAuthException>(() =>
            apple.Service.ValidateIdTokenAsync(apple.Sign(audience: "com.example.other")));
        await Assert.ThrowsAsync<AppleAuthException>(() =>
            apple.Service.ValidateIdTokenAsync(apple.Sign(issuer: "https://evil.example")));
        await Assert.ThrowsAsync<AppleAuthException>(() =>
            apple.Service.ValidateIdTokenAsync(apple.Sign(key: new RsaSecurityKey(RSA.Create(2048)) { KeyId = FakeApple.AppleKeyId })));
        await Assert.ThrowsAsync<AppleAuthException>(() =>
            apple.Service.ValidateIdTokenAsync(apple.Sign(new Dictionary<string, object> { ["nonce"] = "a" }), nonce: "b"));
        await Assert.ThrowsAsync<AppleAuthException>(() =>
            apple.Service.ValidateIdTokenAsync(apple.Sign(), nonce: "missing"));
        // Restricting the audience to the web's client refuses one issued to the app.
        await Assert.ThrowsAsync<AppleAuthException>(() =>
            apple.Service.ValidateIdTokenAsync(apple.Sign(audience: FakeApple.BundleId), audience: FakeApple.ServicesId));
        // An ID token must expire, and not have.
        await Assert.ThrowsAsync<AppleAuthException>(() =>
            apple.Service.ValidateIdTokenAsync(apple.Sign(expires: false)));
        string expiring = apple.Sign(lifetime: TimeSpan.FromMinutes(5));
        apple.Time.Now = apple.Time.Now.AddMinutes(10);
        await Assert.ThrowsAsync<AppleAuthException>(() => apple.Service.ValidateIdTokenAsync(expiring));
    }

    [Fact]
    public async Task ValidateIdToken_RefreshesKeysOnceWhenAppleRotatedThem()
    {
        FakeApple apple = new();
        RsaSecurityKey rotated = new(RSA.Create(2048)) { KeyId = "apple-key-2" };
        apple.Keys.RotatedIn.Add(rotated);

        AppleIdToken token = await apple.Service.ValidateIdTokenAsync(apple.Sign(key: rotated));

        Assert.Equal("001234.abcdef.0987", token.Subject);
        Assert.Equal(1, apple.Keys.Refreshes);
    }

    [Fact]
    public async Task ExchangeCode_PostsTheCodeWithAClientSecret_AndReadsTheTokens()
    {
        FakeApple apple = new();
        apple.Http.Responses.Enqueue((HttpStatusCode.OK,
            """{"access_token":"at","token_type":"Bearer","expires_in":3600,"refresh_token":"rt","id_token":"idt"}"""));

        AppleTokenResponse tokens = await apple.Service.ExchangeCodeAsync("code-1", FakeApple.ServicesId,
            "https://reelshelf.example/auth/apple/callback", CancellationToken.None);

        Assert.Equal(("idt", "at", "rt"), (tokens.IdToken, tokens.AccessToken, tokens.RefreshToken));
        Assert.Equal(apple.Time.Now.AddHours(1), tokens.ExpiresAt);
        (string url, Dictionary<string, string> form) = Assert.Single(apple.Http.Requests);
        Assert.Equal(AppleAuthService.TokenEndpoint, url);
        Assert.Equal(("code-1", FakeApple.ServicesId, "authorization_code", "https://reelshelf.example/auth/apple/callback"),
            (form["code"], form["client_id"], form["grant_type"], form["redirect_uri"]));
        Assert.Equal(FakeApple.ServicesId, new JsonWebToken(form["client_secret"]).Subject);

        apple.Http.Responses.Enqueue((HttpStatusCode.BadRequest, """{"error":"invalid_grant"}"""));
        AppleAuthException refused = await Assert.ThrowsAsync<AppleAuthException>(() =>
            apple.Service.ExchangeCodeAsync("used", FakeApple.ServicesId, null, CancellationToken.None));
        Assert.Contains("invalid_grant", refused.Message);
    }

    [Fact]
    public async Task RevokeRefreshToken_TriesTheAppClientWhenTheWebClientIsRefused()
    {
        FakeApple apple = new();

        Assert.True((await apple.Service.RevokeRefreshTokenAsync("rt-web", CancellationToken.None)).Succeeded);
        (string url, Dictionary<string, string> form) = Assert.Single(apple.Http.Requests);
        Assert.Equal(AppleAuthService.RevokeEndpoint, url);
        Assert.Equal(("rt-web", "refresh_token", FakeApple.ServicesId), (form["token"], form["token_type_hint"], form["client_id"]));

        apple.Http.Requests.Clear();
        apple.Http.Responses.Enqueue((HttpStatusCode.BadRequest, """{"error":"invalid_client"}"""));
        Assert.True((await apple.Service.RevokeRefreshTokenAsync("rt-ios", CancellationToken.None)).Succeeded);
        Assert.Equal([FakeApple.ServicesId, FakeApple.BundleId], apple.Http.Requests.Select(r => r.Form["client_id"]));

        apple.Http.Requests.Clear();
        apple.Http.Responses.Enqueue((HttpStatusCode.BadRequest, """{"error":"invalid_grant"}"""));
        apple.Http.Responses.Enqueue((HttpStatusCode.BadRequest, """{"error":"invalid_grant"}"""));
        AppleRevokeResult failed = await apple.Service.RevokeRefreshTokenAsync("rt-gone", CancellationToken.None);
        Assert.Equal((false, "400 invalid_grant"), (failed.Succeeded, failed.Error));

        // A server error isn't a client mismatch: retried later, not with the other client.
        apple.Http.Requests.Clear();
        apple.Http.Responses.Enqueue((HttpStatusCode.ServiceUnavailable, ""));
        Assert.False((await apple.Service.RevokeRefreshTokenAsync("rt", CancellationToken.None)).Succeeded);
        Assert.Single(apple.Http.Requests);
    }

    [Fact]
    public async Task ValidateNotification_ReadsTheEventsStringOrObject_FromAppleSignedPayloadsForEitherClient()
    {
        FakeApple apple = new();
        string payload = apple.Sign(new Dictionary<string, object>
        {
            ["jti"] = "n1",
            ["events"] = """{"type":"email-disabled","sub":"001234.abcdef.0987","email":"abc@privaterelay.appleid.com","is_private_email":"true","event_time":1700000000000}"""
        }, expires: false);

        AppleNotificationEvent notification = await apple.Service.ValidateNotificationAsync(payload, CancellationToken.None);
        Assert.Equal(new AppleNotificationEvent("email-disabled", "001234.abcdef.0987", "abc@privaterelay.appleid.com", true),
            notification);

        string fromApp = apple.Sign(new Dictionary<string, object>
        {
            ["events"] = new Dictionary<string, object> { ["type"] = "consent-revoked", ["sub"] = "s2" }
        }, audience: FakeApple.BundleId, expires: false);
        Assert.Equal(new AppleNotificationEvent("consent-revoked", "s2", null, false),
            await apple.Service.ValidateNotificationAsync(fromApp, CancellationToken.None));

        await Assert.ThrowsAsync<AppleAuthException>(() => apple.Service.ValidateNotificationAsync(
            apple.Sign(new Dictionary<string, object> { ["events"] = """{"type":"consent-revoked","sub":"s"}""" },
                key: new RsaSecurityKey(RSA.Create(2048)) { KeyId = FakeApple.AppleKeyId }, expires: false),
            CancellationToken.None));
        await Assert.ThrowsAsync<AppleAuthException>(() =>
            apple.Service.ValidateNotificationAsync(apple.Sign(expires: false), CancellationToken.None));
        await Assert.ThrowsAsync<AppleAuthException>(() =>
            apple.Service.ValidateNotificationAsync("not-a-jwt", CancellationToken.None));
    }

    [Fact]
    public void Configuration_AllBlankIsDisabled_PartialOrInvalidFailsOutsideOpenApi()
    {
        string pem = ECDsa.Create(ECCurve.NamedCurves.nistP256).ExportPkcs8PrivateKeyPem();
        Dictionary<string, string?> complete = new()
        {
            [AppleConfiguration.ServicesIdKey] = FakeApple.ServicesId,
            [AppleConfiguration.BundleIdKey] = FakeApple.BundleId,
            [AppleConfiguration.TeamIdKey] = FakeApple.TeamId,
            [AppleConfiguration.KeyIdKey] = FakeApple.KeyId,
            // As pasted into a single-line secret.
            [AppleConfiguration.PrivateKeyKey] = pem.Replace("\n", "\\n")
        };

        Assert.False(Read(new Dictionary<string, string?> { [AppleConfiguration.ServicesIdKey] = " " }, "Production").IsEnabled);

        AppleConfiguration enabled = Read(complete, "Production");
        Assert.True(enabled.IsEnabled);
        Assert.Equal([FakeApple.ServicesId, FakeApple.BundleId], enabled.ClientIds);
        using (ECDsa _ = enabled.CreateSigningKey())
        {
        }

        Dictionary<string, string?> partial = new(complete) { [AppleConfiguration.KeyIdKey] = "" };
        InvalidOperationException missing = Assert.Throws<InvalidOperationException>(() => Read(partial, "Production"));
        Assert.Contains($"Missing or empty: {AppleConfiguration.KeyIdKey}.", missing.Message);

        Dictionary<string, string?> badKey = new(complete) { [AppleConfiguration.PrivateKeyKey] = "-----BEGIN PRIVATE KEY-----\nnope\n-----END PRIVATE KEY-----" };
        Assert.Throws<InvalidOperationException>(() => Read(badKey, "Production"));

        // Document generation never needs Apple's secrets.
        Assert.False(Read(partial, "OpenApi").IsEnabled);
        Assert.False(Read(badKey, "OpenApi").IsEnabled);
    }

    private static AppleConfiguration Read(Dictionary<string, string?> values, string environment)
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        return AppleConfiguration.Read(configuration, new Environment(environment));
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Reelshelf";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
