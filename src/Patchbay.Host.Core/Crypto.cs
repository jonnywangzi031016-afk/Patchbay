using System.Security.Cryptography;
using System.Text;

namespace Patchbay.Host.Core;

/// <summary>RSA-PSS/SHA-256 signing helpers and SHA-256 utilities used by packages and trust policy.</summary>
public static class PackageCrypto
{
    public const int MinimumRsaKeyBits = 3072;

    public static string Sha256Hex(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    public static string Sha256Hex(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (stream.CanSeek)
        {
            stream.Position = 0;
        }

        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public static string Sha256File(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        return Sha256Hex(stream);
    }

    public static (string PrivatePem, string PublicPem) GenerateKeyPair(int bits = MinimumRsaKeyBits)
    {
        if (bits < MinimumRsaKeyBits)
        {
            throw new ArgumentOutOfRangeException(nameof(bits), "RSA keys must have at least 3072 bits.");
        }

        using var rsa = RSA.Create(bits);
        return (rsa.ExportPkcs8PrivateKeyPem(), rsa.ExportSubjectPublicKeyInfoPem());
    }

    public static string PublicKeyFingerprint(string publicPem)
    {
        using var rsa = ImportPublicKey(publicPem);
        return Sha256Hex(rsa.ExportSubjectPublicKeyInfo());
    }

    public static byte[] Sign(byte[] data, string privatePem)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(privatePem);
        if (rsa.KeySize < MinimumRsaKeyBits)
        {
            throw new CryptographicException("Publisher keys must have at least 3072 bits.");
        }

        return rsa.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
    }

    public static bool Verify(byte[] data, byte[] signature, string publicPem)
    {
        try
        {
            using var rsa = ImportPublicKey(publicPem);
            return rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        }
        catch (CryptographicException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public static RSA ImportPublicKey(string publicPem)
    {
        var rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(publicPem);
            if (rsa.KeySize < MinimumRsaKeyBits)
            {
                throw new CryptographicException("RSA keys must have at least 3072 bits.");
            }

            return rsa;
        }
        catch
        {
            rsa.Dispose();
            throw;
        }
    }

    public static byte[] Utf8(string text) => new UTF8Encoding(false, true).GetBytes(text);
}
