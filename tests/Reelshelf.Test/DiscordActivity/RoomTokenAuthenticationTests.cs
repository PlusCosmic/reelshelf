using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Reelshelf.Discord.DiscordActivity;
using Xunit;

namespace Reelshelf.Test.DiscordActivity;

/// <summary>
/// Where the Activity scheme looks for a room token: the bearer header anywhere, and the <c>access_token</c>
/// query parameter only on the watch room hub, where SignalR's WebSocket transport cannot send headers.
/// </summary>
public class RoomTokenAuthenticationTests
{
    private static readonly RoomParticipant Alice = new("111", "i-1", "Alice", null);
    private readonly Clock _clock = new();
    private readonly RoomTokens _tokens;

    public RoomTokenAuthenticationTests()
    {
        _tokens = new RoomTokens(new EphemeralDataProtectionProvider(), _clock);
    }

    [Fact]
    public async Task ValidToken_AuthenticatesViaHeaderAnywhereAndQueryOnlyOnHub_WithoutNameIdentifier()
    {
        string token = _tokens.Issue(Alice).Token;

        AuthenticateResult header = await Authenticate("/api/activity/clips", header: token);
        Assert.True(header.Succeeded);
        Assert.Equal(Alice, RoomTokenAuthentication.ReadParticipant(header.Principal!));
        // The rest of the API reads NameIdentifier as an account id; an Activity principal must not carry one.
        Assert.Null(header.Principal!.FindFirst(ClaimTypes.NameIdentifier));

        AuthenticateResult hub = await Authenticate("/api/activity/hub", query: token);
        Assert.True(hub.Succeeded);
        Assert.Equal(Alice, RoomTokenAuthentication.ReadParticipant(hub.Principal!));
        Assert.Null(hub.Principal!.FindFirst(ClaimTypes.NameIdentifier));

        AuthenticateResult elsewhere = await Authenticate("/api/activity/clips", query: token);
        Assert.True(elsewhere.None);
    }

    [Fact]
    public async Task BadOrExpiredToken_Fails()
    {
        AuthenticateResult bad = await Authenticate("/api/activity/hub", query: "junk");
        Assert.False(bad.Succeeded);
        Assert.False(bad.None);

        string token = _tokens.Issue(Alice).Token;
        _clock.Advance(RoomTokens.Lifetime);
        AuthenticateResult expired = await Authenticate("/api/activity/clips", header: token);
        Assert.False(expired.Succeeded);
        Assert.False(expired.None);
    }

    private async Task<AuthenticateResult> Authenticate(string path, string? header = null, string? query = null)
    {
        DefaultHttpContext context = new();
        context.Request.Path = path;
        if (header is not null)
        {
            context.Request.Headers.Authorization = $"Bearer {header}";
        }

        if (query is not null)
        {
            context.Request.QueryString = QueryString.Create("access_token", query);
        }

        RoomTokenAuthentication handler = new(
            new StaticOptionsMonitor(),
            NullLoggerFactory.Instance,
            UrlEncoder.Default,
            _tokens);
        await handler.InitializeAsync(
            new AuthenticationScheme(RoomTokenAuthentication.Scheme, null, typeof(RoomTokenAuthentication)),
            context);
        return await handler.AuthenticateAsync();
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class StaticOptionsMonitor : IOptionsMonitor<AuthenticationSchemeOptions>
    {
        public AuthenticationSchemeOptions CurrentValue { get; } = new();
        public AuthenticationSchemeOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<AuthenticationSchemeOptions, string?> listener) => null;
    }
}
