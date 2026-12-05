using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Reelshelf.AppSessions;
using Reelshelf.Devices;
using Xunit;

namespace Reelshelf.Test.AppSessions;

/// <summary>The app sign-in's secrets and PKCE, the phone apps' version gate, and the association files.</summary>
public class AppSessionCodesTests
{
    [Fact]
    public void Pkce_AcceptsOnlyTheS256VerifierOfTheChallenge()
    {
        string verifier = AppSessionCodes.Base64Url(RandomNumberGenerator.GetBytes(32));
        string challenge = AppSessionCodes.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

        Assert.True(AppSessionCodes.IsValidChallenge(challenge));
        Assert.True(AppSessionCodes.VerifierMatches(verifier, challenge));
        Assert.False(AppSessionCodes.VerifierMatches(verifier + "x", challenge));
        // The plain method isn't accepted: a verifier never matches itself as a challenge.
        Assert.False(AppSessionCodes.VerifierMatches(verifier, verifier));
        Assert.False(AppSessionCodes.VerifierMatches(null, challenge));
        Assert.False(AppSessionCodes.VerifierMatches(new string('a', 42), challenge));
        Assert.False(AppSessionCodes.VerifierMatches(new string('a', 129), challenge));
        Assert.False(AppSessionCodes.VerifierMatches(verifier[..40] + "+/=", challenge));

        // RFC 7636's own example (appendix B).
        Assert.True(AppSessionCodes.VerifierMatches("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk",
            "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM"));

        Assert.False(AppSessionCodes.IsValidChallenge(null));
        Assert.False(AppSessionCodes.IsValidChallenge(new string('a', 42)));
        Assert.True(AppSessionCodes.IsValidChallenge(new string('a', 128)));
        Assert.False(AppSessionCodes.IsValidChallenge(new string('a', 129)));
        Assert.False(AppSessionCodes.IsValidChallenge(challenge[..42] + "="));
    }

    [Fact]
    public void Tokens_AndCodes_AreRandomPrefixedAndRecognised()
    {
        string token = AppSessionCodes.NewToken();
        Assert.StartsWith("rsa_", token);
        Assert.Equal(47, token.Length);
        Assert.NotEqual(token, AppSessionCodes.NewToken());
        Assert.True(AppSessionCodes.LooksLikeToken(token));
        Assert.False(AppSessionCodes.LooksLikeToken(DeviceCodes.NewToken()));
        Assert.False(AppSessionCodes.LooksLikeToken("rsa_"));
        Assert.False(DeviceCodes.LooksLikeToken(token));
        Assert.Equal(32, AppSessionCodes.Hash(token).Length);

        string code = AppSessionCodes.NewAuthCode();
        Assert.True(AppSessionCodes.LooksLikeAuthCode(code));
        Assert.False(AppSessionCodes.LooksLikeAuthCode("short"));
        Assert.False(AppSessionCodes.LooksLikeAuthCode(code + "!"));

        Assert.Equal("ios", AppClients.Normalize(" iOS "));
        Assert.Equal("android", AppClients.Normalize("android"));
        Assert.Null(AppClients.Normalize("uploader"));
        Assert.Null(AppClients.Normalize(null));
        Assert.Equal("login", AppAuthIntents.Normalize(null));
        Assert.Equal("link", AppAuthIntents.Normalize("LINK"));
        Assert.Null(AppAuthIntents.Normalize("other"));

        // Native Apple: the token carries the lowercase hex SHA-256 of the nonce the app sends.
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData("abc"u8.ToArray())), AppSessionCodes.AppleNonceClaim("abc"));
    }

    [Fact]
    public void PhoneNames_AreTrimmedAndCut_NeverRefusedForLength()
    {
        Assert.Equal("Harry's iPhone", AppSessionService.NormalizeDeviceName("  Harry's iPhone "));
        Assert.Null(AppSessionService.NormalizeDeviceName("   "));
        Assert.Null(AppSessionService.NormalizeDeviceName(null));
        Assert.Equal(64, AppSessionService.NormalizeDeviceName(new string('x', 100))!.Length);
    }

    [Fact]
    public void ClientVersionGate_ComparesEachAppAgainstItsOwnMinimum()
    {
        (string? Header, string Prefix, string Minimum, bool TooOld)[] cases =
        [
            ("ios/1.9.9", ClientVersionGate.IosPrefix, "2.0", true),
            ("ios/2.0 (45)", ClientVersionGate.IosPrefix, "2.0", false),
            ("iOS/2.1.0", ClientVersionGate.IosPrefix, "2.0", false),
            ("ios/nonsense", ClientVersionGate.IosPrefix, "1.0", true),
            ("android/0.9.0", ClientVersionGate.AndroidPrefix, "1.0", true),
            ("android/1.0.0-beta", ClientVersionGate.AndroidPrefix, "1.0", false),
            ("ios/0.1", ClientVersionGate.AndroidPrefix, "9.0", false),
            ("uploader/0.1", ClientVersionGate.IosPrefix, "9.0", false),
            ("uploader/1.1.9", ClientVersionGate.UploaderPrefix, "1.2.0", true),
            (null, ClientVersionGate.IosPrefix, "9.0", false)
        ];

        foreach ((string? header, string prefix, string minimum, bool tooOld) in cases)
        {
            Assert.True(tooOld == ClientVersionGate.IsTooOld(header, prefix, Version.Parse(minimum)),
                $"{header} against {prefix}{minimum}");
        }
    }

    [Fact]
    public async Task AppleAppSiteAssociation_CoversTheCallbackAndShareLinks_OnceConfigured()
    {
        Assert.IsType<NotFound>(WellKnownEndpoints.AppleAppSiteAssociation(Configuration([])).Result);
        Assert.IsType<NotFound>(WellKnownEndpoints.AppleAppSiteAssociation(
            Configuration(new() { ["AppleTeamId"] = "TEAM123456" })).Result);

        ContentHttpResult file = Assert.IsType<ContentHttpResult>(WellKnownEndpoints.AppleAppSiteAssociation(
            Configuration(new() { ["AppleTeamId"] = " TEAM123456 ", ["AppleBundleId"] = "app.reelshelf.ios" })).Result);
        (int status, string contentType, string body) = await ExecuteAsync(file);
        Assert.Equal(StatusCodes.Status200OK, status);
        Assert.StartsWith("application/json", contentType);

        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement details = document.RootElement.GetProperty("applinks").GetProperty("details")[0];
        Assert.Equal(["TEAM123456.app.reelshelf.ios"],
            details.GetProperty("appIDs").EnumerateArray().Select(id => id.GetString()));
        Assert.Equal(["/auth/app/callback*", "/share/*"],
            details.GetProperty("components").EnumerateArray().Select(component => component.GetProperty("/").GetString()));
        Assert.Equal("TEAM123456.app.reelshelf.ios",
            document.RootElement.GetProperty("webcredentials").GetProperty("apps")[0].GetString());
    }

    [Fact]
    public async Task AssetLinks_NameTheAndroidPackageAndItsCertificates_OnceConfigured()
    {
        Assert.IsType<NotFound>(WellKnownEndpoints.AssetLinks(Configuration([])).Result);
        Assert.IsType<NotFound>(WellKnownEndpoints.AssetLinks(
            Configuration(new() { ["AppLinks:AndroidPackageName"] = "app.reelshelf.android" })).Result);

        ContentHttpResult fromList = Assert.IsType<ContentHttpResult>(WellKnownEndpoints.AssetLinks(Configuration(new()
        {
            ["AppLinks:AndroidPackageName"] = "app.reelshelf.android",
            ["AppLinks:AndroidSha256CertFingerprints:0"] = "AA:BB",
            ["AppLinks:AndroidSha256CertFingerprints:1"] = "CC:DD"
        })).Result);
        (int status, string contentType, string body) = await ExecuteAsync(fromList);
        Assert.Equal(StatusCodes.Status200OK, status);
        Assert.StartsWith("application/json", contentType);
        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement statement = Assert.Single(document.RootElement.EnumerateArray());
        Assert.Equal("delegate_permission/common.handle_all_urls", statement.GetProperty("relation")[0].GetString());
        JsonElement target = statement.GetProperty("target");
        Assert.Equal("android_app", target.GetProperty("namespace").GetString());
        Assert.Equal("app.reelshelf.android", target.GetProperty("package_name").GetString());
        Assert.Equal(["AA:BB", "CC:DD"],
            target.GetProperty("sha256_cert_fingerprints").EnumerateArray().Select(value => value.GetString()));

        // One environment variable, separated by commas, works too.
        ContentHttpResult fromString = Assert.IsType<ContentHttpResult>(WellKnownEndpoints.AssetLinks(Configuration(new()
        {
            ["AppLinks:AndroidPackageName"] = "app.reelshelf.android",
            ["AppLinks:AndroidSha256CertFingerprints"] = "AA:BB, CC:DD,"
        })).Result);
        Assert.Contains("\"CC:DD\"", fromString.ResponseContent);
    }

    private static IConfiguration Configuration(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static async Task<(int Status, string ContentType, string Body)> ExecuteAsync(IResult result)
    {
        DefaultHttpContext context = new()
        {
            RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider()
        };
        using MemoryStream body = new();
        context.Response.Body = body;
        await result.ExecuteAsync(context);
        return (context.Response.StatusCode, context.Response.ContentType ?? "",
            Encoding.UTF8.GetString(body.ToArray()));
    }
}
