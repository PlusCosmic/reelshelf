using System.Text.Json;
using Reelshelf.Ops;
using Reelshelf.Video.R2;
using Xunit;

namespace Reelshelf.Test.Ops;

public class OpsObjectStoreTests
{
    [Fact]
    public void ObjectStore_ReportsAwsS3_S3Compatible_AndUnconfigured_WithoutLeakingSecrets()
    {
        OpsObjectStore aws = OpsService.ObjectStore(new R2Options
        {
            Region = "eu-north-1",
            AccessKeyId = "AKIAEXAMPLE",
            SecretAccessKey = "very-secret",
            Bucket = "reelshelf-media",
            MediaBaseUrl = "https://media.reelshelf.test"
        });

        Assert.Equal(new OpsObjectStore(true, "s3", "eu-north-1", null, "reelshelf-media", "https://media.reelshelf.test"),
            aws);
        string awsJson = JsonSerializer.Serialize(aws);
        Assert.DoesNotContain("AKIAEXAMPLE", awsJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("very-secret", awsJson, StringComparison.OrdinalIgnoreCase);

        OpsObjectStore compatible = OpsService.ObjectStore(new R2Options
        {
            Endpoint = "https://objects.example.test",
            Region = "auto",
            AccessKeyId = "compat-key",
            SecretAccessKey = "compat-secret",
            Bucket = "clips",
            MediaBaseUrl = "https://media.example.test"
        });

        Assert.Equal(
            new OpsObjectStore(true, "s3-compatible", "auto", "objects.example.test", "clips",
                "https://media.example.test"),
            compatible);
        string compatibleJson = JsonSerializer.Serialize(compatible);
        Assert.DoesNotContain("compat-key", compatibleJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("compat-secret", compatibleJson, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(new OpsObjectStore(false, null, null, null, null, null), OpsService.ObjectStore(null));
    }
}
