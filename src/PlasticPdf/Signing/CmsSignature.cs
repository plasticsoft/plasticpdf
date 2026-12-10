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

    private static readonly Lazy<HttpClient> Http = new(() => new HttpClient { Timeout = TimeSpan.FromSeconds(60) });

    public static async Task<byte[]> CreateAsync(byte[] signedBytes, PdfSignature signature, DateTimeOffset signingTime, CancellationToken cancellationToken)
    {
        var cms = new SignedCms(new ContentInfo(signedBytes), detached: true);
        var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, signature.Certificate)
        {
            DigestAlgorithm = DigestOid(signature.HashAlgorithm),
            IncludeOption = X509IncludeOption.EndCertOnly,
        };

        signer.Certificates.AddRange(signature.AdditionalCertificates);

        // PAdES identifies the signing certificate in a signed attribute and takes the claimed time from /M; the
        // signing-time attribute must not be present (ETSI EN 319 142-1, 6.3).
        if (signature.Format == SignatureFormat.Pades)
        {
            signer.SignedAttributes.Add(new AsnEncodedData(new Oid(SigningCertificateV2Oid), EncodeSigningCertificateV2(signature.Certificate)));
        }
        else
        {
            signer.SignedAttributes.Add(new Pkcs9SigningTime(signingTime.UtcDateTime));
        }

        cms.ComputeSignature(signer);

#if NETSTANDARD2_0
        // Sign checks this before; kept so that the compiler sees the parameter used.
        _ = cancellationToken;
        if (signature.TimestampServer is not null)
        {
            throw TimestampsNotSupported();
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

#if !NETSTANDARD2_0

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
