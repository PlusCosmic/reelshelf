using System.Net;
using System.Text;
using Reelshelf.Billing;
using Stripe;
using Xunit;

namespace Reelshelf.Test.Billing;

/// <summary>Direct tests for <see cref="StripeBilling"/> over a fake HTTP transport.</summary>
public class StripeBillingTests
{
    private static readonly DateTimeOffset Phase1Start = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Phase1End = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Phase2End = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task CreateCheckoutSessionAsync_SetsManagedPaymentsAndCustomerOrEmail()
    {
        bool emptyPrices = false;
        FakeHttp http = new(request =>
        {
            if (request.Method == HttpMethod.Get && request.Uri.AbsolutePath == "/v1/prices")
            {
                return emptyPrices
                    ? Json("""{"object":"list","url":"/v1/prices","has_more":false,"data":[]}""")
                    : Json("""
                        {"object":"list","url":"/v1/prices","has_more":false,"data":[
                          {"id":"price_plus","object":"price","lookup_key":"plus_monthly","unit_amount":300,"currency":"gbp"}]}
                        """);
            }

            if (request.Method == HttpMethod.Post && request.Uri.AbsolutePath == "/v1/checkout/sessions")
            {
                return Json("""
                    {"id":"cs_1","object":"checkout.session","status":"open","url":"https://checkout.stripe.test/cs_1","subscription":null}
                    """);
            }

            return (HttpStatusCode.NotFound, ErrorJson("not found"));
        });

        StripeBilling billing = new(Client(http));
        Guid userId = Guid.NewGuid();
        BillingPlan plan = BillingPlans.Find("plus_monthly")!;

        // New customer: sends CustomerEmail, omits Customer, enables ManagedPayments and sets metadata.
        StripeCheckoutSession? first = await billing.CreateCheckoutSessionAsync(
            new CheckoutSessionRequest(plan, userId, null, "harry@example.com",
                "https://reelshelf.test/ok", "https://reelshelf.test/cancel"),
            CancellationToken.None);

        Assert.Equal(new StripeCheckoutSession("cs_1", "open", "https://checkout.stripe.test/cs_1", null), first);
        string firstBody = Uri.UnescapeDataString(http.Requests[1].Body!);
        Assert.Contains("mode=subscription", firstBody);
        Assert.Contains("managed_payments[enabled]=true", firstBody);
        Assert.Contains($"client_reference_id={userId}", firstBody);
        Assert.Contains($"subscription_data[metadata][{StripeBilling.UserIdMetadataKey}]={userId}", firstBody);
        Assert.Contains($"integration_identifier={StripeBilling.IntegrationIdentifier}", firstBody);
        Assert.Contains("customer_email=harry@example.com", firstBody);
        Assert.DoesNotContain("&customer=", "&" + firstBody);

        // Existing customer: sends Customer and omits CustomerEmail.
        await billing.CreateCheckoutSessionAsync(
            new CheckoutSessionRequest(plan, userId, "cus_1", "harry@example.com",
                "https://reelshelf.test/ok", "https://reelshelf.test/cancel"),
            CancellationToken.None);

        string secondBody = Uri.UnescapeDataString(http.Requests[3].Body!);
        Assert.Contains("customer=cus_1", secondBody);
        Assert.DoesNotContain("customer_email=", secondBody);

        // Missing price returns null without attempting to create a session.
        emptyPrices = true;
        int requestsBefore = http.Requests.Count;
        Assert.Null(await billing.CreateCheckoutSessionAsync(
            new CheckoutSessionRequest(plan, userId, null, "harry@example.com",
                "https://reelshelf.test/ok", "https://reelshelf.test/cancel"),
            CancellationToken.None));
        Assert.Equal(requestsBefore + 1, http.Requests.Count);
    }

    [Fact]
    public async Task ScheduleDowngradeAsync_CreatesOrReusesScheduleAndUpdatesPhases()
    {
        long start = Phase1Start.ToUnixTimeSeconds();
        long end = Phase1End.ToUnixTimeSeconds();
        string scheduleJson = $$"""
            {"id":"sub_sched_1","object":"subscription_schedule","status":"active",
             "current_phase":{"start_date":{{start}},"end_date":{{end}}},
             "phases":[{"start_date":{{start}},"end_date":{{end}},"items":[{"price":"price_pro_yearly","quantity":1}]}]}
            """;

        FakeHttp http = new(request => (request.Method.Method, request.Uri.AbsolutePath) switch
        {
            ("POST", "/v1/subscription_schedules") => Json(scheduleJson),
            ("GET", "/v1/subscription_schedules/sub_sched_1") => Json(scheduleJson),
            ("POST", "/v1/subscription_schedules/sub_sched_1") => Json(scheduleJson),
            _ => (HttpStatusCode.NotFound, ErrorJson("unexpected"))
        });

        StripeBilling billing = new(Client(http));
        StripeSubscriptionState withoutSchedule = new("sub_1", "cus_1", "active", "pro_yearly", Phase1End, false, null,
            null, null, ItemId: "si_1", ScheduleId: null);

        await billing.ScheduleDowngradeAsync(withoutSchedule, "price_plus_monthly", BillingPlans.Monthly,
            CancellationToken.None);

        Assert.Equal(2, http.Requests.Count);
        Assert.Equal(("POST", "/v1/subscription_schedules"),
            (http.Requests[0].Method.Method, http.Requests[0].Uri.AbsolutePath));
        Assert.Contains("from_subscription=sub_1", Uri.UnescapeDataString(http.Requests[0].Body!));

        Assert.Equal(("POST", "/v1/subscription_schedules/sub_sched_1"),
            (http.Requests[1].Method.Method, http.Requests[1].Uri.AbsolutePath));
        string updateBody = Uri.UnescapeDataString(http.Requests[1].Body!);
        Assert.Contains("end_behavior=release", updateBody);
        Assert.Contains("proration_behavior=none", updateBody);
        Assert.Contains("phases[0][items][0][price]=price_pro_yearly", updateBody);
        Assert.Contains($"phases[0][start_date]={start}", updateBody);
        Assert.Contains($"phases[0][end_date]={end}", updateBody);
        Assert.Contains("phases[1][items][0][price]=price_plus_monthly", updateBody);
        Assert.Contains("phases[1][duration][interval]=month", updateBody);

        // With an existing schedule: reads it via GET instead of creating a new one, then updates it.
        http.Requests.Clear();
        await billing.ScheduleDowngradeAsync(withoutSchedule with { ScheduleId = "sub_sched_1" }, "price_plus_yearly",
            BillingPlans.Yearly, CancellationToken.None);

        Assert.Equal(2, http.Requests.Count);
        Assert.Equal(("GET", "/v1/subscription_schedules/sub_sched_1"),
            (http.Requests[0].Method.Method, http.Requests[0].Uri.AbsolutePath));
        Assert.Equal(("POST", "/v1/subscription_schedules/sub_sched_1"),
            (http.Requests[1].Method.Method, http.Requests[1].Uri.AbsolutePath));
        Assert.Contains("phases[1][duration][interval]=year", Uri.UnescapeDataString(http.Requests[1].Body!));
    }

    [Fact]
    public async Task GetSubscriptionAsync_ParsesNextPhaseAndSwallowsNotFound()
    {
        Guid userId = Guid.NewGuid();
        long start = Phase1Start.ToUnixTimeSeconds();
        long end = Phase1End.ToUnixTimeSeconds();
        long nextEnd = Phase2End.ToUnixTimeSeconds();

        string SubscriptionJson(string scheduleStatus, string nextLookupKey) => $$$"""
            {"id":"sub_1","object":"subscription","customer":"cus_1","status":"active",
             "cancel_at_period_end":false,"cancel_at":null,"ended_at":null,
             "metadata":{"{{{StripeBilling.UserIdMetadataKey}}}":"{{{userId}}}"},
             "items":{"object":"list","data":[{"id":"si_1","object":"subscription_item","current_period_end":{{{end}}},
               "price":{"id":"price_pro","object":"price","lookup_key":"pro_yearly"}}]},
             "schedule":{"id":"sub_sched_1","object":"subscription_schedule","status":"{{{scheduleStatus}}}",
               "current_phase":{"start_date":{{{start}}},"end_date":{{{end}}}},
               "phases":[
                 {"start_date":{{{start}}},"end_date":{{{end}}},"items":[{"price":{"id":"price_pro","object":"price","lookup_key":"pro_yearly"},"quantity":1}]},
                 {"start_date":{{{end}}},"end_date":{{{nextEnd}}},"items":[{"price":{"id":"price_next","object":"price","lookup_key":"{{{nextLookupKey}}}"},"quantity":1}]}]}}
            """;

        FakeHttp http = new(request => request.Uri.AbsolutePath switch
        {
            "/v1/subscriptions/sub_downgrade" => Json(SubscriptionJson("active", "plus_monthly")),
            "/v1/subscriptions/sub_same" => Json(SubscriptionJson("active", "pro_yearly")),
            "/v1/subscriptions/sub_released" => Json(SubscriptionJson("released", "plus_monthly")),
            _ => (HttpStatusCode.NotFound, ErrorJson("No such subscription"))
        });

        StripeBilling billing = new(Client(http));

        StripeSubscriptionState? downgrade = await billing.GetSubscriptionAsync("sub_downgrade", CancellationToken.None);
        Assert.NotNull(downgrade);
        Assert.Equal("cus_1", downgrade.CustomerId);
        Assert.Equal("pro_yearly", downgrade.LookupKey);
        Assert.Equal(Phase1End, downgrade.CurrentPeriodEnd);
        Assert.Equal(userId, downgrade.UserId);
        Assert.Equal("si_1", downgrade.ItemId);
        Assert.Equal("sub_sched_1", downgrade.ScheduleId);
        Assert.Equal("plus_monthly", downgrade.ScheduledLookupKey);
        Assert.Equal(Phase1End, downgrade.ScheduledAt);
        Assert.Contains("expand[0]=schedule.phases.items.price", Uri.UnescapeDataString(http.Requests[0].Uri.Query));

        // Same lookup key or inactive schedule yields no scheduled change.
        StripeSubscriptionState? same = await billing.GetSubscriptionAsync("sub_same", CancellationToken.None);
        Assert.NotNull(same);
        Assert.Null(same.ScheduledLookupKey);
        Assert.Null(same.ScheduledAt);

        StripeSubscriptionState? released = await billing.GetSubscriptionAsync("sub_released", CancellationToken.None);
        Assert.NotNull(released);
        Assert.Null(released.ScheduledLookupKey);
        Assert.Null(released.ScheduledAt);

        Assert.Null(await billing.GetSubscriptionAsync("sub_missing", CancellationToken.None));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task ExpireCheckoutSessionAndReleaseSchedule_SwallowBadRequestAndNotFound(HttpStatusCode status)
    {
        FakeHttp http = new(request =>
        {
            if (request.Uri.AbsolutePath == "/v1/checkout/sessions/cs_ok/expire")
            {
                return Json("""{"id":"cs_ok","object":"checkout.session","status":"expired"}""");
            }

            return (status, ErrorJson("already closed"));
        });

        StripeBilling billing = new(Client(http));

        Assert.True(await billing.ExpireCheckoutSessionAsync("cs_ok", CancellationToken.None));
        Assert.False(await billing.ExpireCheckoutSessionAsync("cs_gone", CancellationToken.None));
        await billing.ReleaseScheduleAsync("sub_sched_gone", CancellationToken.None);
    }

    private static StripeClient Client(FakeHttp http) =>
        new("rk_test_example", httpClient: new SystemNetHttpClient(new HttpClient(http)));

    private static (HttpStatusCode, string) Json(string body) => (HttpStatusCode.OK, body);

    private static string ErrorJson(string message) =>
        $$$"""{"error":{"message":"{{{message}}}","type":"invalid_request_error"}}""";

    private sealed record FakeRequest(HttpMethod Method, Uri Uri, string? Body);

    private sealed class FakeHttp(Func<FakeRequest, (HttpStatusCode Status, string Body)> answer) : HttpMessageHandler
    {
        public List<FakeRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string? body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            FakeRequest recorded = new(request.Method, request.RequestUri!, body);
            Requests.Add(recorded);
            (HttpStatusCode status, string json) = answer(recorded);
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
                RequestMessage = request
            };
        }
    }
}
