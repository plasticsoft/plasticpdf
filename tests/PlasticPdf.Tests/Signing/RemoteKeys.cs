using System.Security.Cryptography;

namespace PlasticPdf.Tests.Signing;

/// <summary>
/// An RSA key like those in hardware security modules and cloud key services: it signs hashes, but cannot be exported.
/// </summary>
internal sealed class RemoteRsa(RSA key) : RSA
{
    /// <summary>How often the key was asked for a signature.</summary>
    public int SignatureCount { get; private set; }

    public override int KeySize => key.KeySize;

    public override byte[] SignHash(byte[] hash, HashAlgorithmName hashAlgorithm, RSASignaturePadding padding)
    {
        SignatureCount++;
        return key.SignHash(hash, hashAlgorithm, padding);
    }

    public override RSAParameters ExportParameters(bool includePrivateParameters) => throw new NotSupportedException();

    public override void ImportParameters(RSAParameters parameters) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            key.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>An ECDSA key that signs hashes, but cannot be exported.</summary>
internal sealed class RemoteECDsa(ECDsa key) : ECDsa
{
    /// <summary>How often the key was asked for a signature.</summary>
    public int SignatureCount { get; private set; }

    public override int KeySize => key.KeySize;

    public override byte[] SignHash(byte[] hash)
    {
        SignatureCount++;
        return key.SignHash(hash);
    }

    public override bool VerifyHash(byte[] hash, byte[] signature) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            key.Dispose();
        }

        base.Dispose(disposing);
    }
}
