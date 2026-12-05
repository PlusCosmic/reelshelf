using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using StackExchange.Redis;

namespace Reelshelf.Stream;

public static class StreamSetup
{
    /// <summary>
    /// The service's settings (<see cref="StreamSettings"/>, which fail startup when unusable), its parts, the cache
    /// sweep, and the metrics exporter.
    /// </summary>
    public static void AddStream(this WebApplicationBuilder builder)
    {
        StreamSettings settings = builder.Configuration.GetSection(StreamSettings.SectionName).Get<StreamSettings>()
                                  ?? new StreamSettings();
        if (string.IsNullOrEmpty(settings.InternalSecret))
        {
            settings.InternalSecret = builder.Configuration["Worker:Secret"];
        }

        if (string.IsNullOrWhiteSpace(settings.RedisConnectionString))
        {
            settings.RedisConnectionString = builder.Configuration.GetConnectionString("RedisConnectionString")
                                             ?? builder.Configuration["RedisConnectionString"];
        }

        if (settings.Problems() is { Count: > 0 } problems)
        {
            throw new InvalidOperationException(string.Join("; ", problems));
        }

        builder.Services.AddSingleton(settings);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddMetrics();
        builder.Services.AddSingleton<StreamMetrics>();
        builder.Services.AddSingleton<Ffmpeg>();
        builder.Services.AddSingleton<StreamCache>();
        builder.Services.AddSingleton<SourceProbes>();
        builder.Services.AddSingleton<EncodeRegistry>();
        builder.Services.AddSingleton<SegmentService>();
        builder.Services.AddSingleton<DownloadService>();
        builder.Services.AddSingleton<CacheSweeper>();
        builder.Services.AddHostedService<CacheSweepService>();

        if (string.IsNullOrWhiteSpace(settings.RedisConnectionString))
        {
            builder.Services.TryAddSingleton<IChunkLock, LocalChunkLock>();
        }
        else
        {
            string environment = (settings.Environment ?? builder.Environment.EnvironmentName).Trim().ToLowerInvariant();
            builder.Services.TryAddSingleton<IConnectionMultiplexer>(_ =>
            {
                ConfigurationOptions options = ConfigurationOptions.Parse(settings.RedisConnectionString);
                options.AbortOnConnectFail = false;
                return ConnectionMultiplexer.Connect(options);
            });
            builder.Services.TryAddSingleton<IChunkLock>(provider => new RedisChunkLock(
                provider.GetRequiredService<IConnectionMultiplexer>(), $"reelshelf:{environment}:stream:v1:",
                provider.GetRequiredService<ILogger<RedisChunkLock>>()));
        }

        AddExporter(builder, settings.Metrics);
    }

    /// <summary>The endpoints, after deleting partial encodes a stopped process left behind.</summary>
    public static void MapStream(this WebApplication app)
    {
        StreamCache cache = app.Services.GetRequiredService<StreamCache>();
        int deleted = cache.DeletePartials(CacheSweeper.PartialIdleTimeout);
        if (deleted > 0)
        {
            app.Logger.LogInformation("Deleted {Count} partial encodes left from before", deleted);
        }

        app.MapStreamEndpoints();
    }

    /// <summary>The metrics exporter, as the API's (<c>QueueMetrics:Exporter</c>): none, or OTLP.</summary>
    private static void AddExporter(WebApplicationBuilder builder, StreamMetricsSettings metrics)
    {
        string exporter = metrics.Exporter.Trim().ToLowerInvariant();
        if (exporter is "" or "none")
        {
            return;
        }

        if (exporter != "otlp")
        {
            throw new InvalidOperationException($"Stream:Metrics:Exporter must be 'none' or 'otlp', not '{metrics.Exporter}'");
        }

        OtlpExportProtocol? protocol = metrics.Protocol.Trim().ToLowerInvariant() switch
        {
            "" => null,
            "grpc" => OtlpExportProtocol.Grpc,
            "http/protobuf" => OtlpExportProtocol.HttpProtobuf,
            _ => throw new InvalidOperationException(
                $"Stream:Metrics:Protocol must be 'grpc' or 'http/protobuf', not '{metrics.Protocol}'")
        };
        Uri? endpoint = null;
        if (!string.IsNullOrWhiteSpace(metrics.Endpoint) &&
            !Uri.TryCreate(metrics.Endpoint.Trim(), UriKind.Absolute, out endpoint))
        {
            throw new InvalidOperationException($"Stream:Metrics:Endpoint '{metrics.Endpoint}' is not an absolute URL");
        }

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService("reelshelf-stream")
                .AddAttributes([new("deployment.environment.name", builder.Environment.EnvironmentName)]))
            .WithMetrics(meters => meters
                .AddMeter(StreamMetrics.MeterName, "Microsoft.AspNetCore.Hosting", "System.Runtime")
                .AddOtlpExporter((exporterOptions, readerOptions) =>
                {
                    if (endpoint is not null)
                    {
                        exporterOptions.Endpoint = endpoint;
                    }

                    if (protocol is not null)
                    {
                        exporterOptions.Protocol = protocol.Value;
                    }

                    if (!string.IsNullOrWhiteSpace(metrics.Headers))
                    {
                        exporterOptions.Headers = metrics.Headers.Trim();
                    }

                    readerOptions.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds =
                        (int)Math.Max(1000, metrics.ExportInterval.TotalMilliseconds);
                }));
    }
}
