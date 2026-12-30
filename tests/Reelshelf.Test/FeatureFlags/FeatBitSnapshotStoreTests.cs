using System.Text.Json;
using FeatBit.Sdk.Server.Model;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Reelshelf.FeatureFlags;
using Xunit;
using static Reelshelf.Test.FeatureFlags.FeatBitTestData;

namespace Reelshelf.Test.FeatureFlags;

public sealed class FeatBitSnapshotStoreTests : IDisposable
{
    private readonly SnapshotDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task SaveAsync_WritesASnapshotTheNextStartServes_ReplacingTheLastAndLeavingNothingElse()
    {
        FeatBitSnapshotStore store = Store(_directory.File);
        Assert.Null(store.Client);

        Assert.True(await store.SaveAsync(Json(Flag("first", rollout: 1)), CancellationToken.None));
        Assert.True(await store.SaveAsync(Json(Flag("second", rollout: 1)), CancellationToken.None));

        FeatBitSnapshotStore restarted = Store(_directory.File);
        Assert.NotNull(restarted.Client);
        FbUser user = FbUser.Builder("ada").Build();
        Assert.True(restarted.Client.BoolVariation("second", user));
        Assert.False(restarted.Client.BoolVariation("first", user));
        Assert.Equal([_directory.File], _directory.Files());
    }

    [Fact]
    public async Task SaveAsync_KeepsTheSavedSnapshot_WhenTheNewOneHasNoFlagsOrIsMalformed()
    {
        string saved = Json(Flag("saved", rollout: 1));
        _directory.Write(saved);
        FeatBitSnapshotStore store = Store(_directory.File);

        // The evaluation server's answer for an environment with nothing in it is an empty body.
        Assert.False(await store.SaveAsync("", CancellationToken.None));
        Assert.False(await store.SaveAsync(Json(), CancellationToken.None));
        Assert.False(await store.SaveAsync(Json(Flag("archived", isArchived: true)), CancellationToken.None));
        await Assert.ThrowsAnyAsync<JsonException>(() => store.SaveAsync("<html>", CancellationToken.None));

        Assert.Equal(saved, await File.ReadAllTextAsync(_directory.File));
        Assert.Equal([_directory.File], _directory.Files());
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"messageType\":\"data-sync\",\"data\":{\"featureFl")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"data\":{\"eventType\":\"full\",\"featureFlags\":[],\"segments\":[]}}")]
    public void UnusableFile_IsIgnoredWithAWarning(string contents)
    {
        _directory.Write(contents);
        RecordingLoggerProvider logs = new();
        using LoggerFactory loggers = new([logs]);

        FeatBitSnapshotStore store = new(Settings(_directory.File), loggers.CreateLogger<FeatBitSnapshotStore>());

        Assert.Null(store.Client);
        Assert.True(logs.Has(LogLevel.Warning, "ignoring it"));
    }

    [Fact]
    public async Task WithoutAPath_NothingIsLoadedOrSaved()
    {
        FeatBitSnapshotStore store = Store(path: null);

        Assert.False(store.IsEnabled);
        Assert.Null(store.Client);
        Assert.False(await store.SaveAsync(Json(Flag("beta")), CancellationToken.None));
    }

    private static FeatBitSnapshotStore Store(string? path) =>
        new(Settings(path), NullLogger<FeatBitSnapshotStore>.Instance);
}
