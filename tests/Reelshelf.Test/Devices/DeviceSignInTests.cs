using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Reelshelf.Devices;
using Xunit;
using static Reelshelf.Test.Devices.DeviceApi;

namespace Reelshelf.Test.Devices;

/// <summary>
/// Device sign-in (ADR-0010) through the API as it is mapped: the RFC 8628 flow, deciding on <c>/device</c>, what a
/// device token may and may not reach, revoking, suspension, the version gate and the sweep.
/// </summary>
public class DeviceSignInTests
{
    [PostgresFact]
    public async Task FullFlow_ValidatesDeviceName_AndEndsWithATokenThatListsBooksAndPlan()
    {
        await using DeviceApi api = await StartAsync();
        Guid user = await api.AddUserAsync();
        Guid book = await api.AddBookAsync(user, "Apex Legends");

        using (HttpResponseMessage empty = await api.SendAsync(HttpMethod.Post, "/api/devices/authorize",
                   json: new { device_name = "   " }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        }

        using (HttpResponseMessage tooLong = await api.SendAsync(HttpMethod.Post, "/api/devices/authorize",
                   json: new { device_name = new string('x', 65) }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        }

        using HttpResponseMessage authorize = await api.SendAsync(HttpMethod.Post, "/api/devices/authorize",
            json: new { device_name = "  Gaming PC  " });
        Assert.Equal(HttpStatusCode.OK, authorize.StatusCode);
        DeviceAuthorizationJson started = (await authorize.Content.ReadFromJsonAsync<DeviceAuthorizationJson>())!;
        Assert.Matches("^[BCDFGHJKLMNPQRSTVWXZ]{4}-[BCDFGHJKLMNPQRSTVWXZ]{4}$", started.user_code);
        Assert.Equal("https://reelshelf.test/device", started.verification_uri);
        Assert.Equal($"https://reelshelf.test/device?code={started.user_code}", started.verification_uri_complete);
        Assert.Equal(5, started.interval);
        Assert.Equal(600, started.expires_in);

        // Only hashes are stored, and the user code without its dash.
        (byte[] storedHash, string storedCode, string storedName) = await api.Connection
            .QuerySingleAsync<(byte[], string, string)>(
                "SELECT device_code_hash, user_code, device_name FROM device_authorization");
        Assert.Equal(DeviceCodes.Hash(started.device_code), storedHash);
        Assert.Equal(started.user_code.Replace("-", ""), storedCode);
        Assert.Equal("Gaming PC", storedName);

        Assert.Equal("authorization_pending", await PollErrorAsync(api, started.device_code));
        Assert.Equal("slow_down", await PollErrorAsync(api, started.device_code));

        // /device shows the request, by its code typed any way.
        using HttpResponseMessage shown = await api.SendAsync(HttpMethod.Get,
            $"/api/devices/authorize/{started.user_code.ToLowerInvariant().Replace("-", "")}", cookieUser: user);
        Assert.Equal(HttpStatusCode.OK, shown.StatusCode);
        using JsonDocument request = JsonDocument.Parse(await shown.Content.ReadAsStringAsync());
        Assert.Equal("Gaming PC", request.RootElement.GetProperty("device_name").GetString());
        Assert.Equal("uploader", request.RootElement.GetProperty("client").GetString());
        Assert.True(request.RootElement.TryGetProperty("expires_at", out _));

        using HttpResponseMessage approve = await api.SendAsync(HttpMethod.Post,
            $"/api/devices/authorize/{started.user_code}/approve", cookieUser: user);
        Assert.Equal(HttpStatusCode.NoContent, approve.StatusCode);

        // Still too soon after the last poll; then, once the interval has passed, the token.
        Assert.Equal("slow_down", await PollErrorAsync(api, started.device_code));
        await PassPollIntervalAsync(api);
        using HttpResponseMessage token = await api.SendAsync(HttpMethod.Post, "/api/devices/token",
            json: new { device_code = started.device_code });
        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
        Assert.Contains("no-store", token.Headers.CacheControl?.ToString());
        DeviceTokenJson issued = (await token.Content.ReadFromJsonAsync<DeviceTokenJson>())!;
        Assert.StartsWith("rsd_", issued.access_token);
        Assert.Equal("Bearer", issued.token_type);

        // The request is gone and the token is stored as a hash, under the device's name.
        Assert.Equal(0, await api.Connection.ExecuteScalarAsync<int>("SELECT count(*) FROM device_authorization"));
        (Guid owner, string name, byte[] tokenHash) = await api.Connection
            .QuerySingleAsync<(Guid, string, byte[])>("SELECT app_user_id, name, token_hash FROM device_token");
        Assert.Equal(user, owner);
        Assert.Equal("Gaming PC", name);
        Assert.Equal(DeviceCodes.Hash(issued.access_token), tokenHash);

        using HttpResponseMessage books = await api.SendAsync(HttpMethod.Get, "/api/games/categories",
            deviceToken: issued.access_token);
        Assert.Equal(HttpStatusCode.OK, books.StatusCode);
        Assert.Contains(book.ToString(), await books.Content.ReadAsStringAsync());

        using HttpResponseMessage plan = await api.SendAsync(HttpMethod.Get, "/api/me/plan",
            deviceToken: issued.access_token);
        Assert.Equal(HttpStatusCode.OK, plan.StatusCode);
    }

    [PostgresFact]
    public async Task DeniedExpiredReusedAndConcurrentExchange_NeverIssueExtraTokens()
    {
        await using DeviceApi api = await StartAsync();
        Guid user = await api.AddUserAsync();

        // Denied request cannot be approved or denied again, hides from /device, and answers access_denied.
        DeviceAuthorizationJson denied = await AuthorizeAsync(api);
        using (HttpResponseMessage deny = await api.SendAsync(HttpMethod.Post,
                   $"/api/devices/authorize/{denied.user_code}/deny", cookieUser: user))
        {
            Assert.Equal(HttpStatusCode.NoContent, deny.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Conflict,
            (await api.SendAsync(HttpMethod.Post, $"/api/devices/authorize/{denied.user_code}/approve", cookieUser: user))
            .StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await api.SendAsync(HttpMethod.Post, $"/api/devices/authorize/{denied.user_code}/deny", cookieUser: user))
            .StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.SendAsync(HttpMethod.Get, $"/api/devices/authorize/{denied.user_code}", cookieUser: user))
            .StatusCode);
        Assert.Equal("access_denied", await PollErrorAsync(api, denied.device_code));
        Assert.Equal(0, await api.Connection.ExecuteScalarAsync<int>("SELECT count(*) FROM device_token"));

        // Expired request is 404 on the website and answers expired_token on poll.
        DeviceAuthorizationJson expired = await AuthorizeAsync(api);
        await api.Connection.ExecuteAsync(
            "UPDATE device_authorization SET expires_at = now() - interval '1 second' WHERE user_code = @code",
            new { code = expired.user_code.Replace("-", "") });
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.SendAsync(HttpMethod.Get, $"/api/devices/authorize/{expired.user_code}", cookieUser: user))
            .StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.SendAsync(HttpMethod.Post, $"/api/devices/authorize/{expired.user_code}/approve", cookieUser: user))
            .StatusCode);
        Assert.Equal("expired_token", await PollErrorAsync(api, expired.device_code));

        // Concurrent double-exchange race: only one of two simultaneous /token polls receives a token, and reuse fails.
        DeviceAuthorizationJson race = await AuthorizeAsync(api);
        using (HttpResponseMessage approveRace = await api.SendAsync(HttpMethod.Post,
                   $"/api/devices/authorize/{race.user_code}/approve", cookieUser: user))
        {
            Assert.Equal(HttpStatusCode.NoContent, approveRace.StatusCode);
        }

        HttpResponseMessage[] concurrent = await Task.WhenAll(
            api.SendAsync(HttpMethod.Post, "/api/devices/token", json: new { device_code = race.device_code }),
            api.SendAsync(HttpMethod.Post, "/api/devices/token", json: new { device_code = race.device_code }));
        try
        {
            Assert.Single(concurrent, r => r.StatusCode == HttpStatusCode.OK);
            HttpResponseMessage loser = Assert.Single(concurrent, r => r.StatusCode != HttpStatusCode.OK);
            Assert.Equal(HttpStatusCode.BadRequest, loser.StatusCode);
            Assert.Equal("expired_token", (await loser.Content.ReadFromJsonAsync<DeviceTokenErrorJson>())!.error);
        }
        finally
        {
            foreach (HttpResponseMessage response in concurrent)
            {
                response.Dispose();
            }
        }

        await PassPollIntervalAsync(api);
        Assert.Equal("expired_token", await PollErrorAsync(api, race.device_code));
        Assert.Equal("expired_token", await PollErrorAsync(api, "not-a-code"));
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.SendAsync(HttpMethod.Post, $"/api/devices/authorize/{race.user_code}/approve", cookieUser: user))
            .StatusCode);
        Assert.Equal(1, await api.Connection.ExecuteScalarAsync<int>("SELECT count(*) FROM device_token"));
    }

    [PostgresFact]
    public async Task WhileTheFlagIsOff_ApprovingAndTheDevicesList_AreNotFound()
    {
        await using DeviceApi api = await StartAsync(new Dictionary<string, string?>
        {
            ["FeatureFlags:Overrides:desktop-uploader"] = "false"
        });
        Guid user = await api.AddUserAsync();
        DeviceAuthorizationJson started = await AuthorizeAsync(api);

        using HttpResponseMessage approve = await api.SendAsync(HttpMethod.Post,
            $"/api/devices/authorize/{started.user_code}/approve", cookieUser: user);
        using HttpResponseMessage devices = await api.SendAsync(HttpMethod.Get, "/api/me/devices", cookieUser: user);

        Assert.Equal(HttpStatusCode.NotFound, approve.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, devices.StatusCode);
        Assert.Equal("authorization_pending", await PollErrorAsync(api, started.device_code));
    }

    [PostgresFact]
    public async Task RevokingSigningOutSuspendingOrDeletingAccount_CutsOffDeviceAccess()
    {
        await using DeviceApi api = await StartAsync();
        Guid user = await api.AddUserAsync();
        Guid stranger = await api.AddUserAsync("stranger");
        Guid deletingUser = await api.AddUserAsync("leaving");

        // Listing and revoking from Settings.
        string pcToken = await api.SignInDeviceAsync(user, "Gaming PC");
        string laptopToken = await api.SignInDeviceAsync(user, "Laptop");
        string thirdToken = await api.SignInDeviceAsync(user, "Deck");

        using HttpResponseMessage listed = await api.SendAsync(HttpMethod.Get, "/api/me/devices", cookieUser: user);
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        using JsonDocument list = JsonDocument.Parse(await listed.Content.ReadAsStringAsync());
        Assert.Equal(["Deck", "Laptop", "Gaming PC"],
            list.RootElement.EnumerateArray().Select(device => device.GetProperty("name").GetString()));
        JsonElement gamingPc = list.RootElement[2];
        foreach (string field in new[] { "id", "created_at", "last_used_at" })
        {
            Assert.True(gamingPc.TryGetProperty(field, out _), field);
        }

        Assert.Equal("uploader", gamingPc.GetProperty("client").GetString());
        string pcId = gamingPc.GetProperty("id").GetString()!;

        Assert.Equal(HttpStatusCode.NotFound,
            (await api.SendAsync(HttpMethod.Delete, $"/api/me/devices/{pcId}", cookieUser: stranger)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await api.SendAsync(HttpMethod.Get, "/api/games/categories", deviceToken: pcToken)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent,
            (await api.SendAsync(HttpMethod.Delete, $"/api/me/devices/{pcId}", cookieUser: user)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.SendAsync(HttpMethod.Get, "/api/games/categories", deviceToken: pcToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.SendAsync(HttpMethod.Delete, $"/api/me/devices/{pcId}", cookieUser: user)).StatusCode);

        // Self sign-out via DELETE /api/devices/current (refuses cookie, revokes only own token).
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.SendAsync(HttpMethod.Delete, "/api/devices/current", cookieUser: user)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await api.SendAsync(HttpMethod.Delete, "/api/devices/current", deviceToken: laptopToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.SendAsync(HttpMethod.Get, "/api/me/plan", deviceToken: laptopToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await api.SendAsync(HttpMethod.Get, "/api/me/plan", deviceToken: thirdToken)).StatusCode);

        // Suspending the account immediately cuts off remaining tokens.
        await api.Connection.ExecuteAsync("UPDATE app_user SET suspended_at = now() WHERE id = @user", new { user });
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.SendAsync(HttpMethod.Get, "/api/games/categories", deviceToken: thirdToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.SendAsync(HttpMethod.Get, "/api/me/plan", deviceToken: thirdToken)).StatusCode);

        // Requesting account deletion also immediately cuts off device tokens.
        string deletingToken = await api.SignInDeviceAsync(deletingUser, "Workstation");
        Assert.Equal(HttpStatusCode.OK,
            (await api.SendAsync(HttpMethod.Get, "/api/me/plan", deviceToken: deletingToken)).StatusCode);
        await api.Connection.ExecuteAsync("UPDATE app_user SET deletion_requested_at = now() WHERE id = @deletingUser",
            new { deletingUser });
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.SendAsync(HttpMethod.Get, "/api/me/plan", deviceToken: deletingToken)).StatusCode);
    }

    [PostgresFact]
    public async Task DeviceTokenScope_RefusesUnlistedAndDecisionEndpoints_AndAllowsListedOnes()
    {
        await using DeviceApi api = await StartAsync();
        Guid user = await api.AddUserAsync();
        Guid book = await api.AddBookAsync(user, "Apex Legends");
        string token = await api.SignInDeviceAsync(user);
        DeviceAuthorizationJson pending = await AuthorizeAsync(api);

        (HttpMethod Method, string Path, object? Json)[] unlisted =
        [
            (HttpMethod.Get, "/api/clips", null),
            (HttpMethod.Get, "/api/me/identities", null),
            (HttpMethod.Put, "/api/me/email", new { email = "new@example.test" }),
            (HttpMethod.Get, "/api/me/devices", null),
            (HttpMethod.Get, $"/api/games/categories/{book}", null),
            (HttpMethod.Get, $"/api/devices/authorize/{pending.user_code}", null),
            (HttpMethod.Post, $"/api/devices/authorize/{pending.user_code}/approve", null),
            (HttpMethod.Post, $"/api/devices/authorize/{pending.user_code}/deny", null),
            (HttpMethod.Post, "/api/clips/bin", new { clip_ids = Array.Empty<Guid>() })
        ];
        foreach ((HttpMethod method, string path, object? json) in unlisted)
        {
            using HttpResponseMessage withToken = await api.SendAsync(method, path, deviceToken: token, json: json);
            Assert.True(withToken.StatusCode == HttpStatusCode.Unauthorized, $"{method} {path}: {withToken.StatusCode}");
        }

        Assert.Equal(HttpStatusCode.OK,
            (await api.SendAsync(HttpMethod.Get, "/api/clips", cookieUser: user)).StatusCode);

        // Listed endpoints accept both the site cookie and a device token.
        foreach ((Guid? cookie, string? bearer, string title) in new (Guid?, string?, string)[]
                 {
                     (user, null, "from-browser"),
                     (null, token, "from-uploader")
                 })
        {
            Assert.Equal(HttpStatusCode.OK,
                (await api.SendAsync(HttpMethod.Get, "/api/games/categories", cookieUser: cookie, deviceToken: bearer))
                .StatusCode);
            Assert.Equal(HttpStatusCode.OK,
                (await api.SendAsync(HttpMethod.Get, "/api/me/plan", cookieUser: cookie, deviceToken: bearer))
                .StatusCode);
            Assert.Equal(HttpStatusCode.OK,
                (await api.SendAsync(HttpMethod.Get, "/api/me", cookieUser: cookie, deviceToken: bearer)).StatusCode);
            Assert.Equal(HttpStatusCode.OK,
                (await api.SendAsync(HttpMethod.Get, "/api/me/features", cookieUser: cookie, deviceToken: bearer))
                .StatusCode);

            using HttpResponseMessage prepared = await api.SendAsync(HttpMethod.Post,
                $"/api/clips/categories/{book}/videos?videoTitle={title}&fileSize=1048576&md5Hash={Guid.NewGuid():N}",
                cookieUser: cookie, deviceToken: bearer);
            Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
            using JsonDocument clip = JsonDocument.Parse(await prepared.Content.ReadAsStringAsync());
            JsonElement upload = clip.RootElement.GetProperty("upload");
            Assert.Equal("s3-multipart", upload.GetProperty("protocol").GetString());
            string uploadId = upload.GetProperty("multipart").GetProperty("upload_id").GetString()!;
            string clipId = clip.RootElement.GetProperty("clip_id").GetString()!;

            Assert.Equal(HttpStatusCode.OK,
                (await api.SendAsync(HttpMethod.Post, $"/api/clips/videos/{clipId}/upload/parts", cookieUser: cookie,
                    deviceToken: bearer, json: new { upload_id = uploadId, part_numbers = new[] { 1 } })).StatusCode);
            Assert.Equal(HttpStatusCode.OK,
                (await api.SendAsync(HttpMethod.Get, $"/api/clips/videos/{clipId}/upload/parts?uploadId={uploadId}",
                    cookieUser: cookie, deviceToken: bearer)).StatusCode);
            using HttpResponseMessage complete = await api.SendAsync(HttpMethod.Post,
                $"/api/clips/videos/{clipId}/upload/complete", cookieUser: cookie, deviceToken: bearer,
                json: new { upload_id = uploadId, parts = Array.Empty<object>() });
            Assert.NotEqual(HttpStatusCode.Unauthorized, complete.StatusCode);
            Assert.NotEqual(HttpStatusCode.Forbidden, complete.StatusCode);

            Assert.Equal(HttpStatusCode.OK,
                (await api.SendAsync(HttpMethod.Delete, $"/api/clips/videos/{clipId}", cookieUser: cookie,
                    deviceToken: bearer)).StatusCode);
        }
    }

    [PostgresFact]
    public async Task ADeviceToken_CantDeleteAClipThatHasUploaded()
    {
        await using DeviceApi api = await StartAsync();
        Guid user = await api.AddUserAsync();
        Guid stranger = await api.AddUserAsync("stranger");
        Guid book = await api.AddBookAsync(user, "Apex Legends");
        string token = await api.SignInDeviceAsync(user);
        Guid ready = await api.AddClipAsync(user, book, "ready");
        Guid uploaded = await api.AddClipAsync(user, book, "uploaded");
        Guid strangers = await api.AddClipAsync(stranger, await api.AddBookAsync(stranger, "Valorant"),
            "awaiting_upload");

        using HttpResponseMessage readyByToken = await api.SendAsync(HttpMethod.Delete, $"/api/clips/videos/{ready}",
            deviceToken: token);
        using HttpResponseMessage uploadedByToken = await api.SendAsync(HttpMethod.Delete,
            $"/api/clips/videos/{uploaded}", deviceToken: token);
        using HttpResponseMessage strangersByToken = await api.SendAsync(HttpMethod.Delete,
            $"/api/clips/videos/{strangers}", deviceToken: token);
        Assert.Equal(HttpStatusCode.Forbidden, readyByToken.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, uploadedByToken.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, strangersByToken.StatusCode);
        Assert.Equal(3, await api.Connection.ExecuteScalarAsync<int>("SELECT count(*) FROM clip"));

        using HttpResponseMessage readyByCookie = await api.SendAsync(HttpMethod.Delete, $"/api/clips/videos/{ready}",
            cookieUser: user);
        Assert.Equal(HttpStatusCode.OK, readyByCookie.StatusCode);
    }

    [PostgresFact]
    public async Task TheVersionGate_RefusesOnlyOlderUploaders_AndAllowsMonitor()
    {
        await using DeviceApi api = await StartAsync(new Dictionary<string, string?>
        {
            ["Uploader:MinimumVersion"] = "1.2.0"
        });
        Guid user = await api.AddUserAsync();
        string token = await api.SignInDeviceAsync(user);

        using HttpResponseMessage old = await api.SendAsync(HttpMethod.Get, "/api/me/plan", deviceToken: token,
            client: "uploader/1.1.9");
        Assert.Equal((HttpStatusCode)426, old.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await old.Content.ReadAsStringAsync());
        Assert.Equal("client_too_old", body.RootElement.GetProperty("error").GetString());
        Assert.Equal("1.2.0", body.RootElement.GetProperty("minimum_version").GetString());

        // Even before signing in, so an old app is told to update instead of failing to sign in.
        using HttpResponseMessage authorize = await api.SendAsync(HttpMethod.Post, "/api/devices/authorize",
            json: new { device_name = "Gaming PC" }, client: "uploader/1.0.0");
        Assert.Equal((HttpStatusCode)426, authorize.StatusCode);

        Assert.Equal(HttpStatusCode.OK,
            (await api.SendAsync(HttpMethod.Get, "/api/me/plan", deviceToken: token, client: "uploader/1.2.0"))
            .StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await api.SendAsync(HttpMethod.Get, "/api/me/plan", deviceToken: token, client: "uploader/1.10.0"))
            .StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await api.SendAsync(HttpMethod.Get, "/api/me/plan", deviceToken: token, client: "monitor/0.1.0"))
            .StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await api.SendAsync(HttpMethod.Get, "/api/me/plan", cookieUser: user)).StatusCode);
    }

    [PostgresFact]
    public async Task TokenUsageDebounceAndStaleSweep_RecordOnceAnHourAndCleanUpExpiredOrUnused()
    {
        await using DeviceApi api = await StartAsync();
        Guid user = await api.AddUserAsync();

        // Usage recording is debounced to at most once an hour.
        string fresh = await api.SignInDeviceAsync(user, "Gaming PC");
        await api.Connection.ExecuteAsync("UPDATE device_token SET last_used_at = now() - interval '2 hours'");

        using (await api.SendAsync(HttpMethod.Get, "/api/me/plan", deviceToken: fresh, client: "uploader/1.0.3"))
        {
        }

        (DateTime lastUsed, string? version) = await api.Connection
            .QuerySingleAsync<(DateTime, string?)>("SELECT last_used_at, client_version FROM device_token");
        Assert.True(lastUsed > DateTime.UtcNow.AddMinutes(-5));
        Assert.Equal("uploader/1.0.3", version);

        using (await api.SendAsync(HttpMethod.Get, "/api/me/plan", deviceToken: fresh, client: "uploader/1.0.4"))
        {
        }

        Assert.Equal("uploader/1.0.3",
            await api.Connection.ExecuteScalarAsync<string>("SELECT client_version FROM device_token"));

        // Sweep deletes expired authorizations and revokes + deletes unused/signed-out tokens.
        string stale = await api.SignInDeviceAsync(user, "Old laptop");
        string removed = await api.SignInDeviceAsync(user, "Signed out");
        using (await api.SendAsync(HttpMethod.Delete, "/api/devices/current", deviceToken: removed))
        {
        }

        await api.Connection.ExecuteAsync(
            "UPDATE device_token SET last_used_at = now() - interval '91 days' WHERE name = 'Old laptop'");
        DeviceAuthorizationJson waiting = await AuthorizeAsync(api);
        await AuthorizeAsync(api);
        await api.Connection.ExecuteAsync("""
            UPDATE device_authorization SET expires_at = now() - interval '1 minute'
            WHERE user_code <> @code
            """, new { code = waiting.user_code.Replace("-", "") });

        await using (AsyncServiceScope scope = api.Services.CreateAsyncScope())
        {
            DeviceSweepResult swept = await scope.ServiceProvider.GetRequiredService<DeviceTokenSweeper>().SweepAsync();
            Assert.Equal(1, swept.ExpiredRequests);
            Assert.Equal(1, swept.RevokedTokens);
        }

        Assert.Equal(1, await api.Connection.ExecuteScalarAsync<int>("SELECT count(*) FROM device_authorization"));
        Assert.Equal(["Gaming PC"], await api.Connection.QueryAsync<string>("SELECT name FROM device_token"));
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.SendAsync(HttpMethod.Get, "/api/me/plan", deviceToken: stale)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await api.SendAsync(HttpMethod.Get, "/api/me/plan", deviceToken: fresh)).StatusCode);
    }

    private static async Task<DeviceAuthorizationJson> AuthorizeAsync(DeviceApi api)
    {
        using HttpResponseMessage authorize = await api.SendAsync(HttpMethod.Post, "/api/devices/authorize",
            json: new { device_name = "Gaming PC" });
        authorize.EnsureSuccessStatusCode();
        return (await authorize.Content.ReadFromJsonAsync<DeviceAuthorizationJson>())!;
    }

    private static async Task<string> PollErrorAsync(DeviceApi api, string deviceCode)
    {
        using HttpResponseMessage response = await api.SendAsync(HttpMethod.Post, "/api/devices/token",
            json: new { device_code = deviceCode });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DeviceTokenErrorJson>())!.error;
    }

    /// <summary>Moves the last poll back past the interval, instead of waiting it out.</summary>
    private static Task PassPollIntervalAsync(DeviceApi api) =>
        api.Connection.ExecuteAsync("UPDATE device_authorization SET last_polled_at = now() - interval '1 minute'");
}
