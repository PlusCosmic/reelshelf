using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Reelshelf.Auth;
using Reelshelf.Billing;
using Reelshelf.FeatureFlags;
using Reelshelf.Test.Billing;
using Xunit;

namespace Reelshelf.Test.FeatureFlags;

public class PostHogPersonSyncTests
{
    private static readonly Guid Ada = Guid.NewGuid();
    private static readonly Guid Ben = Guid.NewGuid();

    [Fact]
    public async Task Sync_IdentifiesInitialAccounts_NoOpsWhenUnchanged_AndSendsOnlyDeltas()
    {
        FakePersonStore store = new();
        store.Accounts.Add(new PostHogPersonAccount(Ada, UserRole.Admin, null));
        store.Accounts.Add(new PostHogPersonAccount(Ben, UserRole.Editor, AccountTier.Plus));
        FakeStore billing = new();
        billing.Subscriptions.Add(Subscription(Ben, AccountTier.Pro));
        FakePeople people = new();
        PostHogPersonSync sync = Sync(store, billing, people);

        // Initial pass identifies both accounts with the better of granted tier and subscription.
        Assert.Equal(2, await sync.RunAsync(CancellationToken.None));
        Dictionary<Guid, FeatureFlagSubject> identified = people.Identified.ToDictionary(subject => subject.AccountId);
        Assert.Equal(new FeatureFlagSubject(Ada, UserRole.Admin, AccountTier.Free, null), identified[Ada]);
        Assert.Equal(new FeatureFlagSubject(Ben, UserRole.Editor, AccountTier.Pro, AccountTier.Plus), identified[Ben]);
        Assert.Equal(2, store.Synced.Count);

        // Second pass with no changes sends nothing and returns 0.
        people.Identified.Clear();
        Assert.Equal(0, await sync.RunAsync(CancellationToken.None));
        Assert.Empty(people.Identified);

        // Third pass after Ben changes sends only Ben.
        store.Accounts[1] = new PostHogPersonAccount(Ben, UserRole.Editor, AccountTier.Unlimited);
        Assert.Equal(1, await sync.RunAsync(CancellationToken.None));
        FeatureFlagSubject delta = Assert.Single(people.Identified);
        Assert.Equal(Ben, delta.AccountId);
        Assert.Equal(AccountTier.Unlimited, delta.Tier);
    }

    [Fact]
    public async Task AFailedIdentifyRecordsNothing()
    {
        FakePersonStore store = new();
        store.Accounts.Add(new PostHogPersonAccount(Ada, UserRole.Admin, null));

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            Sync(store, new FakeStore(), new FakePeople { Fail = true }).RunAsync(CancellationToken.None));

        Assert.Empty(store.Synced);
    }

    [Fact]
    public async Task Client_SendsIdentifyAndDeletePayloads_AndSkipsHttpForEmptyBatch()
    {
        RecordingHandler handler = new(HttpStatusCode.OK);
        PostHogPeopleClient client = new(new HttpClient(handler), Settings());

        await client.IdentifyAsync([], CancellationToken.None);
        Assert.Empty(handler.Requests);

        await client.IdentifyAsync([new FeatureFlagSubject(Ada, UserRole.Admin, AccountTier.Free, null)],
            CancellationToken.None);
        HttpRequestMessage identifyReq = Assert.Single(handler.Requests);
        Assert.Equal("https://eu.i.posthog.com/batch/", identifyReq.RequestUri!.ToString());
        using (JsonDocument body = JsonDocument.Parse(handler.Bodies[0]))
        {
            Assert.Equal("phc_x", body.RootElement.GetProperty("api_key").GetString());
            JsonElement identify = Assert.Single(body.RootElement.GetProperty("batch").EnumerateArray());
            Assert.Equal("$identify", identify.GetProperty("event").GetString());
            Assert.Equal(Ada.ToString(), identify.GetProperty("distinct_id").GetString());
            JsonElement set = identify.GetProperty("properties").GetProperty("$set");
            Assert.Equal("admin", set.GetProperty("role").GetString());
            Assert.Equal("free", set.GetProperty("tier").GetString());
            Assert.Equal("none", set.GetProperty("granted_tier").GetString());
        }

        handler.Status = HttpStatusCode.Accepted;
        await client.DeleteAsync(Ada, CancellationToken.None);
        HttpRequestMessage deleteReq = handler.Requests[1];
        Assert.Equal("https://eu.posthog.com/api/projects/12345/persons/bulk_delete/",
            deleteReq.RequestUri!.ToString());
        Assert.Equal("Bearer phx_personal", deleteReq.Headers.Authorization!.ToString());
        using (JsonDocument body = JsonDocument.Parse(handler.Bodies[1]))
        {
            Assert.Equal(Ada.ToString(),
                Assert.Single(body.RootElement.GetProperty("distinct_ids").EnumerateArray()).GetString());
        }
    }

    [Fact]
    public async Task Client_ThrowsHttpRequestException_WhenPostHogRefusesIdentifyOrDelete()
    {
        PostHogPeopleClient client = new(new HttpClient(new RecordingHandler(HttpStatusCode.Forbidden)), Settings());

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.IdentifyAsync([new FeatureFlagSubject(Ada, UserRole.Admin, AccountTier.Free, null)],
                CancellationToken.None));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.DeleteAsync(Ada, CancellationToken.None));
    }

    private static PostHogPersonSync Sync(IPostHogPersonStore store, IBillingStore billing, IPostHogPeople people) =>
        new(store, billing, people, NullLogger<PostHogPersonSync>.Instance);

    private static PostHogSettings Settings() => new("phc_x", "phx_y", "12345", "phx_personal", PostHogSettings.DefaultHostUrl,
        PostHogSettings.DefaultApiHostUrl, PostHogSettings.DefaultPersonSyncInterval);

    private static BillingSubscription Subscription(Guid userId, AccountTier tier) =>
        new($"sub_{userId:N}", userId, "active", "pro_monthly", tier, null, false, null, null);

    private sealed class FakePersonStore : IPostHogPersonStore
    {
        public List<PostHogPersonAccount> Accounts { get; } = [];
        public Dictionary<Guid, string> Synced { get; } = [];

        public Task<List<PostHogPersonAccount>> GetAccounts() => Task.FromResult(Accounts.ToList());

        public Task<Dictionary<Guid, string>> GetSynced() => Task.FromResult(new Dictionary<Guid, string>(Synced));

        public Task MarkSynced(IReadOnlyCollection<(Guid AccountId, string Properties)> synced)
        {
            foreach ((Guid accountId, string properties) in synced)
            {
                Synced[accountId] = properties;
            }

            return Task.CompletedTask;
        }
    }

    private sealed class FakePeople : IPostHogPeople
    {
        public bool Fail { get; init; }
        public List<FeatureFlagSubject> Identified { get; } = [];

        public Task IdentifyAsync(IReadOnlyList<FeatureFlagSubject> subjects, CancellationToken cancellationToken)
        {
            if (Fail)
            {
                throw new HttpRequestException("PostHog is down");
            }

            Identified.AddRange(subjects);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(Guid accountId, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class RecordingHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = status;
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(Status) { Content = new StringContent("{}") };
        }
    }
}
