using Reelshelf.Auth;

namespace Reelshelf.FeatureFlags;

/// <summary>
/// Answers 404 from an endpoint whose flag is off for the caller (or, given several, all of them are), as if the endpoint weren't there. Hiding a feature in
/// the frontend isn't enough: its endpoints carry this too. Put it after <c>RequireAuthorization()</c>, so the caller is
/// known.
/// </summary>
public sealed class RequireFeatureFilter(params string[] keys) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (!context.HttpContext.Items.TryGetValue(AuthenticatedUser.HttpContextKey, out object? item) ||
            item is not AuthenticatedUser user)
        {
            return TypedResults.Unauthorized();
        }

        FeatureFlagService flags = context.HttpContext.RequestServices.GetRequiredService<FeatureFlagService>();
        foreach (string key in keys)
        {
            if (await flags.IsEnabledAsync(key, user, context.HttpContext.RequestAborted))
            {
                return await next(context);
            }
        }

        return TypedResults.NotFound();
    }
}

public static class RequireFeatureExtensions
{
    /// <summary>Answers 404 unless the flag is on for the caller.</summary>
    public static TBuilder RequireFeature<TBuilder>(this TBuilder builder, string key)
        where TBuilder : IEndpointConventionBuilder
    {
        if (!FeatureFlagKeys.IsKnown(key))
        {
            throw new ArgumentException($"'{key}' isn't in FeatureFlagKeys.All.", nameof(key));
        }

        return builder.RequireAnyFeature(key);
    }

    /// <summary>Answers 404 unless at least one of the flags is on for the caller.</summary>
    public static TBuilder RequireAnyFeature<TBuilder>(this TBuilder builder, params string[] keys)
        where TBuilder : IEndpointConventionBuilder
    {
        if (keys.Length == 0)
        {
            throw new ArgumentException("Name at least one flag.", nameof(keys));
        }

        foreach (string key in keys)
        {
            if (!FeatureFlagKeys.IsKnown(key))
            {
                throw new ArgumentException($"'{key}' isn't in FeatureFlagKeys.All.", nameof(keys));
            }
        }

        return builder.AddEndpointFilter(new RequireFeatureFilter(keys));
    }
}
