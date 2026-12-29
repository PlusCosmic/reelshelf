using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Reelshelf.Auth;
using Reelshelf.Billing;
using Reelshelf.Exceptions;
using Reelshelf.FeatureFlags;
using Reelshelf.LandingShelf;
using Reelshelf.Test.Auth.Apple;
using Xunit;

namespace Reelshelf.Test.FeatureFlags;

/// <summary>The preview cookie, what it does to flag checks, and the answers it changes.</summary>
public class FeatureFlagPreviewTests
{
    private static readonly EphemeralDataProtectionProvider Protection = new();

    private static readonly AuthenticatedUser User = new(Guid.NewGuid(), "ada", null, null, null, true,
        UserRole.Editor, AccountTier.Free, []);

    private readonly FakeTime _time = new(DateTimeOffset.UtcNow);

    [Fact]
    public void SetPreview_WritesALockedDownCookie_ThatReadsBack()
    {
        (FlagPreviewResponse answer, HttpContext http) = Set(
            new() { [FeatureFlagKeys.LandingRefresh] = true, [FeatureFlagKeys.AppleSignIn] = false }, "  laptop ");

        Assert.True(answer.Active);
        Assert.Equal("laptop", answer.Device);
        Assert.Equal(_time.GetUtcNow() + FeatureFlagPreviewCookie.Lifetime, answer.ExpiresAt);
        Assert.Equal("private, no-store", http.Response.Headers.CacheControl);

        string setCookie = http.Response.Headers.SetCookie.Single()!;
        Assert.StartsWith("rs_flag_preview=", setCookie);
        foreach (string attribute in new[] { "path=/", "secure", "samesite=lax", "httponly", "expires=" })
        {
            Assert.Contains(attribute, setCookie);
        }

        // The payload is encrypted, not just encoded.
        Assert.DoesNotContain("laptop", setCookie);

        FlagPreviewResponse read = Get(CookieIn(http));
        Assert.True(read.Active);
        Assert.Equal(answer.Overrides, read.Overrides);
        Assert.Equal("laptop", read.Device);
    }

    [Fact]
    public void SetPreview_RefusesUnknownFlagsAndLongDeviceNames_WithoutWritingACookie()
    {
        DefaultHttpContext http = new();
        Assert.Throws<BadRequestException>(() => Set(new() { ["not-a-flag"] = true }, null, http));
        Assert.Throws<BadRequestException>(() =>
            Set([], new string('a', FeatureFlagPreviewEndpoints.MaxDeviceLength + 1), http));
        Assert.False(http.Response.Headers.ContainsKey("Set-Cookie"));
    }

    [Fact]
    public void SetPreview_KeepsTheDeviceIdWhenChanged_AndEndsThePreviewWhenNothingIsLeft()
    {
        string first = CookieIn(Set([], "laptop").Http);
        string second = CookieIn(Set(new() { [FeatureFlagKeys.ClipSearch] = true }, "desk", Request(first)).Http);
        Assert.Equal(Preview(first).Current!.DeviceId, Preview(second).Current!.DeviceId);

        (FlagPreviewResponse answer, HttpContext http) = Set([], " ", Request(second));
        Assert.False(answer.Active);
        Assert.Contains("expires=Thu, 01 Jan 1970", http.Response.Headers.SetCookie.Single());
    }

    [Fact]
    public void Preview_IsInactiveWhenAbsentTamperedForgedOrExpired()
    {
        string cookie = CookieIn(Set(new() { [FeatureFlagKeys.LandingRefresh] = true }, null).Http);
        Assert.True(Get(cookie).Active);

        FlagPreviewResponse absent = Get(null);
        Assert.False(absent.Active);
        Assert.Empty(absent.Overrides);
        Assert.Null(absent.ExpiresAt);

        char middle = cookie[cookie.Length / 2];
        string tampered = cookie[..(cookie.Length / 2)] + (middle == 'A' ? 'B' : 'A') + cookie[(cookie.Length / 2 + 1)..];
        Assert.False(Get(tampered).Active);
        Assert.False(Get($"{FeatureFlagPreviewCookie.Name}=nonsense").Active);

        // Another purpose's payload isn't a preview, though the same keys protect it.
        string otherPurpose = Protection.CreateProtector("something else").ToTimeLimitedDataProtector()
            .Protect("""{"DeviceId":"00000000-0000-0000-0000-000000000001","Overrides":{}}""", TimeSpan.FromDays(1));
        Assert.False(Get($"{FeatureFlagPreviewCookie.Name}={otherPurpose}").Active);

        _time.Now += FeatureFlagPreviewCookie.Lifetime;
        Assert.False(Get(cookie).Active);
    }

    [Fact]
    public void Preview_DropsFlagsThisBuildNoLongerHas()
    {
        string value = Protection.CreateProtector("Reelshelf.FeatureFlags.Preview.v1").ToTimeLimitedDataProtector()
            .Protect("""
                {"DeviceId":"00000000-0000-0000-0000-000000000001","Overrides":{"retired":true,"clip-search":false}}
                """, _time.GetUtcNow().AddDays(1));

        FlagPreviewResponse answer = Get($"{FeatureFlagPreviewCookie.Name}={value}");

        Assert.True(answer.Active);
        Assert.Equal(new Dictionary<string, bool> { [FeatureFlagKeys.ClipSearch] = false }, answer.Overrides);
    }

    [Fact]
    public async Task Flags_GoByConfigurationThenPreviewThenEvaluator()
    {
        string cookie = CookieIn(Set(new()
        {
            [FeatureFlagKeys.PaidPlans] = true,
            [FeatureFlagKeys.LandingRefresh] = true,
            [FeatureFlagKeys.ClipSearch] = false
        }, null).Http);
        FeatureFlagServiceTests.FakeEvaluator evaluator = new()
        {
            Enabled = [FeatureFlagKeys.ClipSearch, FeatureFlagKeys.MobileApp]
        };
        FeatureFlagService flags = FeatureFlagServiceTests.Service(evaluator,
            new() { [FeatureFlagKeys.PaidPlans] = false }, preview: Preview(cookie));

        // Signed in: configuration keeps paid plans off, the preview turns clip search off and the landing page on,
        // and the evaluator answers for the rest.
        Assert.Equal([FeatureFlagKeys.MobileApp, FeatureFlagKeys.LandingRefresh], await flags.GetEnabledAsync(User));
        Assert.DoesNotContain(FeatureFlagKeys.ClipSearch, evaluator.Calls.Single().Keys);
        // The account is still who it is.
        Assert.Equal(User.Id.ToString(), evaluator.Calls.Single().Subject.DistinctId);

        // Signed out the same applies.
        Assert.False(await flags.IsEnabledForAnonymousAsync(FeatureFlagKeys.PaidPlans));
        Assert.True(await flags.IsEnabledForAnonymousAsync(FeatureFlagKeys.LandingRefresh));
        Assert.False(await flags.IsEnabledForAnonymousAsync(FeatureFlagKeys.ClipSearch));
        Assert.Single(evaluator.Calls);
    }

    [Fact]
    public async Task AnonymousChecks_CarryThePreviewDevice_OnlyWithAPreview()
    {
        FeatureFlagServiceTests.FakeEvaluator evaluator = new();
        FeatureFlagPreview named = Preview(CookieIn(Set([], "laptop").Http));
        await FeatureFlagServiceTests.Service(evaluator, preview: named)
            .IsEnabledForAnonymousAsync(FeatureFlagKeys.AppleSignIn);
        FeatureFlagPreview unnamed = Preview(
            CookieIn(Set(new() { [FeatureFlagKeys.ClipSearch] = true }, null).Http));
        await FeatureFlagServiceTests.Service(evaluator, preview: unnamed)
            .IsEnabledForAnonymousAsync(FeatureFlagKeys.AppleSignIn);
        await FeatureFlagServiceTests.Service(evaluator, preview: Preview(null))
            .IsEnabledForAnonymousAsync(FeatureFlagKeys.AppleSignIn);

        List<FeatureFlagSubject> subjects = evaluator.Calls.Select(call => call.Subject).ToList();
        Assert.All(subjects, subject => Assert.True(subject.IsAnonymous));
        Assert.Equal($"preview:{named.Current!.DeviceId}", subjects[0].DistinctId);
        Assert.Equal(new Dictionary<string, object?> { ["preview_device"] = "laptop" }, subjects[0].PersonProperties());
        Assert.Equal($"preview:{unnamed.Current!.DeviceId}", subjects[1].DistinctId);
        Assert.Empty(subjects[1].PersonProperties());
        Assert.Equal("anonymous", subjects[2].DistinctId);
        Assert.Empty(subjects[2].PersonProperties());
    }

    [Fact]
    public async Task OutsideARequest_ThereIsNoPreview()
    {
        FeatureFlagPreview preview = new(new HttpContextAccessor { HttpContext = null }, Cookie());
        FeatureFlagServiceTests.FakeEvaluator evaluator = new() { Enabled = [FeatureFlagKeys.ClipSearch] };
        FeatureFlagService flags = FeatureFlagServiceTests.Service(evaluator, preview: preview);

        Assert.Null(preview.Current);
        Assert.True(await flags.IsEnabledAsync(FeatureFlagKeys.ClipSearch, Guid.NewGuid()));
        Assert.False(await flags.IsEnabledForAnonymousAsync(FeatureFlagKeys.LandingRefresh));
        Assert.Equal("anonymous", evaluator.Calls[^1].Subject.DistinctId);
    }

    [Fact]
    public void ClearPreview_ExpiresTheCookie()
    {
        DefaultHttpContext http = new();

        FeatureFlagPreviewEndpoints.ClearPreview(http);

        string setCookie = http.Response.Headers.SetCookie.Single()!;
        Assert.StartsWith("rs_flag_preview=;", setCookie);
        Assert.Contains("expires=Thu, 01 Jan 1970", setCookie);
        Assert.Contains("path=/", setCookie);
        Assert.Equal("private, no-store", http.Response.Headers.CacheControl);
    }

    [Fact]
    public async Task LandingShelf_FollowsThePreview_AndIsNeverCachedWithTheCookie()
    {
        LandingShelfCache cache = new();
        cache.Set(new LandingShelfResponse(
            [new LandingShelfGame(1, "Minecraft", "minecraft", "https://x", "#5a9148", null, [])], _time.GetUtcNow()));

        async Task<(bool Refreshed, IHeaderDictionary Headers)> Ask(string? cookie)
        {
            HttpContext http = Request(cookie);
            FeatureFlagService flags = FeatureFlagServiceTests.Service(new FeatureFlagServiceTests.FakeEvaluator(),
                preview: Preview(cookie));
            LandingShelfResponse shelf =
                (await LandingShelfEndpoints.GetLandingShelf(cache, flags, http, CancellationToken.None)).Value!;
            return (shelf.RefreshedPage, http.Response.Headers);
        }

        (bool visitor, IHeaderDictionary visitorHeaders) = await Ask(null);
        Assert.False(visitor);
        Assert.Equal("public, max-age=30", visitorHeaders.CacheControl);
        Assert.Equal("Cookie", visitorHeaders.Vary);

        (bool previewing, IHeaderDictionary previewHeaders) =
            await Ask(CookieIn(Set(new() { [FeatureFlagKeys.LandingRefresh] = true }, null).Http));
        Assert.True(previewing);
        Assert.Equal("private, no-store", previewHeaders.CacheControl);
        Assert.Equal("Cookie", previewHeaders.Vary);

        // Even one that can't be read.
        (bool broken, IHeaderDictionary brokenHeaders) = await Ask($"{FeatureFlagPreviewCookie.Name}=nonsense");
        Assert.False(broken);
        Assert.Equal("private, no-store", brokenHeaders.CacheControl);
    }

    private FeatureFlagPreviewCookie Cookie() => new(Protection, _time);

    private FeatureFlagPreview Preview(string? cookie) => PreviewIn(Request(cookie));

    private FeatureFlagPreview PreviewIn(HttpContext http) => new(new FixedAccessor(http), Cookie());

    private FlagPreviewResponse Get(string? cookie)
    {
        HttpContext http = Request(cookie);
        FlagPreviewResponse answer = FeatureFlagPreviewEndpoints.GetPreview(PreviewIn(http), http).Value!;
        Assert.Equal("private, no-store", http.Response.Headers.CacheControl);
        return answer;
    }

    private (FlagPreviewResponse Answer, HttpContext Http) Set(Dictionary<string, bool> overrides, string? device,
        HttpContext? http = null)
    {
        http ??= new DefaultHttpContext();
        FlagPreviewResponse answer = FeatureFlagPreviewEndpoints.SetPreview(
            new SetFlagPreviewRequest(overrides, device), PreviewIn(http), Cookie(), http).Value!;
        return (answer, http);
    }

    private static HttpContext Request(string? cookie)
    {
        DefaultHttpContext http = new();
        if (cookie is not null)
        {
            http.Request.Headers.Cookie = cookie;
        }

        return http;
    }

    private static string CookieIn(HttpContext http) => http.Response.Headers.SetCookie.Single()!.Split(';')[0];

    /// <summary>Several requests at once, which <see cref="HttpContextAccessor"/>'s ambient one can't hold.</summary>
    private sealed class FixedAccessor(HttpContext http) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; } = http;
    }
}
