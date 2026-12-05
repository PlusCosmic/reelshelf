using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Reelshelf.AppSessions;
using Reelshelf.Email;
using Reelshelf.FeatureFlags;
using Reelshelf.Test.Devices;
using Xunit;

namespace Reelshelf.Test.AppSessions;

/// <summary>
/// Helpers for driving the phone apps' sign-in through <see cref="DeviceApi"/>: the browser leg (the external cookie a
/// provider's callback leaves, then <c>/auth/post-login-redirect</c>), PKCE pairs, redeeming codes, and fakes for the
/// <c>mobile-app</c> flag and the mail the API sends.
/// </summary>
internal static class AppSessionApi
{
    public const string Callback = "https://reelshelf.test/auth/app/callback";

    /// <summary>A DeviceApi whose <c>mobile-app</c> flag and mail are the given fakes.</summary>
    public static Task<DeviceApi> StartAsync(MobileAppFlag flag, RecordingEmailSender? mail = null,
        IDictionary<string, string?>? settings = null, Action<IServiceCollection>? configure = null)
    {
        return DeviceApi.StartAsync(settings, services =>
        {
            services.AddSingleton<IFeatureFlagEvaluator>(flag);
            if (mail is not null)
            {
                services.AddSingleton<IEmailSender>(mail);
            }

            configure?.Invoke(services);
        });
    }

    public static (string Verifier, string Challenge) NewPkce()
    {
        string verifier = AppSessionCodes.Base64Url(RandomNumberGenerator.GetBytes(32));
        return (verifier, AppSessionCodes.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    /// <summary>
    /// The end of a browser sign-in an app started: the provider has called back with this identity, and
    /// <c>/auth/post-login-redirect</c> answers. Returns the response (a redirect).
    /// </summary>
    public static async Task<HttpResponseMessage> FinishBrowserSignInAsync(DeviceApi api, string provider,
        string providerUserId, string challenge, string client = AppClients.Ios, string intent = AppAuthIntents.Login,
        string? username = null)
    {
        string cookie = api.ExternalCookieFor(provider, providerUserId, username ?? $"{provider}_{providerUserId}",
            new Dictionary<string, string?>
            {
                ["reelshelf.app_client"] = client,
                ["reelshelf.app_code_challenge"] = challenge,
                ["reelshelf.app_intent"] = intent
            });
        return await api.SendAsync(HttpMethod.Get, "/auth/post-login-redirect", cookie: cookie);
    }

    /// <summary>The query of the app callback a sign-in redirected to.</summary>
    public static Dictionary<string, string> CallbackQuery(HttpResponseMessage redirect)
    {
        Assert.Equal(System.Net.HttpStatusCode.Redirect, redirect.StatusCode);
        string location = redirect.Headers.Location!.ToString();
        Assert.StartsWith(Callback + "?", location);
        return QueryHelpers.ParseQuery(new Uri(location).Query)
            .ToDictionary(pair => pair.Key, pair => pair.Value.ToString());
    }

    /// <summary>A browser sign-in's code, as the app receives it.</summary>
    public static async Task<string> BrowserCodeAsync(DeviceApi api, string provider, string providerUserId,
        string challenge, string client = AppClients.Ios, string intent = AppAuthIntents.Login)
    {
        using HttpResponseMessage redirect =
            await FinishBrowserSignInAsync(api, provider, providerUserId, challenge, client, intent);
        return CallbackQuery(redirect)["code"];
    }

    public static Task<HttpResponseMessage> ExchangeAsync(DeviceApi api, string code, string verifier,
        string deviceName = "Harry's iPhone", string? client = null) =>
        api.SendAsync(HttpMethod.Post, "/api/app/sessions",
            json: new { code, code_verifier = verifier, device_name = deviceName }, client: client);

    /// <summary>An app session for an existing account, minted as a sign-in that ended in the account would.</summary>
    public static async Task<SessionJson> SignInAppAsync(DeviceApi api, Guid userId, string client = AppClients.Ios,
        string deviceName = "Harry's iPhone")
    {
        (string verifier, string challenge) = NewPkce();
        string code;
        await using (AsyncServiceScope scope = api.Services.CreateAsyncScope())
        {
            code = await scope.ServiceProvider.GetRequiredService<AppSessionService>()
                .IssueLoginCode(client, challenge, userId);
        }

        using HttpResponseMessage response = await ExchangeAsync(api, code, verifier, deviceName);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<SessionJson>())!;
    }

    public static async Task<string> ErrorAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ErrorJson>())!.error;

    // Snake case as the API sends it.
#pragma warning disable IDE1006
    public sealed record SessionJson(string token, Guid session_id, string client, string device_name,
        DateTimeOffset created_at);

    public sealed record ErrorJson(string error, string message);

    public sealed record LinkJson(string provider, string outcome);
#pragma warning restore IDE1006
}

/// <summary>The <c>mobile-app</c> flag: on for every account except those switched off here; other flags off.</summary>
internal sealed class MobileAppFlag : IFeatureFlagEvaluator
{
    public ConcurrentDictionary<Guid, bool> Off { get; } = new();

    /// <summary>Off for every account, such as one a sign-in is about to create.</summary>
    public bool OffForEveryone { get; set; }

    public Task<IReadOnlySet<string>> GetEnabledAsync(FeatureFlagSubject subject, IReadOnlyCollection<string> keys,
        CancellationToken cancellationToken)
    {
        IReadOnlySet<string> enabled = keys.Contains(FeatureFlagKeys.MobileApp) && !subject.IsAnonymous &&
                                       !OffForEveryone && !Off.ContainsKey(subject.AccountId)
            ? new HashSet<string> { FeatureFlagKeys.MobileApp }
            : new HashSet<string>();
        return Task.FromResult(enabled);
    }
}

internal sealed class RecordingEmailSender : IEmailSender
{
    public ConcurrentQueue<EmailMessage> Sent { get; } = new();

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        Sent.Enqueue(message);
        return Task.CompletedTask;
    }
}
