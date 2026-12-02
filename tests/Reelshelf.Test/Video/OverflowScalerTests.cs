using System.Diagnostics.Metrics;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Reelshelf.Video.Transcoding;
using Reelshelf.Video.Transcoding.Overflow;
using Xunit;

namespace Reelshelf.Test.Video;

/// <summary>
/// The overflow pool's decision (<see cref="OverflowScaler"/>) against a fake backlog and fake launchers, one pool or
/// several, and its startup checks (<see cref="OverflowSetup"/>).
/// </summary>
public class OverflowScalerTests
{
    private static readonly TimeSpan Old = TimeSpan.FromMinutes(5);

    [Fact]
    public async Task Disabled_NoStorage_EmptyQueue_OrBelowThreshold_StartsNothing()
    {
        Harness disabled = new(o => o.Enabled = false);
        Assert.Equal(OverflowTickOutcome.Disabled, (await disabled.TickAsync()).Outcome);
        Assert.Empty(disabled.Backlog.Requests);
        Assert.Equal(0, disabled.Launcher.ListCalls);

        Harness noStorage = new(storageConfigured: false);
        noStorage.Backlog.Next = new OverflowBacklog(10, Old);
        Assert.Equal(OverflowTickOutcome.NoStorage, (await noStorage.TickAsync()).Outcome);
        Assert.Empty(noStorage.Backlog.Requests);
        Assert.Equal(0, noStorage.Launcher.ListCalls);

        Harness empty = new();
        empty.Backlog.Next = OverflowBacklog.Empty;
        Assert.Equal(OverflowTickOutcome.BelowThreshold, (await empty.TickAsync()).Outcome);
        Assert.Empty(empty.Launcher.StartRequests);

        Harness young = new();
        young.Backlog.Next = new OverflowBacklog(10, TimeSpan.FromSeconds(119));
        OverflowTick tick = await young.TickAsync();
        Assert.Equal(OverflowTickOutcome.BelowThreshold, tick.Outcome);
        Assert.Empty(young.Launcher.StartRequests);
        // The running tasks are still counted, for the gauge.
        Assert.Equal(0, young.Metrics.Running);
    }

    [Fact]
    public async Task PastTheThreshold_RespectsRunningMaxTasksAndMaxStartPerTick()
    {
        Harness basic = new();
        basic.Backlog.Next = new OverflowBacklog(3, TimeSpan.FromMinutes(2));
        basic.Launcher.Running = 1;
        OverflowTick tick = await basic.TickAsync();
        Assert.Equal(OverflowTickOutcome.Started, tick.Outcome);
        Assert.Equal(2, tick.Started);
        Assert.Equal([2], basic.Launcher.StartRequests);
        Assert.Equal(3, basic.Metrics.Running);

        Harness capped = new(o => o.MaxTasks = 4);
        capped.Backlog.Next = new OverflowBacklog(50, Old);
        capped.Launcher.Running = 3;
        Assert.Equal(1, (await capped.TickAsync()).Started);

        capped.Clock.Advance(TimeSpan.FromMinutes(3));
        capped.Launcher.Running = 4;
        Assert.Equal(OverflowTickOutcome.Enough, (await capped.TickAsync()).Outcome);
        Assert.Equal([1], capped.Launcher.StartRequests);

        // More running than the cap (the cap was lowered) still starts nothing.
        capped.Launcher.Running = 6;
        Assert.Equal(OverflowTickOutcome.Enough, (await capped.TickAsync()).Outcome);

        Harness perTick = new(o =>
        {
            o.MaxTasks = 20;
            o.MaxStartPerTick = 3;
        });
        perTick.Backlog.Next = new OverflowBacklog(50, Old);
        Assert.Equal(3, (await perTick.TickAsync()).Started);
    }

    [Theory]
    [InlineData(10, 0, 4, 4, 4)]
    [InlineData(2, 0, 4, 4, 2)]
    [InlineData(10, 2, 8, 3, 3)]
    [InlineData(10, 5, 4, 4, 0)]
    public void TasksToStart_IsTheSmallestOfTheThreeLimits(long pending, int running, int maxTasks, int perTick, int expected)
    {
        OverflowOptions options = new() { MaxTasks = maxTasks, MaxStartPerTick = perTick };
        Assert.Equal(expected, OverflowScaler.TasksToStart(pending, running, options));
    }

    [Fact]
    public async Task Cooldown_BlocksUntilElapsed_AndIsNotStartedWhenNothingStarts()
    {
        Harness noStart = new();
        noStart.Backlog.Next = new OverflowBacklog(10, Old);
        noStart.Launcher.Accept = 0;
        Assert.Equal(0, (await noStart.TickAsync()).Started);
        noStart.Launcher.Accept = int.MaxValue;
        Assert.Equal(4, (await noStart.TickAsync()).Started);

        Harness test = new(o =>
        {
            o.MaxTasks = 10;
            o.MaxStartPerTick = 2;
            o.Cooldown = TimeSpan.FromMinutes(2);
        });
        test.Backlog.Next = new OverflowBacklog(10, Old);
        Assert.Equal(2, (await test.TickAsync()).Started);

        // The new tasks may not be listed yet; the cooldown keeps them from being started twice.
        test.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(OverflowTickOutcome.CoolingDown, (await test.TickAsync()).Outcome);
        test.Clock.Advance(TimeSpan.FromSeconds(89));
        Assert.Equal(OverflowTickOutcome.CoolingDown, (await test.TickAsync()).Outcome);

        test.Clock.Advance(TimeSpan.FromSeconds(1));
        test.Launcher.Running = 2;
        Assert.Equal(2, (await test.TickAsync()).Started);
        Assert.Equal([2, 2], test.Launcher.StartRequests);
    }

    [Fact]
    public async Task BacklogRequest_PassesNormalizedJobTypesAndMaxAttempts()
    {
        Harness all = new(transcoding: new TranscodingOptions { MaxAttempts = 5 });
        await all.TickAsync();
        (int maxAttempts, IReadOnlyList<string> types) = Assert.Single(all.Backlog.Requests);
        Assert.Equal(5, maxAttempts);
        Assert.Empty(types);

        Harness some = new(o => o.JobTypes = "transcode, trim,transcode");
        await some.TickAsync();
        Assert.Equal(["transcode", "trim"], Assert.Single(some.Backlog.Requests).JobTypes);
    }

    [Fact]
    public async Task CountingAndStartingFailures_LogAndRetryWithoutCooldown()
    {
        Harness backlogDown = new();
        backlogDown.Backlog.Error = new InvalidOperationException("database down");
        Assert.Equal(OverflowTickOutcome.CountFailed, (await backlogDown.TickAsync()).Outcome);
        Assert.Equal(0, backlogDown.Launcher.ListCalls);

        Harness countFails = new();
        countFails.Backlog.Next = new OverflowBacklog(10, Old);
        countFails.Launcher.ListError = new InvalidOperationException("throttled");
        OverflowTick failedCount = await countFails.TickAsync();
        Assert.Equal(OverflowTickOutcome.CountFailed, failedCount.Outcome);
        Assert.Empty(countFails.Launcher.StartRequests);
        Assert.Null(countFails.Metrics.Running);

        countFails.Launcher.ListError = null;
        Assert.Equal(4, (await countFails.TickAsync()).Started);

        Harness startFails = new();
        startFails.Backlog.Next = new OverflowBacklog(10, Old);
        startFails.Launcher.StartError = new InvalidOperationException("PERMISSION_DENIED");
        Assert.Equal(OverflowTickOutcome.StartFailed, (await startFails.TickAsync()).Outcome);

        startFails.Launcher.StartError = null;
        startFails.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(4, (await startFails.TickAsync()).Started);
    }

    [Fact]
    public async Task Cancellation_IsPropagated_NotSwallowedAsCountOrStartFailure()
    {
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();

        Harness onBacklog = new();
        onBacklog.Backlog.Error = new OperationCanceledException(cancelled.Token);
        await Assert.ThrowsAsync<OperationCanceledException>(() => onBacklog.Scaler.TickAsync(cancelled.Token));

        Harness onCount = new();
        onCount.Backlog.Next = new OverflowBacklog(5, Old);
        onCount.Launcher.ListError = new OperationCanceledException(cancelled.Token);
        await Assert.ThrowsAsync<OperationCanceledException>(() => onCount.Scaler.TickAsync(cancelled.Token));

        Harness onStart = new();
        onStart.Backlog.Next = new OverflowBacklog(5, Old);
        onStart.Launcher.StartError = new OperationCanceledException(cancelled.Token);
        await Assert.ThrowsAsync<OperationCanceledException>(() => onStart.Scaler.TickAsync(cancelled.Token));
    }

    [Fact]
    public async Task MultiPool_FillsPoolsInOrder_AndHandsShortfallToTheNext()
    {
        Harness twoPools = new(o =>
        {
            o.MaxTasks = 10;
            o.MaxStartPerTick = 10;
            o.Ecs.MaxTasks = 4;
            o.Batch.MaxTasks = 6;
        }, pools: ["ecs", "batch"]);
        twoPools.Backlog.Next = new OverflowBacklog(7, Old);
        twoPools.Launchers["ecs"].Running = 1;

        OverflowTick tick = await twoPools.TickAsync();
        Assert.Equal(OverflowTickOutcome.Started, tick.Outcome);
        Assert.Equal(6, tick.Started);
        Assert.Equal([3], twoPools.Launchers["ecs"].StartRequests);
        Assert.Equal([3], twoPools.Launchers["batch"].StartRequests);
        Assert.Equal(new Dictionary<string, int> { ["ecs"] = 3, ["batch"] = 3 }, tick.StartedByPool);
        Assert.Equal(4, twoPools.Metrics.RunningIn("ecs"));
        Assert.Equal(3, twoPools.Metrics.RunningIn("batch"));
        Assert.Equal(7, twoPools.Metrics.Running);

        Harness threePools = new(o =>
        {
            o.MaxTasks = 12;
            o.MaxStartPerTick = 12;
            o.Ec2.MaxTasks = 4;
            o.Ecs.MaxTasks = 4;
            o.Batch.MaxTasks = 6;
        }, pools: ["ec2", "ecs", "batch"]);
        threePools.Backlog.Next = new OverflowBacklog(11, Old);
        threePools.Launchers["ec2"].Running = 2;
        // EC2 Spot can only place one more this tick; Fargate takes 4, Batch takes the remaining 4.
        threePools.Launchers["ec2"].Accept = 1;

        OverflowTick cascaded = await threePools.TickAsync();
        Assert.Equal(OverflowTickOutcome.Started, cascaded.Outcome);
        Assert.Equal(9, cascaded.Started);
        Assert.Equal([2], threePools.Launchers["ec2"].StartRequests);
        Assert.Equal([4], threePools.Launchers["ecs"].StartRequests);
        Assert.Equal([4], threePools.Launchers["batch"].StartRequests);
        Assert.Equal(new Dictionary<string, int> { ["ec2"] = 1, ["ecs"] = 4, ["batch"] = 4 }, cascaded.StartedByPool);
        Assert.Equal(3, threePools.Metrics.RunningIn("ec2"));
    }

    [Fact]
    public async Task MultiPool_RespectsPerPoolAndOverallCaps()
    {
        OverflowOptions capDefaults = new() { MaxTasks = 7, Ecs = { MaxTasks = 4 }, Ec2 = { MaxTasks = 5 } };
        Assert.Equal(5, capDefaults.MaxTasksFor("ec2"));
        Assert.Equal(4, capDefaults.MaxTasksFor("ecs"));
        Assert.Equal(7, capDefaults.MaxTasksFor("batch"));

        Harness allAtCap = new(o =>
        {
            o.MaxTasks = 20;
            o.MaxStartPerTick = 10;
            o.Ecs.MaxTasks = 4;
            o.Batch.MaxTasks = 6;
        }, pools: ["ecs", "batch"]);
        allAtCap.Backlog.Next = new OverflowBacklog(50, Old);
        allAtCap.Launchers["ecs"].Running = 4;
        allAtCap.Launchers["batch"].Running = 6;
        Assert.Equal(OverflowTickOutcome.Enough, (await allAtCap.TickAsync()).Outcome);
        Assert.Empty(allAtCap.Launchers["ecs"].StartRequests);
        Assert.Empty(allAtCap.Launchers["batch"].StartRequests);

        Harness overallCap = new(o =>
        {
            o.MaxTasks = 5;
            o.MaxStartPerTick = 10;
            o.Ecs.MaxTasks = 4;
            o.Batch.MaxTasks = 6;
        }, pools: ["ecs", "batch"]);
        overallCap.Backlog.Next = new OverflowBacklog(50, Old);
        overallCap.Launchers["batch"].Running = 2;
        OverflowTick limited = await overallCap.TickAsync();
        Assert.Equal(3, limited.Started);
        Assert.Equal([3], overallCap.Launchers["ecs"].StartRequests);
        Assert.Empty(overallCap.Launchers["batch"].StartRequests);
    }

    [Fact]
    public async Task MultiPool_HandlesPoolErrors_UncountablePools_AndMixedZeroPlusThrow()
    {
        // One pool throwing hands its share to the next.
        Harness failover = new(o =>
        {
            o.MaxTasks = 10;
            o.MaxStartPerTick = 10;
            o.Ecs.MaxTasks = 4;
        }, pools: ["ecs", "batch"]);
        failover.Backlog.Next = new OverflowBacklog(3, Old);
        failover.Launchers["ecs"].StartError = new InvalidOperationException("AccessDenied");
        OverflowTick failoverTick = await failover.TickAsync();
        Assert.Equal(OverflowTickOutcome.Started, failoverTick.Outcome);
        Assert.Equal(3, failoverTick.Started);
        Assert.Equal([3], failover.Launchers["batch"].StartRequests);
        Assert.Equal(new Dictionary<string, int> { ["batch"] = 3 }, failoverTick.StartedByPool);

        // Every pool throwing is StartFailed.
        Harness allThrow = new(o => o.MaxTasks = 10, pools: ["ecs", "batch"]);
        allThrow.Backlog.Next = new OverflowBacklog(3, Old);
        allThrow.Launchers["ecs"].StartError = new InvalidOperationException("AccessDenied");
        allThrow.Launchers["batch"].StartError = new InvalidOperationException("PERMISSION_DENIED");
        Assert.Equal(OverflowTickOutcome.StartFailed, (await allThrow.TickAsync()).Outcome);

        // Mixed 0 accepted + throw returns Started=0 without setting a cooldown.
        Harness mixed = new(o => o.MaxTasks = 10, pools: ["ecs", "batch"]);
        mixed.Backlog.Next = new OverflowBacklog(3, Old);
        mixed.Launchers["ecs"].Accept = 0;
        mixed.Launchers["batch"].StartError = new InvalidOperationException("PERMISSION_DENIED");
        OverflowTick mixedTick = await mixed.TickAsync();
        Assert.Equal(OverflowTickOutcome.Started, mixedTick.Outcome);
        Assert.Equal(0, mixedTick.Started);
        mixed.Launchers["ecs"].Accept = int.MaxValue;
        Assert.Equal(3, (await mixed.TickAsync()).Started);

        // A pool that can't be counted is taken as full (4), leaving only 8 - 4 = 4 for Batch.
        Harness uncountable = new(o =>
        {
            o.MaxTasks = 8;
            o.MaxStartPerTick = 10;
            o.Ecs.MaxTasks = 4;
            o.Batch.MaxTasks = 6;
        }, pools: ["ecs", "batch"]);
        uncountable.Backlog.Next = new OverflowBacklog(20, Old);
        uncountable.Launchers["ecs"].ListError = new InvalidOperationException("throttled");
        OverflowTick uncountableTick = await uncountable.TickAsync();
        Assert.Equal(OverflowTickOutcome.Started, uncountableTick.Outcome);
        Assert.Equal(4, uncountableTick.Running);
        Assert.Empty(uncountable.Launchers["ecs"].StartRequests);
        Assert.Equal([4], uncountable.Launchers["batch"].StartRequests);
        Assert.Null(uncountable.Metrics.RunningIn("ecs"));
    }

    [Fact]
    public async Task LauncherReturningOutOfRangeCount_IsClampedToZeroAndAsk()
    {
        Harness negative = new(o => o.MaxTasks = 4);
        negative.Backlog.Next = new OverflowBacklog(3, Old);
        negative.Launcher.RawStartResult = -5;
        OverflowTick negTick = await negative.TickAsync();
        Assert.Equal(OverflowTickOutcome.Started, negTick.Outcome);
        Assert.Equal(0, negTick.Started);
        // Zero clamped starts must not start a cooldown.
        negative.Launcher.RawStartResult = 99;
        OverflowTick overTick = await negative.TickAsync();
        Assert.Equal(OverflowTickOutcome.Started, overTick.Outcome);
        Assert.Equal(3, overTick.Started);
        Assert.Equal(3, negative.Metrics.Running);
    }

    [Fact]
    public async Task Metrics_ReportRunningAndStartedTasks_TaggedWithPool()
    {
        Harness test = new(o =>
        {
            o.MaxTasks = 10;
            o.Ecs.MaxTasks = 1;
        }, pools: ["ecs", "batch"]);
        test.Backlog.Next = new OverflowBacklog(3, Old);
        List<(string Name, long Value, string? Pool)> recorded = [];
        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter == test.Metrics.Meter)
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            string? pool = null;
            foreach (KeyValuePair<string, object?> tag in tags)
            {
                if (tag.Key == OverflowMetrics.PoolTag)
                {
                    pool = tag.Value as string;
                }
            }

            recorded.Add((instrument.Name, value, pool));
        });
        listener.Start();

        listener.RecordObservableInstruments();
        Assert.Empty(recorded);

        await test.TickAsync();
        listener.RecordObservableInstruments();

        Assert.Equal(OverflowMetrics.MeterName, test.Metrics.Meter.Name);
        Assert.Contains(("reelshelf.overflow.tasks_started", 1L, "ecs"), recorded);
        Assert.Contains(("reelshelf.overflow.tasks_started", 2L, "batch"), recorded);
        Assert.Contains(("reelshelf.overflow.tasks_running", 1L, "ecs"), recorded);
        Assert.Contains(("reelshelf.overflow.tasks_running", 2L, "batch"), recorded);
    }

    [Fact]
    public void Setup_IsOffByDefault_AndSkipsOpenApi()
    {
        Assert.False(RegistersTheService(Build(new Dictionary<string, string?>())));
        Assert.False(RegistersTheService(Build(new Dictionary<string, string?> { ["Overflow:Enabled"] = "true" },
            "OpenApi")));
    }

    [Fact]
    public void Setup_SinglePool_RegistersOnlyThatPool_AndIgnoresUnusedPools()
    {
        IServiceCollection batchServices = Build(CompleteSettings());
        Assert.True(RegistersTheService(batchServices));
        using (ServiceProvider batchProvider = batchServices.BuildServiceProvider())
        {
            Assert.Equal("europe-west9", batchProvider.GetRequiredService<IOptions<OverflowOptions>>().Value.Batch.Region);
        }

        // ECS alone needs no Batch settings and ignores an incomplete Ec2 section.
        Dictionary<string, string?> ecsOnly = EcsSettings();
        ecsOnly["Overflow:Enabled"] = "true";
        ecsOnly["Overflow:Pools"] = "ecs";
        ecsOnly["Overflow:Ec2:Cluster"] = "reelshelf-overflow-ec2-prod";
        IServiceCollection ecsServices = Build(ecsOnly);
        Assert.True(RegistersTheService(ecsServices));
        Assert.DoesNotContain(ecsServices, descriptor => descriptor.ServiceType == typeof(IBatchJobs));
        using (ServiceProvider ecsProvider = ecsServices.BuildServiceProvider())
        {
            Assert.Equal(["ecs"], ecsProvider.GetRequiredService<OverflowPools>().All.Select(pool => pool.Name));
        }

        // EC2 alone needs no subnets, Batch, or Fargate settings.
        Dictionary<string, string?> ec2Only = Ec2Settings();
        ec2Only["Overflow:Enabled"] = "true";
        ec2Only["Overflow:Pools"] = "ec2";
        IServiceCollection ec2Services = Build(ec2Only);
        Assert.True(RegistersTheService(ec2Services));
        Assert.DoesNotContain(ec2Services, descriptor => descriptor.ServiceType == typeof(IBatchJobs));
        Assert.DoesNotContain(ec2Services, descriptor => Equals(descriptor.ServiceKey, "ecs"));
        using ServiceProvider ec2Provider = ec2Services.BuildServiceProvider();
        Assert.Equal(["ec2"], ec2Provider.GetRequiredService<OverflowPools>().All.Select(pool => pool.Name));
    }

    [Fact]
    public void Setup_MultiplePools_RegistersThemInOrder_EachEcsPoolWithItsOwnClient()
    {
        Dictionary<string, string?> twoPoolSettings = CompleteSettings();
        foreach ((string key, string? value) in EcsSettings())
        {
            twoPoolSettings[key] = value;
        }

        twoPoolSettings["Overflow:Pools"] = "ECS, batch";
        IServiceCollection twoServices = Build(twoPoolSettings);
        twoServices.AddSingleton(TimeProvider.System);
        twoServices.AddSingleton<IBatchJobs>(new NoBatch());
        twoServices.AddKeyedSingleton<IEcsTasks>("ecs", new NoEcs());
        using (ServiceProvider twoProvider = twoServices.BuildServiceProvider())
        {
            OverflowPools twoPools = twoProvider.GetRequiredService<OverflowPools>();
            Assert.Equal(["ecs", "batch"], twoPools.All.Select(pool => pool.Name));
            Assert.IsType<EcsOverflowTaskLauncher>(twoPools.All[0].Launcher);
            Assert.IsType<BatchOverflowTaskLauncher>(twoPools.All[1].Launcher);
        }

        Dictionary<string, string?> threePoolSettings = CompleteSettings();
        foreach ((string key, string? value) in EcsSettings().Concat(Ec2Settings()))
        {
            threePoolSettings[key] = value;
        }

        threePoolSettings["Overflow:Pools"] = "ec2,ecs,batch";
        IServiceCollection threeServices = Build(threePoolSettings);
        threeServices.AddSingleton(TimeProvider.System);
        NoEcs ec2Client = new();
        NoEcs ecsClient = new();
        threeServices.AddSingleton<IBatchJobs>(new NoBatch());
        threeServices.AddKeyedSingleton<IEcsTasks>("ec2", ec2Client);
        threeServices.AddKeyedSingleton<IEcsTasks>("ecs", ecsClient);
        using ServiceProvider threeProvider = threeServices.BuildServiceProvider();

        OverflowPools pools = threeProvider.GetRequiredService<OverflowPools>();
        Assert.Equal(["ec2", "ecs", "batch"], pools.All.Select(pool => pool.Name));
        Assert.Equal("ec2", Assert.IsType<EcsOverflowTaskLauncher>(pools.All[0].Launcher).Pool);
        Assert.Equal("ecs", Assert.IsType<EcsOverflowTaskLauncher>(pools.All[1].Launcher).Pool);
        Assert.NotSame(pools.All[0].Launcher, pools.All[1].Launcher);
        Assert.Same(ec2Client, threeProvider.GetRequiredKeyedService<IEcsTasks>("ec2"));
        Assert.Same(ecsClient, threeProvider.GetRequiredKeyedService<IEcsTasks>("ecs"));
        Assert.IsType<BatchOverflowTaskLauncher>(pools.All[2].Launcher);
        OverflowOptions options = threeProvider.GetRequiredService<IOptions<OverflowOptions>>().Value;
        Assert.Equal("reelshelf-overflow-ec2-spot", options.Ec2.CapacityProvider);
        Assert.Equal("FARGATE_SPOT", options.Ecs.CapacityProvider);
    }

    [Fact]
    public void Setup_ThrowsWhenEnabledOptionsHaveProblems()
    {
        Dictionary<string, string?> bad = EcsSettings();
        bad["Overflow:Enabled"] = "true";
        bad["Overflow:Pools"] = "ecs,lambda";

        Assert.Contains("unknown pools: lambda",
            Assert.Throws<InvalidOperationException>(() => Build(bad)).Message);
    }

    [Fact]
    public void Options_Problems_RejectMissingRequiredEcsAndEc2Settings()
    {
        string[] ecsRequired =
        [
            "Overflow:Ecs:Region",
            "Overflow:Ecs:Cluster",
            "Overflow:Ecs:TaskDefinition",
            "Overflow:Ecs:Subnets",
            "Overflow:Ecs:SecurityGroups",
            "Overflow:Ecs:CapacityProvider"
        ];
        foreach (string key in ecsRequired)
        {
            Dictionary<string, string?> settings = EcsSettings();
            settings["Overflow:Pools"] = "ecs";
            settings[key] = " ";
            Assert.Contains(Bind(settings).Problems(), p => p.Contains($"{key} is missing"));
        }

        string[] ec2Required =
        [
            "Overflow:Ec2:Region",
            "Overflow:Ec2:Cluster",
            "Overflow:Ec2:CapacityProvider",
            "Overflow:Ec2:TaskDefinition"
        ];
        foreach (string key in ec2Required)
        {
            Dictionary<string, string?> settings = Ec2Settings();
            settings["Overflow:Pools"] = "ec2";
            settings[key] = " ";
            Assert.Contains(Bind(settings).Problems(), p => p.Contains($"{key} is missing"));
        }

        // EC2 has no default CapacityProvider.
        Dictionary<string, string?> noEc2Cap = Ec2Settings();
        noEc2Cap.Remove("Overflow:Ec2:CapacityProvider");
        noEc2Cap["Overflow:Pools"] = "ec2";
        Assert.Contains(Bind(noEc2Cap).Problems(), p => p.Contains("Overflow:Ec2:CapacityProvider is missing"));
    }

    [Fact]
    public void Options_Problems_RejectInvalidGeneralEcsAndEc2Settings()
    {
        (string Key, string Value, string Expected)[] generalAndEcs =
        [
            ("Overflow:Pools", "ecs,lambda", "unknown pools: lambda"),
            ("Overflow:Pools", " , ", "names no pool"),
            ("Overflow:JobTypes", "transcode,encode", "unknown job types: encode"),
            ("Overflow:MaxTasks", "0", "MaxTasks must be at least 1"),
            ("Overflow:MaxStartPerTick", "0", "MaxStartPerTick must be at least 1"),
            ("Overflow:ScaleUpAfter", "-00:00:01", "can't be negative"),
            ("Overflow:Cooldown", "-00:00:01", "can't be negative"),
            ("Overflow:Ecs:TaskDefinition", "reelshelf-worker-overflow-prod:3", "must be the family"),
            ("Overflow:Ecs:WorkerImage", "ghcr.io/pluscosmic/reelshelf-worker", "must name a tag"),
            ("Overflow:Ecs:AccessKeyId", "AKIAEXAMPLE", "must both be set"),
            ("Overflow:Ecs:MaxTasks", "-1", "can't be negative")
        ];
        foreach ((string key, string value, string expected) in generalAndEcs)
        {
            Dictionary<string, string?> settings = EcsSettings();
            settings["Overflow:Pools"] = "ecs";
            settings[key] = value;
            Assert.Contains(Bind(settings).Problems(), p => p.Contains(expected));
        }

        (string Key, string Value, string Expected)[] ec2Invalid =
        [
            ("Overflow:Ec2:TaskDefinition", "reelshelf-worker-overflow-ec2-prod:3", "Overflow:Ec2:TaskDefinition must be the family"),
            ("Overflow:Ec2:WorkerImage", "ghcr.io/pluscosmic/reelshelf-worker", "Overflow:Ec2:WorkerImage must name a tag"),
            ("Overflow:Ec2:AccessKeyId", "AKIAEXAMPLE", "Overflow:Ec2:AccessKeyId and SecretAccessKey must both be set"),
            ("Overflow:Ec2:MaxTasks", "-1", "can't be negative"),
            ("Overflow:Ec2:Cluster", "reelshelf-overflow-prod", "must be different clusters"),
            ("Overflow:Ec2:ProvisionTimeout", "00:00:00", "Overflow:Ec2:ProvisionTimeout must be positive")
        ];
        foreach ((string key, string value, string expected) in ec2Invalid)
        {
            Dictionary<string, string?> settings = EcsSettings();
            foreach ((string ec2Key, string? ec2Value) in Ec2Settings())
            {
                settings[ec2Key] = ec2Value;
            }

            settings["Overflow:Pools"] = "ec2,ecs";
            settings[key] = value;
            Assert.Contains(Bind(settings).Problems(), p => p.Contains(expected));
        }
    }

    private static OverflowOptions Bind(Dictionary<string, string?> settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings).Build()
            .GetSection(OverflowOptions.SectionName).Get<OverflowOptions>()!;

    private static Dictionary<string, string?> CompleteSettings() => new()
    {
        ["Overflow:Enabled"] = "true",
        ["Overflow:Batch:ProjectId"] = "p",
        ["Overflow:Batch:Region"] = "europe-west9",
        ["Overflow:Batch:InstanceTemplate"] = "reelshelf-overflow-c4-v1",
        ["Overflow:Batch:ServiceAccount"] = "worker@p.iam.gserviceaccount.com",
        ["Overflow:Batch:WorkerImage"] = "ghcr.io/pluscosmic/reelshelf-worker:sha-abc",
        ["Overflow:Batch:WorkerSecret"] = "projects/p/secrets/reelshelf-worker-gcp/versions/latest",
        ["Overflow:Batch:ApiBaseUrl"] = "https://reelshelf.example"
    };

    private static Dictionary<string, string?> EcsSettings() => new()
    {
        ["Overflow:Ecs:Region"] = "eu-north-1",
        ["Overflow:Ecs:Cluster"] = "reelshelf-overflow-prod",
        ["Overflow:Ecs:TaskDefinition"] = "reelshelf-worker-overflow-prod",
        ["Overflow:Ecs:Subnets"] = "subnet-a,subnet-b",
        ["Overflow:Ecs:SecurityGroups"] = "sg-1",
        ["Overflow:Ecs:WorkerImage"] = "ghcr.io/pluscosmic/reelshelf-worker:sha-abc"
    };

    private static Dictionary<string, string?> Ec2Settings() => new()
    {
        ["Overflow:Ec2:Region"] = "eu-north-1",
        ["Overflow:Ec2:Cluster"] = "reelshelf-overflow-ec2-prod",
        ["Overflow:Ec2:CapacityProvider"] = "reelshelf-overflow-ec2-spot",
        ["Overflow:Ec2:TaskDefinition"] = "reelshelf-worker-overflow-ec2-prod",
        ["Overflow:Ec2:WorkerImage"] = "ghcr.io/pluscosmic/reelshelf-worker:sha-abc"
    };

    private static bool RegistersTheService(IServiceCollection services) =>
        services.Any(descriptor => descriptor.ServiceType == typeof(IHostedService) &&
                                   descriptor.ImplementationType == typeof(OverflowBackgroundService));

    private static IServiceCollection Build(Dictionary<string, string?> settings, string? environment = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(
            new WebApplicationOptions { EnvironmentName = environment ?? Environments.Production });
        builder.Configuration.AddInMemoryCollection(settings);
        builder.AddTranscodeOverflow();
        return builder.Services;
    }

    private sealed class Harness
    {
        public Harness(
            Action<OverflowOptions>? configure = null,
            bool storageConfigured = true,
            TranscodingOptions? transcoding = null,
            string[]? pools = null)
        {
            OverflowOptions options = new() { Enabled = true };
            configure?.Invoke(options);
            ServiceProvider services = new ServiceCollection().AddMetrics().AddSingleton<OverflowMetrics>()
                .BuildServiceProvider();
            Metrics = services.GetRequiredService<OverflowMetrics>();
            foreach (string pool in pools ?? [OverflowOptions.BatchPool])
            {
                Launchers[pool] = new FakeLauncher();
            }

            Scaler = new OverflowScaler(Backlog,
                new OverflowPools(Launchers.Select(pair => new OverflowPool(pair.Key, pair.Value)).ToList()),
                new FakeStorage(storageConfigured), Metrics,
                Options.Create(options), new FixedOptions<TranscodingOptions>(transcoding ?? new TranscodingOptions()),
                Clock, NullLogger<OverflowScaler>.Instance);
        }

        public FakeBacklog Backlog { get; } = new();

        /// <summary>Each pool's fake, in the pools' order.</summary>
        public Dictionary<string, FakeLauncher> Launchers { get; } = [];

        /// <summary>The first pool's fake.</summary>
        public FakeLauncher Launcher => Launchers.Values.First();
        public Clock Clock { get; } = new();
        public OverflowMetrics Metrics { get; }
        public OverflowScaler Scaler { get; }

        public Task<OverflowTick> TickAsync() => Scaler.TickAsync(CancellationToken.None);
    }

    private sealed class FakeBacklog : IOverflowBacklogReader
    {
        public OverflowBacklog Next { get; set; } = OverflowBacklog.Empty;
        public Exception? Error { get; set; }
        public List<(int MaxAttempts, IReadOnlyList<string> JobTypes)> Requests { get; } = [];

        public Task<OverflowBacklog> ReadAsync(int maxAttempts, IReadOnlyList<string> jobTypes,
            CancellationToken cancellationToken)
        {
            Requests.Add((maxAttempts, jobTypes));
            return Error is null ? Task.FromResult(Next) : Task.FromException<OverflowBacklog>(Error);
        }
    }

    private sealed class FakeLauncher : IOverflowTaskLauncher
    {
        public int Running { get; set; }
        public int Accept { get; set; } = int.MaxValue;
        public int? RawStartResult { get; set; }
        public Exception? ListError { get; set; }
        public Exception? StartError { get; set; }
        public int ListCalls { get; private set; }
        public List<int> StartRequests { get; } = [];

        public Task<int> CountActiveTasksAsync(CancellationToken cancellationToken)
        {
            ListCalls++;
            return ListError is null ? Task.FromResult(Running) : Task.FromException<int>(ListError);
        }

        public Task<int> StartTasksAsync(int count, CancellationToken cancellationToken)
        {
            if (StartError is not null)
            {
                return Task.FromException<int>(StartError);
            }

            StartRequests.Add(count);
            return Task.FromResult(RawStartResult ?? Math.Min(count, Accept));
        }
    }

    private sealed class NoBatch : IBatchJobs
    {
        public IAsyncEnumerable<Google.Cloud.Batch.V1.Job> ListAsync(string parent, string filter,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task CreateAsync(Google.Cloud.Batch.V1.CreateJobRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task DeleteAsync(string name, string reason, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class NoEcs : IEcsTasks
    {
        public Task<IReadOnlyList<string>> ListTaskArnsAsync(string cluster, string startedBy,
            Amazon.ECS.DesiredStatus desiredStatus, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Amazon.ECS.Model.TaskDefinition> DescribeLatestAsync(string family,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Amazon.ECS.Model.TaskDefinition> RegisterAsync(
            Amazon.ECS.Model.RegisterTaskDefinitionRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Amazon.ECS.Model.RunTaskResponse> RunTaskAsync(Amazon.ECS.Model.RunTaskRequest request,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<Amazon.ECS.Model.Task>> DescribeTasksAsync(string cluster,
            IReadOnlyList<string> taskArns, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task StopTaskAsync(string cluster, string taskArn, string reason, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeStorage(bool configured) : ITranscodeStorage
    {
        public bool IsConfigured => configured;

        public TranscodeJobUrls UrlsFor(Guid clipId, string jobType, int videoVersion, int currentVersion,
            TimeSpan lifetime) => TranscodeJobUrls.None;

        public Task DeleteSourceAsync(Guid clipId) => Task.CompletedTask;

        public Task DeleteVersionAsync(Guid clipId, int videoVersion) => Task.CompletedTask;

        public Task DeleteOtherVersionsAsync(Guid clipId, int keepVersion) => Task.CompletedTask;

        public Task DeleteAllVersionsAsync(Guid clipId) => Task.CompletedTask;
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 10, 18, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class FixedOptions<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
