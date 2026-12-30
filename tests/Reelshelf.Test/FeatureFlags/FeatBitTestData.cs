using System.Reflection;
using System.Text.Json;
using FeatBit.Sdk.Server;
using FeatBit.Sdk.Server.Options;
using Microsoft.Extensions.Logging;
using Reelshelf.FeatureFlags;

namespace Reelshelf.Test.FeatureFlags;

/// <summary>Flags as FeatBit's evaluation server sends them, over the WebSocket and from <c>latest-all</c> alike.</summary>
internal static class FeatBitTestData
{
    private const string On = "on";
    private const string Off = "off";

    public static string Json(params object[] flags) => JsonSerializer.Serialize(new
    {
        messageType = "data-sync",
        data = new { eventType = "full", featureFlags = flags, segments = Array.Empty<object>() }
    });

    /// <summary>
    /// A boolean flag that is on where <paramref name="property"/> equals <paramref name="value"/>, and for
    /// <paramref name="rollout"/> of everyone else.
    /// </summary>
    public static object Flag(string key, double rollout = 0, string? property = null, string? value = null,
        bool isEnabled = true, bool isArchived = false) => new
    {
        id = Guid.NewGuid(),
        key,
        updatedAt = DateTime.UtcNow,
        variationType = "boolean",
        variations = new[] { new { id = On, value = "true" }, new { id = Off, value = "false" } },
        targetUsers = Array.Empty<object>(),
        rules = property is null
            ? []
            : new object[]
            {
                new
                {
                    id = "rule",
                    name = "rule",
                    conditions = new[] { new { property, op = "Equal", value } },
                    variations = new[] { new { id = On, rollout = new[] { 0d, 1d } } }
                }
            },
        isEnabled,
        disabledVariationId = Off,
        fallthrough = new
        {
            variations = new[]
            {
                new { id = On, rollout = new[] { 0d, rollout } },
                new { id = Off, rollout = new[] { rollout, 1d } }
            }
        },
        isArchived
    };

    public static IFbClient OfflineClient(params object[] flags) =>
        new FbClient(new FbOptionsBuilder().Offline(true).UseJsonBootstrapProvider(Json(flags)).Build());

    public static FeatBitSettings Settings(string? snapshotPath = null) => new("secret",
        new Uri("ws://127.0.0.1:1"), new Uri("http://127.0.0.1:1"), TimeSpan.FromMilliseconds(100), snapshotPath);
}

/// <summary>An online client in whatever state the test gives it, answering from an offline one.</summary>
internal class FakeFbClient : DispatchProxy
{
    private IFbClient? _flags;

    public bool Initialized { get; set; }

    public FbClientStatus Status { get; set; }

    public IFbClient Client => (IFbClient)(object)this;

    public static FakeFbClient With(FbClientStatus status, bool initialized, IFbClient? flags = null)
    {
        FakeFbClient fake = (FakeFbClient)(object)Create<IFbClient, FakeFbClient>();
        (fake.Status, fake.Initialized, fake._flags) = (status, initialized, flags);
        return fake;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
    {
        "get_Initialized" => Initialized,
        "get_Status" => Status,
        nameof(IFbClient.BoolVariation) when Initialized => targetMethod.Invoke(_flags, args),
        _ => throw new NotSupportedException($"{targetMethod?.Name} isn't expected in this state.")
    };
}

/// <summary>A directory of the test's own for snapshots, deleted with everything in it.</summary>
internal sealed class SnapshotDirectory : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"featbit-{Guid.NewGuid():N}");

    /// <summary>In a directory that doesn't exist until something is saved.</summary>
    public string File => Path.Combine(_root, "flags", "snapshot.json");

    public void Write(string contents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File)!);
        System.IO.File.WriteAllText(File, contents);
    }

    public string[] Files() => Directory.GetFiles(_root, "*", SearchOption.AllDirectories);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}

internal sealed class RecordingLoggerProvider : ILoggerProvider, ILogger
{
    private readonly List<(LogLevel Level, string Message)> _entries = [];

    public bool Has(LogLevel level, string text)
    {
        lock (_entries)
        {
            return _entries.Any(entry => entry.Level == level && entry.Message.Contains(text));
        }
    }

    public ILogger CreateLogger(string categoryName) => this;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        lock (_entries)
        {
            _entries.Add((logLevel, formatter(state, exception)));
        }
    }

    public void Dispose()
    {
    }
}
