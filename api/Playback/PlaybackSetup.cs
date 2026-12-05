using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Reelshelf.Playback;

public static class PlaybackSetup
{
    /// <summary>
    /// The stream service's signed URLs and cache purge (<see cref="StreamOptions"/>, all optional) and the fallback
    /// counter. Settings that are set but unusable fail startup.
    /// </summary>
    public static void AddPlayback(this WebApplicationBuilder builder)
    {
        IConfigurationSection section = builder.Configuration.GetSection(StreamOptions.SectionName);
        builder.Services.Configure<StreamOptions>(section);
        StreamOptions settings = section.Get<StreamOptions>() ?? new StreamOptions();
        if (settings.Problems() is { Count: > 0 } problems)
        {
            throw new InvalidOperationException(string.Join("; ", problems));
        }

        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddMetrics();
        builder.Services.AddSingleton<PlaybackMetrics>();
        builder.Services.AddSingleton<StreamUrls>();
        builder.Services.AddHttpClient(HttpStreamCachePurger.HttpClientName,
            client => client.Timeout = TimeSpan.FromSeconds(10));
        builder.Services.AddSingleton<IStreamCachePurger, HttpStreamCachePurger>();
    }
}
