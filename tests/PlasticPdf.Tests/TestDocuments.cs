using System.Globalization;
using System.Text;
using PlasticPdf.Internal;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;

namespace PlasticPdf.Tests;

/// <summary>Builds test documents with PdfPig's <see cref="PdfDocumentBuilder"/>.</summary>
internal static class TestDocuments
{
    /// <summary>A4 pages, each with the text "Body N" near the top left.</summary>
    public static byte[] WithPages(int count, string? title = null)
    {
        var builder = new PdfDocumentBuilder();
        if (title is not null)
        {
            builder.DocumentInformation.Title = title;
        }

        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        for (var i = 1; i <= count; i++)
        {
            var page = builder.AddPage(PageSize.A4);
            page.AddText($"Body {i}", 12, new PdfPoint(72, 750), font);
        }

        return builder.Build();
    }

    /// <summary>Gives the first page a crop box.</summary>
    public static byte[] WithCropBox(byte[] input, PdfRectangle crop)
    {
        using var document = PdfDocument.Open(input);
        var builder = new PdfIncrementalUpdateBuilder(document);
        var page = new PageEditor(new ObjectAccess(document, builder)).GetPage(1);
        page.Update(page.Dictionary.With(NameToken.CropBox, new ArrayToken(
        [
            new NumericToken(crop.Left),
            new NumericToken(crop.Bottom),
            new NumericToken(crop.Right),
            new NumericToken(crop.Top),
        ])));
        return builder.Build();
    }

    /// <summary>Gives the root of the page tree a crop box, which its pages inherit.</summary>
    public static byte[] WithInheritedCropBox(byte[] input, PdfRectangle crop)
    {
        using var document = PdfDocument.Open(input);
        var builder = new PdfIncrementalUpdateBuilder(document);
        var pages = (IndirectReferenceToken)document.Structure.Catalog.CatalogDictionary.Data[NameToken.Pages];
        var root = (DictionaryToken)document.Structure.GetObject(pages.Data).Data;
        builder.ReplaceObject(pages.Data, root.With(NameToken.CropBox, new ArrayToken(
        [
            new NumericToken(crop.Left),
            new NumericToken(crop.Bottom),
            new NumericToken(crop.Right),
            new NumericToken(crop.Top),
        ])));
        return builder.Build();
    }

    /// <summary>
    /// Damages a document: its cross-reference table no longer lists an object. PdfPig finds the object by searching the file, but
    /// cannot replace it.
    /// </summary>
    public static byte[] WithUnlistedObject(byte[] input, Func<PdfDocument, IndirectReference> getObject)
    {
        using var document = PdfDocument.Open(input);
        var offset = document.Structure.CrossReferenceTable.ObjectOffsets[getObject(document)].Value1;
        var latin1 = Encoding.GetEncoding("ISO-8859-1");
        return latin1.GetBytes(latin1.GetString(input).Replace(offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n", "0000000000 65535 f"));
    }

    /// <summary>Damages a document: its objects that are the name <c>/Unreadable</c> lose their content, so that PdfPig cannot read them.</summary>
    public static byte[] WithUnreadableObjects(byte[] input)
    {
        var latin1 = Encoding.GetEncoding("ISO-8859-1");
        return latin1.GetBytes(latin1.GetString(input).Replace("/Unreadable", "           "));
    }

    /// <summary>Damages a document: an object has a wrong byte at its end. Most software ignores that, but PdfPig does not find the object.</summary>
    public static byte[] WithWrongEnd(byte[] input, IndirectReference reference)
    {
        var latin1 = Encoding.GetEncoding("ISO-8859-1");
        var text = latin1.GetString(input);
        var end = text.IndexOf("endobj", text.IndexOf($"\n{reference.ObjectNumber} 0 obj", StringComparison.Ordinal), StringComparison.Ordinal);
        return latin1.GetBytes(text.Remove(end, 6).Insert(end, "endobX"));
    }

    /// <summary>
    /// Damages a document: an object is not where the cross-reference table says, so PdfPig searches the file for it. It then has the last
    /// version of every object, which is a wrong one for another object.
    /// </summary>
    public static byte[] WithSearch(byte[] input, IndirectReference misplaced, IndirectReference other)
    {
        using var document = PdfDocument.Open(input);
        string Entry(IndirectReference x) =>
            document.Structure.CrossReferenceTable.ObjectOffsets[x].Value1.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n";

        var latin1 = Encoding.GetEncoding("ISO-8859-1");
        return latin1.GetBytes(
            latin1.GetString(input).Replace(Entry(misplaced), Entry(document.Structure.Trailer.Root)) + $"\n{other.ObjectNumber} 0 obj\n(unused)\nendobj\n");
    }

    /// <summary>Gives the document XMP metadata, for example a PDF/A identification.</summary>
    public static byte[] WithXmpMetadata(byte[] input, string xml) => WithCatalogEntry(input, "Metadata", new StreamToken(
        new DictionaryToken(new Dictionary<NameToken, IToken>
        {
            [NameToken.Type] = NameToken.Metadata,
            [NameToken.Subtype] = NameToken.Create("XML"),
        }),
        Encoding.UTF8.GetBytes(xml)));

    /// <summary>Gives the catalog an entry that refers to a new object.</summary>
    public static byte[] WithCatalogEntry(byte[] input, string key, IToken value)
    {
        using var document = PdfDocument.Open(input);
        var builder = new PdfIncrementalUpdateBuilder(document);
        var catalog = document.Structure.Catalog.CatalogDictionary.With(NameToken.Create(key), builder.AddObject(value));
        builder.ReplaceObject(document.Structure.Trailer.Root, catalog);
        return builder.Build();
    }

    /// <summary>XMP metadata that claims PDF/A, with the identification as attributes or as elements.</summary>
    public static string PdfAMetadata(int part, string conformance, bool asElements = false, string? doctype = null) =>
        (doctype ?? string.Empty) +
        "<?xpacket begin=\"\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>" +
        "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">" +
        (asElements
            ? $"<rdf:Description rdf:about=\"\" xmlns:pdfaid=\"http://www.aiim.org/pdfa/ns/id/\"><pdfaid:part>{part}</pdfaid:part><pdfaid:conformance>{conformance}</pdfaid:conformance></rdf:Description>"
            : $"<rdf:Description rdf:about=\"\" xmlns:pdfaid=\"http://www.aiim.org/pdfa/ns/id/\" pdfaid:part=\"{part}\" pdfaid:conformance=\"{conformance}\"/>") +
        "</rdf:RDF></x:xmpmeta><?xpacket end=\"w\"?>";
}
