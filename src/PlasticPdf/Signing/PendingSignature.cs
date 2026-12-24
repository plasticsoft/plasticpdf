using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PlasticPdf.Internal;
using PlasticPdf.Stamping;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Graphics.Operations;
using UglyToad.PdfPig.Graphics.Operations.General;
using UglyToad.PdfPig.Graphics.Operations.SpecialGraphicsState;
using UglyToad.PdfPig.Graphics.Operations.TextObjects;
using UglyToad.PdfPig.Graphics.Operations.TextPositioning;
using UglyToad.PdfPig.Graphics.Operations.TextShowing;
using UglyToad.PdfPig.Graphics.Operations.TextState;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;

namespace PlasticPdf.Signing;

/// <summary>
/// A signature added to the update: the signature field with its widget, the signature dictionary with
/// placeholders for <c>/ByteRange</c> and <c>/Contents</c>, and the entries in the page and the form.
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
    private static readonly NameToken SigFlagsKey = NameToken.Create("SigFlags");
    private static readonly NameToken FieldTypeKey = NameToken.Create("FT");

    private readonly ObjectAccess objects;
    private readonly IndirectReferenceToken signatureDictionaryReference;
    private DictionaryToken signatureDictionary;

    private PendingSignature(ObjectAccess objects, PdfSignature signature, DateTimeOffset signingTime, IndirectReferenceToken reference, DictionaryToken dictionary, int contentsLength)
    {
        this.objects = objects;
        Signature = signature;
        Format = signature.Format;
        SigningTime = signingTime;
        signatureDictionaryReference = reference;
        signatureDictionary = dictionary;
        ContentsLength = contentsLength;
    }

    public PdfSignature Signature { get; }

    /// <summary>The format the signature dictionary names. <see cref="PdfSignature.Format"/> can be changed later.</summary>
    public SignatureFormat Format { get; }

    public DateTimeOffset SigningTime { get; }

    /// <summary>The number of bytes reserved for the CMS signature.</summary>
    public int ContentsLength { get; private set; }

    /// <summary>Adds the signature field, its widget and the signature dictionary to the update.</summary>
    public static PendingSignature Add(ObjectAccess objects, PageEditor pages, StampRenderer renderer, PdfSignature signature)
    {
        if (signature.PageNumber > pages.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(signature), signature.PageNumber, $"The signature's page number is beyond the {pages.Count} pages of the document.");
        }

        if (signature.TimestampServer is not null && !CmsSignature.SupportsTimestamps)
        {
            throw CmsSignature.TimestampsNotSupported();
        }

        if (signature.PrivateKey is not null && !CmsSignature.SupportsSeparateKeys)
        {
            throw CmsSignature.SeparateKeysNotSupported();
        }

        var signingTime = signature.SigningTime ?? DateTimeOffset.Now;
        var signerName = signature.SignerName ?? signature.Certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
        var contentsLength = EstimateContentsLength(signature);

        var dictionary = CreateSignatureDictionary(signature, signerName, signingTime, contentsLength);
        var reference = objects.Add(dictionary);

        var catalogReference = objects.Document.Structure.Trailer.Root;
        var catalog = objects.Get(catalogReference) as DictionaryToken
            ?? throw new NotSupportedException("The document catalog is not a dictionary.");
        var (form, formReference) = ReadForm(objects, catalog);
        var fields = objects.Get<ArrayToken>(form, NameToken.Fields)?.Data ?? [];
        var fieldName = ChooseFieldName(objects, fields, signature.FieldName);

        var page = pages.GetPage(signature.PageNumber);
        var (rectangle, appearance) = signature.Area is { } area
            ? CreateVisibleAppearance(objects, renderer, page, area, signature.AppearanceText ?? DefaultText(signature, signerName, signingTime))
            : (new PdfRectangle(0, 0, 0, 0), CreateEmptyAppearance(objects));

        var widget = objects.Add(new DictionaryToken(new Dictionary<NameToken, IToken>
        {
            [NameToken.Type] = NameToken.Annot,
            [NameToken.Subtype] = NameToken.Widget,
            [FieldTypeKey] = NameToken.Create("Sig"),
            [NameToken.T] = new StringToken(fieldName),
            [NameToken.V] = reference,
            [NameToken.Rect] = ToArray(rectangle),
            [NameToken.F] = new NumericToken(4 | 128),
            [NameToken.P] = new IndirectReferenceToken(page.Reference),
            [NameToken.Ap] = new DictionaryToken(new Dictionary<NameToken, IToken> { [NameToken.N] = appearance }),
        }));

        var annotations = objects.Get<ArrayToken>(page.Dictionary, NameToken.Annots)?.Data ?? [];
        page.Update(page.Dictionary.With(NameToken.Annots, new ArrayToken([.. annotations, widget])));

        var flags = (objects.Get<NumericToken>(form, SigFlagsKey)?.Int ?? 0) | 3;
        form = form.With(NameToken.Fields, new ArrayToken([.. fields, widget])).With(SigFlagsKey, new NumericToken(flags));
        if (formReference is { } existing)
        {
            objects.Replace(existing, form);
        }
        else
        {
            catalog = objects.Get(catalogReference) as DictionaryToken ?? catalog;
            objects.Replace(catalogReference, catalog.With(NameToken.AcroForm, form));
        }

        return new PendingSignature(objects, signature, signingTime, reference, dictionary, contentsLength);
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

    private static (DictionaryToken Form, IndirectReference? Reference) ReadForm(ObjectAccess objects, DictionaryToken catalog)
    {
        if (!catalog.TryGet(NameToken.AcroForm, out var value))
        {
            return (DictionaryToken.Empty, null);
        }

        var form = objects.Resolve<DictionaryToken>(value) ?? DictionaryToken.Empty;
        return (form, value is IndirectReferenceToken reference ? reference.Data : null);
    }

    private static string ChooseFieldName(ObjectAccess objects, IReadOnlyList<IToken> fields, string? requested)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (objects.Resolve<DictionaryToken>(field) is { } dictionary && objects.Get<StringToken>(dictionary, NameToken.T) is { } name)
            {
                names.Add(name.Data);
            }
        }

        if (requested is not null)
        {
            return names.Contains(requested)
                ? throw new InvalidOperationException($"The document already has a field named '{requested}'.")
                : requested;
        }

        var index = 1;
        while (names.Contains("Signature" + index.ToString(CultureInfo.InvariantCulture)))
        {
            index++;
        }

        return "Signature" + index.ToString(CultureInfo.InvariantCulture);
    }

    private static string DefaultText(PdfSignature signature, string signerName, DateTimeOffset signingTime)
    {
        var lines = new List<string>
        {
            "Digitally signed by " + signerName,
            "Date: " + signingTime.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
        };

        if (!string.IsNullOrEmpty(signature.Reason))
        {
            lines.Add("Reason: " + signature.Reason);
        }

        if (!string.IsNullOrEmpty(signature.Location))
        {
            lines.Add("Location: " + signature.Location);
        }

        return string.Join("\n", lines);
    }

    private static IndirectReferenceToken CreateEmptyAppearance(ObjectAccess objects) =>
        objects.Add(new StreamToken(
            new DictionaryToken(new Dictionary<NameToken, IToken>
            {
                [NameToken.Type] = NameToken.Xobject,
                [NameToken.Subtype] = NameToken.Form,
                [NameToken.Bbox] = ToArray(new PdfRectangle(0, 0, 0, 0)),
            }),
            []));

    /// <summary>
    /// The widget's rectangle in user space, and an appearance whose text is upright as the page is shown: its
    /// matrix turns it against the page rotation.
    /// </summary>
    private static (PdfRectangle Rectangle, IndirectReferenceToken Appearance) CreateVisibleAppearance(
        ObjectAccess objects, StampRenderer renderer, EditablePage page, PdfRectangle area, string text)
    {
        var corners = new[] { area.BottomLeft, area.BottomRight, area.TopLeft, area.TopRight };
        var (visibleLeft, visibleBottom) = (corners.Min(x => x.X), corners.Min(x => x.Y));
        var (width, height) = (corners.Max(x => x.X) - visibleLeft, corners.Max(x => x.Y) - visibleBottom);

        // The area is in PdfPig's coordinates, so it is mapped back as PdfPig mapped it.
        var (crop, rotation) = page.PdfPigView;
        var toUserSpace = StampRenderer.VisibleToUserSpace(crop, rotation);
        var mapped = new[]
        {
            toUserSpace.Transform(new PdfPoint(visibleLeft, visibleBottom)),
            toUserSpace.Transform(new PdfPoint(visibleLeft + width, visibleBottom + height)),
        };
        var rectangle = new PdfRectangle(mapped.Min(x => x.X), mapped.Min(x => x.Y), mapped.Max(x => x.X), mapped.Max(x => x.Y));

        // The text is upright on the page as it is shown now, with the rotation set so far in this edit. If the edit turned
        // the page by 90 or 270 degrees, the width and height of the area change places there.
        if ((page.Rotation - rotation) % 180 != 0)
        {
            (width, height) = (height, width);
        }

        var font = StandardFontText.Get(Standard14Font.Helvetica);
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(font.Encode).ToList();
        const double Padding = 2;
        const double LineSpacing = 1.15;
        var widest = lines.Count == 0 ? 0 : lines.Max(x => font.Width(x, 1));
        var heightPerPoint = ((lines.Count - 1) * LineSpacing) + font.Ascent(1) + font.Descent(1);
        var size = Math.Min(
            widest > 0 ? (width - (2 * Padding)) / widest : double.MaxValue,
            (height - (2 * Padding)) / heightPerPoint);
        size = Math.Max(1, Math.Min(24, size));

        var operations = new List<IGraphicsStateOperation>
        {
            Push.Value,
            BeginText.Value,
            new SetFontAndSize(NameToken.Create("F1"), size),
            new SetNonStrokeColorDeviceGray(0),
        };

        var baseline = height - Padding - font.Ascent(size);
        for (var i = 0; i < lines.Count; i++)
        {
            operations.Add(new SetTextMatrix([1, 0, 0, 1, Padding, baseline - (i * size * LineSpacing)]));
            operations.Add(new ShowText(lines[i]));
        }

        operations.Add(EndText.Value);
        operations.Add(Pop.Value);

        using var content = new MemoryStream();
        foreach (var operation in operations)
        {
            operation.Write(content);
        }

        var stream = PageEditor.CreateStream(content.ToArray());
        var dictionary = stream.StreamDictionary
            .With(NameToken.Type, NameToken.Xobject)
            .With(NameToken.Subtype, NameToken.Form)
            .With(NameToken.Bbox, ToArray(new PdfRectangle(0, 0, width, height)))
            .With(NameToken.Matrix, RotationMatrix(page.Rotation))
            .With(NameToken.Resources, new DictionaryToken(new Dictionary<NameToken, IToken>
            {
                [NameToken.Font] = new DictionaryToken(new Dictionary<NameToken, IToken>
                {
                    [NameToken.Create("F1")] = renderer.GetFont(Standard14Font.Helvetica),
                }),
            }));

        return (rectangle, objects.Add(new StreamToken(dictionary, stream.Data)));
    }

    /// <summary>Turns the appearance so that it is upright on a page that viewers turn clockwise.</summary>
    private static ArrayToken RotationMatrix(int rotation)
    {
        var (a, b, c, d) = rotation switch
        {
            90 => (0, 1, -1, 0),
            180 => (-1, 0, 0, -1),
            270 => (0, -1, 1, 0),
            _ => (1, 0, 0, 1),
        };

        return new ArrayToken([new NumericToken(a), new NumericToken(b), new NumericToken(c), new NumericToken(d), new NumericToken(0), new NumericToken(0)]);
    }

    private static ArrayToken ToArray(PdfRectangle rectangle) => new(
    [
        new NumericToken(rectangle.Left),
        new NumericToken(rectangle.Bottom),
        new NumericToken(rectangle.Right),
        new NumericToken(rectangle.Top),
    ]);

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
