using Microsoft.AspNetCore.Authentication;
using Reelshelf.Auth;

namespace Reelshelf.Devices;

public static class DeviceSetup
{
    /// <summary>
    /// Device sign-in (ADR-0010): the <c>DeviceToken</c> scheme, the clients' version gate options and the daily sweep
    /// (never in <c>OpenApi</c>). The policies that accept it are in <see cref="AuthorizationPolicies"/>.
    /// </summary>
    public static void AddDevices(this WebApplicationBuilder builder)
    {
        builder.Services.Configure<DeviceOptions>(builder.Configuration.GetSection(DeviceOptions.SectionName));
        builder.Services.Configure<UploaderOptions>(builder.Configuration.GetSection(UploaderOptions.SectionName));
        builder.Services.Configure<IosAppOptions>(builder.Configuration.GetSection(IosAppOptions.SectionName));
        builder.Services.Configure<AndroidAppOptions>(builder.Configuration.GetSection(AndroidAppOptions.SectionName));
        builder.Services.AddScoped<DeviceStatements>();
        builder.Services.AddScoped<DeviceSignInService>();
        builder.Services.AddScoped<DeviceTokenSweeper>();

        builder.Services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, DeviceTokenAuthentication>(
                DeviceTokenAuthentication.SchemeName, configureOptions: null);

        if (!builder.Environment.IsEnvironment("OpenApi"))
        {
            builder.Services.AddHostedService<DeviceTokenSweepService>();
        }
    }

    /// <summary>The uploader's and the phone apps' version gate, before anything else under <c>/api</c> runs.</summary>
    public static IApplicationBuilder UseClientVersionGate(this IApplicationBuilder app) =>
        app.UseMiddleware<ClientVersionGate>();
}
