using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PlasticPdf.Tests.Signing;

/// <summary>Certificates for the signing tests, created on the fly.</summary>
internal static class TestCertificates
{
    private const string TimeStampingOid = "1.3.6.1.5.5.7.3.8";

    private static readonly Lazy<X509Certificate2> LazySigner = new(() => CreateSelfSigned("CN=PlasticPdf Test Signer, O=PlasticPdf"));
    private static readonly Lazy<X509Certificate2> LazyECDsaSigner = new(CreateSelfSignedECDsa);
    private static readonly Lazy<(X509Certificate2 Root, X509Certificate2 Signer)> LazyChain = new(CreateChain);

    /// <summary>A self-signed RSA certificate with its private key.</summary>
    public static X509Certificate2 Signer => LazySigner.Value;

    /// <summary>A self-signed certificate with its private key on the curve P-256.</summary>
    public static X509Certificate2 ECDsaSigner => LazyECDsaSigner.Value;

    /// <summary>A root certificate and a signer certificate it issued.</summary>
    public static (X509Certificate2 Root, X509Certificate2 Signer) Chain => LazyChain.Value;

    public static X509Certificate2 CreateSelfSigned(string subject, int keySize = 2048, bool timeStamping = false)
    {
        using var key = RSA.Create(keySize);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, critical: true));
        if (timeStamping)
        {
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(TimeStampingOid)], critical: true));
        }

        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        return Persist(certificate);
    }

    /// <summary>The certificate without its private key, as it is when the key is kept elsewhere.</summary>
    public static X509Certificate2 WithoutPrivateKey(X509Certificate2 certificate) =>
#if NET9_0_OR_GREATER
        X509CertificateLoader.LoadCertificate(certificate.RawData);
#else
        new(certificate.RawData);
#endif

    /// <summary>Certificates that only take up room. They share a key and do not have it, as creating keys takes time.</summary>
    public static X509Certificate2[] CreateFillers(int count)
    {
        using var key = RSA.Create(2048);
        return Enumerable.Range(0, count).Select(i =>
        {
            var request = new CertificateRequest($"CN=PlasticPdf Filler {i}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
            return WithoutPrivateKey(certificate);
        }).ToArray();
    }

    /// <summary>A certificate with an elliptic curve key that is for key agreement and not for signatures, without its private key.</summary>
    public static X509Certificate2 CreateForKeyAgreement()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=PlasticPdf Test Key Agreement", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyAgreement, critical: true));
        return request.Create(
            request.SubjectName, X509SignatureGenerator.CreateForECDsa(key), DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1), new byte[] { 1 });
    }

    private static X509Certificate2 CreateSelfSignedECDsa()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=PlasticPdf Test ECDSA Signer", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, critical: true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        return Persist(certificate);
    }

    private static (X509Certificate2 Root, X509Certificate2 Signer) CreateChain()
    {
        using var rootKey = RSA.Create(2048);
        var rootRequest = new CertificateRequest("CN=PlasticPdf Test Root", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, critical: true));
        using var root = rootRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(2));

        using var signerKey = RSA.Create(2048);
        var signerRequest = new CertificateRequest("CN=PlasticPdf Chained Signer", signerKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        signerRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using var issued = signerRequest.Create(root, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1), [1, 2, 3, 4]);
        using var signer = issued.CopyWithPrivateKey(signerKey);

        return (Persist(root), Persist(signer));
    }

    /// <summary>
    /// Exports and imports the certificate, so that its key is persisted: the CMS implementation of .NET Framework
    /// cannot sign with the ephemeral key of a certificate that was just created.
    /// </summary>
    private static X509Certificate2 Persist(X509Certificate2 certificate)
    {
        var pfx = certificate.Export(X509ContentType.Pfx, "test");
#if NET9_0_OR_GREATER
        return X509CertificateLoader.LoadPkcs12(pfx, "test", X509KeyStorageFlags.Exportable);
#else
        return new X509Certificate2(pfx, "test", X509KeyStorageFlags.Exportable);
#endif
    }
}
