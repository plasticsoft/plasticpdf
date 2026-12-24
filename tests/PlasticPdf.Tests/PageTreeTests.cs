using System.Globalization;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;

namespace PlasticPdf.Tests;

/// <summary>Page trees other than the flat one <see cref="PdfDocumentBuilder"/> writes.</summary>
public class PageTreeTests
{
    [Fact]
    public void NestedPageTree_InheritsFromTheNearestParent_AndKeepsThePageOrder()
    {
        // Pages 1 and 2 are kids of an intermediate node with its own rotation, page 3 is a kid of the root.
        var nested = WithPageTree(TestDocuments.WithPages(3), (builder, root, pages) =>
        {
            var node = builder.AddObject(new DictionaryToken(new Dictionary<NameToken, IToken>
            {
                [NameToken.Type] = NameToken.Pages,
                [NameToken.Kids] = new ArrayToken([pages[0], pages[1]]),
                [NameToken.Count] = new NumericToken(2),
                [NameToken.Rotate] = new NumericToken(90),
            }));
            return root
                .With(NameToken.Kids, new ArrayToken([node, pages[2]]))
                .With(NameToken.Rotate, new NumericToken(180));
        });

        using var document = PdfDocument.Open(nested);
        var editor = new PdfEditor(document);
        editor.RotatePages(90);
        editor.AddTextFooter("Page {page}");

        using var result = PdfDocument.Open(editor.Build());
        var token = TestContext.Current.CancellationToken;
        Assert.Equal([180, 180, 270], result.GetPages(token).Select(x => x.Rotation.Value));
        Assert.All(result.GetPages(token), page =>
        {
            Assert.Contains($"Body {page.Number}", page.Text);
            Assert.Contains($"Page {page.Number}", page.Text);
        });
    }

    [Fact]
    public void PageListedTwice_IsRefused()
    {
        // Both pages are the same object, so a change of one would also change the other.
        var shared = WithPageTree(TestDocuments.WithPages(1), (_, root, pages) => root
            .With(NameToken.Kids, new ArrayToken([pages[0], pages[0]]))
            .With(NameToken.Count, new NumericToken(2)));

        using var document = PdfDocument.Open(shared);
        Assert.Equal(2, document.NumberOfPages);
        Assert.Throws<NotSupportedException>(() => new PdfEditor(document));
    }

    [Fact]
    public void PageWithoutObject_IsRefused()
    {
        var missing = WithPageTree(TestDocuments.WithPages(1), (_, root, pages) => root
            .With(NameToken.Kids, new ArrayToken([pages[0], new IndirectReferenceToken(new IndirectReference(9999, 0))]))
            .With(NameToken.Count, new NumericToken(2)));

        using var document = PdfDocument.Open(missing);
        Assert.Equal(2, document.NumberOfPages);
        Assert.Throws<NotSupportedException>(() => new PdfEditor(document));
    }

    [Fact]
    public void ResourcesMissingInTheCrossReferenceTable_AreKept()
    {
        // PdfPig finds such objects by searching the file, so the page has its font; a stamp must not remove it.
        var damaged = WithResourcesMissingInTheCrossReferenceTable(TestDocuments.WithPages(1));
        using var document = PdfDocument.Open(damaged);
        Assert.Contains("Body 1", document.GetPage(1, TestContext.Current.CancellationToken).Text);

        var editor = new PdfEditor(document);
        editor.AddTextFooter("Footer");

        using var result = PdfDocument.Open(editor.Build());
        var text = result.GetPage(1, TestContext.Current.CancellationToken).Text;
        Assert.Contains("Footer", text);
        Assert.Contains("Body 1", text);
    }

    private static byte[] WithResourcesMissingInTheCrossReferenceTable(byte[] input)
    {
        using var document = PdfDocument.Open(input);
        var builder = new PdfIncrementalUpdateBuilder(document);
        var page = document.Structure.Catalog.GetPageNode(1);
        var resources = builder.AddObject(page.NodeDictionary.Data[NameToken.Resources]);
        builder.ReplaceObject(page.Reference, page.NodeDictionary.With(NameToken.Resources, resources));

        // Mark the entry of the resources as free in the cross-reference table of the update.
        var latin1 = Encoding.GetEncoding("ISO-8859-1");
        var pdf = latin1.GetString(builder.Build());
        var offset = pdf.IndexOf($"\n{resources.Data.ObjectNumber} 0 obj", input.Length - 1, StringComparison.Ordinal) + 1;
        var entry = offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n";
        Assert.Contains(entry, pdf);
        return latin1.GetBytes(pdf.Replace(entry, "0000000000 65535 f"));
    }

    private static byte[] WithPageTree(byte[] input, Func<PdfIncrementalUpdateBuilder, DictionaryToken, IReadOnlyList<IToken>, DictionaryToken> change)
    {
        using var document = PdfDocument.Open(input);
        var builder = new PdfIncrementalUpdateBuilder(document);
        var root = ((IndirectReferenceToken)document.Structure.Catalog.CatalogDictionary.Data[NameToken.Pages]).Data;
        var dictionary = (DictionaryToken)document.Structure.GetObject(root).Data;
        builder.ReplaceObject(root, change(builder, dictionary, ((ArrayToken)dictionary.Data[NameToken.Kids]).Data));
        return builder.Build();
    }
}
