using System.Security.Cryptography;

namespace Reelshelf.Auth.Apple;

/// <summary>
/// Sign in with Apple's settings. <c>AppleServicesId</c> is the client id the web (and Android) sign-in uses,
/// <c>AppleBundleId</c> the iOS app's; <c>ApplePrivateKey</c> is the <c>.p8</c> key (PEM) whose id is
/// <c>AppleKeyId</c>, from the team <c>AppleTeamId</c>. Apple is enabled only when all five are set.
/// </summary>
public sealed class AppleConfiguration
{
    public const string ServicesIdKey = "AppleServicesId";
    public const string BundleIdKey = "AppleBundleId";
    public const string TeamIdKey = "AppleTeamId";
    public const string KeyIdKey = "AppleKeyId";
    public const string PrivateKeyKey = "ApplePrivateKey";

    private static readonly string[] Keys = [ServicesIdKey, BundleIdKey, TeamIdKey, KeyIdKey, PrivateKeyKey];

    /// <summary>Apple left switched off: its routes answer 404.</summary>
    public static readonly AppleConfiguration Disabled = new("", "", "", "", "");

    public AppleConfiguration(string servicesId, string bundleId, string teamId, string keyId, string privateKey)
    {
        ServicesId = servicesId;
        BundleId = bundleId;
        TeamId = teamId;
        KeyId = keyId;
        PrivateKeyPem = privateKey;
    }

    public string ServicesId { get; }
    public string BundleId { get; }
    public string TeamId { get; }
    public string KeyId { get; }
    public string PrivateKeyPem { get; }

    public bool IsEnabled => ServicesId.Length > 0;

    /// <summary>The client ids Apple may issue tokens to for Reelshelf: the web's services id and the iOS bundle id.</summary>
    public IReadOnlyList<string> ClientIds => IsEnabled ? [ServicesId, BundleId] : [];

    /// <summary>
    /// Reads the five keys. All blank leaves Apple disabled, so a deployment whose secrets aren't populated yet keeps
    /// starting. Some set but not all, or a key that isn't a valid EC private key, is a misconfiguration and throws
    /// on startup, naming what to fix. Document generation builds without secrets, so <c>OpenApi</c> never throws.
    /// </summary>
    public static AppleConfiguration Read(IConfiguration configuration, IHostEnvironment environment)
    {
        Dictionary<string, string> values = Keys.ToDictionary(key => key, key => Normalize(key, configuration[key]));
        bool lenient = environment.IsEnvironment("OpenApi");

        if (values.Values.All(value => value.Length == 0))
        {
            return Disabled;
        }

        string[] missing = Keys.Where(key => values[key].Length == 0).ToArray();
        if (missing.Length > 0)
        {
            return lenient
                ? Disabled
                : throw new InvalidOperationException(
                    $"Sign in with Apple is partly configured. Missing or empty: {string.Join(", ", missing)}. " +
                    $"Set all of {string.Join(", ", Keys)}, or none of them to leave Apple switched off.");
        }

        if (!IsValidPrivateKey(values[PrivateKeyKey]))
        {
            return lenient
                ? Disabled
                : throw new InvalidOperationException(
                    $"{PrivateKeyKey} isn't a valid EC private key. Paste the whole .p8 file Apple issued, " +
                    "including its BEGIN and END lines.");
        }

        return new AppleConfiguration(values[ServicesIdKey], values[BundleIdKey], values[TeamIdKey],
            values[KeyIdKey], values[PrivateKeyKey]);
    }

    /// <summary>A fresh signing key for one client secret; the caller disposes it.</summary>
    public ECDsa CreateSigningKey()
    {
        ECDsa key = ECDsa.Create();
        key.ImportFromPem(PrivateKeyPem);
        return key;
    }

    private static bool IsValidPrivateKey(string pem)
    {
        try
        {
            using ECDsa key = ECDsa.Create();
            key.ImportFromPem(pem);
            // Signing proves the PEM held a private key, not only a public one.
            key.SignData([0], HashAlgorithmName.SHA256);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            return false;
        }
    }

    private static string Normalize(string key, string? value)
    {
        string trimmed = value?.Trim() ?? "";
        // A PEM pasted into a single-line secret often arrives with its line breaks escaped.
        return key == PrivateKeyKey ? trimmed.Replace("\\n", "\n", StringComparison.Ordinal) : trimmed;
    }
}
