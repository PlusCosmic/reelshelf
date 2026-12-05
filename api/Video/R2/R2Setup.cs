using Reelshelf.Video.Transcoding;

namespace Reelshelf.Video.R2;

public static class R2Setup
{
    /// <summary>
    /// Registers the <c>r2</c> video host and its bucket as the transcode jobs' storage when <c>Storage:*</c> or
    /// <c>R2:*</c> is configured; otherwise registers neither, so startup fails outside the <c>OpenApi</c> environment
    /// (<see cref="VideoHostRegistration.AddClipVideoHostRouting"/>) and transcode jobs get no URLs. Call it before
    /// the routing.
    /// </summary>
    public static IServiceCollection AddR2VideoHost(this IServiceCollection services, IConfiguration configuration)
    {
        R2Options? options = R2Options.FromConfiguration(configuration);
        if (options is null)
        {
            services.AddSingleton<ITranscodeStorage, UnconfiguredTranscodeStorage>();
            return services;
        }

        services.AddSingleton(options);
        services.AddSingleton<R2Storage>();
        services.AddSingleton<IUploadProbe, FfprobeUploadProbe>();
        services.AddSingleton<ITranscodeStorage>(provider => provider.GetRequiredService<R2Storage>());
        services.AddClipVideoHost<R2VideoHost, R2MediaUrls>(VideoHostNames.R2);
        services.AddKeyedSingleton<IClipVideoDownloads, R2Downloads>(VideoHostNames.R2);
        services.AddSingleton<IClipMetadataProbe, FfprobeClipMetadataProbe>();
        services.AddScoped<ClipMetadataBackfillStatements>();
        services.AddScoped<ClipMetadataBackfill>();
        return services;
    }
}
