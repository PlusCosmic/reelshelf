using Reelshelf.Billing;
using Xunit;

namespace Reelshelf.Test.Billing;

public class BillingWebhookEventTests
{
    [Fact]
    public void Parse_CheckoutSessionCompleted_HandlesAccountRefsAndExpandedObjects()
    {
        Guid userId = Guid.NewGuid();
        BillingWebhookEvent standard = BillingWebhookEvent.Parse($$$$"""
            {"id":"evt_1","type":"checkout.session.completed","data":{"object":{"object":"checkout.session",
            "client_reference_id":"{{{{userId}}}}","customer":"cus_1","subscription":"sub_1","mode":"subscription"}}}
            """);
        Assert.Equal(new BillingWebhookEvent("evt_1", "checkout.session.completed", "sub_1", "cus_1", userId), standard);

        BillingWebhookEvent nullRef = BillingWebhookEvent.Parse("""
            {"id":"evt_2","type":"checkout.session.completed","data":{"object":{"client_reference_id":null,
            "customer":"cus_1","subscription":"sub_1"}}}
            """);
        Assert.Equal(new BillingWebhookEvent("evt_2", "checkout.session.completed", "sub_1", "cus_1", null), nullRef);

        BillingWebhookEvent nonGuidRef = BillingWebhookEvent.Parse("""
            {"id":"evt_3","type":"checkout.session.completed","data":{"object":{"client_reference_id":"not-a-guid",
            "customer":{"id":"cus_exp","object":"customer"},"subscription":{"id":"sub_exp","object":"subscription"}}}}
            """);
        Assert.Equal(new BillingWebhookEvent("evt_3", "checkout.session.completed", "sub_exp", "cus_exp", null),
            nonGuidRef);
    }

    [Fact]
    public void Parse_SubscriptionOtherAndMissingDataObject_CarryExpectedFields()
    {
        BillingWebhookEvent subscription = BillingWebhookEvent.Parse("""
            {"id":"evt_2","type":"customer.subscription.updated","data":{"object":{"id":"sub_2","object":"subscription",
            "customer":{"id":"cus_2","object":"customer"},"status":"active"}}}
            """);
        Assert.Equal(new BillingWebhookEvent("evt_2", "customer.subscription.updated", "sub_2", "cus_2", null),
            subscription);

        BillingWebhookEvent unhandled = BillingWebhookEvent.Parse("""
            {"id":"evt_6","type":"charge.refunded","data":{"object":{"id":"ch_6","customer":"cus_6"}}}
            """);
        Assert.Equal(new BillingWebhookEvent("evt_6", "charge.refunded", null, null, null), unhandled);

        BillingWebhookEvent missingObject = BillingWebhookEvent.Parse("""
            {"id":"evt_7","type":"customer.subscription.updated","data":{}}
            """);
        Assert.Equal(new BillingWebhookEvent("evt_7", "customer.subscription.updated", null, null, null), missingObject);

        BillingWebhookEvent missingData = BillingWebhookEvent.Parse("""
            {"id":"evt_8","type":"checkout.session.completed"}
            """);
        Assert.Equal(new BillingWebhookEvent("evt_8", "checkout.session.completed", null, null, null), missingData);
    }

    [Fact]
    public void Parse_InvoiceEvents_ExtractSubscriptionAcrossApiVersions()
    {
        BillingWebhookEvent nested = BillingWebhookEvent.Parse("""
            {"id":"evt_3","type":"invoice.payment_failed","data":{"object":{"id":"in_3","customer":"cus_3",
            "parent":{"type":"subscription_details","subscription_details":{"subscription":"sub_3"}}}}}
            """);
        Assert.Equal(new BillingWebhookEvent("evt_3", "invoice.payment_failed", "sub_3", "cus_3", null), nested);

        BillingWebhookEvent legacy = BillingWebhookEvent.Parse("""
            {"id":"evt_4","type":"invoice.paid","data":{"object":{"id":"in_4","customer":"cus_4","subscription":"sub_4"}}}
            """);
        Assert.Equal(new BillingWebhookEvent("evt_4", "invoice.paid", "sub_4", "cus_4", null), legacy);

        BillingWebhookEvent oneOff = BillingWebhookEvent.Parse("""
            {"id":"evt_5","type":"invoice.paid","data":{"object":{"id":"in_5","customer":"cus_5","parent":null}}}
            """);
        Assert.Equal(new BillingWebhookEvent("evt_5", "invoice.paid", null, "cus_5", null), oneOff);
    }

    [Fact]
    public void Parse_ScheduleEvents_ExtractSubscriptionAndMatchHandledTypes()
    {
        BillingWebhookEvent updated = BillingWebhookEvent.Parse("""
            {"id":"evt_1","type":"subscription_schedule.updated","data":{"object":{"id":"sub_sched_1","customer":"cus_1","subscription":"sub_1"}}}
            """);
        Assert.Equal(("sub_1", "cus_1"), (updated.SubscriptionId, updated.CustomerId));

        BillingWebhookEvent released = BillingWebhookEvent.Parse("""
            {"id":"evt_2","type":"subscription_schedule.released","data":{"object":{"id":"sub_sched_1","customer":"cus_1","subscription":null,"released_subscription":"sub_1"}}}
            """);
        Assert.Equal(("sub_1", "cus_1"), (released.SubscriptionId, released.CustomerId));

        foreach (string type in new[]
                 {
                     "checkout.session.completed",
                     "customer.subscription.created",
                     "customer.subscription.updated",
                     "customer.subscription.deleted",
                     "customer.subscription.paused",
                     "customer.subscription.resumed",
                     "invoice.paid",
                     "invoice.payment_failed",
                     "subscription_schedule.created",
                     "subscription_schedule.updated",
                     "subscription_schedule.released",
                     "subscription_schedule.canceled",
                     "subscription_schedule.completed"
                 })
        {
            Assert.Contains(type, BillingWebhookEvent.HandledTypes);
        }

        Assert.DoesNotContain("charge.refunded", BillingWebhookEvent.HandledTypes);
    }
}
