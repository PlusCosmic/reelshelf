using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Reelshelf.Auth;
using Reelshelf.Billing;
using Xunit;

namespace Reelshelf.Test.Billing;

public class BillingServiceTests
{
    private static readonly AuthenticatedUser User = new(Guid.NewGuid(), "harry", null, null, "harry@example.com", true,
        UserRole.Editor, null, []);

    private static (BillingService Service, FakeStripe Stripe, FakeStore Store) Build() => Build(new NoPlanEndingNotifier());

    private static (BillingService Service, FakeStripe Stripe, FakeStore Store) Build(IPlanEndingNotifier planEnding,
        string planChangeConfiguration = "bpc_change")
    {
        FakeStripe stripe = new();
        FakeStore store = new();
        store.Users.Add(User.Id);
        BillingOptions options = new()
        {
            SecretKey = "rk_test",
            WebhookSecret = "whsec_test",
            FrontendOrigin = "https://reelshelf.test",
            PlanChangePortalConfiguration = planChangeConfiguration
        };
        BillingService service = new(stripe, store, options, new MemoryCache(new MemoryCacheOptions()), planEnding,
            NullLogger<BillingService>.Instance);
        return (service, stripe, store);
    }

    private static StripeSubscriptionState State(string id, string customerId, string status = "active",
        string? lookupKey = "plus_monthly", Guid? userId = null) =>
        new(id, customerId, status, lookupKey, DateTimeOffset.Parse("2026-11-23T00:00:00Z"), false, null, null, userId);

    [Fact]
    public async Task StartCheckout_SendsRequestForNewAndExistingCustomer_AndRemembersSessionUnderLock()
    {
        var (service, stripe, store) = Build();

        CheckoutResult first = await service.StartCheckout(User, "pro_yearly", CancellationToken.None);

        Assert.Equal(new CheckoutResult(CheckoutOutcome.Created, "https://checkout.stripe.test/1"), first);
        Assert.Equal("cs_1", store.CheckoutSessions[User.Id]);
        Assert.Equal(1, store.CheckoutLocks);
        CheckoutSessionRequest firstRequest = Assert.Single(stripe.Checkouts);
        Assert.Equal("pro_yearly", firstRequest.Plan.LookupKey);
        Assert.Equal(User.Id, firstRequest.UserId);
        Assert.Null(firstRequest.CustomerId);
        Assert.Equal("harry@example.com", firstRequest.CustomerEmail);
        Assert.Equal("https://reelshelf.test/settings?billing=success", firstRequest.SuccessUrl);
        Assert.Equal("https://reelshelf.test/settings?billing=cancelled", firstRequest.CancelUrl);

        store.Customers[User.Id] = "cus_1";
        CheckoutResult second = await service.StartCheckout(User, "plus_monthly", CancellationToken.None);

        Assert.Equal(CheckoutOutcome.Created, second.Outcome);
        Assert.Equal("cus_1", stripe.Checkouts[1].CustomerId);
        Assert.Equal("cs_2", store.CheckoutSessions[User.Id]);
        Assert.Equal(2, store.CheckoutLocks);
    }

    [Fact]
    public async Task StartCheckout_RefusesUnknownPlanUnavailablePriceAndOpenSubscriptions()
    {
        var (service, stripe, store) = Build();

        Assert.Equal(CheckoutOutcome.UnknownPlan,
            (await service.StartCheckout(User, "free", CancellationToken.None)).Outcome);

        stripe.MissingPrices = true;
        Assert.Equal(CheckoutOutcome.PlanUnavailable,
            (await service.StartCheckout(User, "plus_monthly", CancellationToken.None)).Outcome);
        stripe.MissingPrices = false;

        foreach (string status in new[] { "active", "trialing", "past_due", "unpaid", "paused" })
        {
            store.Subscriptions.Clear();
            store.Subscriptions.Add(new BillingSubscription("sub_1", User.Id, status, "plus_monthly", AccountTier.Plus,
                null, false, null, null));

            CheckoutResult result = await service.StartCheckout(User, "pro_monthly", CancellationToken.None);

            Assert.Equal(CheckoutOutcome.AlreadySubscribed, result.Outcome);
        }

        Assert.Empty(stripe.Checkouts);
    }

    [Fact]
    public async Task StartCheckout_AllowsEndedOrIncompleteSubscriptions()
    {
        foreach (string status in new[] { "canceled", "incomplete", "incomplete_expired" })
        {
            var (service, _, store) = Build();
            store.Subscriptions.Add(new BillingSubscription("sub_1", User.Id, status, "plus_monthly", AccountTier.Plus,
                null, false, null, null));

            CheckoutResult result = await service.StartCheckout(User, "plus_monthly", CancellationToken.None);

            Assert.Equal(CheckoutOutcome.Created, result.Outcome);
        }
    }

    [Fact]
    public async Task StartCheckout_AfterAPaymentTheWebhookHasntBroughtYet_RecordsItAndRefusesASecond()
    {
        var (service, stripe, store) = Build();
        await service.StartCheckout(User, "plus_monthly", CancellationToken.None);
        stripe.Sessions["cs_1"] = stripe.Sessions["cs_1"] with { Status = "complete", SubscriptionId = "sub_1" };
        stripe.Subscriptions["sub_1"] = State("sub_1", "cus_1", userId: User.Id);

        CheckoutResult result = await service.StartCheckout(User, "pro_monthly", CancellationToken.None);

        Assert.Equal(CheckoutOutcome.AlreadySubscribed, result.Outcome);
        Assert.Single(stripe.Checkouts);
        Assert.Equal("active", Assert.Single(store.Subscriptions).Status);
        Assert.Equal("cus_1", store.Customers[User.Id]);
    }

    [Fact]
    public async Task StartCheckout_ExpiresOpenPreviousCheckout_AndProceedsIfExpireReportsAlreadyClosed()
    {
        var (service, stripe, _) = Build();
        await service.StartCheckout(User, "plus_monthly", CancellationToken.None);

        CheckoutResult second = await service.StartCheckout(User, "pro_yearly", CancellationToken.None);

        Assert.Equal(new CheckoutResult(CheckoutOutcome.Created, "https://checkout.stripe.test/2"), second);
        Assert.Equal(["cs_1"], stripe.Expired);

        // If the previous open session expired elsewhere before ExpireCheckoutSessionAsync landed (returns false,
        // re-read shows "expired"), a new checkout is still created.
        stripe.CompleteOnExpire = id => stripe.Sessions[id] with { Status = "expired", Url = null };
        CheckoutResult third = await service.StartCheckout(User, "plus_monthly", CancellationToken.None);

        Assert.Equal(new CheckoutResult(CheckoutOutcome.Created, "https://checkout.stripe.test/3"), third);
    }

    [Fact]
    public async Task StartCheckout_WhenTheOpenOneIsPaidAsItIsExpired_RefusesASecond()
    {
        var (service, stripe, _) = Build();
        await service.StartCheckout(User, "plus_monthly", CancellationToken.None);
        stripe.Subscriptions["sub_1"] = State("sub_1", "cus_1", userId: User.Id);
        stripe.CompleteOnExpire = id => stripe.Sessions[id] with { Status = "complete", SubscriptionId = "sub_1" };

        CheckoutResult result = await service.StartCheckout(User, "plus_monthly", CancellationToken.None);

        Assert.Equal(CheckoutOutcome.AlreadySubscribed, result.Outcome);
        Assert.Single(stripe.Checkouts);
    }

    [Fact]
    public async Task StartCheckout_AfterACompletedCheckoutWhosePaymentFailed_IsAllowed()
    {
        var (service, stripe, _) = Build();
        await service.StartCheckout(User, "plus_monthly", CancellationToken.None);
        stripe.Sessions["cs_1"] = stripe.Sessions["cs_1"] with { Status = "complete", SubscriptionId = "sub_1" };
        stripe.Subscriptions["sub_1"] = State("sub_1", "cus_1", status: "incomplete", userId: User.Id);

        CheckoutResult result = await service.StartCheckout(User, "plus_monthly", CancellationToken.None);

        Assert.Equal(CheckoutOutcome.Created, result.Outcome);
    }

    [Fact]
    public async Task OpenPortal_ReturnsNullWithoutCustomer_AndPortalUrlWithCustomer()
    {
        var (service, stripe, store) = Build();
        Assert.Null(await service.OpenPortal(User, CancellationToken.None));

        store.Customers[User.Id] = "cus_1";
        string? url = await service.OpenPortal(User, CancellationToken.None);

        Assert.Equal("https://portal.stripe.test/cus_1", url);
        Assert.Equal("https://reelshelf.test/settings?billing=portal", stripe.PortalReturnUrl);
    }

    [Fact]
    public async Task HandleWebhook_LinksCustomerRecordsCurrentStripeStateAndIgnoresUnhandledEvents()
    {
        // Unhandled events read nothing.
        var (service, stripe, store) = Build();
        await service.HandleWebhook(
            new BillingWebhookEvent("evt_0", "charge.refunded", "sub_1", "cus_1", null), CancellationToken.None);
        Assert.Equal(0, stripe.SubscriptionReads);
        Assert.Empty(store.Subscriptions);

        // checkout.session.completed links the customer and records the subscription.
        stripe.Subscriptions["sub_1"] = State("sub_1", "cus_1", lookupKey: "pro_monthly");
        await service.HandleWebhook(
            new BillingWebhookEvent("evt_1", "checkout.session.completed", "sub_1", "cus_1", User.Id),
            CancellationToken.None);
        Assert.Equal("cus_1", store.Customers[User.Id]);
        Assert.Equal(new BillingSubscription("sub_1", User.Id, "active", "pro_monthly", AccountTier.Pro,
            DateTimeOffset.Parse("2026-11-23T00:00:00Z"), false, null, null), Assert.Single(store.Subscriptions));

        // Repeated deliveries leave one row; late out-of-order events still end in Stripe's current state.
        BillingWebhookEvent invoicePaid = new("evt_2", "invoice.paid", "sub_1", "cus_1", null);
        await service.HandleWebhook(invoicePaid, CancellationToken.None);
        await service.HandleWebhook(invoicePaid, CancellationToken.None);
        Assert.Single(store.Subscriptions);

        stripe.Subscriptions["sub_1"] = State("sub_1", "cus_1", status: "canceled", lookupKey: "legacy_plan");
        await service.HandleWebhook(
            new BillingWebhookEvent("evt_old", "customer.subscription.created", "sub_1", "cus_1", null),
            CancellationToken.None);
        BillingSubscription updated = Assert.Single(store.Subscriptions);
        Assert.Equal("canceled", updated.Status);
        Assert.Null(updated.Tier);

        // A subscription event arriving before checkout.session.completed finds the account from metadata.
        var (earlyService, earlyStripe, earlyStore) = Build();
        earlyStripe.Subscriptions["sub_early"] = State("sub_early", "cus_early", userId: User.Id);
        await earlyService.HandleWebhook(
            new BillingWebhookEvent("evt_early", "customer.subscription.created", "sub_early", "cus_early", null),
            CancellationToken.None);
        Assert.Equal("cus_early", earlyStore.Customers[User.Id]);
        Assert.Equal(User.Id, Assert.Single(earlyStore.Subscriptions).UserId);
    }

    [Fact]
    public async Task SyncSubscription_ReadsAndRecordsUnderSubscriptionLock_ForWebhooksAndSettledCheckouts()
    {
        var (service, stripe, store) = Build();
        store.Customers[User.Id] = "cus_1";
        stripe.Subscriptions["sub_1"] = State("sub_1", "cus_1");
        stripe.OnSubscriptionRead = id =>
        {
            Assert.Contains(id, store.HeldSubscriptionLocks);
            store.Log.Add($"read {id}");
        };

        await service.HandleWebhook(new BillingWebhookEvent("evt_1", "invoice.paid", "sub_1", "cus_1", null),
            CancellationToken.None);
        Assert.Equal(["lock sub_1", "read sub_1", "upsert sub_1", "release sub_1"], store.Log);

        // Settling a previous checkout also syncs under the subscription lock.
        var (checkoutService, checkoutStripe, checkoutStore) = Build();
        await checkoutService.StartCheckout(User, "plus_monthly", CancellationToken.None);
        checkoutStripe.Sessions["cs_1"] =
            checkoutStripe.Sessions["cs_1"] with { Status = "complete", SubscriptionId = "sub_2" };
        checkoutStripe.Subscriptions["sub_2"] = State("sub_2", "cus_2", userId: User.Id);
        checkoutStripe.OnSubscriptionRead = id => Assert.Contains(id, checkoutStore.HeldSubscriptionLocks);

        await checkoutService.StartCheckout(User, "pro_monthly", CancellationToken.None);
        Assert.Equal(["lock sub_2", "upsert sub_2", "release sub_2"], checkoutStore.Log);
    }

    [Fact]
    public async Task SyncSubscription_WhenRecordedForAnotherAccount_KeepsOwnerAndSuppressesNotifications()
    {
        RecordingPlanEnding planEnding = new();
        var (service, stripe, store) = Build(planEnding);
        Guid other = Guid.NewGuid();
        store.Users.Add(other);
        store.Customers[User.Id] = "cus_1";
        store.Subscriptions.Add(new BillingSubscription("sub_1", other, "active", "plus_monthly", AccountTier.Plus,
            null, false, null, null));
        stripe.Subscriptions["sub_1"] = State("sub_1", "cus_1") with { CancelAtPeriodEnd = true };

        await service.HandleWebhook(new BillingWebhookEvent("evt_1", "customer.subscription.updated", "sub_1", "cus_1",
            null), CancellationToken.None);

        BillingSubscription recorded = Assert.Single(store.Subscriptions);
        Assert.Equal(other, recorded.UserId);
        Assert.True(recorded.CancelAtPeriodEnd);
        Assert.Empty(stripe.Cancelled);
        Assert.Empty(planEnding.Ends);
    }

    [Fact]
    public async Task SyncSubscription_HandlesUnknownCustomersAndCancelsBillableOrphansOnly()
    {
        // No account owns the customer and no user hint -> left alone (may be Dashboard-created).
        var (unknownService, unknownStripe, unknownStore) = Build();
        unknownStripe.Subscriptions["sub_1"] = State("sub_1", "cus_unknown");
        await unknownService.HandleWebhook(
            new BillingWebhookEvent("evt_1", "customer.subscription.updated", "sub_1", "cus_unknown", null),
            CancellationToken.None);
        Assert.Empty(unknownStore.Subscriptions);
        Assert.Empty(unknownStripe.Cancelled);

        // Checkout for a deleted account -> cancelled.
        var (deletedService, deletedStripe, deletedStore) = Build();
        Guid deleted = Guid.NewGuid();
        deletedStripe.Subscriptions["sub_del"] = State("sub_del", "cus_del", userId: deleted);
        await deletedService.HandleWebhook(
            new BillingWebhookEvent("evt_2", "checkout.session.completed", "sub_del", "cus_del", deleted),
            CancellationToken.None);
        Assert.Equal(["sub_del"], deletedStripe.Cancelled);
        Assert.Empty(deletedStore.Subscriptions);

        // Subscription of an account being deleted (linked customer, user row gone/deleting) -> cancelled.
        var (deletingService, deletingStripe, deletingStore) = Build();
        deletingStore.Customers[User.Id] = "cus_1";
        deletingStore.Users.Remove(User.Id);
        deletingStripe.Subscriptions["sub_1"] = State("sub_1", "cus_1");
        await deletingService.HandleWebhook(
            new BillingWebhookEvent("evt_3", "customer.subscription.updated", "sub_1", "cus_1", null),
            CancellationToken.None);
        Assert.Equal(["sub_1"], deletingStripe.Cancelled);

        // Already-canceled subscription of a gone account -> left alone.
        var (goneService, goneStripe, _) = Build();
        goneStripe.Subscriptions["sub_done"] = State("sub_done", "cus_done", status: "canceled", userId: Guid.NewGuid());
        await goneService.HandleWebhook(
            new BillingWebhookEvent("evt_4", "customer.subscription.deleted", "sub_done", "cus_done", null),
            CancellationToken.None);
        Assert.Empty(goneStripe.Cancelled);
    }

    [Fact]
    public async Task SyncSubscription_NotifiesPlanEndingOnce_ForCancelAtPeriodEndOrCancelAt_AndSwallowsErrors()
    {
        RecordingPlanEnding planEnding = new();
        var (service, stripe, store) = Build(planEnding);
        store.Customers[User.Id] = "cus_1";
        stripe.Subscriptions["sub_1"] = State("sub_1", "cus_1");
        BillingWebhookEvent updated = new("evt_1", "customer.subscription.updated", "sub_1", "cus_1", null);
        await service.HandleWebhook(updated, CancellationToken.None);
        Assert.Empty(planEnding.Ends);

        // CancelAtPeriodEnd notifies once, not on repeat deliveries.
        stripe.Subscriptions["sub_1"] = State("sub_1", "cus_1") with { CancelAtPeriodEnd = true };
        await service.HandleWebhook(updated, CancellationToken.None);
        await service.HandleWebhook(updated, CancellationToken.None);
        Assert.Equal((User.Id, DateTimeOffset.Parse("2026-11-23T00:00:00Z")), Assert.Single(planEnding.Ends));

        // A fixed CancelAt date also triggers notification, and a throwing notifier does not break the sync.
        DateTimeOffset fixedEnd = DateTimeOffset.Parse("2026-12-01T12:00:00Z");
        planEnding.ThrowOnNotify = true;
        stripe.Subscriptions["sub_2"] = State("sub_2", "cus_1") with { CancelAt = fixedEnd };
        await service.HandleWebhook(
            new BillingWebhookEvent("evt_2", "customer.subscription.updated", "sub_2", "cus_1", null),
            CancellationToken.None);

        Assert.Equal(2, planEnding.Ends.Count);
        Assert.Equal((User.Id, fixedEnd), planEnding.Ends[1]);
        Assert.Contains(store.Subscriptions, s => s.Id == "sub_2" && s.CancelAt == fixedEnd);
    }

    [Fact]
    public async Task Prices_AreReadFromStripeOnceAndKeyedByLookupKey()
    {
        var (service, stripe, _) = Build();
        stripe.Prices.Add(new StripePlanPrice("plus_monthly", 300, "gbp"));
        stripe.Prices.Add(new StripePlanPrice("pro_yearly", 8_000, "gbp"));

        IReadOnlyDictionary<string, StripePlanPrice> first = await service.GetPrices(CancellationToken.None);
        IReadOnlyDictionary<string, StripePlanPrice> second = await service.GetPrices(CancellationToken.None);

        Assert.Equal(300, first["plus_monthly"].UnitAmount);
        Assert.False(first.ContainsKey("plus_yearly"));
        Assert.Same(first, second);
        Assert.Equal(1, stripe.PriceReads);
    }

    [Fact]
    public async Task CancelAll_CancelsOnlySubscriptionsThatCouldStillBill()
    {
        var (service, stripe, store) = Build();
        foreach (string status in new[] { "active", "past_due", "unpaid", "incomplete", "canceled", "incomplete_expired" })
        {
            store.Subscriptions.Add(new BillingSubscription($"sub_{status}", User.Id, status, "plus_monthly",
                AccountTier.Plus, null, false, null, null));
        }

        await service.CancelAllAsync(User.Id, CancellationToken.None);

        Assert.Equal(["sub_active", "sub_past_due", "sub_unpaid", "sub_incomplete"], stripe.Cancelled);
    }

    /// <summary>An account on <paramref name="lookupKey"/>, recorded locally and at Stripe, with every plan's price.</summary>
    private static (BillingService Service, FakeStripe Stripe, FakeStore Store) Subscribed(string lookupKey,
        string planChangeConfiguration = "bpc_change")
    {
        var (service, stripe, store) = Build(new NoPlanEndingNotifier(), planChangeConfiguration);
        foreach (BillingPlan plan in BillingPlans.All)
        {
            stripe.Prices.Add(new StripePlanPrice(plan.LookupKey, 100, "gbp", $"price_{plan.LookupKey}"));
        }

        store.Customers[User.Id] = "cus_1";
        StripeSubscriptionState state = State("sub_1", "cus_1", lookupKey: lookupKey, userId: User.Id) with
        {
            ItemId = "si_1"
        };
        stripe.Subscriptions["sub_1"] = state;
        store.Subscriptions.Add(new BillingSubscription("sub_1", User.Id, "active", lookupKey,
            BillingPlans.Find(lookupKey)!.Tier, state.CurrentPeriodEnd, false, null, null));
        return (service, stripe, store);
    }

    [Theory]
    [InlineData("plus_monthly", "pro_monthly", true)]
    [InlineData("plus_yearly", "pro_monthly", true)]
    [InlineData("plus_monthly", "plus_yearly", true)]
    [InlineData("pro_monthly", "plus_yearly", false)]
    [InlineData("pro_yearly", "pro_monthly", false)]
    [InlineData("pro_yearly", "plus_monthly", false)]
    public void IsUpgrade_IsAHigherTierOrYearlyInsteadOfMonthly(string from, string to, bool upgrade)
    {
        Assert.Equal(upgrade, BillingService.IsUpgrade(BillingPlans.Find(from)!, BillingPlans.Find(to)!));
    }

    [Fact]
    public async Task ChangePlan_ToABetterPlan_OpensStripesConfirmationForIt()
    {
        var (service, stripe, _) = Subscribed("plus_monthly");

        PlanChangeResult result = await service.ChangePlan(User, "pro_yearly", CancellationToken.None);

        Assert.Equal(new PlanChangeResult(PlanChangeOutcome.Confirm, "https://portal.stripe.test/confirm/1"), result);
        Assert.Equal(new PlanChangeSessionRequest("cus_1", "sub_1", "si_1", "price_pro_yearly", "bpc_change",
            "https://reelshelf.test/settings?billing=portal"), Assert.Single(stripe.PlanChanges));
        Assert.Empty(stripe.Downgrades);
    }

    [Fact]
    public async Task ChangePlan_ToALesserPlan_WaitsForTheEndOfThePaidPeriod()
    {
        var (service, stripe, store) = Subscribed("pro_yearly");

        PlanChangeResult result = await service.ChangePlan(User, "plus_monthly", CancellationToken.None);

        DateTimeOffset periodEnd = stripe.Subscriptions["sub_1"].CurrentPeriodEnd!.Value;
        Assert.Equal(new PlanChangeResult(PlanChangeOutcome.Scheduled, At: periodEnd), result);
        Assert.Equal(("sub_1", "price_plus_monthly", "month"), Assert.Single(stripe.Downgrades));
        Assert.Empty(stripe.PlanChanges);

        // Recorded at once, without waiting for the webhook; the account keeps Pro until then.
        BillingSubscription recorded = Assert.Single(store.Subscriptions);
        Assert.Equal(("plus_monthly", periodEnd), (recorded.ScheduledLookupKey, recorded.ScheduledAt));
        Assert.Equal(AccountTier.Pro, recorded.Tier);
    }

    [Fact]
    public async Task ChangePlanAndKeepPlan_DropWaitingDowngrade()
    {
        // Upgrading with a downgrade waiting releases the schedule first.
        var (upgradeService, upgradeStripe, upgradeStore) = Subscribed("pro_monthly");
        await upgradeService.ChangePlan(User, "plus_monthly", CancellationToken.None);
        PlanChangeResult upgrade = await upgradeService.ChangePlan(User, "pro_yearly", CancellationToken.None);
        Assert.Equal(PlanChangeOutcome.Confirm, upgrade.Outcome);
        Assert.Equal(["sub_sched_1"], upgradeStripe.Released);
        Assert.Null(Assert.Single(upgradeStore.Subscriptions).ScheduledLookupKey);

        // Changing back to the current plan drops the waiting downgrade.
        var (sameService, sameStripe, sameStore) = Subscribed("pro_monthly");
        await sameService.ChangePlan(User, "plus_monthly", CancellationToken.None);
        PlanChangeResult same = await sameService.ChangePlan(User, "pro_monthly", CancellationToken.None);
        Assert.Equal(PlanChangeOutcome.SamePlan, same.Outcome);
        Assert.Equal(["sub_sched_1"], sameStripe.Released);
        Assert.Null(Assert.Single(sameStore.Subscriptions).ScheduledLookupKey);

        // KeepPlan returns false with no schedule, true once one exists and drops it.
        var (keepService, keepStripe, keepStore) = Subscribed("pro_monthly");
        Assert.False(await keepService.KeepPlan(User, CancellationToken.None));
        await keepService.ChangePlan(User, "plus_yearly", CancellationToken.None);
        Assert.True(await keepService.KeepPlan(User, CancellationToken.None));
        Assert.Equal(["sub_sched_1"], keepStripe.Released);
        Assert.Null(Assert.Single(keepStore.Subscriptions).ScheduledLookupKey);
    }

    [Fact]
    public async Task ChangePlan_IsRefusedWhenItCantApply()
    {
        var (unconfigured, _, _) = Subscribed("plus_monthly", planChangeConfiguration: "");
        Assert.Equal(PlanChangeOutcome.Unavailable,
            (await unconfigured.ChangePlan(User, "pro_monthly", CancellationToken.None)).Outcome);

        var (service, _, store) = Subscribed("plus_monthly");
        Assert.Equal(PlanChangeOutcome.UnknownPlan,
            (await service.ChangePlan(User, "free", CancellationToken.None)).Outcome);
        Assert.Equal(PlanChangeOutcome.SamePlan,
            (await service.ChangePlan(User, "plus_monthly", CancellationToken.None)).Outcome);

        // Set to end, or a payment failing: that is sorted out in the portal first.
        store.Subscriptions[0] = store.Subscriptions[0] with { CancelAtPeriodEnd = true };
        Assert.Equal(PlanChangeOutcome.NotChangeable,
            (await service.ChangePlan(User, "pro_monthly", CancellationToken.None)).Outcome);
        store.Subscriptions[0] = store.Subscriptions[0] with { CancelAtPeriodEnd = false, Status = "past_due" };
        Assert.Equal(PlanChangeOutcome.NotChangeable,
            (await service.ChangePlan(User, "pro_monthly", CancellationToken.None)).Outcome);

        store.Subscriptions.Clear();
        Assert.Equal(PlanChangeOutcome.NotSubscribed,
            (await service.ChangePlan(User, "pro_monthly", CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task AccountTierService_ResolvesTiersAndFiltersMinimumAcrossGrantedAndPaid()
    {
        FakeStore store = new();
        FakeAccessStore access = new();
        AccountTierService tiers = new(store, access);

        Guid paidPro = Guid.NewGuid();
        Guid grantedPlus = Guid.NewGuid();
        Guid grantedUnlimited = Guid.NewGuid();
        Guid lapsedPro = Guid.NewGuid();
        Guid freeUser = Guid.NewGuid();

        store.Subscriptions.Add(new BillingSubscription("sub_pro", paidPro, "active", "pro_monthly", AccountTier.Pro,
            null, false, null, null));
        store.Subscriptions.Add(new BillingSubscription("sub_lapsed", lapsedPro, "canceled", "pro_monthly",
            AccountTier.Pro, null, false, null, null));
        access.GrantedTiers[grantedPlus] = AccountTier.Plus;
        access.GrantedTiers[grantedUnlimited] = AccountTier.Unlimited;

        AuthenticatedUser authPro = User with { Id = paidPro, GrantedTier = AccountTier.Plus };
        Assert.Equal(AccountTier.Pro, await tiers.GetTier(authPro));
        Assert.Equal(AccountTier.Plus, await tiers.GetTier(grantedPlus));
        Assert.Equal(AccountTier.Unlimited, await tiers.GetTier(grantedUnlimited));
        Assert.Equal(AccountTier.Free, await tiers.GetTier(lapsedPro));
        Assert.Equal(AccountTier.Free, await tiers.GetTier(freeUser));

        Guid[] all = [freeUser, lapsedPro, grantedPlus, paidPro, grantedUnlimited];
        Assert.Equal([grantedPlus, paidPro, grantedUnlimited], await tiers.FilterAtLeast(AccountTier.Plus, all));
        Assert.Equal([paidPro, grantedUnlimited], await tiers.FilterAtLeast(AccountTier.Pro, all));
        Assert.Equal([grantedUnlimited], await tiers.FilterAtLeast(AccountTier.Unlimited, all));
    }

    private sealed class RecordingPlanEnding : IPlanEndingNotifier
    {
        public List<(Guid UserId, DateTimeOffset EndsAt)> Ends { get; } = [];
        public bool ThrowOnNotify { get; set; }

        public Task SubscriptionEndingAsync(Guid userId, BillingSubscription subscription, DateTimeOffset endsAt,
            CancellationToken cancellationToken)
        {
            Ends.Add((userId, endsAt));
            if (ThrowOnNotify)
            {
                throw new InvalidOperationException("mail down");
            }

            return Task.CompletedTask;
        }
    }

    private sealed class FakeAccessStore : IAccountAccessStore
    {
        public Dictionary<Guid, AccountTier?> GrantedTiers { get; } = [];

        public Task<AccountTier?> GetGrantedTier(Guid userId) =>
            Task.FromResult(GrantedTiers.GetValueOrDefault(userId));

        public Task<List<Guid>> GetUserIdsWithGrantedTierAtLeast(AccountTier minimum) =>
            Task.FromResult(GrantedTiers
                .Where(pair => pair.Value is { } tier && tier >= minimum)
                .Select(pair => pair.Key)
                .ToList());

        public Task<List<AccountAccessRow>> FindAccounts(string query, int limit) =>
            throw new NotImplementedException();

        public Task<AccountAccessRow?> GetAccount(Guid userId) => throw new NotImplementedException();
        public Task<List<AccountAccessChange>> GetChanges(Guid userId) => throw new NotImplementedException();

        public Task<AccessChangeOutcome> SetRole(Guid userId, UserRole role, Guid changedBy, string reason) =>
            throw new NotImplementedException();

        public Task<AccessChangeOutcome> SetGrantedTier(Guid userId, AccountTier? tier, Guid changedBy, string reason) =>
            throw new NotImplementedException();

        public Task<AccessChangeOutcome> SetSuspended(Guid userId, bool suspended, Guid changedBy, string reason) =>
            throw new NotImplementedException();
    }
}
