using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Reelshelf.Billing;
using Reelshelf.Discord.DiscordActivity;
using Reelshelf.FeatureFlags;
using Reelshelf.Plans;
using Xunit;

namespace Reelshelf.Test.Architecture;

/// <summary>
/// Executable checks for repository-wide architectural and cross-stack invariants that previously lived only as prose.
/// </summary>
public sealed class RepoInvariantsTests
{
    [Fact]
    public async Task EveryEndpoint_DeclaresExplicitAuthorizationOrAllowAnonymous_AndUsesExpectedPrefix()
    {
        await using WebApplication app = BuildOpenApiApp();

        List<RouteEndpoint> endpoints = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .ToList();

        Assert.NotEmpty(endpoints);

        List<string> missingAuth = [];
        List<string> unexpectedPrefix = [];

        foreach (RouteEndpoint endpoint in endpoints)
        {
            string pattern = endpoint.RoutePattern.RawText ?? "";
            string normalized = "/" + pattern.TrimStart('/');

            bool isOpenApi = normalized.StartsWith("/openapi", StringComparison.OrdinalIgnoreCase);
            bool isAllowedPrefix =
                normalized.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) ||
                normalized.Equals("/api", StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith("/auth/", StringComparison.OrdinalIgnoreCase) ||
                // The phone apps' association files, where Apple and Android look for them.
                normalized.StartsWith("/.well-known/", StringComparison.OrdinalIgnoreCase) ||
                normalized.Equals("/health", StringComparison.OrdinalIgnoreCase) ||
                isOpenApi;

            if (!isAllowedPrefix)
            {
                unexpectedPrefix.Add($"{endpoint.DisplayName} ({normalized})");
            }

            if (isOpenApi)
            {
                continue;
            }

            bool hasAuthorize = endpoint.Metadata.GetMetadata<IAuthorizeData>() is not null;
            bool hasAllowAnonymous = endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;
            if (!hasAuthorize && !hasAllowAnonymous)
            {
                missingAuth.Add($"{endpoint.DisplayName} ({normalized})");
            }
        }

        Assert.Empty(missingAuth);
        Assert.Empty(unexpectedPrefix);
    }

    [Fact]
    public async Task OpenApiEnvironment_DisablesAllReelshelfBackgroundServices()
    {
        await using WebApplication app = BuildOpenApiApp();

        List<string> reelshelfBackgroundServices = app.Services
            .GetServices<IHostedService>()
            .Where(service => service is BackgroundService)
            .Select(service => service.GetType().FullName ?? service.GetType().Name)
            .Where(name => name.StartsWith("Reelshelf.", StringComparison.Ordinal))
            .ToList();

        Assert.Empty(reelshelfBackgroundServices);
    }

    [Fact]
    public async Task ApiJsonSerialization_UsesSnakeCaseLower()
    {
        await using WebApplication app = BuildOpenApiApp();

        JsonOptions options = app.Services.GetRequiredService<IOptions<JsonOptions>>().Value;
        Assert.Equal(JsonNamingPolicy.SnakeCaseLower, options.SerializerOptions.PropertyNamingPolicy);
    }

    [Fact]
    public async Task InternalWorkerWebhookAndWellKnownEndpoints_AreExcludedFromOpenApi()
    {
        await using WebApplication app = BuildOpenApiApp();

        List<RouteEndpoint> internalEndpoints = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint =>
            {
                string path = "/" + (endpoint.RoutePattern.RawText ?? "").TrimStart('/');
                return path.StartsWith("/api/worker", StringComparison.OrdinalIgnoreCase) ||
                       path.Equals("/api/billing/webhook", StringComparison.OrdinalIgnoreCase) ||
                       path.Equals("/auth/apple/notifications", StringComparison.OrdinalIgnoreCase) ||
                       path.StartsWith("/.well-known/", StringComparison.OrdinalIgnoreCase);
            })
            .ToList();

        Assert.NotEmpty(internalEndpoints);
        Assert.All(internalEndpoints, endpoint =>
        {
            IExcludeFromDescriptionMetadata? excluded = endpoint.Metadata.GetMetadata<IExcludeFromDescriptionMetadata>();
            Assert.True(excluded?.ExcludeFromDescription == true,
                $"Endpoint {endpoint.RoutePattern.RawText} must call ExcludeFromDescription() so it stays out of OpenAPI.");
        });
    }

    [Fact]
    public void FrontendPlanLimits_MatchApiTierLimits()
    {
        string source = File.ReadAllText(Path.Combine(RepositoryRoot(), "frontend", "src", "copy", "planLimits.ts"));

        AssertTierMatches(source, "free", TierLimits.For(AccountTier.Free));
        AssertTierMatches(source, "plus", TierLimits.For(AccountTier.Plus));
        AssertTierMatches(source, "pro", TierLimits.For(AccountTier.Pro));

        Match minBillableMatch = Regex.Match(source, @"minBillableClipSeconds:\s*(\d+)");
        Assert.True(minBillableMatch.Success, "minBillableClipSeconds not found in frontend/src/copy/planLimits.ts");
        Assert.Equal(TierLimits.MinBillableClipSeconds, int.Parse(minBillableMatch.Groups[1].Value));

        Match multipleMatch = Regex.Match(source, @"fairUseMultiple:\s*(\d+)");
        Assert.True(multipleMatch.Success, "fairUseMultiple not found in frontend/src/copy/planLimits.ts");
        int fairUseMultiple = int.Parse(multipleMatch.Groups[1].Value);

        foreach (AccountTier tier in new[] { AccountTier.Free, AccountTier.Plus, AccountTier.Pro })
        {
            TierLimits limits = TierLimits.For(tier);
            Assert.Equal(limits.MaxTotalSeconds * fairUseMultiple, limits.MaxNewSecondsPer30Days);
        }
    }

    [Fact]
    public void FrontendFeatureFlagKeys_MatchApiFeatureFlagKeys()
    {
        string source = File.ReadAllText(Path.Combine(
            RepositoryRoot(), "frontend", "src", "shared", "services", "featureFlags.ts"));

        Match arrayMatch = Regex.Match(source, @"export const featureFlagKeys\s*=\s*\[(?<body>[\s\S]*?)\]\s*as const;");
        Assert.True(arrayMatch.Success, "featureFlagKeys array not found in featureFlags.ts");

        List<string> frontendKeys = Regex.Matches(arrayMatch.Groups["body"].Value, @"""([^""]+)""")
            .Select(match => match.Groups[1].Value)
            .ToList();

        Assert.Equal(FeatureFlagKeys.All, frontendKeys);
    }

    [Fact]
    public void ActivityReactionEmoji_MatchesWatchRoomReactionEmoji()
    {
        string source = File.ReadAllText(Path.Combine(
            RepositoryRoot(), "frontend", "src", "components", "Activity", "domain.ts"));

        Match arrayMatch = Regex.Match(source, @"export const reactionEmoji\s*=\s*\[(?<body>[^\]]+)\]\s*as const;");
        Assert.True(arrayMatch.Success, "reactionEmoji array not found in Activity/domain.ts");

        List<string> frontendEmoji = Regex.Matches(arrayMatch.Groups["body"].Value, @"""([^""]+)""")
            .Select(match => match.Groups[1].Value)
            .ToList();

        Assert.Equal(WatchRoom.ReactionEmoji, frontendEmoji);
    }

    [Fact]
    public void Migrations_FollowSequentialEvolveNamingFromV16_AndDisableErase()
    {
        string migrationsDir = Path.Combine(RepositoryRoot(), "migrations", "db", "migrations");
        List<string> files = Directory.GetFiles(migrationsDir, "*.sql")
            .Select(Path.GetFileName)
            .Where(name => name is not null)
            .Cast<string>()
            .ToList();

        Assert.NotEmpty(files);

        Regex pattern = new(@"^V(?<version>\d+)__[a-z0-9_]+\.sql$", RegexOptions.Compiled);
        List<int> versions = [];
        foreach (string file in files)
        {
            Match match = pattern.Match(file);
            Assert.True(match.Success, $"Migration file '{file}' must match V<n>__<snake_case>.sql.");
            versions.Add(int.Parse(match.Groups["version"].Value));
        }

        versions.Sort();
        Assert.Equal(16, versions[0]);
        Assert.Equal(versions.Count, versions.Distinct().Count());
        for (int i = 1; i < versions.Count; i++)
        {
            Assert.Equal(versions[i - 1] + 1, versions[i]);
        }

        string runnerProgram = File.ReadAllText(Path.Combine(RepositoryRoot(), "migrations", "Program.cs"));
        Assert.Contains("IsEraseDisabled = true", runnerProgram);
        Assert.Contains("Refusing to run migrations against a non-empty database with no Evolve metadata.", runnerProgram);
    }

    [Fact]
    public void StoreProductId_MatchesAcrossFrontendAndDesktop()
    {
        string root = RepositoryRoot();
        string deviceCopy = File.ReadAllText(Path.Combine(root, "frontend", "src", "copy", "device.ts"));
        string desktopLinks = File.ReadAllText(Path.Combine(root, "desktop", "app", "src", "links.rs"));

        Match desktopMatch = Regex.Match(desktopLinks, @"pub const STORE_PRODUCT_ID:\s*&str\s*=\s*""([^""]+)""");
        Assert.True(desktopMatch.Success, "STORE_PRODUCT_ID not found in desktop/app/src/links.rs");
        string productId = desktopMatch.Groups[1].Value;

        Assert.Contains($"https://apps.microsoft.com/detail/{productId}", deviceCopy);
    }

    [Fact]
    public async Task PlaylistsApi_UsesPlaylistNotCollectionInSymbolsAndRoutes()
    {
        List<string> violations = [];

        foreach (Type type in typeof(Reelshelf.Playlists.PlaylistEndpoints).Assembly.GetTypes())
        {
            if (type.Namespace is null || !type.Namespace.StartsWith("Reelshelf.Playlists", StringComparison.Ordinal))
            {
                continue;
            }

            if (type.Name.Contains("Collection", StringComparison.OrdinalIgnoreCase))
            {
                violations.Add($"Type {type.FullName}");
            }

            foreach (System.Reflection.MemberInfo member in type.GetMembers(
                         System.Reflection.BindingFlags.Public |
                         System.Reflection.BindingFlags.NonPublic |
                         System.Reflection.BindingFlags.Instance |
                         System.Reflection.BindingFlags.Static |
                         System.Reflection.BindingFlags.DeclaredOnly))
            {
                if (member.Name.Contains("Collection", StringComparison.OrdinalIgnoreCase))
                {
                    violations.Add($"Member {type.Name}.{member.Name}");
                }
            }
        }

        await using WebApplication app = BuildOpenApiApp();
        foreach (RouteEndpoint endpoint in ((IEndpointRouteBuilder)app).DataSources
                     .SelectMany(source => source.Endpoints)
                     .OfType<RouteEndpoint>())
        {
            string pattern = endpoint.RoutePattern.RawText ?? "";
            if (pattern.Contains("collection", StringComparison.OrdinalIgnoreCase))
            {
                violations.Add($"Route {pattern}");
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void AwsSdkPackages_ShareTheSameMajorMinorVersionLine()
    {
        string root = RepositoryRoot();
        List<(string Project, string Package, string Version, string MajorMinor)> references = [];

        foreach (string csproj in Directory.GetFiles(root, "*.csproj", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, csproj);
            if (relative.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
                relative.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            XDocument doc = XDocument.Load(csproj);
            foreach (XElement pkg in doc.Descendants("PackageReference"))
            {
                string? include = pkg.Attribute("Include")?.Value;
                string? version = pkg.Attribute("Version")?.Value;
                if (include is null || version is null || !include.StartsWith("AWSSDK.", StringComparison.Ordinal))
                {
                    continue;
                }

                string[] parts = version.Split('.');
                Assert.True(parts.Length >= 2, $"Expected major.minor version for {include} in {relative}, found '{version}'.");
                references.Add((relative, include, version, $"{parts[0]}.{parts[1]}"));
            }
        }

        Assert.NotEmpty(references);
        List<string> lines = references.Select(r => r.MajorMinor).Distinct(StringComparer.Ordinal).Order().ToList();
        Assert.True(lines.Count == 1,
            "All AWSSDK.* packages must stay on the same major.minor line so AWSSDK.Core and protocol extensions remain binary-compatible. Found: " +
            string.Join(", ", references.Select(r => $"{r.Package} {r.Version} ({r.Project})")));
    }

    private static void AssertTierMatches(string source, string tierKey, TierLimits expected)
    {
        Match match = Regex.Match(
            source,
            $@"{tierKey}:\s*\{{\s*minutes:\s*(?<minutes>[\d_]+),\s*maxClipSeconds:\s*(?<secs>[\d_]+)\s*\}}");
        Assert.True(match.Success, $"Tier '{tierKey}' not found in frontend/src/copy/planLimits.ts");

        int minutes = int.Parse(match.Groups["minutes"].Value.Replace("_", ""));
        int seconds = int.Parse(match.Groups["secs"].Value.Replace("_", ""));
        Assert.Equal(expected.MaxTotalSeconds, minutes * 60);
        Assert.Equal(expected.MaxClipSeconds, seconds);
    }

    private static WebApplication BuildOpenApiApp()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "OpenApi"
        });
        builder.AddReelshelfApi();
        WebApplication app = builder.Build();
        app.UseReelshelfApi();
        app.MapReelshelfApi();
        return app;
    }

    private static string RepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Reelshelf.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Reelshelf.sln not found");
    }
}
