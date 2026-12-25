using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using UglyToad.PdfPig.Core;

namespace PlasticPdf.Signing;

/// <summary>The kind of signature written into the document.</summary>
public enum SignatureFormat
{
    /// <summary>
    /// PAdES (ETSI EN 319 142), the format of advanced electronic signatures in the EU: a CAdES signature with the
    /// signing certificate as signed attribute, sub filter <c>ETSI.CAdES.detached</c>.
    /// </summary>
    Pades,

    /// <summary>A CMS signature with sub filter <c>adbe.pkcs7.detached</c>, for older validators.</summary>
    Pkcs7,
}

/// <summary>A digital signature to add to a document with <see cref="PdfEditor.Sign"/> or <see cref="PdfEditor.SignField"/>.</summary>
/// <remarks>
/// The signature covers the whole document as it is written, including the other changes of the same edit. It is
/// added as an incremental update, so earlier signatures stay valid.
/// </remarks>
/// <example>
/// <code>
/// using var certificate = X509CertificateLoader.LoadPkcs12FromFile("signer.p12", password);
/// using var document = PdfDocument.Open("contract.pdf");
/// var editor = new PdfEditor(document);
/// editor.Sign(new PdfSignature(certificate) { Reason = "Approved", Location = "Berlin" });
/// File.WriteAllBytes("contract-signed.pdf", await editor.BuildAsync());
/// </code>
/// </example>
public sealed class PdfSignature
{
    private int? pageNumber;

    /// <summary>Describes a signature.</summary>
    /// <param name="certificate">The signer's certificate, with its private key.</param>
    /// <exception cref="ArgumentException">The certificate has no private key.</exception>
    public PdfSignature(X509Certificate2 certificate)
    {
        Certificate = certificate ?? throw new ArgumentNullException(nameof(certificate));
        if (!certificate.HasPrivateKey)
        {
            throw new ArgumentException(
                "The certificate has no private key, so it cannot sign. If the key is kept elsewhere, pass it as well (needs .NET 8 or later).",
                nameof(certificate));
        }
    }

    /// <summary>
    /// Describes a signature with a private key that is kept apart from the certificate, for example in a hardware
    /// security module (HSM), on a smart card or in a cloud key service. Needs .NET 8 or later.
    /// </summary>
    /// <param name="certificate">The signer's certificate. It need not have its private key.</param>
    /// <param name="privateKey">
    /// The private key that belongs to the certificate: an <see cref="RSA"/> or <see cref="ECDsa"/> object that signs
    /// where the key is. It is only asked for the size of the key and to sign a hash, so the key never has to leave its
    /// place. An RSA key has to allow PKCS #1 v1.5 signatures. Do not dispose it before the document is built.
    /// </param>
    /// <remarks>
    /// <para>
    /// Some .NET libraries for such devices and services provide an object like that. If yours does not, derive a class
    /// from <see cref="RSA"/> or <see cref="ECDsa"/> that overrides <c>KeySize</c> and <c>SignHash</c>. For ECDSA,
    /// <c>SignHash</c> has to return r and s one after the other; some services, such as AWS KMS, answer with a DER
    /// structure instead. Some also only sign with the hash the key is made for, for example SHA-384 with a P-384 key: set
    /// <see cref="HashAlgorithm"/> to it.
    /// </para>
    /// <para>
    /// On Windows, also use this for a key in the certificate store that asks for a PIN, such as one on a smart card, and
    /// pass <c>certificate.GetRSAPrivateKey()</c> or <c>certificate.GetECDsaPrivateKey()</c>: with the certificate alone,
    /// .NET does not ask for the PIN and signing fails.
    /// </para>
    /// <para>
    /// The key is used once per document. Only if the signature turns out larger than the room reserved for it, for
    /// example with an unusually large time stamp, the document is written and signed a second time. A key object that
    /// does not report the size of the key always signs twice.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// The key is neither an RSA nor an ECDSA key, or the certificate is not for signatures with such a key.
    /// </exception>
    public PdfSignature(X509Certificate2 certificate, AsymmetricAlgorithm privateKey)
    {
        Certificate = certificate ?? throw new ArgumentNullException(nameof(certificate));
        PrivateKey = privateKey ?? throw new ArgumentNullException(nameof(privateKey));
        if (privateKey is not (RSA or ECDsa))
        {
            throw new ArgumentException("Only RSA and ECDSA keys can sign.", nameof(privateKey));
        }

        // .NET checks the signature with this key, and without it fails with a NullReferenceException after signing.
        using AsymmetricAlgorithm? publicKey = privateKey is RSA ? certificate.GetRSAPublicKey() : certificate.GetECDsaPublicKey();
        if (publicKey is null)
        {
            throw new ArgumentException(
                $"The certificate is not for {(privateKey is RSA ? "RSA (PKCS #1 v1.5)" : "ECDSA")} signatures.", nameof(certificate));
        }
    }

    /// <summary>The signer's certificate.</summary>
    public X509Certificate2 Certificate { get; }

    /// <summary>The private key given apart from the certificate; <c>null</c> if the certificate's own key signs.</summary>
    public AsymmetricAlgorithm? PrivateKey { get; }

    /// <summary>
    /// Further certificates to embed, usually the intermediate certificates between the signer's certificate and a
    /// trusted root, so that validators can build the chain without fetching them.
    /// </summary>
    public X509Certificate2Collection AdditionalCertificates { get; } = [];

    /// <summary>The format. Default: <see cref="SignatureFormat.Pades"/>.</summary>
    public SignatureFormat Format { get; set; } = SignatureFormat.Pades;

    /// <summary>The digest algorithm: SHA-256 (default), SHA-384 or SHA-512.</summary>
    public HashAlgorithmName HashAlgorithm { get; set; } = HashAlgorithmName.SHA256;

    /// <summary>Why the document is signed, for example <c>"Approved"</c>.</summary>
    public string? Reason { get; set; }

    /// <summary>Where it is signed, for example a city.</summary>
    public string? Location { get; set; }

    /// <summary>How to reach the signer, for example an e-mail address.</summary>
    public string? ContactInfo { get; set; }

    /// <summary>The signer's name shown by viewers. Default: the name in the certificate.</summary>
    public string? SignerName { get; set; }

    /// <summary>
    /// The time of signing claimed by the signer. Default: now. Without a <see cref="TimestampServer"/>, it is not
    /// proven by anyone.
    /// </summary>
    public DateTimeOffset? SigningTime { get; set; }

    /// <summary>
    /// A time stamp authority (RFC 3161) that confirms the time of signing, for example a qualified trust service.
    /// With one, the signature is PAdES B-T rather than B-B. <see cref="PdfEditor.BuildAsync(CancellationToken)"/>
    /// contacts it over HTTP. Needs .NET 8 or later.
    /// </summary>
    public Uri? TimestampServer { get; set; }

    /// <summary>
    /// The name of the new signature field. Default: <c>Signature1</c>, or the next free number. It must not be empty or have a
    /// period. Not for <see cref="PdfEditor.SignField"/>, which signs an existing field.
    /// </summary>
    public string? FieldName { get; set; }

    /// <summary>The page of a visible signature. Default: 1. Not for <see cref="PdfEditor.SignField"/>.</summary>
    public int PageNumber
    {
        get => pageNumber ?? 1;
        set => pageNumber = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Page numbers start at 1.");
    }

    /// <summary>
    /// Where the signature is shown, in PdfPig's page coordinates (origin at the bottom left of the page as the
    /// viewer shows it), so an area PdfPig found can be used. They are those of the page as it was opened, also if it was
    /// turned in the same edit. <c>null</c> (default): the signature is invisible.
    /// Not for <see cref="PdfEditor.SignField"/>: an existing field has its own area.
    /// </summary>
    public PdfRectangle? Area { get; set; }

    /// <summary>
    /// The text of a visible signature; <c>\n</c> starts a new line. Default: the signer's name, the time of signing,
    /// the reason and the location. It is written with Helvetica, as large as fits into the area;
    /// characters outside Windows-1252 become <c>?</c>. An empty text leaves the area blank, which also keeps PDF/A.
    /// </summary>
    public string? AppearanceText { get; set; }

    /// <summary>Whether the signature names a new field or says where to put it.</summary>
    internal bool HasPlace => FieldName is not null || pageNumber is not null || Area is not null;
}
