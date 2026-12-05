using Microsoft.AspNetCore.Authentication;
using Reelshelf.Auth;

namespace Reelshelf.AppSessions;

public static class AppSessionSetup
{
    /// <summary>
    /// The iOS and Android apps' sign-in (issue #397): the <c>AppSession</c> scheme, its statements and service, and
    /// every authorization policy (<see cref="AuthorizationPolicies"/>), whose default accepts app sessions beside the
    /// site cookie. The daily device sweep also tidies app sessions and codes.
    /// </summary>
    public static void AddAppSessions(this WebApplicationBuilder builder)
    {
        builder.Services.AddScoped<AppSessionStatements>();
        builder.Services.AddScoped<IAppSessionRevoker>(provider => provider.GetRequiredService<AppSessionStatements>());
        builder.Services.AddScoped<AppSessionService>();

        builder.Services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, AppSessionAuthentication>(
                AppSessionAuthentication.SchemeName, configureOptions: null);
        builder.Services.AddAuthorizationBuilder().AddReelshelfPolicies();
    }
}
