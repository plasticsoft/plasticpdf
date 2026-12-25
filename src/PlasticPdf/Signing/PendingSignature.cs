using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PlasticPdf.Internal;
using PlasticPdf.Stamping;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;

namespace PlasticPdf.Signing;

/// <summary>
/// A signature added to the update, in a new or an existing field: the signature dictionary with placeholders for
/// <c>/ByteRange</c> and <c>/Contents</c>.
/// </summary>
/// <remarks>
/// After PdfPig wrote the update, the placeholders are filled in the written bytes: the byte ranges first, then the
/// CMS signature over them. Candidate for PdfPig: signature placeholders in <see cref="PdfIncrementalUpdateBuilder"/>.
/// </remarks>
internal sealed class PendingSignature
{
    // Written by PdfPig as 32-bit integers; 10 digits leave room for the real offsets of files up to 9.9 GB.
    private const int ByteRangePlaceholder = 2_000_000_000;

    private static readonly NameToken ByteRangeKey = NameToken.Create("ByteRange");
    private static readonly NameToken SubFilterKey = NameToken.Create("SubFilter");

    private readonly ObjectAccess objects;
    private readonly IndirectReferenceToken signatureDictionaryReference;
    private DictionaryToken signatureDictionary;

    /// <summary>Adds the signature dictionary to the update.</summary>
    private PendingSignature(ObjectAccess objects, PdfSignature signature, string signerName, DateTimeOffset signingTime, DictionaryToken? lockReference = null)
    {
        this.objects = objects;
        Signature = signature;
        Format = signature.Format;
        SigningTime = signingTime;
        ContentsLength = EstimateContentsLength(signature);
        signatureDictionary = CreateSignatureDictionary(signature, signerName, signingTime, ContentsLength);
        if (lockReference is not null)
        {
            signatureDictionary = signatureDictionary.With(NameToken.Create("Reference"), new ArrayToken([lockReference]));
        }

        signatureDictionaryReference = objects.Add(signatureDictionary);
    }

    public PdfSignature Signature { get; }

    /// <summary>The format the signature dictionary names. <see cref="PdfSignature.Format"/> can be changed later.</summary>
    public SignatureFormat Format { get; }

    public DateTimeOffset SigningTime { get; }

    /// <summary>The number of bytes reserved for the CMS signature.</summary>
    public int ContentsLength { get; private set; }

    /// <summary>Signs with a new field.</summary>
    /// <param name="objects">The objects of the update.</param>
    /// <param name="pages">The pages of the document.</param>
    /// <param name="renderer">Provides the standard font of a visible signature.</param>
    /// <param name="signature">The signature.</param>
    /// <param name="requirePdfAConformance">Refuses text for PDF/A documents, see <see cref="PdfEditor.AllowPdfAViolations"/>.</param>
    public static PendingSignature SignNewField(
        ObjectAccess objects, PageEditor pages, StampRenderer renderer, PdfSignature signature, Action<string> requirePdfAConformance)
    {
        if (signature.PageNumber > pages.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(signature), signature.PageNumber, $"The signature's page number is beyond the {pages.Count} pages of the document.");
        }

        RequireSupport(signature);
        var fields = new SignatureFields(objects, pages, renderer);
        var name = fields.ChooseName(signature.FieldName);
        var page = pages.GetPage(signature.PageNumber);
        fields.RequireReplaceable(page.Reference);
        var rectangle = signature.Area is { } area ? SignatureAppearance.ToUserSpace(page, area) : new PdfRectangle(0, 0, 0, 0);
        var (signerName, signingTime) = ReadSigner(signature);
        var text = GetVisibleText(signature, signerName, signingTime, [rectangle], requirePdfAConformance);

        // Nothing is added to the update before everything is checked.
        var pending = new PendingSignature(objects, signature, signerName, signingTime);
        fields.Add(name, page, rectangle, text, pending.signatureDictionaryReference);
        return pending;
    }

    /// <summary>Signs with an empty field of the document.</summary>
    /// <param name="objects">The objects of the update.</param>
    /// <param name="pages">The pages of the document.</param>
    /// <param name="renderer">Provides the standard font of a visible signature.</param>
    /// <param name="fieldName">The fully qualified name of the field.</param>
    /// <param name="signature">The signature.</param>
    /// <param name="requirePdfAConformance">Refuses text for PDF/A documents, see <see cref="PdfEditor.AllowPdfAViolations"/>.</param>
    public static PendingSignature SignExistingField(
        ObjectAccess objects,
        PageEditor pages,
        StampRenderer renderer,
        string fieldName,
        PdfSignature signature,
        Action<string> requirePdfAConformance)
    {
        if (signature.HasPlace)
        {
            throw new ArgumentException(
                $"The field '{fieldName}' has its own name and place. {nameof(PdfSignature.FieldName)}, {nameof(PdfSignature.PageNumber)} and " +
                $"{nameof(PdfSignature.Area)} are only for new fields.",
                nameof(signature));
        }

        RequireSupport(signature);
        var fields = new SignatureFields(objects, pages, renderer);
        var field = fields.GetEmpty(fieldName);
        fields.CheckSeedValues(field, signature);
        var (signerName, signingTime) = ReadSigner(signature);
        var text = GetVisibleText(signature, signerName, signingTime, field.Widgets.Select(fields.GetRectangle), requirePdfAConformance);
        var lockReference = fields.CreateLockReference(field);

        var pending = new PendingSignature(objects, signature, signerName, signingTime, lockReference);
        fields.Sign(field, pending.signatureDictionaryReference, text);
        return pending;
    }

    /// <summary>Makes room for a larger CMS signature than estimated; the update has to be written again.</summary>
    public void Enlarge(int contentsLength)
    {
        ContentsLength = contentsLength;
        signatureDictionary = signatureDictionary.With(NameToken.Contents, CreateContentsPlaceholder(contentsLength));
        objects.Replace(signatureDictionaryReference.Data, signatureDictionary);
    }

    /// <summary>
    /// Finds the placeholders in the written document and fills in <c>/ByteRange</c>.
    /// </summary>
    /// <returns>The offsets of the <c>/Contents</c> hex string, from its <c>&lt;</c> to after its <c>&gt;</c>.</returns>
    public (int Start, int End) FillByteRange(byte[] pdf)
    {
        var placeholder = new byte[(ContentsLength * 2) + 2];
        placeholder[0] = (byte)'<';
        placeholder.AsSpan(1, ContentsLength * 2).Fill((byte)'0');
        placeholder[placeholder.Length - 1] = (byte)'>';

        // The update is at the end of the file, so the last match is this signature's, not one of an earlier revision.
        var start = LastIndexOf(pdf, placeholder, pdf.Length);
        if (start < 0)
        {
            throw new InvalidOperationException("The signature placeholder was not found in the written document.");
        }

        var end = start + placeholder.Length;
        var objectStart = LastIndexOf(pdf, "obj"u8.ToArray(), start);
        var key = IndexOf(pdf, Encoding.ASCII.GetBytes("/ByteRange"), objectStart, start);
        var open = key < 0 ? -1 : Array.IndexOf(pdf, (byte)'[', key);
        var close = open < 0 ? -1 : Array.IndexOf(pdf, (byte)']', open);
        if (objectStart < 0 || key < 0 || open < 0 || close < 0 || close > start)
        {
            throw new InvalidOperationException("The byte range placeholder was not found in the written document.");
        }

        var written = Encoding.ASCII.GetString(pdf, open + 1, close - open - 1).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var expected = new[] { "0", Placeholder, Placeholder, Placeholder };
        if (!written.SequenceEqual(expected))
        {
            throw new InvalidOperationException("The byte range placeholder was not written as expected.");
        }

        var value = string.Join(" ", new long[] { 0, start, end, pdf.Length - end }.Select(x => x.ToString(CultureInfo.InvariantCulture)));
        var width = close - open - 1;
        var padded = Encoding.ASCII.GetBytes(" " + value.PadRight(width - 1));
        Buffer.BlockCopy(padded, 0, pdf, open + 1, width);
        return (start, end);
    }

    private static string Placeholder => ByteRangePlaceholder.ToString(CultureInfo.InvariantCulture);

    /// <summary>Writes the CMS signature into the <c>/Contents</c> hex string.</summary>
    public static void FillContents(byte[] pdf, (int Start, int End) contents, byte[] cms)
    {
        const string Hex = "0123456789ABCDEF";
        var position = contents.Start + 1;
        foreach (var value in cms)
        {
            pdf[position++] = (byte)Hex[value >> 4];
            pdf[position++] = (byte)Hex[value & 0xF];
        }
    }

    private static void RequireSupport(PdfSignature signature)
    {
        if (signature.TimestampServer is not null && !CmsSignature.SupportsTimestamps)
        {
            throw CmsSignature.TimestampsNotSupported();
        }

        if (signature.PrivateKey is not null && !CmsSignature.SupportsSeparateKeys)
        {
            throw CmsSignature.SeparateKeysNotSupported();
        }
    }

    private static (string Name, DateTimeOffset Time) ReadSigner(PdfSignature signature) => (
        signature.SignerName ?? signature.Certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false),
        signature.SigningTime ?? DateTimeOffset.Now);

    /// <summary>The text to show in the widgets, or <c>null</c> if they are not visible or the signer wants none.</summary>
    private static string? GetVisibleText(
        PdfSignature signature, string signerName, DateTimeOffset signingTime, IEnumerable<PdfRectangle> widgets, Action<string> requirePdfAConformance)
    {
        var text = signature.AppearanceText ?? SignatureAppearance.DefaultText(signature, signerName, signingTime);
        if (string.IsNullOrWhiteSpace(text) || !widgets.Any(SignatureAppearance.IsVisible))
        {
            return null;
        }

        requirePdfAConformance($"The text of a visible signature (an empty {nameof(PdfSignature.AppearanceText)} leaves it out)");
        return text;
    }

    private static DictionaryToken CreateSignatureDictionary(PdfSignature signature, string signerName, DateTimeOffset signingTime, int contentsLength)
    {
        // /ByteRange and /Contents come first, so that the byte range is found before any text of the signer.
        var entries = new Dictionary<NameToken, IToken>
        {
            [NameToken.Type] = NameToken.Sig,
            [ByteRangeKey] = new ArrayToken(
            [
                new NumericToken(0),
                new NumericToken(ByteRangePlaceholder),
                new NumericToken(ByteRangePlaceholder),
                new NumericToken(ByteRangePlaceholder),
            ]),
            [NameToken.Contents] = CreateContentsPlaceholder(contentsLength),
            [NameToken.Filter] = NameToken.Create("Adobe.PPKLite"),
            [SubFilterKey] = NameToken.Create(signature.Format == SignatureFormat.Pkcs7 ? "adbe.pkcs7.detached" : "ETSI.CAdES.detached"),
            [NameToken.M] = new StringToken(ToPdfDate(signingTime)),
        };

        if (!string.IsNullOrEmpty(signerName))
        {
            entries[NameToken.Name] = new StringToken(signerName);
        }

        AddText(entries, "Reason", signature.Reason);
        AddText(entries, "Location", signature.Location);
        AddText(entries, "ContactInfo", signature.ContactInfo);
        return new DictionaryToken(entries);
    }

    private static void AddText(Dictionary<NameToken, IToken> entries, string key, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            entries[NameToken.Create(key)] = new StringToken(value!);
        }
    }

    private static HexToken CreateContentsPlaceholder(int length) => new(new string('0', length * 2).AsSpan());

    /// <summary>
    /// Room for the CMS signature: the embedded certificates, the signature value and attributes, and a time stamp
    /// token. A signature that does not fit makes the update be written again with more room.
    /// </summary>
    private static int EstimateContentsLength(PdfSignature signature)
    {
        var certificates = signature.Certificate.RawData.Length + signature.AdditionalCertificates.Cast<X509Certificate2>().Sum(x => x.RawData.Length);
        var timestamp = signature.TimestampServer is null ? 0 : 8192;
        return certificates + timestamp + 4096;
    }

    /// <summary>A PDF date such as <c>D:20261210143000+01'00'</c>.</summary>
    internal static string ToPdfDate(DateTimeOffset time)
    {
        var offset = time.Offset;
        var sign = offset < TimeSpan.Zero ? '-' : '+';
        offset = offset.Duration();
        return string.Format(
            CultureInfo.InvariantCulture,
            "D:{0:yyyyMMddHHmmss}{1}{2:00}'{3:00}'",
            time,
            sign,
            offset.Hours,
            offset.Minutes);
    }

    private static int LastIndexOf(byte[] data, byte[] pattern, int before)
    {
        for (var i = Math.Min(before, data.Length) - pattern.Length; i >= 0; i--)
        {
            if (data.AsSpan(i, pattern.Length).SequenceEqual(pattern))
            {
                return i;
            }
        }

        return -1;
    }

    private static int IndexOf(byte[] data, byte[] pattern, int from, int before)
    {
        for (var i = Math.Max(0, from); i <= before - pattern.Length; i++)
        {
            if (data.AsSpan(i, pattern.Length).SequenceEqual(pattern))
            {
                return i;
            }
        }

        return -1;
    }
}
