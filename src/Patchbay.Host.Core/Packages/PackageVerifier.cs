using System.Security.Cryptography;
using System.Text;
using Patchbay.Host.Abstractions;

namespace Patchbay.Host.Core;

public sealed class PackageVerificationException(string code, string message) : IOException(message)
{
    public string Code { get; } = code;
}

/// <summary>Verified framework package. RootPath is the package directory containing framework.json.</summary>
public sealed record FrameworkPackage(
    string RootPath,
    FrameworkManifest Manifest,
    TrustAssessment Trust,
    string ManifestSha256,
    string ContentSha256);

/// <summary>
/// Layers B3 (integrity and provenance) plus strict manifest reading. Signatures are detached raw
/// RSA-PSS/SHA-256 files at META-INF/signatures/&lt;keyId&gt;.sig over the exact manifest bytes.
/// </summary>
public static class PackageVerifier
{
    public static FrameworkPackage LoadFrameworkPackage(string packageDirectory, TrustStore trust, bool allowUnsignedDev = false)
    {
        ArgumentNullException.ThrowIfNull(packageDirectory);
        ArgumentNullException.ThrowIfNull(trust);
        var root = NormalizeDirectory(packageDirectory);
        var manifestPath = Path.Combine(root, "framework.json");
        var manifestBytes = ReadManifestBytes(manifestPath, "framework.json");
        var result = ManifestCodec.ReadFramework(manifestBytes);
        if (!result.IsValid || result.Value is null)
        {
            throw Invalid("INVALID_MANIFEST", result.Issues);
        }

        var manifest = result.Value;
        var required = trust.RequiredSignatures(manifest);
        var validSigners = VerifySignatures(root, manifestBytes, trust, TrustRoles.FrameworkSigner);
        var assessment = AssessTrust(validSigners, required, allowUnsignedDev, "framework");
        VerifyFiles(root, manifest.Files, "framework.json");
        var digest = ContentDigest("framework", manifestBytes, manifest.Files);
        return new FrameworkPackage(root, manifest, assessment, PackageCrypto.Sha256Hex(manifestBytes), digest);
    }

    public static FrameworkPackage LoadInstalledFramework(string frameworksRoot, string packageDirectory, TrustStore trust, bool allowUnsignedDev = false)
    {
        var package = LoadFrameworkPackage(packageDirectory, trust, allowUnsignedDev);
        var issues = PackageLayoutValidator.ValidateFrameworkDirectory(frameworksRoot, package.RootPath, package.Manifest);
        if (issues.Count > 0)
        {
            throw Invalid(ProblemCodes.PathManifestMismatch, issues);
        }

        return package;
    }

    public static ModulePackage LoadModulePackage(string packageDirectory, TrustStore trust, bool allowUnsignedDev = false)
    {
        ArgumentNullException.ThrowIfNull(packageDirectory);
        ArgumentNullException.ThrowIfNull(trust);
        var root = NormalizeDirectory(packageDirectory);
        var manifestPath = Path.Combine(root, "module.json");
        var manifestBytes = ReadManifestBytes(manifestPath, "module.json");
        var result = ManifestCodec.ReadModule(manifestBytes);
        if (!result.IsValid || result.Value is null)
        {
            throw Invalid("INVALID_MANIFEST", result.Issues);
        }

        var manifest = result.Value;
        var validSigners = VerifySignatures(root, manifestBytes, trust, TrustRoles.ModuleSigner);
        var assessment = AssessTrust(validSigners, 1, allowUnsignedDev, "module");
        VerifyFiles(root, manifest.Files, "module.json");
        var digest = ContentDigest("module", manifestBytes, manifest.Files);
        return new ModulePackage(root, manifest, assessment, digest);
    }

    public static ModulePackage LoadInstalledModule(string modulesRoot, string packageDirectory, TrustStore trust, bool allowUnsignedDev = false)
    {
        var package = LoadModulePackage(packageDirectory, trust, allowUnsignedDev);
        var issues = PackageLayoutValidator.ValidateModuleDirectory(modulesRoot, package.RootPath, package.Manifest);
        if (issues.Count > 0)
        {
            throw Invalid(ProblemCodes.PathManifestMismatch, issues);
        }

        return package;
    }

    public static string ComputePayloadSha256(ModulePackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        var entry = package.Manifest.Payload.Entry;
        var root = NormalizeDirectory(package.RootPath);
        var full = Path.GetFullPath(Path.Combine(root, entry.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
        {
            throw new PackageVerificationException(ProblemCodes.InvalidPayloadEntry, "Payload entry is missing or outside the package: " + entry);
        }

        FileSafety.RejectLinks(full);
        return PackageCrypto.Sha256File(full);
    }

    private static string NormalizeDirectory(string packageDirectory)
    {
        var root = Path.GetFullPath(packageDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!Directory.Exists(root))
        {
            throw new PackageVerificationException("PACKAGE_NOT_FOUND", "Package directory does not exist: " + packageDirectory);
        }

        FileSafety.RejectLinks(root);
        return root;
    }

    private static byte[] ReadManifestBytes(string path, string name)
    {
        FileSafety.RejectLinks(path);
        if (!File.Exists(path))
        {
            throw new PackageVerificationException("MANIFEST_MISSING", name + " is missing.");
        }

        var info = new FileInfo(path);
        if (info.Length > ManifestCodec.MaxManifestBytes)
        {
            throw new PackageVerificationException("INVALID_MANIFEST", name + " exceeds 1 MiB.");
        }

        return File.ReadAllBytes(path);
    }

    private static List<string> VerifySignatures(string root, byte[] manifestBytes, TrustStore trust, string role)
    {
        var valid = new List<string>();
        var signaturesDirectory = Path.Combine(root, "META-INF", "signatures");
        if (!Directory.Exists(signaturesDirectory))
        {
            return valid;
        }

        FileSafety.RejectLinks(signaturesDirectory);
        foreach (var signatureFile in Directory.EnumerateFiles(signaturesDirectory, "*.sig"))
        {
            FileSafety.RejectLinks(signatureFile);
            var keyId = Path.GetFileNameWithoutExtension(signatureFile);
            if (!trust.TryGetSigner(keyId, out var signer) || signer is null || !signer.Roles.Contains(role, StringComparer.Ordinal))
            {
                continue;
            }

            var signature = File.ReadAllBytes(signatureFile);
            if (signature.Length == 0 || signature.Length > 65536)
            {
                continue;
            }

            if (PackageCrypto.Verify(manifestBytes, signature, signer.PublicKeyPem))
            {
                valid.Add(keyId);
            }
        }

        valid.Sort(StringComparer.Ordinal);
        return valid;
    }

    private static TrustAssessment AssessTrust(List<string> validSigners, int required, bool allowUnsignedDev, string kind)
    {
        if (validSigners.Count >= required)
        {
            return new TrustAssessment(TrustLevel.CommunitySigned, validSigners, $"Validated {validSigners.Count} authorized {kind} signature(s); {required} required.");
        }

        if (allowUnsignedDev)
        {
            return new TrustAssessment(TrustLevel.LocalUnsigned, validSigners,
                $"Development mode: {kind} signature policy not enforced ({validSigners.Count} valid, {required} required).");
        }

        var code = validSigners.Count == 0 ? "SIGNATURE_REQUIRED" : "SIGNATURE_INVALID";
        throw new PackageVerificationException(code,
            $"Package does not satisfy the {kind} signature policy: {validSigners.Count} valid authorized signature(s), {required} required.");
    }

    private static void VerifyFiles(string root, IReadOnlyList<PackageFile> files, string manifestName)
    {
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { manifestName };
        foreach (var file in files)
        {
            allowed.Add(file.Path);
            var full = FullPathInside(root, file.Path);
            FileSafety.RejectLinks(full);
            if (!File.Exists(full))
            {
                throw new PackageVerificationException("FILE_MISSING", "Listed file is missing: " + file.Path);
            }

            var info = new FileInfo(full);
            if (info.Length != file.Size)
            {
                throw new PackageVerificationException("FILE_SIZE_MISMATCH", $"Size mismatch for {file.Path}: manifest {file.Size}, actual {info.Length}.");
            }

            if (!string.Equals(PackageCrypto.Sha256File(full), file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new PackageVerificationException("FILE_HASH_MISMATCH", "SHA-256 mismatch for " + file.Path + ".");
            }
        }

        foreach (var actual in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            FileSafety.RejectLinks(actual);
            var relative = Path.GetRelativePath(root, actual).Replace('\\', '/');
            if (relative.StartsWith("META-INF/signatures/", StringComparison.OrdinalIgnoreCase) &&
                relative.EndsWith(".sig", StringComparison.OrdinalIgnoreCase) &&
                relative.IndexOf('/', "META-INF/signatures/".Length) < 0)
            {
                continue;
            }

            if (!allowed.Contains(relative))
            {
                throw new PackageVerificationException("UNLISTED_FILE", "Package contains an unlisted file: " + relative);
            }
        }
    }

    private static string FullPathInside(string root, string relativePath)
    {
        var full = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new PackageVerificationException(ProblemCodes.InvalidPackagePath, "Path escapes the package root: " + relativePath);
        }

        return full;
    }

    private static string ContentDigest(string kind, byte[] manifestBytes, IReadOnlyList<PackageFile> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("patchbay.package.v1\0"u8);
        hash.AppendData(Encoding.UTF8.GetBytes(kind + "\0"));
        hash.AppendData(manifestBytes);
        hash.AppendData("\0"u8);
        foreach (var file in files.OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(file.Path));
            hash.AppendData("\0"u8);
            hash.AppendData(Encoding.UTF8.GetBytes(file.Sha256));
            hash.AppendData("\n"u8);
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static PackageVerificationException Invalid(string fallbackCode, IReadOnlyList<ValidationIssue> issues)
    {
        var first = issues.FirstOrDefault();
        return new PackageVerificationException(first?.Code ?? fallbackCode, string.Join("; ", issues.Select(issue => issue.Code + ": " + issue.Message)));
    }
}
