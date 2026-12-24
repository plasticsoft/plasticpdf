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

    /// <summary>Gives the document XMP metadata, for example a PDF/A identification.</summary>
    public static byte[] WithXmpMetadata(byte[] input, string xml)
    {
        using var document = PdfDocument.Open(input);
        var builder = new PdfIncrementalUpdateBuilder(document);
        var metadata = builder.AddObject(new StreamToken(
            new DictionaryToken(new Dictionary<NameToken, IToken>
            {
                [NameToken.Type] = NameToken.Metadata,
                [NameToken.Subtype] = NameToken.Create("XML"),
            }),
            System.Text.Encoding.UTF8.GetBytes(xml)));
        var root = document.Structure.Trailer.Root;
        var catalog = (DictionaryToken)document.Structure.GetObject(root).Data;
        builder.ReplaceObject(root, catalog.With(NameToken.Metadata, metadata));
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
