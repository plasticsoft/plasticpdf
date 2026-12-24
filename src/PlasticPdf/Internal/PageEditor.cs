using System.Text;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Tokens;

namespace PlasticPdf.Internal;

/// <summary>
/// Finds the page objects of the document so that they can be replaced in the update.
/// </summary>
/// <remarks>
/// PdfPig's page tree (<c>Catalog.Pages</c>, <c>PageTreeNode</c> per page) is internal, and <c>Page</c> does not
/// expose its object reference, so the <c>/Kids</c> tree is walked here. Candidate for PdfPig: a public page reference.
/// </remarks>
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
        var catalog = objects.Document.Structure.Catalog.CatalogDictionary;
        if (!catalog.TryGet(NameToken.Pages, out var root) || root is not IndirectReferenceToken rootReference)
        {
            throw new NotSupportedException("The page tree of the document cannot be edited.");
        }

        Walk(rootReference);

        if (pages.Count != objects.Document.NumberOfPages)
        {
            throw new NotSupportedException(
                $"The page tree has {pages.Count} pages where PdfPig found {objects.Document.NumberOfPages}; PdfPig may have repaired it, so it cannot be edited.");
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

    private void Walk(IndirectReferenceToken root)
    {
        var visited = new HashSet<IndirectReference>();
        var stack = new Stack<(IndirectReferenceToken Node, Dictionary<NameToken, IToken> Inherited)>();
        stack.Push((root, []));

        while (stack.Count > 0)
        {
            var (node, inherited) = stack.Pop();
            if (!visited.Add(node.Data) || objects.Resolve<DictionaryToken>(node) is not { } dictionary)
            {
                continue;
            }

            var kids = objects.Get<ArrayToken>(dictionary, NameToken.Kids);
            var isPage = dictionary.TryGet(NameToken.Type, out NameToken type) ? type == NameToken.Page : kids is null;
            if (isPage)
            {
                pages.Add(new EditablePage(this, objects, node.Data, inherited, pages.Count + 1));
                continue;
            }

            var childInherited = new Dictionary<NameToken, IToken>(inherited);
            foreach (var key in InheritableKeys)
            {
                if (dictionary.TryGet(key, out var value))
                {
                    childInherited[key] = value;
                }
            }

            for (var i = (kids?.Length ?? 0) - 1; i >= 0; i--)
            {
                if (kids!.Data[i] is IndirectReferenceToken kid)
                {
                    stack.Push((kid, childInherited));
                }
                else
                {
                    throw new NotSupportedException("The page tree contains a page that is not an indirect object.");
                }
            }
        }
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
