using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Reelshelf.AppSessions;
using Reelshelf.Auth;
using Reelshelf.Devices;
using Reelshelf.Test.Devices;
using Reelshelf.Users;
using Xunit;
using static Reelshelf.Test.AppSessions.AppSessionApi;

namespace Reelshelf.Test.AppSessions;

/// <summary>
/// The phone apps' sign-in through the API as it is mapped (issue #397): the browser leg with PKCE, redeeming codes,
/// the <c>mobile-app</c> flag, what an <c>rsa_…</c> session may and may not reach, signing out and revoking,
/// Settings → Devices, linking from the app, and the sweep.
/// </summary>
public class AppSessionApiTests
{
    [PostgresFact]
    public async Task BrowserSignIn_EndsAtTheAppCallbackWithoutACookie_AndItsCodeRedeemsOnceWithItsVerifier()
    {
        MobileAppFlag flag = new();
        await using DeviceApi api = await AppSessionApi.StartAsync(flag);
        (string verifier, string challenge) = NewPkce();

        using HttpResponseMessage redirect = await FinishBrowserSignInAsync(api, AuthProvider.Discord, "1001", challenge);
        Dictionary<string, string> callback = CallbackQuery(redirect);
        // No site cookie: the app gets a one-time code instead.
        Assert.DoesNotContain(redirect.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies)
            ? cookies
            : [], cookie => cookie.StartsWith("pcdash.auth=", StringComparison.Ordinal));
        Assert.Equal(["code"], callback.Keys);
        string code = callback["code"];

        // The account was created, and only the code's hash is stored, bound to the app and its challenge.
        Guid userId = await api.Connection.QuerySingleAsync<Guid>(
            "SELECT user_id FROM user_identity WHERE provider = 'discord' AND provider_user_id = '1001'");
        (byte[] hash, string client, string intent, string storedChallenge, Guid? codeUser) = await api.Connection
            .QuerySingleAsync<(byte[], string, string, string, Guid?)>(
                "SELECT code_hash, client, intent, code_challenge, user_id FROM app_auth_code");
        Assert.Equal(AppSessionCodes.Hash(code), hash);
        Assert.Equal(("ios", "login", challenge, userId), (client, intent, storedChallenge, codeUser));

        // A wrong verifier spends the code.
        (string otherVerifier, _) = NewPkce();
        using (HttpResponseMessage wrong = await ExchangeAsync(api, code, otherVerifier))
        {
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
            Assert.Equal("invalid_code", await ErrorAsync(wrong));
        }

        using (HttpResponseMessage spent = await ExchangeAsync(api, code, verifier))
        {
            Assert.Equal(HttpStatusCode.BadRequest, spent.StatusCode);
        }

        // A fresh sign-in, redeemed with its verifier, is an app session.
        string fresh = await BrowserCodeAsync(api, AuthProvider.Discord, "1001", challenge);
        using (HttpResponseMessage blank = await ExchangeAsync(api, fresh, verifier, deviceName: "   "))
        {
            Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);
            Assert.Equal("invalid_request", await ErrorAsync(blank));
        }

        using HttpResponseMessage exchanged = await ExchangeAsync(api, fresh, verifier, "  Harry's iPhone  ",
            client: "ios/1.0.0");
        Assert.Equal(HttpStatusCode.OK, exchanged.StatusCode);
        Assert.Contains("no-store", exchanged.Headers.CacheControl?.ToString());
        SessionJson session = (await exchanged.Content.ReadFromJsonAsync<SessionJson>())!;
        Assert.StartsWith("rsa_", session.token);
        Assert.Equal(("ios", "Harry's iPhone"), (session.client, session.device_name));
        (Guid owner, byte[] tokenHash, string storedClient, string name, string? version) = await api.Connection
            .QuerySingleAsync<(Guid, byte[], string, string, string?)>(
                "SELECT user_id, token_hash, client, device_name, client_version FROM app_session WHERE id = @id",
                new { id = session.session_id });
        Assert.Equal((userId, "ios", "Harry's iPhone", "ios/1.0.0"), (owner, storedClient, name, version));
        Assert.Equal(AppSessionCodes.Hash(session.token), tokenHash);

        using (HttpResponseMessage reused = await ExchangeAsync(api, fresh, verifier))
        {
            Assert.Equal(HttpStatusCode.BadRequest, reused.StatusCode);
        }

        // An expired code is refused.
        string expiring = await BrowserCodeAsync(api, AuthProvider.Discord, "1001", challenge);
        await api.Connection.ExecuteAsync(
            "UPDATE app_auth_code SET expires_at = now() - interval '1 second' WHERE code_hash = @hash",
            new { hash = AppSessionCodes.Hash(expiring) });
        using (HttpResponseMessage expired = await ExchangeAsync(api, expiring, verifier))
        {
            Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        }

        // A link code never signs in.
        string linkCode = await BrowserCodeAsync(api, AuthProvider.Twitch, "2002", challenge,
            intent: AppAuthIntents.Link);
        using (HttpResponseMessage asSignIn = await ExchangeAsync(api, linkCode, verifier))
        {
            Assert.Equal(HttpStatusCode.BadRequest, asSignIn.StatusCode);
        }

        // Android works the same way.
        string android = await BrowserCodeAsync(api, AuthProvider.Discord, "1001", challenge, AppClients.Android);
        using HttpResponseMessage androidSession = await ExchangeAsync(api, android, verifier, "Pixel 9");
        Assert.Equal("android", (await androidSession.Content.ReadFromJsonAsync<SessionJson>())!.client);
        Assert.Equal(1, await api.Connection.ExecuteScalarAsync<int>("SELECT count(*) FROM app_user"));
    }

    [PostgresFact]
    public async Task MintingASession_NeedsTheMobileAppFlagAndAnActiveAccount_AndLinkSignInsChangeNoAccount()
    {
        MobileAppFlag flag = new();
        await using DeviceApi api = await AppSessionApi.StartAsync(flag);
        (string verifier, string challenge) = NewPkce();

        string code = await BrowserCodeAsync(api, AuthProvider.Discord, "1001", challenge);
        Guid userId = await api.Connection.QuerySingleAsync<Guid>("SELECT id FROM app_user");
        flag.Off[userId] = true;
        using (HttpResponseMessage unavailable = await ExchangeAsync(api, code, verifier))
        {
            Assert.Equal(HttpStatusCode.Forbidden, unavailable.StatusCode);
            Assert.Equal("mobile_app_unavailable", await ErrorAsync(unavailable));
        }

        Assert.Equal(0, await api.Connection.ExecuteScalarAsync<int>("SELECT count(*) FROM app_session"));
        flag.Off.Clear();

        // A code issued before a suspension doesn't become a session after it.
        string beforeSuspension = await BrowserCodeAsync(api, AuthProvider.Discord, "1001", challenge);
        await api.Connection.ExecuteAsync("UPDATE app_user SET suspended_at = now() WHERE id = @userId", new { userId });
        using (HttpResponseMessage suspended = await ExchangeAsync(api, beforeSuspension, verifier))
        {
            Assert.Equal(HttpStatusCode.Forbidden, suspended.StatusCode);
            Assert.Equal("account_suspended", await ErrorAsync(suspended));
        }

        // Signing in to a suspended account goes back to the app with the reason, and no code.
        using (HttpResponseMessage redirect =
               await FinishBrowserSignInAsync(api, AuthProvider.Discord, "1001", challenge))
        {
            Assert.Equal(new Dictionary<string, string> { ["error"] = "suspended" }, CallbackQuery(redirect));
        }

        // A link sign-in verifies the identity without creating or changing an account.
        using (HttpResponseMessage link = await FinishBrowserSignInAsync(api, AuthProvider.Google, "g-1", challenge,
                   intent: AppAuthIntents.Link))
        {
            Dictionary<string, string> query = CallbackQuery(link);
            Assert.Equal("link", query["intent"]);
            Assert.True(AppSessionCodes.LooksLikeAuthCode(query["code"]));
        }

        Assert.Equal(1, await api.Connection.ExecuteScalarAsync<int>("SELECT count(*) FROM app_user"));
        Assert.Equal(0, await api.Connection.ExecuteScalarAsync<int>(
            "SELECT count(*) FROM user_identity WHERE provider = 'google'"));
        // The verified identity is stored encrypted, never in the clear.
        string payload = await api.Connection.QuerySingleAsync<string>(
            "SELECT identity_payload FROM app_auth_code WHERE intent = 'link'");
        Assert.DoesNotContain("g-1", payload);
    }

    [PostgresFact]
    public async Task AnAppSession_ReachesTheUserEndpoints_AndIsCutOffWhenSignedOutRevokedSuspendedOrDeleted()
    {
        await using DeviceApi api = await AppSessionApi.StartAsync(new MobileAppFlag());
        Guid user = await api.AddUserAsync();
        Guid book = await api.AddBookAsync(user, "Apex Legends");
        string token = (await SignInAppAsync(api, user)).token;

        foreach (string path in new[]
                 {
                     "/api/clips", "/api/me", "/api/me/plan", "/api/me/features", "/api/me/identities",
                     "/api/games/categories", "/api/playlists", "/api/clips/bin"
                 })
        {
            using HttpResponseMessage response = await api.SendAsync(HttpMethod.Get, path, deviceToken: token);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {response.StatusCode}");
        }

        // Uploading from the phone: preparing a clip and its multipart parts.
        using (HttpResponseMessage prepared = await api.SendAsync(HttpMethod.Post,
                   $"/api/clips/categories/{book}/videos?videoTitle=phone&fileSize=1048576&md5Hash={Guid.NewGuid():N}",
                   deviceToken: token))
        {
            Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
            using JsonDocument clip = JsonDocument.Parse(await prepared.Content.ReadAsStringAsync());
            string uploadId = clip.RootElement.GetProperty("upload").GetProperty("multipart").GetProperty("upload_id")
                .GetString()!;
            string clipId = clip.RootElement.GetProperty("clip_id").GetString()!;
            Assert.Equal(HttpStatusCode.OK,
                (await api.SendAsync(HttpMethod.Post, $"/api/clips/videos/{clipId}/upload/parts", deviceToken: token,
                    json: new { upload_id = uploadId, part_numbers = new[] { 1 } })).StatusCode);
        }

        // last_used_at and client_version are written at most hourly.
        await api.Connection.ExecuteAsync("UPDATE app_session SET last_used_at = now() - interval '2 hours'");
        using (await api.SendAsync(HttpMethod.Get, "/api/me", deviceToken: token, client: "ios/1.2.0"))
        {
        }

        (DateTime lastUsed, string? version) = await api.Connection
            .QuerySingleAsync<(DateTime, string?)>("SELECT last_used_at, client_version FROM app_session");
        Assert.True(lastUsed > DateTime.UtcNow.AddMinutes(-5));
        Assert.Equal("ios/1.2.0", version);
        using (await api.SendAsync(HttpMethod.Get, "/api/me", deviceToken: token, client: "ios/1.3.0"))
        {
        }

        Assert.Equal("ios/1.2.0", await api.Connection.ExecuteScalarAsync<string>("SELECT client_version FROM app_session"));

        // Unknown tokens and a device token's sign-out don't apply.
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.SendAsync(HttpMethod.Get, "/api/me", deviceToken: AppSessionCodes.NewToken())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.SendAsync(HttpMethod.Delete, "/api/devices/current", deviceToken: token)).StatusCode);

        // Signing the app out: refused for the cookie, immediate for the app.
        using (HttpResponseMessage withCookie =
               await api.SendAsync(HttpMethod.Delete, "/api/app/sessions/current", cookieUser: user))
        {
            Assert.Equal(HttpStatusCode.BadRequest, withCookie.StatusCode);
        }

        Assert.Equal(HttpStatusCode.NoContent,
            (await api.SendAsync(HttpMethod.Delete, "/api/app/sessions/current", deviceToken: token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.SendAsync(HttpMethod.Get, "/api/me", deviceToken: token)).StatusCode);

        // Suspension: refused at once, and the sessions are revoked for good.
        Guid admin = await api.AddUserAsync("admin");
        await api.Connection.ExecuteAsync("UPDATE app_user SET role = 'Admin' WHERE id = @admin", new { admin });
        string suspendedToken = (await SignInAppAsync(api, user)).token;
        await api.Connection.ExecuteAsync("UPDATE app_user SET suspended_at = now() WHERE id = @user", new { user });
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.SendAsync(HttpMethod.Get, "/api/clips", deviceToken: suspendedToken)).StatusCode);
        await api.Connection.ExecuteAsync("UPDATE app_user SET suspended_at = NULL WHERE id = @user", new { user });
        await using (AsyncServiceScope scope = api.Services.CreateAsyncScope())
        {
            Assert.Equal(AccessChangeOutcome.Changed, await scope.ServiceProvider.GetRequiredService<IAccountAccessStore>()
                .SetSuspended(user, true, admin, "test"));
        }

        Assert.Equal(0, await api.Connection.ExecuteScalarAsync<int>(
            "SELECT count(*) FROM app_session WHERE user_id = @user AND revoked_at IS NULL", new { user }));

        // Deletion: refused at once, and marking the account revokes its sessions.
        Guid leaving = await api.AddUserAsync("leaving");
        string leavingToken = (await SignInAppAsync(api, leaving, AppClients.Android, "Pixel")).token;
        Assert.Equal(HttpStatusCode.OK,
            (await api.SendAsync(HttpMethod.Get, "/api/me/plan", deviceToken: leavingToken)).StatusCode);
        await using (AsyncServiceScope scope = api.Services.CreateAsyncScope())
        {
            Assert.NotNull(await scope.ServiceProvider.GetRequiredService<IAccountDeletionStore>()
                .MarkForDeletion(leaving));
        }

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.SendAsync(HttpMethod.Get, "/api/me/plan", deviceToken: leavingToken)).StatusCode);
        Assert.Equal(0, await api.Connection.ExecuteScalarAsync<int>(
            "SELECT count(*) FROM app_session WHERE user_id = @leaving AND revoked_at IS NULL", new { leaving }));
    }

    [PostgresFact]
    public async Task EveryRestrictedRoute_RefusesAnAppSessionToken_EvenAnAdmins()
    {
        await using DeviceApi api = await AppSessionApi.StartAsync(new MobileAppFlag(), settings:
            new Dictionary<string, string?>
            {
                ["FeatureFlags:Overrides:paid-plans"] = "true",
                ["FeatureFlags:Overrides:ops-monitor"] = "true"
            });
        Guid admin = await api.AddUserAsync("admin");
        await api.Connection.ExecuteAsync("UPDATE app_user SET role = 'Admin' WHERE id = @admin", new { admin });
        string token = (await SignInAppAsync(api, admin)).token;

        List<RouteEndpoint> restricted = api.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => AppSessionPolicyTests.IsRestricted(Path(endpoint)) &&
                               endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null)
            .ToList();
        Assert.True(restricted.Count > 20, $"only {restricted.Count} restricted endpoints found");

        List<string> reached = [];
        foreach (RouteEndpoint endpoint in restricted)
        {
            foreach (string method in endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"])
            {
                string path = Regex.Replace(Path(endpoint), @"\{(\*{0,2})(?<name>\w+)(?<constraint>:[^}]*)?\}",
                    match => match.Groups["constraint"].Value.Contains("guid")
                        ? Guid.NewGuid().ToString()
                        : match.Groups["name"].Value == "provider"
                            ? "discord"
                            : "BCDFGHJK");
                using HttpResponseMessage response = await api.SendAsync(new HttpMethod(method), path,
                    deviceToken: token, json: method is "GET" or "DELETE" ? null : new { });
                if (response.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
                {
                    reached.Add($"{method} {path}: {(int)response.StatusCode}");
                }
            }
        }

        Assert.Empty(reached);

        // The same token works where it should, and the cookie still reaches the admin pages.
        Assert.Equal(HttpStatusCode.OK, (await api.SendAsync(HttpMethod.Get, "/api/me", deviceToken: token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await api.SendAsync(HttpMethod.Get, "/api/admin/accounts?query=ad", cookieUser: admin)).StatusCode);
    }

    [PostgresFact]
    public async Task SettingsDevices_ListsDesktopAppsAndPhones_SaysWhichIsAsking_AndRevokesEither()
    {
        await using DeviceApi api = await AppSessionApi.StartAsync(new MobileAppFlag());
        Guid user = await api.AddUserAsync();
        Guid stranger = await api.AddUserAsync("stranger");
        string uploader = await api.SignInDeviceAsync(user, "Gaming PC");
        SessionJson iphone = await SignInAppAsync(api, user, AppClients.Ios, "Harry's iPhone");
        SessionJson pixel = await SignInAppAsync(api, user, AppClients.Android, "Pixel 9");

        using (HttpResponseMessage listed = await api.SendAsync(HttpMethod.Get, "/api/me/devices", cookieUser: user))
        {
            Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
            using JsonDocument list = JsonDocument.Parse(await listed.Content.ReadAsStringAsync());
            Assert.Equal(
                [("Pixel 9", "android", "app_session"), ("Harry's iPhone", "ios", "app_session"), ("Gaming PC", "uploader", "device")],
                list.RootElement.EnumerateArray().Select(device => (
                    device.GetProperty("name").GetString(),
                    device.GetProperty("client").GetString(),
                    device.GetProperty("kind").GetString())));
            Assert.All(list.RootElement.EnumerateArray(), device => Assert.False(device.GetProperty("is_current").GetBoolean()));
        }

        using (HttpResponseMessage fromPhone =
               await api.SendAsync(HttpMethod.Get, "/api/me/devices", deviceToken: iphone.token))
        {
            using JsonDocument list = JsonDocument.Parse(await fromPhone.Content.ReadAsStringAsync());
            Assert.Equal([iphone.session_id.ToString()], list.RootElement.EnumerateArray()
                .Where(device => device.GetProperty("is_current").GetBoolean())
                .Select(device => device.GetProperty("id").GetString()));
        }

        // A device token still can't list devices.
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.SendAsync(HttpMethod.Get, "/api/me/devices", deviceToken: uploader)).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound,
            (await api.SendAsync(HttpMethod.Delete, $"/api/me/devices/{pixel.session_id}", cookieUser: stranger))
            .StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await api.SendAsync(HttpMethod.Delete, $"/api/me/devices/{pixel.session_id}", cookieUser: user)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.SendAsync(HttpMethod.Get, "/api/me", deviceToken: pixel.token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.SendAsync(HttpMethod.Delete, $"/api/me/devices/{pixel.session_id}", cookieUser: user)).StatusCode);

        // From a phone, removing the desktop app.
        Guid pcId = await api.Connection.QuerySingleAsync<Guid>("SELECT id FROM device_token");
        Assert.Equal(HttpStatusCode.NoContent,
            (await api.SendAsync(HttpMethod.Delete, $"/api/me/devices/{pcId}", deviceToken: iphone.token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.SendAsync(HttpMethod.Get, "/api/me/plan", deviceToken: uploader)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.SendAsync(HttpMethod.Get, "/api/me", deviceToken: iphone.token)).StatusCode);
    }

    [PostgresFact]
    public async Task SettingsDevices_IsThereWithEitherTheUploaderOrTheMobileAppFlag()
    {
        MobileAppFlag flag = new();
        await using DeviceApi api = await AppSessionApi.StartAsync(flag, settings: new Dictionary<string, string?>
        {
            ["FeatureFlags:Overrides:desktop-uploader"] = "false"
        });
        Guid phoneUser = await api.AddUserAsync("phone");
        Guid neither = await api.AddUserAsync("neither");
        flag.Off[neither] = true;

        Assert.Equal(HttpStatusCode.OK,
            (await api.SendAsync(HttpMethod.Get, "/api/me/devices", cookieUser: phoneUser)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.SendAsync(HttpMethod.Get, "/api/me/devices", cookieUser: neither)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.SendAsync(HttpMethod.Delete, $"/api/me/devices/{Guid.NewGuid()}", cookieUser: neither)).StatusCode);
        // Approving a desktop sign-in stays with the uploader's flag.
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.SendAsync(HttpMethod.Get, "/api/devices/authorize/BCDFGHJK", cookieUser: phoneUser)).StatusCode);
    }

    [PostgresFact]
    public async Task LinkingFromTheApp_RedeemsOnlyLinkCodes_ReportsEachOutcome_AndMailsTheOwner()
    {
        RecordingEmailSender mail = new();
        await using DeviceApi api = await AppSessionApi.StartAsync(new MobileAppFlag(), mail);
        (string verifier, string challenge) = NewPkce();

        // Harry signs in to the app with Discord; Sam's account has Google.
        string token;
        using (HttpResponseMessage signIn = await ExchangeAsync(api,
                   await BrowserCodeAsync(api, AuthProvider.Discord, "1001", challenge), verifier))
        {
            Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
            token = (await signIn.Content.ReadFromJsonAsync<SessionJson>())!.token;
        }

        Guid harry = await api.Connection.QuerySingleAsync<Guid>("SELECT id FROM app_user");
        await api.Connection.ExecuteAsync("UPDATE app_user SET email = 'harry@example.test' WHERE id = @harry",
            new { harry });
        await BrowserCodeAsync(api, AuthProvider.Google, "g-sam", challenge);

        // A sign-in code isn't a link code, and the cookie can't redeem one.
        string loginCode = await BrowserCodeAsync(api, AuthProvider.Twitch, "t-elsewhere", challenge);
        using (HttpResponseMessage wrongIntent = await LinkAsync(api, token, loginCode, verifier))
        {
            Assert.Equal(HttpStatusCode.BadRequest, wrongIntent.StatusCode);
            Assert.Equal("invalid_code", await ErrorAsync(wrongIntent));
        }

        string forCookie = await LinkCodeAsync(api, AuthProvider.Twitch, "t-1", challenge);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.SendAsync(HttpMethod.Post, "/api/app/links",
            cookieUser: harry, json: new { code = forCookie, code_verifier = verifier })).StatusCode);

        string wrongVerifier = await LinkCodeAsync(api, AuthProvider.Twitch, "t-1", challenge);
        using (HttpResponseMessage refused = await LinkAsync(api, token, wrongVerifier, NewPkce().Verifier))
        {
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        // Linked, and the owner is told.
        using (HttpResponseMessage linked =
               await LinkAsync(api, token, await LinkCodeAsync(api, AuthProvider.Twitch, "t-1", challenge), verifier))
        {
            Assert.Equal(HttpStatusCode.OK, linked.StatusCode);
            Assert.Equal(new LinkJson("twitch", "linked"), await linked.Content.ReadFromJsonAsync<LinkJson>());
        }

        Assert.Equal(harry, await api.Connection.QuerySingleAsync<Guid>(
            "SELECT user_id FROM user_identity WHERE provider = 'twitch' AND provider_user_id = 't-1'"));
        Assert.Equal("harry@example.test", Assert.Single(mail.Sent).To);

        using (HttpResponseMessage again =
               await LinkAsync(api, token, await LinkCodeAsync(api, AuthProvider.Twitch, "t-1", challenge), verifier))
        {
            Assert.Equal(new LinkJson("twitch", "already_linked"), await again.Content.ReadFromJsonAsync<LinkJson>());
        }

        using (HttpResponseMessage otherTwitch =
               await LinkAsync(api, token, await LinkCodeAsync(api, AuthProvider.Twitch, "t-2", challenge), verifier))
        {
            Assert.Equal(HttpStatusCode.Conflict, otherTwitch.StatusCode);
            Assert.Equal("provider_already_linked", await ErrorAsync(otherTwitch));
        }

        using (HttpResponseMessage samsGoogle =
               await LinkAsync(api, token, await LinkCodeAsync(api, AuthProvider.Google, "g-sam", challenge), verifier))
        {
            Assert.Equal(HttpStatusCode.Conflict, samsGoogle.StatusCode);
            Assert.Equal("linked_to_another_account", await ErrorAsync(samsGoogle));
        }

        Assert.Single(mail.Sent);
    }

    [PostgresFact]
    public async Task TheSweep_RevokesIdlePhones_AndDeletesSignedOutPhonesAndSpentCodes()
    {
        await using DeviceApi api = await AppSessionApi.StartAsync(new MobileAppFlag());
        Guid user = await api.AddUserAsync();
        SessionJson fresh = await SignInAppAsync(api, user, deviceName: "Fresh");
        SessionJson idle = await SignInAppAsync(api, user, deviceName: "Idle");
        SessionJson signedOut = await SignInAppAsync(api, user, deviceName: "Signed out");
        using (await api.SendAsync(HttpMethod.Delete, "/api/app/sessions/current", deviceToken: signedOut.token))
        {
        }

        await api.Connection.ExecuteAsync(
            "UPDATE app_session SET last_used_at = now() - interval '91 days' WHERE id = @id", new { id = idle.session_id });
        // One live code waits; the others are spent or expired.
        (_, string challenge) = NewPkce();
        await using (AsyncServiceScope scope = api.Services.CreateAsyncScope())
        {
            AppSessionService service = scope.ServiceProvider.GetRequiredService<AppSessionService>();
            await service.IssueLoginCode(AppClients.Ios, challenge, user);
            string expired = await service.IssueLoginCode(AppClients.Ios, challenge, user);
            await api.Connection.ExecuteAsync(
                "UPDATE app_auth_code SET expires_at = now() - interval '1 minute' WHERE code_hash = @hash",
                new { hash = AppSessionCodes.Hash(expired) });
        }

        Assert.Equal(5, await api.Connection.ExecuteScalarAsync<int>("SELECT count(*) FROM app_auth_code"));

        await using (AsyncServiceScope scope = api.Services.CreateAsyncScope())
        {
            DeviceSweepResult swept = await scope.ServiceProvider.GetRequiredService<DeviceTokenSweeper>().SweepAsync();
            Assert.Equal(1, swept.RevokedAppSessions);
            Assert.Equal(4, swept.DeletedAppAuthCodes);
        }

        Assert.Equal(["Fresh"], await api.Connection.QueryAsync<string>("SELECT device_name FROM app_session"));
        Assert.Equal(1, await api.Connection.ExecuteScalarAsync<int>("SELECT count(*) FROM app_auth_code"));
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.SendAsync(HttpMethod.Get, "/api/me", deviceToken: idle.token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.SendAsync(HttpMethod.Get, "/api/me", deviceToken: fresh.token)).StatusCode);
    }

    [PostgresFact]
    public async Task VersionGateAndAssociationFiles_OverHttp()
    {
        Auth.Apple.FakeApple apple = new();
        await using DeviceApi api = await AppSessionApi.StartAsync(new MobileAppFlag(), settings:
            new Dictionary<string, string?>
            {
                ["Ios:MinimumVersion"] = "2.0",
                ["Android:MinimumVersion"] = "1.5",
                ["AppleServicesId"] = Auth.Apple.FakeApple.ServicesId,
                ["AppleBundleId"] = Auth.Apple.FakeApple.BundleId,
                ["AppleTeamId"] = Auth.Apple.FakeApple.TeamId,
                ["AppleKeyId"] = Auth.Apple.FakeApple.KeyId,
                ["ApplePrivateKey"] = apple.Configuration.PrivateKeyPem
            });
        Guid user = await api.AddUserAsync();

        foreach ((string client, HttpStatusCode expected) in new[]
                 {
                     ("ios/1.9.9", (HttpStatusCode)426), ("ios/2.0.0", HttpStatusCode.OK),
                     ("android/1.4", (HttpStatusCode)426), ("android/1.5.0", HttpStatusCode.OK),
                     ("uploader/0.1", HttpStatusCode.OK)
                 })
        {
            using HttpResponseMessage response = await api.SendAsync(HttpMethod.Get, "/api/me", cookieUser: user,
                client: client);
            Assert.True(expected == response.StatusCode, $"{client}: {response.StatusCode}");
        }

        // An old app is told to update before it signs in.
        using (HttpResponseMessage oldSignIn = await ExchangeAsync(api, "code", "verifier", client: "ios/1.0"))
        {
            Assert.Equal((HttpStatusCode)426, oldSignIn.StatusCode);
            Assert.Equal("2.0", JsonDocument.Parse(await oldSignIn.Content.ReadAsStringAsync()).RootElement
                .GetProperty("minimum_version").GetString());
        }

        using HttpResponseMessage association = await api.SendAsync(HttpMethod.Get, "/.well-known/apple-app-site-association");
        Assert.Equal(HttpStatusCode.OK, association.StatusCode);
        Assert.Equal("application/json", association.Content.Headers.ContentType?.MediaType);
        Assert.Contains($"{Auth.Apple.FakeApple.TeamId}.{Auth.Apple.FakeApple.BundleId}",
            await association.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.SendAsync(HttpMethod.Get, "/.well-known/assetlinks.json")).StatusCode);
    }

    private static string Path(RouteEndpoint endpoint) => "/" + (endpoint.RoutePattern.RawText ?? "").TrimStart('/');

    private static async Task<string> LinkCodeAsync(DeviceApi api, string provider, string providerUserId,
        string challenge) =>
        await BrowserCodeAsync(api, provider, providerUserId, challenge, intent: AppAuthIntents.Link);

    private static Task<HttpResponseMessage> LinkAsync(DeviceApi api, string token, string code, string verifier) =>
        api.SendAsync(HttpMethod.Post, "/api/app/links", deviceToken: token,
            json: new { code, code_verifier = verifier });
}
