using Microsoft.Extensions.Configuration;
using Reelshelf.Billing;
using Xunit;

namespace Reelshelf.Test.Billing;

public class BillingOptionsTests
{
    private static IConfiguration Configuration(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(value => new KeyValuePair<string, string?>(value.Key, value.Value)))
            .Build();

    [Fact]
    public void FromConfiguration_ValidatesSecretsAndParsesOriginAndPlanChangeConfig()
    {
        Assert.Null(BillingOptions.FromConfiguration(Configuration(("Billing:WebhookSecret", "whsec_1"))));
        Assert.Null(BillingOptions.FromConfiguration(Configuration(
            ("Billing:SecretKey", "   "),
            ("Billing:WebhookSecret", "whsec_1"))));

        Assert.Throws<InvalidOperationException>(() =>
            BillingOptions.FromConfiguration(Configuration(("Billing:SecretKey", "rk_test_1"))));
        Assert.Throws<InvalidOperationException>(() =>
            BillingOptions.FromConfiguration(Configuration(
                ("Billing:SecretKey", "rk_test_1"),
                ("Billing:WebhookSecret", "   "))));

        BillingOptions? defaults = BillingOptions.FromConfiguration(Configuration(
            ("Billing:SecretKey", "rk_test_1"),
            ("Billing:WebhookSecret", "whsec_1")));
        Assert.NotNull(defaults);
        Assert.Equal("http://localhost:5173", defaults.FrontendOrigin);
        Assert.False(defaults.CanChangePlan);

        BillingOptions? configured = BillingOptions.FromConfiguration(Configuration(
            ("Billing:SecretKey", "rk_test_1"),
            ("Billing:WebhookSecret", "whsec_1"),
            ("FrontendOrigin", "https://reelshelf.app/"),
            ("Billing:PlanChangePortalConfiguration", "bpc_change_1")));
        Assert.NotNull(configured);
        Assert.Equal("https://reelshelf.app", configured.FrontendOrigin);
        Assert.True(configured.CanChangePlan);
        Assert.Equal("bpc_change_1", configured.PlanChangePortalConfiguration);
    }
}
