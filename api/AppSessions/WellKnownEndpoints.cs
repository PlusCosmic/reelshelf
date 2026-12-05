using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.HttpResults;
using Reelshelf.Auth.Apple;

namespace Reelshelf.AppSessions;

/// <summary>
/// The association files that let the iOS and Android apps open Reelshelf links: Apple's
/// <c>apple-app-site-association</c> (Universal Links and the https callback of <c>ASWebAuthenticationSession</c>) and
/// Android's <c>assetlinks.json</c> (verified App Links). They cover the app sign-in callback, so only the app can
/// receive its one-time code, and share links. Both come from configuration, answer <c>application/json</c> without a
/// redirect (as Apple and Android require), and 404 until configured. They are for the operating systems, not API
/// clients, so they stay out of the OpenAPI document.
/// </summary>
public static class WellKnownEndpoints
{
    public const string AndroidPackageNameKey = "AppLinks:AndroidPackageName";
    public const string AndroidFingerprintsKey = "AppLinks:AndroidSha256CertFingerprints";

    /// <summary>The paths the apps open: the sign-in callback, and share links.</summary>
    private static readonly string[] AppPaths = ["/auth/app/callback*", "/share/*"];

    public static void MapWellKnownEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup(".well-known");
        group.MapGet("apple-app-site-association", AppleAppSiteAssociation)
            .WithName("AppleAppSiteAssociation")
            .AllowAnonymous()
            .ExcludeFromDescription();
        group.MapGet("assetlinks.json", AssetLinks)
            .WithName("AndroidAssetLinks")
            .AllowAnonymous()
            .ExcludeFromDescription();
    }

    /// <summary>
    /// <c>applinks</c> for the callback and share links, and <c>webcredentials</c>, which an
    /// <c>ASWebAuthenticationSession</c> needs to finish on an https callback. Needs <c>AppleTeamId</c> and
    /// <c>AppleBundleId</c>.
    /// </summary>
    public static Results<ContentHttpResult, NotFound> AppleAppSiteAssociation(IConfiguration configuration)
    {
        string teamId = configuration[AppleConfiguration.TeamIdKey]?.Trim() ?? "";
        string bundleId = configuration[AppleConfiguration.BundleIdKey]?.Trim() ?? "";
        if (teamId.Length == 0 || bundleId.Length == 0)
        {
            return TypedResults.NotFound();
        }

        string appId = $"{teamId}.{bundleId}";
        JsonArray components = [];
        foreach (string path in AppPaths)
        {
            components.Add(new JsonObject { ["/"] = path });
        }

        JsonObject document = new()
        {
            ["applinks"] = new JsonObject
            {
                ["details"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["appIDs"] = new JsonArray { appId },
                        ["components"] = components
                    }
                }
            },
            ["webcredentials"] = new JsonObject { ["apps"] = new JsonArray { appId } }
        };
        return Json(document);
    }

    /// <summary>
    /// The Android app's package and signing certificates, allowed to handle every Reelshelf link. Needs
    /// <c>AppLinks:AndroidPackageName</c> and <c>AppLinks:AndroidSha256CertFingerprints</c> (a list, or one value
    /// separated by commas).
    /// </summary>
    public static Results<ContentHttpResult, NotFound> AssetLinks(IConfiguration configuration)
    {
        string packageName = configuration[AndroidPackageNameKey]?.Trim() ?? "";
        string[] fingerprints = Fingerprints(configuration);
        if (packageName.Length == 0 || fingerprints.Length == 0)
        {
            return TypedResults.NotFound();
        }

        JsonArray certificates = [];
        foreach (string fingerprint in fingerprints)
        {
            certificates.Add(fingerprint);
        }

        JsonArray document =
        [
            new JsonObject
            {
                ["relation"] = new JsonArray { "delegate_permission/common.handle_all_urls" },
                ["target"] = new JsonObject
                {
                    ["namespace"] = "android_app",
                    ["package_name"] = packageName,
                    ["sha256_cert_fingerprints"] = certificates
                }
            }
        ];
        return Json(document);
    }

    private static string[] Fingerprints(IConfiguration configuration)
    {
        IConfigurationSection section = configuration.GetSection(AndroidFingerprintsKey);
        IEnumerable<string> values = section.GetChildren().Any()
            ? section.GetChildren().Select(child => child.Value ?? "")
            : (section.Value ?? "").Split(',');
        return values
            .Select(value => value.Trim())
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    // Written as built: the API's snake_case naming would rename appIDs and the rest.
    private static ContentHttpResult Json(JsonNode document) =>
        TypedResults.Text(document.ToJsonString(), "application/json");
}
