using System.Formats.Asn1;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

namespace PlasticPdf.Signing;

/// <summary>Creates the detached CMS signature over the signed byte ranges, with .NET's <see cref="SignedCms"/>.</summary>
internal static class CmsSignature
{
    private const string SigningCertificateV2Oid = "1.2.840.113549.1.9.16.2.47";
    private const string TimestampTokenOid = "1.2.840.113549.1.9.16.2.14";

    /// <summary>The <see cref="Exception.HResult"/> of a <see cref="CryptographicException"/> without an error code.</summary>
    private const int NoErrorCode = unchecked((int)0x80131501);

    private static readonly Lazy<HttpClient> Http = new(() => new HttpClient { Timeout = TimeSpan.FromSeconds(60) });

    public static async Task<byte[]> CreateAsync(
        byte[] signedBytes, PdfSignature signature, SignatureFormat format, DateTimeOffset signingTime, CancellationToken cancellationToken)
    {
        var cms = new SignedCms(new ContentInfo(signedBytes), detached: true);
        var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, signature.Certificate)
        {
            DigestAlgorithm = DigestOid(signature.HashAlgorithm),
            IncludeOption = X509IncludeOption.EndCertOnly,
#if !NETSTANDARD2_0
            PrivateKey = signature.PrivateKey,
#endif
        };

        signer.Certificates.AddRange(signature.AdditionalCertificates);

        // PAdES identifies the signing certificate in a signed attribute and takes the claimed time from /M; the
        // signing-time attribute must not be present (ETSI EN 319 142-1, 6.3).
        if (format == SignatureFormat.Pades)
        {
            signer.SignedAttributes.Add(new AsnEncodedData(new Oid(SigningCertificateV2Oid), EncodeSigningCertificateV2(signature.Certificate)));
        }
        else
        {
            signer.SignedAttributes.Add(new Pkcs9SigningTime(signingTime.UtcDateTime));
        }

        try
        {
            cms.ComputeSignature(signer);
            if (signature.PrivateKey is not null)
            {
                // .NET does not check ECDSA signatures that are longer than the size of the key suggests, such as those in DER.
                cms.CheckSignature(verifySignatureOnly: true);
            }
        }
        catch (CryptographicException exception) when (signature.PrivateKey is not null && exception.HResult == NoErrorCode)
        {
            // The message of .NET does not say that the key may be the wrong one. Errors of the device, such as a cancelled
            // PIN dialog, have an error code and pass unchanged.
            throw new CryptographicException(
                $"Signing with the separate private key failed: {exception.Message} Check that the key belongs to the certificate.", exception);
        }

#if NETSTANDARD2_0
        // Sign checks this before; kept so that the compiler sees the parameter used.
        _ = cancellationToken;
        if (signature.TimestampServer is not null)
        {
            throw TimestampsNotSupported();
        }

        if (signature.Certificate.GetKeyAlgorithm() == ECPublicKeyOid)
        {
            return CorrectECDsaAlgorithm(cms.Encode(), signature.HashAlgorithm);
        }
#else
        if (signature.TimestampServer is { } server)
        {
            var signerInfo = cms.SignerInfos[0];
            var token = await RequestTimestampAsync(server, signerInfo.GetSignature(), signature.HashAlgorithm, cancellationToken).ConfigureAwait(false);
            signerInfo.AddUnsignedAttribute(new AsnEncodedData(new Oid(TimestampTokenOid), token));
        }
#endif

        return cms.Encode();
    }

    /// <summary>Time stamps need .NET 8 or later: the .NET Standard 2.0 build of the CMS library cannot add them.</summary>
    internal static bool SupportsTimestamps =>
#if NETSTANDARD2_0
        false;
#else
        true;
#endif

    internal static PlatformNotSupportedException TimestampsNotSupported() =>
        new("Time stamps (PdfSignature.TimestampServer) need .NET 8 or later; on .NET Framework, sign without one.");

    /// <summary>
    /// Separate private keys need .NET 8 or later: the .NET Standard 2.0 build of the CMS library only signs with the
    /// key of the certificate.
    /// </summary>
    internal static bool SupportsSeparateKeys =>
#if NETSTANDARD2_0
        false;
#else
        true;
#endif

    internal static PlatformNotSupportedException SeparateKeysNotSupported() =>
        new("A private key apart from the certificate (PdfSignature.PrivateKey) needs .NET 8 or later; on .NET Framework, use a " +
            "certificate that has its private key, for example from the Windows certificate store.");

#if NETSTANDARD2_0
    private const string ECPublicKeyOid = "1.2.840.10045.2.1";

    /// <summary>
    /// Writes the algorithm of an ECDSA signature as RFC 5753 requires it: with the hash. .NET Framework only writes the
    /// type of the key there, and strict validators reject that. The signature does not cover this entry.
    /// </summary>
    private static byte[] CorrectECDsaAlgorithm(byte[] cms, HashAlgorithmName hashAlgorithm)
    {
        var explicitContent = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
        var writer = new AsnWriter(AsnEncodingRules.DER);
        var contentInfo = new AsnReader(cms, AsnEncodingRules.BER).ReadSequence();
        using (writer.PushSequence())
        {
            writer.WriteEncodedValue(contentInfo.ReadEncodedValue().Span);
            var signedData = contentInfo.ReadSequence(explicitContent).ReadSequence();
            using (writer.PushSequence(explicitContent))
            using (writer.PushSequence())
            {
                // The signer infos are the last entry; the only one is that of this signature.
                var entry = signedData.ReadEncodedValue();
                while (signedData.HasData)
                {
                    writer.WriteEncodedValue(entry.Span);
                    entry = signedData.ReadEncodedValue();
                }

                var signerInfo = new AsnReader(entry, AsnEncodingRules.BER).ReadSetOf().ReadSequence();
                using (writer.PushSetOf())
                using (writer.PushSequence())
                {
                    // Version, signer, digest algorithm and signed attributes come before the signature algorithm.
                    for (var i = 0; i < 4; i++)
                    {
                        writer.WriteEncodedValue(signerInfo.ReadEncodedValue().Span);
                    }

                    signerInfo.ReadSequence();
                    using (writer.PushSequence())
                    {
                        writer.WriteObjectIdentifier(ECDsaOid(hashAlgorithm));
                    }

                    while (signerInfo.HasData)
                    {
                        writer.WriteEncodedValue(signerInfo.ReadEncodedValue().Span);
                    }
                }
            }
        }

        return writer.Encode();
    }

    private static string ECDsaOid(HashAlgorithmName name) =>
        name == HashAlgorithmName.SHA256 ? "1.2.840.10045.4.3.2"
        : name == HashAlgorithmName.SHA384 ? "1.2.840.10045.4.3.3"
        : "1.2.840.10045.4.3.4";
#else

    /// <summary>Asks the time stamp authority to stamp the signature value (RFC 3161, a signature time stamp).</summary>
    private static async Task<byte[]> RequestTimestampAsync(Uri server, byte[] signatureValue, HashAlgorithmName hashAlgorithm, CancellationToken cancellationToken)
    {
        var nonce = new byte[8];
        using (var random = RandomNumberGenerator.Create())
        {
            random.GetBytes(nonce);
        }

        // A nonce with the high bit set would be read as negative.
        nonce[0] &= 0x7F;

        var request = Rfc3161TimestampRequest.CreateFromData(signatureValue, hashAlgorithm, requestedPolicyId: null, nonce: nonce, requestSignerCertificates: true);
        using var content = new ByteArrayContent(request.Encode());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/timestamp-query");

        using var response = await Http.Value.PostAsync(server, content, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new CryptographicException($"The time stamp authority answered with status {(int)response.StatusCode} ({response.ReasonPhrase}).");
        }

        var answer = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        var token = request.ProcessResponse(answer, out _);
        return token.AsSignedCms().Encode();
    }
#endif

    /// <summary>
    /// The ESS signing-certificate-v2 attribute (RFC 5035): the SHA-256 hash of the signer's certificate, with its
    /// issuer and serial number.
    /// </summary>
    internal static byte[] EncodeSigningCertificateV2(X509Certificate2 certificate)
    {
        byte[] hash;
        using (var sha256 = SHA256.Create())
        {
            hash = sha256.ComputeHash(certificate.RawData);
        }

        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                using (writer.PushSequence())
                {
                    // hashAlgorithm is left out: SHA-256 is its default.
                    writer.WriteOctetString(hash);
                    WriteIssuerSerial(writer, certificate);
                }
            }
        }

        return writer.Encode();
    }

    private static void WriteIssuerSerial(AsnWriter writer, X509Certificate2 certificate)
    {
        // The serial number as encoded in the certificate (GetSerialNumber is little-endian).
        var serial = certificate.GetSerialNumber();
        Array.Reverse(serial);
        if (serial.Length > 1 && ((serial[0] == 0 && serial[1] < 0x80) || (serial[0] == 0xFF && serial[1] >= 0x80)))
        {
            // Not minimally encoded, so it cannot be written as DER; issuerSerial is optional.
            return;
        }

        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 4, isConstructed: true)))
                {
                    writer.WriteEncodedValue(certificate.IssuerName.RawData);
                }
            }

            writer.WriteInteger(serial);
        }
    }

    private static Oid DigestOid(HashAlgorithmName name)
    {
        if (name == HashAlgorithmName.SHA256)
        {
            return new Oid("2.16.840.1.101.3.4.2.1");
        }

        if (name == HashAlgorithmName.SHA384)
        {
            return new Oid("2.16.840.1.101.3.4.2.2");
        }

        if (name == HashAlgorithmName.SHA512)
        {
            return new Oid("2.16.840.1.101.3.4.2.3");
        }

        throw new NotSupportedException($"The digest algorithm {name.Name} is not supported; use SHA-256, SHA-384 or SHA-512.");
    }
}
