using System.Net;
using System.Text.Json;
using Dapper;
using Reelshelf.FeatureFlags;
using Reelshelf.Test.Devices;
using Xunit;

namespace Reelshelf.Test.FeatureFlags;

/// <summary>The preview endpoints through the whole app: who may set one, and that it outlasts the session.</summary>
public class FeatureFlagPreviewApiTests
{
    private static readonly object LandingOn = new
    {
        overrides = new Dictionary<string, bool> { [FeatureFlagKeys.LandingRefresh] = true },
        device = "laptop"
    };

    [PostgresFact]
    public async Task OnlyAnAdminsSiteSession_CanSetAPreview()
    {
        await using DeviceApi api = await DeviceApi.StartAsync();
        Guid admin = await AddAdminAsync(api);
        Guid editor = await api.AddUserAsync();

        using HttpResponseMessage anonymous = await PutAsync(api, LandingOn);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using HttpResponseMessage member = await PutAsync(api, LandingOn, editor);
        Assert.Equal(HttpStatusCode.Forbidden, member.StatusCode);
        string deviceToken = await api.SignInDeviceAsync(admin);
        using HttpResponseMessage device = await api.SendAsync(HttpMethod.Put, "/api/admin/flag-preview",
            deviceToken: deviceToken, json: LandingOn);
        Assert.Equal(HttpStatusCode.Unauthorized, device.StatusCode);
        using HttpResponseMessage unknown = await PutAsync(api,
            new { overrides = new Dictionary<string, bool> { ["not-a-flag"] = true } }, admin);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.All([anonymous, member, device, unknown], response => Assert.Null(PreviewCookie(response)));

        using HttpResponseMessage set = await PutAsync(api, LandingOn, admin);
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        Assert.NotNull(PreviewCookie(set));
    }

    [PostgresFact]
    public async Task APreview_OutlastsSigningOut_UntilItIsCleared()
    {
        await using DeviceApi api = await DeviceApi.StartAsync();
        Guid admin = await AddAdminAsync(api);
        using HttpResponseMessage set = await PutAsync(api, LandingOn, admin);
        string preview = PreviewCookie(set)!;

        using HttpResponseMessage signOut = await api.SendAsync(HttpMethod.Post, "/auth/logout",
            cookie: $"{api.CookieFor(admin)}; {preview}");
        Assert.Equal(HttpStatusCode.OK, signOut.StatusCode);
        Assert.Contains(signOut.Headers.GetValues("Set-Cookie"), value => value.StartsWith("pcdash.auth="));
        Assert.Null(PreviewCookie(signOut));

        // Signed out, with the preview cookie alone.
        using HttpResponseMessage state = await api.SendAsync(HttpMethod.Get, "/api/flag-preview", cookie: preview);
        Assert.True(state.Headers.CacheControl!.NoStore);
        JsonElement answer = await JsonAsync(state);
        Assert.True(answer.GetProperty("active").GetBoolean());
        Assert.Equal("laptop", answer.GetProperty("device").GetString());
        Assert.True(answer.GetProperty("overrides").GetProperty(FeatureFlagKeys.LandingRefresh).GetBoolean());

        using HttpResponseMessage landing = await api.SendAsync(HttpMethod.Get, "/api/landing/shelf", cookie: preview);
        Assert.True((await JsonAsync(landing)).GetProperty("refreshed_page").GetBoolean());
        Assert.True(landing.Headers.CacheControl!.NoStore);
        Assert.Contains("Cookie", landing.Headers.Vary);

        using HttpResponseMessage cleared = await api.SendAsync(HttpMethod.Delete, "/api/flag-preview", cookie: preview);
        Assert.Equal(HttpStatusCode.NoContent, cleared.StatusCode);
        Assert.Equal("rs_flag_preview=", PreviewCookie(cleared));

        // A visitor without the cookie is told there's no preview, and is never given one.
        using HttpResponseMessage visitor = await api.SendAsync(HttpMethod.Get, "/api/flag-preview");
        Assert.False((await JsonAsync(visitor)).GetProperty("active").GetBoolean());
        Assert.Null(PreviewCookie(visitor));
        using HttpResponseMessage visitorLanding = await api.SendAsync(HttpMethod.Get, "/api/landing/shelf");
        Assert.False((await JsonAsync(visitorLanding)).GetProperty("refreshed_page").GetBoolean());
        Assert.Null(PreviewCookie(visitorLanding));
    }

    private static Task<HttpResponseMessage> PutAsync(DeviceApi api, object body, Guid? user = null) =>
        api.SendAsync(HttpMethod.Put, "/api/admin/flag-preview", cookieUser: user, json: body);

    private static string? PreviewCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? values)
            ? values.FirstOrDefault(value => value.StartsWith($"{FeatureFlagPreviewCookie.Name}="))?.Split(';')[0]
            : null;

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    private static async Task<Guid> AddAdminAsync(DeviceApi api)
    {
        Guid admin = await api.AddUserAsync("admin");
        await api.Connection.ExecuteAsync("UPDATE app_user SET role = 'Admin' WHERE id = @admin", new { admin });
        return admin;
    }
}
