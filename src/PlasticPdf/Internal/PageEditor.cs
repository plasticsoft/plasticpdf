using System.Text;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Tokens;

namespace PlasticPdf.Internal;

/// <summary>
/// Finds the page objects of the document so that they can be replaced in the update.
/// </summary>
internal sealed class PageEditor
{
    private static readonly NameToken[] InheritableKeys = [NameToken.Resources, NameToken.MediaBox, NameToken.CropBox, NameToken.Rotate];

    private readonly ObjectAccess objects;
    private readonly List<EditablePage> pages = [];
    private readonly HashSet<IndirectReference> wrappedPages = [];
    private IndirectReferenceToken? saveStateStream;
    private IndirectReferenceToken? restoreStateStream;

    public PageEditor(ObjectAccess objects)
    {
        this.objects = objects;
        var references = new HashSet<IndirectReference>();
        for (var pageNumber = 1; pageNumber <= objects.Document.NumberOfPages; pageNumber++)
        {
            var node = objects.Document.Structure.Catalog.GetPageNode(pageNumber);
            if (!references.Add(node.Reference))
            {
                throw new NotSupportedException(
                    $"Page {pageNumber} is the same object as an earlier page, so the pages cannot be edited separately.");
            }

            if (objects.Resolve<DictionaryToken>(new IndirectReferenceToken(node.Reference)) is null)
            {
                throw new NotSupportedException($"Page {pageNumber} has no page object, so the document cannot be edited.");
            }

            pages.Add(new EditablePage(this, objects, node.Reference, ReadInherited(node), pageNumber));
        }
    }

    public int Count => pages.Count;

    public EditablePage GetPage(int pageNumber)
    {
        if (pageNumber < 1 || pageNumber > pages.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(pageNumber), pageNumber, $"The document has {pages.Count} pages.");
        }

        return pages[pageNumber - 1];
    }

    /// <summary>The entries a page inherits, each from the nearest ancestor that has it.</summary>
    private static Dictionary<NameToken, IToken> ReadInherited(PageTreeNode page)
    {
        var inherited = new Dictionary<NameToken, IToken>();
        for (var node = page.Parent; node is not null; node = node.Parent)
        {
            foreach (var key in InheritableKeys)
            {
                if (!inherited.ContainsKey(key) && node.NodeDictionary.TryGet(key, out var value))
                {
                    inherited[key] = value;
                }
            }
        }

        return inherited;
    }

    /// <summary>Makes sure the page's existing content is enclosed in q/Q, so that it cannot change the state added content starts with.</summary>
    internal IReadOnlyList<IToken> WrapExistingContent(IndirectReference page, IReadOnlyList<IToken> contents)
    {
        if (!wrappedPages.Add(page) || contents.Count == 0)
        {
            return contents;
        }

        saveStateStream ??= objects.Add(CreateStream(Encoding.ASCII.GetBytes("q\n"), compress: false));
        restoreStateStream ??= objects.Add(CreateStream(Encoding.ASCII.GetBytes("\nQ\n"), compress: false));
        return [saveStateStream, .. contents, restoreStateStream];
    }

    /// <summary>
    /// Creates a content stream, Flate-compressed with PdfPig's <see cref="FlateFilter"/>. PdfPig's writer sets
    /// <c>/Length</c>. Streams of a few bytes stay uncompressed, as the compression would make them larger.
    /// </summary>
    internal static StreamToken CreateStream(byte[] data, bool compress = true)
    {
        if (!compress)
        {
            return new StreamToken(DictionaryToken.Empty, data);
        }

        using var input = new MemoryStream(data);
        var encoded = new FlateFilter().Encode(input, DictionaryToken.Empty);
        return new StreamToken(
            new DictionaryToken(new Dictionary<NameToken, IToken> { [NameToken.Filter] = NameToken.FlateDecode }),
            encoded);
    }
}
