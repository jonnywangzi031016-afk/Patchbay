using System.Security.Cryptography;
using System.Text.Json;
using Patchbay.Host.Abstractions;

namespace Patchbay.Host.Core;

public static class TrustRoles
{
    public const string FrameworkSigner = "framework-signer";
    public const string ModuleSigner = "module-signer";

    public static readonly IReadOnlyList<string> HighRiskFrameworkPermissions =
        ["process.inject", "system.settings", "service.control", "elevation.admin"];

    public static bool IsKnownRole(string role) => role is FrameworkSigner or ModuleSigner;
}

/// <summary>Authorized publisher key inside the root-signed trust policy.</summary>
public sealed record TrustedSigner(string KeyId, string PublisherId, IReadOnlyList<string> Roles, string PublicKeyPem);

/// <summary>Trust policy signed by one or more offline root keys.</summary>
public sealed record TrustPolicy(int Version, IReadOnlyList<TrustedSigner> Signers, int HighRiskThreshold = 2);

public sealed class TrustStoreException(string message) : IOException(message);

/// <summary>
/// Trust anchors: trust/roots/*.pem are root public keys; trust/policy.json is the authorization list;
/// trust/policy.sig.&lt;rootKeyId&gt; contains a base64 RSA-PSS signature over the exact policy.json bytes.
/// </summary>
public sealed class TrustStore
{
    private readonly Dictionary<string, TrustedSigner> signers;

    private TrustStore(bool isConfigured, IReadOnlyList<string> rootIds, TrustPolicy? policy)
    {
        IsConfigured = isConfigured;
        RootKeyIds = rootIds;
        Policy = policy;
        signers = new Dictionary<string, TrustedSigner>(StringComparer.Ordinal);
        if (policy is not null)
        {
            foreach (var signer in policy.Signers)
            {
                signers.Add(signer.KeyId, signer);
            }
        }
    }

    public bool IsConfigured { get; }

    public IReadOnlyList<string> RootKeyIds { get; }

    public TrustPolicy? Policy { get; }

    public IReadOnlyCollection<TrustedSigner> Signers => signers.Values;

    public static TrustStore Empty { get; } = new(false, [], null);

    public static string RootsDirectory(string dataDirectory) => Path.Combine(dataDirectory, "trust", "roots");

    public static string PolicyPath(string dataDirectory) => Path.Combine(dataDirectory, "trust", "policy.json");

    public bool TryGetSigner(string keyId, out TrustedSigner? signer) => signers.TryGetValue(keyId, out signer);

    public bool IsAuthorized(string keyId, string role) =>
        signers.TryGetValue(keyId, out var signer) && signer.Roles.Contains(role, StringComparer.Ordinal);

    public int RequiredSignatures(FrameworkManifest framework)
    {
        var highRisk = framework.Permissions is not null && framework.Permissions.Any(permission =>
            TrustRoles.HighRiskFrameworkPermissions.Contains(permission, StringComparer.Ordinal));
        return highRisk ? Math.Max(1, Policy?.HighRiskThreshold ?? 2) : 1;
    }

    public static TrustStore Load(string dataDirectory)
    {
        ArgumentNullException.ThrowIfNull(dataDirectory);
        var rootsDirectory = RootsDirectory(dataDirectory);
        var policyPath = PolicyPath(dataDirectory);
        if (!File.Exists(policyPath))
        {
            return Empty;
        }

        if (!Directory.Exists(rootsDirectory))
        {
            throw new TrustStoreException("A trust policy exists but trust/roots is missing.");
        }

        var roots = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rootFile in Directory.EnumerateFiles(rootsDirectory, "*.pem"))
        {
            var keyId = Path.GetFileNameWithoutExtension(rootFile);
            if (string.IsNullOrWhiteSpace(keyId))
            {
                continue;
            }

            var pem = File.ReadAllText(rootFile);
            try
            {
                using var _ = PackageCrypto.ImportPublicKey(pem);
            }
            catch (Exception exception) when (exception is CryptographicException or ArgumentException)
            {
                throw new TrustStoreException("Invalid root public key " + keyId + ": " + exception.Message);
            }

            roots.Add(keyId, pem);
        }

        if (roots.Count == 0)
        {
            throw new TrustStoreException("A trust policy requires at least one root public key.");
        }

        var policyBytes = File.ReadAllBytes(policyPath);
        var validRootSignature = false;
        foreach (var rootId in roots.Keys)
        {
            var signaturePath = Path.Combine(dataDirectory, "trust", "policy.sig." + rootId);
            if (!File.Exists(signaturePath))
            {
                continue;
            }

            try
            {
                var signature = Convert.FromBase64String(File.ReadAllText(signaturePath).Trim());
                if (PackageCrypto.Verify(policyBytes, signature, roots[rootId]))
                {
                    validRootSignature = true;
                    break;
                }
            }
            catch (FormatException)
            {
                // Malformed signature files are ignored; another valid root signature may still authorize the policy.
            }
        }

        if (!validRootSignature)
        {
            throw new TrustStoreException("Trust policy is not signed by any configured root key.");
        }

        TrustPolicy? policy;
        try
        {
            policy = JsonSerializer.Deserialize<TrustPolicy>(policyBytes, PatchbayJson.Options);
        }
        catch (JsonException exception)
        {
            throw new TrustStoreException("Trust policy JSON is invalid: " + exception.Message);
        }

        if (policy is null || policy.Version != 1 || policy.Signers is null || policy.HighRiskThreshold < 1)
        {
            throw new TrustStoreException("Unsupported or incomplete trust policy.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var signer in policy.Signers)
        {
            if (signer is null || string.IsNullOrWhiteSpace(signer.KeyId) || string.IsNullOrWhiteSpace(signer.PublisherId) ||
                signer.Roles is null || signer.Roles.Count == 0 || signer.Roles.Any(role => !TrustRoles.IsKnownRole(role)) ||
                !seen.Add(signer.KeyId))
            {
                throw new TrustStoreException("Invalid or duplicate signer in trust policy.");
            }

            try
            {
                using var _ = PackageCrypto.ImportPublicKey(signer.PublicKeyPem);
            }
            catch (Exception exception) when (exception is CryptographicException or ArgumentException)
            {
                throw new TrustStoreException("Invalid public key for signer " + signer.KeyId + ": " + exception.Message);
            }
        }

        return new TrustStore(true, roots.Keys.Order(StringComparer.Ordinal).ToArray(), policy);
    }
}

/// <summary>Administrative helpers for installing roots and writing a root-signed trust policy.</summary>
public static class TrustStoreAdmin
{
    public static void InstallRootPublicKey(string dataDirectory, string rootKeyId, string publicPem)
    {
        if (string.IsNullOrWhiteSpace(rootKeyId) || rootKeyId.IndexOfAny(['/', '\\', ':']) >= 0)
        {
            throw new ArgumentException("Invalid root key id.", nameof(rootKeyId));
        }

        using var _ = PackageCrypto.ImportPublicKey(publicPem);
        var folder = TrustStore.RootsDirectory(dataDirectory);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, rootKeyId + ".pem"), publicPem, new System.Text.UTF8Encoding(false));
    }

    public static void WriteSignedPolicy(string dataDirectory, TrustPolicy policy, string rootKeyId, string rootPrivatePem)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (policy.Version != 1)
        {
            throw new ArgumentException("Only trust policy version 1 is supported.", nameof(policy));
        }

        var rootPublicPath = Path.Combine(TrustStore.RootsDirectory(dataDirectory), rootKeyId + ".pem");
        if (!File.Exists(rootPublicPath))
        {
            throw new TrustStoreException("Root public key is not installed: " + rootKeyId);
        }

        using (var check = RSA.Create())
        {
            check.ImportFromPem(rootPrivatePem);
            using var _ = PackageCrypto.ImportPublicKey(File.ReadAllText(rootPublicPath));
            if (check.KeySize < PackageCrypto.MinimumRsaKeyBits)
            {
                throw new CryptographicException("Root keys must have at least 3072 bits.");
            }
        }

        var trustDirectory = Path.Combine(dataDirectory, "trust");
        Directory.CreateDirectory(trustDirectory);
        var policyBytes = JsonSerializer.SerializeToUtf8Bytes(policy, PatchbayJson.IndentedOptions);
        var signature = PackageCrypto.Sign(policyBytes, rootPrivatePem);
        if (!PackageCrypto.Verify(policyBytes, signature, File.ReadAllText(rootPublicPath)))
        {
            throw new TrustStoreException("Root private key does not match the installed root public key: " + rootKeyId);
        }

        File.WriteAllBytes(Path.Combine(trustDirectory, "policy.json"), policyBytes);
        File.WriteAllText(Path.Combine(trustDirectory, "policy.sig." + rootKeyId), Convert.ToBase64String(signature) + "\n", new System.Text.UTF8Encoding(false));
    }
}
