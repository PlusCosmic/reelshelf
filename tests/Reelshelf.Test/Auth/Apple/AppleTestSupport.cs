using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Reelshelf.Auth.Apple;

namespace Reelshelf.Test.Auth.Apple;

/// <summary>
/// Stands in for Apple: a team key for client secrets, an RSA key Apple "signs" ID tokens and notifications with,
/// and a fake HTTP endpoint for Apple's token and revoke calls.
/// </summary>
internal sealed class FakeApple
{
    public const string ServicesId = "app.reelshelf.web";
    public const string BundleId = "app.reelshelf.ios";
    public const string TeamId = "TEAM123456";
    public const string KeyId = "KEY1234567";
    public const string AppleKeyId = "apple-key-1";

    public FakeApple(DateTimeOffset? now = null)
    {
        TeamKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Configuration = new AppleConfiguration(ServicesId, BundleId, TeamId, KeyId, TeamKey.ExportPkcs8PrivateKeyPem());
        SigningKey = new RsaSecurityKey(RSA.Create(2048)) { KeyId = AppleKeyId };
        Keys = new FakeSigningKeys([SigningKey]);
        Time = new FakeTime(now ?? DateTimeOffset.UtcNow);
        Http = new FakeHttp();
        Service = new AppleAuthService(Configuration, Keys, Http, Time, NullLogger<AppleAuthService>.Instance);
    }

    public ECDsa TeamKey { get; }
    public AppleConfiguration Configuration { get; }
    public RsaSecurityKey SigningKey { get; }
    public FakeSigningKeys Keys { get; }
    public FakeTime Time { get; }
    public FakeHttp Http { get; }
    public AppleAuthService Service { get; }

    /// <summary>A token as Apple would sign it, with <paramref name="claims"/> added to (or replacing) the defaults.</summary>
    public string Sign(
        IDictionary<string, object>? claims = null,
        string audience = ServicesId,
        string issuer = AppleAuthService.Issuer,
        TimeSpan? lifetime = null,
        SecurityKey? key = null,
        bool expires = true)
    {
        DateTime now = Time.GetUtcNow().UtcDateTime;
        Dictionary<string, object> payload = new()
        {
            ["sub"] = "001234.abcdef.0987"
        };
        foreach ((string name, object value) in claims ?? new Dictionary<string, object>())
        {
            payload[name] = value;
        }

        SecurityTokenDescriptor descriptor = new()
        {
            Issuer = issuer,
            Audience = audience,
            IssuedAt = now.AddMinutes(-1),
            NotBefore = now.AddMinutes(-1),
            Claims = payload,
            SigningCredentials = new SigningCredentials(key ?? SigningKey, SecurityAlgorithms.RsaSha256)
        };
        if (expires)
        {
            descriptor.Expires = now.Add(lifetime ?? TimeSpan.FromMinutes(10));
        }

        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = expires }.CreateToken(descriptor);
    }
}

internal sealed class FakeSigningKeys(List<SecurityKey> keys) : IAppleSigningKeys
{
    public List<SecurityKey> Keys { get; } = keys;

    /// <summary>Keys a refresh adds, as when Apple rotates its keys.</summary>
    public List<SecurityKey> RotatedIn { get; } = [];

    public int Refreshes { get; private set; }

    public Task<IReadOnlyCollection<SecurityKey>> GetAsync(bool refresh, CancellationToken cancellationToken)
    {
        if (refresh)
        {
            Refreshes++;
            Keys.AddRange(RotatedIn);
            RotatedIn.Clear();
        }

        return Task.FromResult<IReadOnlyCollection<SecurityKey>>(Keys.ToList());
    }
}

internal sealed class FakeTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Records each request with its form and answers from a queue of responses (200 "{}" when it runs out).</summary>
internal sealed class FakeHttp : HttpMessageHandler, IHttpClientFactory
{
    public List<(string Url, Dictionary<string, string> Form)> Requests { get; } = [];
    public Queue<(HttpStatusCode Status, string Body)> Responses { get; } = new();

    public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        Dictionary<string, string> form = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(body)
            .ToDictionary(pair => pair.Key, pair => pair.Value.ToString());
        Requests.Add((request.RequestUri!.ToString(), form));

        (HttpStatusCode status, string responseBody) = Responses.Count > 0 ? Responses.Dequeue() : (HttpStatusCode.OK, "{}");
        return new HttpResponseMessage(status) { Content = new StringContent(responseBody) };
    }
}
