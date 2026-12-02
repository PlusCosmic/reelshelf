using Reelshelf.StorageCheck;
using Xunit;

namespace Reelshelf.Test.StorageCheck;

public class CheckSettingsTests
{
    private static readonly Dictionary<string, string> AwsStore = new()
    {
        ["Storage__Region"] = "eu-north-1",
        ["Storage__Bucket"] = "media-bucket",
        ["Storage__AccessKeyId"] = "AKIAEXAMPLE",
        ["Storage__SecretAccessKey"] = "secret-value",
        ["Storage__MediaBaseUrl"] = "https://media.example"
    };

    private static CheckSettings Parse(Dictionary<string, string> environment, params string[] args) =>
        Parse(environment, _ => throw new FileNotFoundException(), args);

    private static CheckSettings Parse(Dictionary<string, string> environment,
        Func<string, IReadOnlyList<string>> readFile, params string[] args) =>
        CheckSettings.Parse(["--site-origin", "https://reelshelf.app", .. args], environment, readFile)
        ?? throw new InvalidOperationException("help");

    [Fact]
    public void Environment_EnvFile_AndCliPrecedence_IgnoreR2()
    {
        // Environment with R2__* (what `infisical run --env=prod` injects) ignores R2 and unrelated settings.
        Dictionary<string, string> environment = new(AwsStore)
        {
            ["Storage__AccessKeyId"] = "from-environment",
            ["R2__AccountId"] = "0123456789abcdef",
            ["R2__AccessKeyId"] = "r2-key",
            ["R2__SecretAccessKey"] = "r2-secret",
            ["R2__Bucket"] = "r2-bucket",
            ["R2__MediaBaseUrl"] = "https://media.example",
            ["DatabaseConnectionString"] = "Host=db;Password=hunter2",
            ["Moderation__Cloudflare__ApiToken"] = "cloudflare-token"
        };

        CheckSettings fromEnv = Parse(environment);
        Assert.Equal("media-bucket", fromEnv.Store.Bucket);
        Assert.Equal("eu-north-1", fromEnv.Store.Region);
        Assert.Equal("", fromEnv.Store.AccountId);
        Assert.Null(fromEnv.Store.ServiceUrl);
        Assert.Equal(
            ["R2__AccessKeyId", "R2__AccountId", "R2__Bucket", "R2__MediaBaseUrl", "R2__SecretAccessKey"],
            fromEnv.Ignored);
        Assert.DoesNotContain(fromEnv.Sources, source => source.Name.StartsWith("R2", StringComparison.Ordinal));
        Assert.All(fromEnv.Sources, source => Assert.Equal("environment", source.Source));

        // --env-file wins over environment (including export prefix, literal values after '=', and ignored R2__* lines);
        // CLI options win over --env-file.
        string[] file =
        [
            "# written by secrets.sh",
            "",
            "Storage__Bucket=file-bucket",
            "Storage__AccessKeyId=AKIAFROMFILE",
            "export Storage__SecretAccessKey=a/b+c=d==",
            "R2__Bucket=ignored-in-file",
            "Unrelated__Setting=whatever"
        ];

        CheckSettings layered = Parse(environment, path => path == "/keys.env" ? file : throw new FileNotFoundException(),
            "--env-file", "/keys.env", "--storage-bucket", "cli-bucket");

        Assert.Equal("cli-bucket", layered.Store.Bucket);
        Assert.Equal("AKIAFROMFILE", layered.Store.AccessKeyId);
        // Everything after the first '=' is the value, taken literally.
        Assert.Equal("a/b+c=d==", layered.Store.SecretAccessKey);
        Assert.Contains("R2__Bucket (env file)", layered.Ignored);
        Assert.Contains(new SettingSource("Storage:Bucket", "command line"), layered.Sources);
        Assert.Contains(new SettingSource("Storage:AccessKeyId", "--env-file keys.env"), layered.Sources);
        Assert.Contains(new SettingSource("Storage:Region", "environment"), layered.Sources);
    }

    [Fact]
    public void ToolOptions_ConnectHostPort_AndHelp_AreParsed()
    {
        Dictionary<string, string> environment = new(AwsStore)
        {
            ["Moderation__EvidenceBucket"] = "evidence-bucket",
            ["Moderation__CloudFront__DistributionId"] = "E123"
        };

        CheckSettings settings = Parse(environment, "--media-connect-host", "d111.cloudfront.net", "--no-purge-wait",
            "--purge-wait-seconds=60", "--other-origin", "https://other.example/");

        Assert.Equal("evidence-bucket", settings.EvidenceBucket);
        Assert.Equal("E123", settings.DistributionId);
        Assert.Equal("d111.cloudfront.net", settings.MediaConnectHost);
        Assert.Null(settings.MediaConnectPort);
        Assert.False(settings.PurgeWait);
        Assert.Equal(TimeSpan.FromSeconds(60), settings.PurgeWaitLimit);
        Assert.Equal("https://other.example", settings.OtherOrigin);
        Assert.Equal("https://reelshelf.app", settings.SiteOrigin);

        CheckSettings withPort = Parse(new Dictionary<string, string>(AwsStore), "--media-connect-host", "127.0.0.1:9443");
        Assert.Equal("127.0.0.1", withPort.MediaConnectHost);
        Assert.Equal(9443, withPort.MediaConnectPort);

        Assert.Null(CheckSettings.Parse(["--help"], new Dictionary<string, string>(), _ => []));
        Assert.Null(CheckSettings.Parse(["-h"], new Dictionary<string, string>(), _ => []));
    }

    [Fact]
    public void SecretsAndEnvFileErrors_AreRefusedWithoutLeakingValues()
    {
        string[][] cliSecrets =
        [
            ["--storage-secret-access-key", "x"],
            ["--storage-access-key-id", "x"],
            ["--Storage:SecretAccessKey=x"]
        ];
        foreach (string[] args in cliSecrets)
        {
            UsageException cliError = Assert.Throws<UsageException>(() => Parse(new Dictionary<string, string>(AwsStore), args));
            Assert.Contains("never taken from the command line", cliError.Message);
        }

        UsageException malformed = Assert.Throws<UsageException>(() => Parse(new Dictionary<string, string>(AwsStore),
            _ => ["Storage__Bucket=media", "not a setting sk-very-secret"], "--env-file", "/keys.env"));
        Assert.Contains("line 2", malformed.Message);
        Assert.DoesNotContain("sk-very-secret", malformed.Message);

        UsageException unreadable = Assert.Throws<UsageException>(() => Parse(new Dictionary<string, string>(AwsStore),
            _ => throw new FileNotFoundException("missing"), "--env-file", "/missing.env"));
        Assert.Contains("--env-file", unreadable.Message);
        Assert.Contains("FileNotFoundException", unreadable.Message);

        UsageException partial = Assert.Throws<UsageException>(() => Parse(new Dictionary<string, string>
        {
            ["Storage__Region"] = "eu-north-1",
            ["Storage__SecretAccessKey"] = "secret-value"
        }));
        Assert.Contains("Storage:AccessKeyId", partial.Message);
        Assert.Contains("Storage:Bucket", partial.Message);
        Assert.DoesNotContain("secret-value", partial.Message);
    }

    [Fact]
    public void MissingRequiredSettings_InvalidOrigin_UnknownArgs_AndNonAwsDistribution_AreRefused()
    {
        Assert.Throws<UsageException>(() => Parse(new Dictionary<string, string> { ["R2__Bucket"] = "r2" }));

        UsageException missingOrigin = Assert.Throws<UsageException>(() =>
            CheckSettings.Parse([], new Dictionary<string, string>(AwsStore), _ => []));
        Assert.Contains("--site-origin", missingOrigin.Message);

        UsageException badOrigin = Assert.Throws<UsageException>(() =>
            CheckSettings.Parse(["--site-origin", "https://reelshelf.app/path"], new Dictionary<string, string>(AwsStore), _ => []));
        Assert.Contains("origin", badOrigin.Message);

        Assert.Throws<UsageException>(() => Parse(new Dictionary<string, string>(AwsStore), "--bucket", "x"));

        Dictionary<string, string> nonAwsDistribution = new(AwsStore)
        {
            ["Storage__Endpoint"] = "https://127.0.0.1:9000",
            ["Moderation__CloudFront__DistributionId"] = "E123"
        };
        Assert.Throws<UsageException>(() => Parse(nonAwsDistribution));
    }

    [Theory]
    [InlineData("--other-origin", "https://reelshelf.app", "must differ from --site-origin")]
    [InlineData("--media-connect-host", "host/with/path", "--media-connect-host")]
    [InlineData("--purge-wait-seconds", "3601", "--purge-wait-seconds")]
    public void InvalidToolOptionValues_AreRefused(string option, string value, string expectedMessage)
    {
        UsageException error = Assert.Throws<UsageException>(() =>
            Parse(new Dictionary<string, string>(AwsStore), option, value));

        Assert.Contains(expectedMessage, error.Message);
    }
}
