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

/// <summary>A digital signature to add to a document with <see cref="PdfEditor.Sign"/>.</summary>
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
    private int pageNumber = 1;

    /// <summary>Describes a signature.</summary>
    /// <param name="certificate">The signer's certificate, with its private key.</param>
    /// <exception cref="ArgumentException">The certificate has no private key.</exception>
    public PdfSignature(X509Certificate2 certificate)
    {
        Certificate = certificate ?? throw new ArgumentNullException(nameof(certificate));
        if (!certificate.HasPrivateKey)
        {
            throw new ArgumentException("The certificate has no private key, so it cannot sign.", nameof(certificate));
        }
    }

    /// <summary>The signer's certificate, with its private key.</summary>
    public X509Certificate2 Certificate { get; }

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

    /// <summary>The name of the signature field. Default: <c>Signature1</c>, or the next free number.</summary>
    public string? FieldName { get; set; }

    /// <summary>The page of a visible signature. Default: 1.</summary>
    public int PageNumber
    {
        get => pageNumber;
        set => pageNumber = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Page numbers start at 1.");
    }

    /// <summary>
    /// Where the signature is shown, in PdfPig's page coordinates (origin at the bottom left of the page as the
    /// viewer shows it), so an area PdfPig found can be used. <c>null</c> (default): the signature is invisible.
    /// </summary>
    public PdfRectangle? Area { get; set; }

    /// <summary>
    /// The text of a visible signature; <c>\n</c> starts a new line. Default: the signer's name, the time of signing,
    /// the reason and the location. It is written with Helvetica, as large as fits into <see cref="Area"/>;
    /// characters outside Windows-1252 become <c>?</c>.
    /// </summary>
    public string? AppearanceText { get; set; }
}
