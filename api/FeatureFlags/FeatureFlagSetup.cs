using FeatBit.Sdk.Server.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PostHog;
using PostHog.Config;

namespace Reelshelf.FeatureFlags;

/// <summary>
/// PostHog's settings (<c>PostHog:*</c>), set on prod only: the free plan has one project. Null without a project
/// token. A token without the secret key (a Project Secret API Key, for local flag evaluation) fails startup, since the
/// SDK would otherwise ask PostHog on every check. People are sent only with the project id and a Personal API Key
/// with <c>person:write</c> (<see cref="SyncsPeople"/>), which deleting them with their accounts needs; without them
/// flags still work.
/// </summary>
public sealed record PostHogSettings(
    string ProjectToken,
    string SecretKey,
    string? ProjectId,
    string? PersonalApiKey,
    Uri HostUrl,
    Uri ApiHostUrl,
    TimeSpan PersonSyncInterval)
{
    /// <summary>EU Cloud's ingestion host (ADR-0009); the SDK's own default is the US host.</summary>
    public static readonly Uri DefaultHostUrl = new("https://eu.i.posthog.com");

    /// <summary>EU Cloud's app and REST API host, where people are deleted.</summary>
    public static readonly Uri DefaultApiHostUrl = new("https://eu.posthog.com");

    /// <summary>How often the person sync looks for accounts whose properties changed; a change of access wakes it sooner.</summary>
    public static readonly TimeSpan DefaultPersonSyncInterval = TimeSpan.FromMinutes(15);

    public static PostHogSettings? FromConfiguration(IConfigurationSection section)
    {
        string? token = section["ProjectToken"];
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        string secretKey = Require(section, "SecretKey", "which local flag evaluation needs");

        return new PostHogSettings(
            token.Trim(),
            secretKey,
            Optional(section, "ProjectId"),
            Optional(section, "PersonalApiKey"),
            Url(section, "HostUrl") ?? DefaultHostUrl,
            Url(section, "ApiHostUrl") ?? DefaultApiHostUrl,
            section.GetValue<TimeSpan?>("PersonSyncInterval") ?? DefaultPersonSyncInterval);
    }

    /// <summary>Whether accounts are identified to PostHog: only when their people can be deleted too.</summary>
    public bool SyncsPeople => ProjectId is not null && PersonalApiKey is not null;

    private static string? Optional(IConfigurationSection section, string key)
    {
        string? value = section[key];
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string Require(IConfigurationSection section, string key, string why)
    {
        string? value = section[key];
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"PostHog:ProjectToken is set without PostHog:{key}, {why}.");
        }

        return value.Trim();
    }

    private static Uri? Url(IConfigurationSection section, string key)
    {
        string? value = section[key];
        return string.IsNullOrWhiteSpace(value) ? null : new Uri(value);
    }
}

public static class FeatureFlagSetup
{
    /// <summary>
    /// Each download of the definitions is billed as 10 flag requests, so polling every 5 minutes (about 86,400 a month)
    /// keeps one instance well inside the free plan's million; the SDK's 30 seconds would use about 864,000.
    /// </summary>
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Registers the flag service. FeatBit where <c>FeatBit:EnvSecret</c> is set, whatever PostHog's settings say;
    /// otherwise PostHog where <c>PostHog:ProjectToken</c> is, which is prod alone (one project on the free plan).
    /// Anywhere else every flag is off unless <c>FeatureFlags:Overrides</c> turns it on. Nothing is sent to PostHog
    /// unless it is the one in use.
    /// </summary>
    public static void AddFeatureFlags(this WebApplicationBuilder builder)
    {
        builder.Services.Configure<FeatureFlagOptions>(builder.Configuration.GetSection(FeatureFlagOptions.SectionName));
        builder.Services.AddScoped<IFeatureFlagSubjects, FeatureFlagSubjects>();
        builder.Services.AddScoped<FeatureFlagService>();
        // Admins previewing flags in one browser: a cookie, read on each request that checks a flag.
        builder.Services.AddHttpContextAccessor();
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<FeatureFlagPreviewCookie>();
        builder.Services.AddScoped<IFeatureFlagPreview, FeatureFlagPreview>();
        builder.Services.AddSingleton<PostHogPersonSyncSignal>();

        // Generating the OpenAPI document needs no flags, whatever is configured.
        bool generatingOpenApi = builder.Environment.IsEnvironment("OpenApi");
        IConfigurationSection posthog = builder.Configuration.GetSection("PostHog");
        if (!generatingOpenApi &&
            FeatBitSettings.FromConfiguration(builder.Configuration.GetSection(FeatBitSettings.SectionName)) is
                { } featbit)
        {
            builder.AddFeatBitFlags(featbit);
        }
        else if (!generatingOpenApi && PostHogSettings.FromConfiguration(posthog) is { } settings)
        {
            builder.AddPostHogFlags(settings, posthog);
        }
        else
        {
            builder.Services.AddSingleton<IFeatureFlagEvaluator, NoFeatureFlagEvaluator>();
            builder.Services.AddSingleton<IPostHogPeople, NoPostHogPeople>();
        }
    }

    private static void AddFeatBitFlags(this WebApplicationBuilder builder, FeatBitSettings settings)
    {
        builder.Services.AddSingleton(settings);
        // Connects as the host starts, waiting up to FeatBit:StartWaitTime, and closes as it stops.
        builder.Services.AddFeatBit(settings.ToOptions());
        builder.Services.AddSingleton<FeatBitSnapshotStore>();
        builder.Services.AddHttpClient(FeatBitSnapshotSyncService.HttpClientName,
            client => client.Timeout = TimeSpan.FromSeconds(10));
        builder.Services.AddHostedService<FeatBitSnapshotSyncService>();
        builder.Services.AddSingleton<IFeatureFlagEvaluator, FeatBitFeatureFlagEvaluator>();
        builder.Services.AddSingleton<IPostHogPeople, NoPostHogPeople>();
        builder.Services.AddHealthChecks().AddCheck<FeatBitHealthCheck>("featbit");
    }

    private static void AddPostHogFlags(this WebApplicationBuilder builder, PostHogSettings settings,
        IConfigurationSection posthog)
    {
        builder.Services.AddSingleton(settings);
        builder.Services.AddPostHog(options => options
            .UseConfigurationSection(posthog)
            .PostConfigure(sdk =>
            {
                sdk.HostUrl = settings.HostUrl;
                // The SDK reads PostHog:PersonalApiKey as an old name for its secret key; flags use the project's.
                sdk.SecretKey = settings.SecretKey;
                if (string.IsNullOrWhiteSpace(posthog["FeatureFlagPollInterval"]))
                {
                    sdk.FeatureFlagPollInterval = DefaultPollInterval;
                }
            }));
        builder.Services.AddSingleton<IFeatureFlagEvaluator, PostHogFeatureFlagEvaluator>();

        if (!settings.SyncsPeople)
        {
            builder.Services.AddSingleton<IPostHogPeople, NoPostHogPeople>();
            builder.Services.AddHostedService<PostHogPersonSyncOffWarning>();
            return;
        }

        builder.Services.AddHttpClient<IPostHogPeople, PostHogPeopleClient>(PostHogPeopleClient.HttpClientName,
            client => client.Timeout = TimeSpan.FromSeconds(30));
        builder.Services.AddScoped<IPostHogPersonStore, PostHogPersonStatements>();
        builder.Services.AddScoped<PostHogPersonSync>();
        builder.Services.AddHostedService<PostHogPersonSyncService>();
    }
}

/// <summary>Says at startup that PostHog is configured for flags but sends no people, and what turns that on.</summary>
public sealed class PostHogPersonSyncOffWarning(ILogger<PostHogPersonSyncOffWarning> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        logger.LogWarning(
            "PostHog:ProjectId or PostHog:PersonalApiKey isn't set, so accounts aren't identified to PostHog and its UI " +
            "won't list the role, tier and granted_tier properties; flags still work");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
