using Google.Cloud.Batch.V1;
using Google.Protobuf.WellKnownTypes;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Reelshelf.Video.Transcoding.Overflow;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Reelshelf.Test.Video;

/// <summary>
/// The overflow pool on Google Cloud Batch: the job <see cref="BatchOverflowTaskLauncher"/> creates, how it counts
/// tasks and clears jobs that never start (against a fake Batch), and the backend's startup checks.
/// </summary>
public class BatchOverflowTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 22, 16, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Job_RunsTheWorkerFromTheTemplate_WithItsSecret_RetryingOnPreemption()
    {
        OverflowOptions options = Options(Settings());

        Job job = BatchOverflowTaskLauncher.BuildJob(options, 3);

        TaskGroup group = Assert.Single(job.TaskGroups);
        Assert.Equal(3, group.TaskCount);
        Assert.Equal(3, group.Parallelism);
        TaskSpec spec = group.TaskSpec;
        Assert.Equal("ghcr.io/pluscosmic/reelshelf-worker:sha-abc", Assert.Single(spec.Runnables).Container.ImageUri);
        Assert.Equal("https://reelshelf.example", spec.Environment.Variables["Worker__ApiBaseUrl"]);
        Assert.Equal("4", spec.Environment.Variables["Worker__LogicalProcessors"]);
        Assert.Equal("00:01:00", spec.Environment.Variables["Worker__ExitWhenIdleAfter"]);
        Assert.Equal("gce", spec.Environment.Variables["Worker__PreemptionNotice"]);
        // The secret comes from Secret Manager, never as a plain variable.
        Assert.False(spec.Environment.Variables.ContainsKey("Worker__Secret"));
        Assert.Equal("projects/p/secrets/reelshelf-worker-gcp/versions/latest", spec.Environment.SecretVariables["Worker__Secret"]);
        Assert.Equal(4000, spec.ComputeResource.CpuMilli);
        Assert.Equal(6144, spec.ComputeResource.MemoryMib);
        Assert.Equal(Duration.FromTimeSpan(TimeSpan.FromHours(12)), spec.MaxRunDuration);
        Assert.Equal(BatchOverflowTaskLauncher.MaxRetryCount, spec.MaxRetryCount);
        LifecyclePolicy retry = Assert.Single(spec.LifecyclePolicies);
        Assert.Equal(LifecyclePolicy.Types.Action.RetryTask, retry.Action);
        Assert.Equal([50001], retry.ActionCondition.ExitCodes);

        AllocationPolicy allocation = job.AllocationPolicy;
        Assert.Equal(["regions/europe-west9"], allocation.Location.AllowedLocations);
        // A template and no instance policy: only the template gives the VMs a Standard-tier IP.
        AllocationPolicy.Types.InstancePolicyOrTemplate instances = Assert.Single(allocation.Instances);
        Assert.Equal("projects/p/global/instanceTemplates/reelshelf-overflow-c4-v1", instances.InstanceTemplate);
        Assert.Null(instances.Policy);
        Assert.Equal("worker@p.iam.gserviceaccount.com", allocation.ServiceAccount.Email);
        Assert.Equal("reelshelf-overflow", allocation.Labels["pool"]);
        Assert.Equal(LogsPolicy.Types.Destination.CloudLogging, job.LogsPolicy.Destination);
    }

    [Fact]
    public void ActiveTasks_AreTheAskedForLessTheFinished()
    {
        // Just created: no status yet, so every task counts.
        Assert.Equal(4, BatchOverflowTaskLauncher.ActiveTasks(JobOf(4, JobStatus.Types.State.Queued)));
        Assert.Equal(2, BatchOverflowTaskLauncher.ActiveTasks(
            JobOf(4, JobStatus.Types.State.Running, ("RUNNING", 2), ("SUCCEEDED", 1), ("FAILED", 1))));
        // A preempted task waiting to be retried is pending, and still counts.
        Assert.Equal(3, BatchOverflowTaskLauncher.ActiveTasks(
            JobOf(3, JobStatus.Types.State.Running, ("RUNNING", 2), ("PENDING", 1))));
        Assert.Equal(0, BatchOverflowTaskLauncher.ActiveTasks(JobOf(4, JobStatus.Types.State.Succeeded, ("SUCCEEDED", 4))));
        Assert.Equal(0, BatchOverflowTaskLauncher.ActiveTasks(JobOf(4, JobStatus.Types.State.Failed, ("FAILED", 4))));
        Assert.Equal(0, BatchOverflowTaskLauncher.ActiveTasks(JobOf(4, JobStatus.Types.State.DeletionInProgress)));
    }

    [Fact]
    public void NeverStarted_OnlyAnOldQueuedOrScheduledJobWithNoTaskEverStarted()
    {
        Assert.Equal(TimeSpan.FromMinutes(3), new OverflowBatchOptions().ProvisionTimeout);

        TimeSpan timeout = TimeSpan.FromMinutes(10);
        Job stuck = JobOf(2, JobStatus.Types.State.Scheduled, ("PENDING", 2));
        stuck.CreateTime = Timestamp.FromDateTimeOffset(Now - TimeSpan.FromMinutes(11));
        Assert.True(BatchOverflowTaskLauncher.NeverStarted(stuck, Now, timeout));

        Job noCreateTime = JobOf(2, JobStatus.Types.State.Scheduled, ("PENDING", 2));
        Assert.False(BatchOverflowTaskLauncher.NeverStarted(noCreateTime, Now, timeout));

        Job young = stuck.Clone();
        young.CreateTime = Timestamp.FromDateTimeOffset(Now - TimeSpan.FromMinutes(9));
        Assert.False(BatchOverflowTaskLauncher.NeverStarted(young, Now, timeout));

        Job partly = JobOf(2, JobStatus.Types.State.Scheduled, ("PENDING", 1), ("RUNNING", 1));
        partly.CreateTime = stuck.CreateTime;
        Assert.False(BatchOverflowTaskLauncher.NeverStarted(partly, Now, timeout));

        Job running = JobOf(2, JobStatus.Types.State.Running, ("PENDING", 2));
        running.CreateTime = stuck.CreateTime;
        Assert.False(BatchOverflowTaskLauncher.NeverStarted(running, Now, timeout));

        Job failed = JobOf(2, JobStatus.Types.State.Failed, ("PENDING", 2));
        failed.CreateTime = stuck.CreateTime;
        Assert.False(BatchOverflowTaskLauncher.NeverStarted(failed, Now, timeout));
    }

    [Fact]
    public async Task Counting_FiltersByPoolLabel_DeletesJobsThatNeverStarted_AndCountsTheRest()
    {
        Assert.Equal(
            "allocation_policy.labels.pool=\"reelshelf-overflow\" AND status.state!=\"SUCCEEDED\" AND status.state!=\"FAILED\"",
            BatchOverflowTaskLauncher.ActiveJobsFilter(Options(Settings())));

        FakeBatch batch = new();
        Job stuck = JobOf(3, JobStatus.Types.State.Scheduled, ("PENDING", 3));
        stuck.Name = "projects/p/locations/europe-west9/jobs/stuck";
        stuck.CreateTime = Timestamp.FromDateTimeOffset(Now - TimeSpan.FromMinutes(30));
        stuck.Status.StatusEvents.Add(new StatusEvent { Description = "Quota CPUS_PER_VM_FAMILY exceeded" });
        Job working = JobOf(2, JobStatus.Types.State.Running, ("RUNNING", 2));
        working.Name = "projects/p/locations/europe-west9/jobs/working";
        working.CreateTime = stuck.CreateTime;
        batch.Jobs.AddRange([stuck, working]);

        int active = await Launcher(batch).CountActiveTasksAsync(CancellationToken.None);

        Assert.Equal(2, active);
        Assert.Equal(["projects/p/locations/europe-west9/jobs/stuck"], batch.Deleted);
        Assert.Equal("projects/p/locations/europe-west9", batch.ListedParent);
        Assert.Equal(BatchOverflowTaskLauncher.ActiveJobsFilter(Options(Settings())), batch.ListedFilter);
    }

    [Fact]
    public async Task AJobThatCantBeDeleted_StillCounts()
    {
        FakeBatch batch = new() { FailDeletes = true };
        Job stuck = JobOf(3, JobStatus.Types.State.Scheduled);
        stuck.Name = "projects/p/locations/europe-west9/jobs/stuck";
        stuck.CreateTime = Timestamp.FromDateTimeOffset(Now - TimeSpan.FromMinutes(30));
        batch.Jobs.Add(stuck);

        Assert.Equal(3, await Launcher(batch).CountActiveTasksAsync(CancellationToken.None));
    }

    [Fact]
    public async Task AfterAJobNeverStarted_ThePoolHoldsBack_ThenRecoversAfterProvisionTimeout()
    {
        FakeBatch batch = new();
        Job stuck = JobOf(3, JobStatus.Types.State.Scheduled);
        stuck.Name = "projects/p/locations/europe-west9/jobs/stuck";
        stuck.CreateTime = Timestamp.FromDateTimeOffset(Now - TimeSpan.FromMinutes(30));
        batch.Jobs.Add(stuck);
        MutableTime time = new(Now);
        BatchOverflowTaskLauncher launcher = Launcher(batch, time);

        Assert.Equal(0, await launcher.CountActiveTasksAsync(CancellationToken.None));

        // Held back for ProvisionTimeout (3m default) so the scaler offers tasks to the next pool.
        Assert.Equal(0, await launcher.StartTasksAsync(3, CancellationToken.None));
        time.Now = Now + TimeSpan.FromMinutes(2);
        Assert.Equal(0, await launcher.StartTasksAsync(3, CancellationToken.None));
        Assert.Empty(batch.Created);

        // Once ProvisionTimeout passes, the pool accepts tasks again.
        time.Now = Now + TimeSpan.FromMinutes(3);
        Assert.Equal(3, await launcher.StartTasksAsync(3, CancellationToken.None));
        Assert.Single(batch.Created);
    }

    [Fact]
    public async Task Starting_CreatesOneJobWithValidUniqueIds()
    {
        string id = BatchOverflowTaskLauncher.NewJobId(Now);
        Assert.Matches("^overflow-20261022-160000-[0-9a-f]{4}$", id);
        Assert.Matches("^[a-z]([a-z0-9-]{0,61}[a-z0-9])?$", id);
        Assert.NotEqual(id, BatchOverflowTaskLauncher.NewJobId(Now));

        FakeBatch batch = new();
        int started = await Launcher(batch).StartTasksAsync(5, CancellationToken.None);

        Assert.Equal(5, started);
        CreateJobRequest request = Assert.Single(batch.Created);
        Assert.Equal("projects/p/locations/europe-west9", request.Parent);
        Assert.StartsWith("overflow-20261022-160000-", request.JobId);
        Assert.Equal(5, Assert.Single(request.Job.TaskGroups).TaskCount);
        Assert.True(Guid.TryParse(request.RequestId, out _));
    }

    [Fact]
    public void BatchOptions_Problems_RejectMissingAndInvalidSettings()
    {
        Assert.Empty(Options(Settings()).Problems());

        string[] requiredKeys =
        [
            "Overflow:Batch:ProjectId",
            "Overflow:Batch:Region",
            "Overflow:Batch:InstanceTemplate",
            "Overflow:Batch:ServiceAccount",
            "Overflow:Batch:WorkerImage",
            "Overflow:Batch:WorkerSecret",
            "Overflow:Batch:ApiBaseUrl"
        ];
        foreach (string key in requiredKeys)
        {
            Dictionary<string, string?> settings = Settings();
            settings[key] = " ";
            Assert.Contains(Options(settings).Problems(), problem => problem.Contains($"{key} is missing"));
        }

        (string Key, string Value, string Expected)[] invalid =
        [
            ("Overflow:StartedBy", "Reelshelf Overflow", "StartedBy must be 1 to 63 lowercase letters"),
            ("Overflow:Batch:ApiBaseUrl", "reelshelf.example", "ApiBaseUrl must be an absolute http(s) URL"),
            ("Overflow:Batch:Vcpus", "0", "Vcpus and MemoryMib must be at least 1"),
            ("Overflow:Batch:ProvisionTimeout", "00:00:00", "ProvisionTimeout must be positive"),
            ("Overflow:Batch:CredentialsBase64", "not base64!", "CredentialsBase64 isn't base64")
        ];
        foreach ((string key, string value, string expected) in invalid)
        {
            Dictionary<string, string?> settings = Settings();
            settings[key] = value;
            Assert.Contains(Options(settings).Problems(), problem => problem.Contains(expected));
        }
    }

    [Fact]
    public void Setup_Batch_RegistersTheBatchLauncher_AndThrowsOnInvalidOptions()
    {
        IServiceCollection services = Build(Settings());

        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IHostedService) &&
                                                descriptor.ImplementationType == typeof(OverflowBackgroundService));
        // Batch is the default pool, and the only one without Overflow:Pools.
        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(BatchOverflowTaskLauncher));
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(EcsOverflowTaskLauncher));

        Dictionary<string, string?> invalid = Settings();
        invalid["Overflow:Batch:ProjectId"] = " ";
        Assert.Contains("Overflow:Batch:ProjectId is missing",
            Assert.Throws<InvalidOperationException>(() => Build(invalid)).Message);
    }

    private static Dictionary<string, string?> Settings() => new()
    {
        ["Overflow:Enabled"] = "true",
        ["Overflow:Batch:ProjectId"] = "p",
        ["Overflow:Batch:Region"] = "europe-west9",
        ["Overflow:Batch:InstanceTemplate"] = "projects/p/global/instanceTemplates/reelshelf-overflow-c4-v1",
        ["Overflow:Batch:ServiceAccount"] = "worker@p.iam.gserviceaccount.com",
        ["Overflow:Batch:WorkerImage"] = "ghcr.io/pluscosmic/reelshelf-worker:sha-abc",
        ["Overflow:Batch:WorkerSecret"] = "projects/p/secrets/reelshelf-worker-gcp/versions/latest",
        ["Overflow:Batch:ApiBaseUrl"] = "https://reelshelf.example"
    };

    private static OverflowOptions Options(Dictionary<string, string?> settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings).Build()
            .GetSection(OverflowOptions.SectionName).Get<OverflowOptions>()!;

    private static IServiceCollection Build(Dictionary<string, string?> settings)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(
            new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection(settings);
        builder.AddTranscodeOverflow();
        return builder.Services;
    }

    private static BatchOverflowTaskLauncher Launcher(FakeBatch batch, TimeProvider? time = null) =>
        new(batch, Microsoft.Extensions.Options.Options.Create(Options(Settings())), time ?? new MutableTime(Now),
            NullLogger<BatchOverflowTaskLauncher>.Instance);

    private static Job JobOf(int taskCount, JobStatus.Types.State state, params (string State, long Count)[] counts)
    {
        JobStatus.Types.TaskGroupStatus group = new();
        foreach ((string name, long count) in counts)
        {
            group.Counts[name] = count;
        }

        return new Job
        {
            TaskGroups = { new TaskGroup { TaskCount = taskCount } },
            Status = new JobStatus { State = state, TaskGroups = { ["group0"] = group } }
        };
    }

    private sealed class FakeBatch : IBatchJobs
    {
        public List<Job> Jobs { get; } = [];
        public List<string> Deleted { get; } = [];
        public List<CreateJobRequest> Created { get; } = [];
        public bool FailDeletes { get; init; }
        public string? ListedParent { get; private set; }
        public string? ListedFilter { get; private set; }

        public async IAsyncEnumerable<Job> ListAsync(string parent, string filter,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            ListedParent = parent;
            ListedFilter = filter;
            foreach (Job job in Jobs)
            {
                await Task.Yield();
                yield return job;
            }
        }

        public Task CreateAsync(CreateJobRequest request, CancellationToken cancellationToken)
        {
            Created.Add(request);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string name, string reason, CancellationToken cancellationToken)
        {
            if (FailDeletes)
            {
                throw new InvalidOperationException("Batch said no");
            }

            Deleted.Add(name);
            return Task.CompletedTask;
        }
    }

    private sealed class MutableTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
