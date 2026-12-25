using PlasticPdf.Internal;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Geometry;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;

namespace PlasticPdf.Forms;

/// <summary>What the appearance of a field shows.</summary>
/// <param name="Lines">The lines of its text without white space.</param>
/// <param name="TextArea">Where the text is, from the last baseline to the first one.</param>
/// <param name="FontSize">The size of the largest characters.</param>
/// <param name="ShapeCount">The number of its lines and areas, such as a border, a background or the lines between the cells of a comb.</param>
internal sealed record AppearanceContent(IReadOnlyList<string> Lines, PdfRectangle TextArea, double FontSize, int ShapeCount)
{
    /// <summary>Whether the text is that of a value, with a new line for each line of the value. Long ones may be broken.</summary>
    public bool Shows(IEnumerable<string> value)
    {
        var next = 0;
        foreach (var line in value.Select(WithoutSpace))
        {
            for (var start = 0; start < line.Length; start += Lines[next++].Length)
            {
                if (next == Lines.Count || string.CompareOrdinal(line, start, Lines[next], 0, Lines[next].Length) != 0)
                {
                    return false;
                }
            }
        }

        return next == Lines.Count;
    }

    public static string WithoutSpace(string text) => string.Concat(text.Where(x => !char.IsWhiteSpace(x)));
}

/// <summary>
/// Reads what the appearances of fields show. PdfPig reads only pages, so this opens a copy of the document that has a page for
/// each appearance.
/// </summary>
internal static class AppearanceReader
{
    /// <summary>The content of appearances.</summary>
    /// <param name="objects">The objects of the document. Those that are new in the update are not in the copy.</param>
    /// <param name="appearances">The appearance streams. They have a bounding box.</param>
    /// <returns>
    /// The content by the appearances. Those that cut off a part of their text are missing, as some software does not fit it into
    /// the field, and those that PdfPig cannot read.
    /// </returns>
    public static IReadOnlyDictionary<IndirectReference, AppearanceContent> Read(ObjectAccess objects, IReadOnlyList<IndirectReferenceToken> appearances)
    {
        var contents = new Dictionary<IndirectReference, AppearanceContent>();
        if (appearances.Count == 0)
        {
            return contents;
        }

        try
        {
            using var copy = PdfDocument.Open(CreateCopy(objects, appearances));
            for (var i = 0; i < appearances.Count; i++)
            {
                if (Read(copy, i + 1) is { } content)
                {
                    contents[appearances[i].Data] = content;
                }
            }
        }
        catch (Exception)
        {
            // PdfPig cannot write the damaged resources of an appearance, for example.
        }

        return contents;
    }

    private static byte[] CreateCopy(ObjectAccess objects, IReadOnlyList<IndirectReferenceToken> appearances)
    {
        var builder = new PdfIncrementalUpdateBuilder(objects.Document);
        var pages = appearances.Select(x => (IToken)builder.AddObject(CreatePage(objects, x))).ToList();
        var tree = builder.AddObject(new DictionaryToken(new Dictionary<NameToken, IToken>
        {
            [NameToken.Type] = NameToken.Pages,
            [NameToken.Kids] = new ArrayToken(pages),
            [NameToken.Count] = new NumericToken(pages.Count),
        }));

        var structure = objects.Document.Structure;
        builder.ReplaceObject(structure.Trailer.Root, structure.Catalog.CatalogDictionary.With(NameToken.Pages, tree));
        return builder.Build();
    }

    private static DictionaryToken CreatePage(ObjectAccess objects, IndirectReferenceToken appearance)
    {
        var dictionary = objects.Resolve<StreamToken>(appearance)?.StreamDictionary ?? DictionaryToken.Empty;
        var box = objects.GetRectangle(dictionary, NameToken.Bbox) ?? default;
        var page = new DictionaryToken(new Dictionary<NameToken, IToken>
        {
            [NameToken.Type] = NameToken.Page,
            [NameToken.MediaBox] = new ArrayToken([new NumericToken(box.Left), new NumericToken(box.Bottom), new NumericToken(box.Right), new NumericToken(box.Top)]),
            [NameToken.Contents] = appearance,
        });
        return dictionary.TryGet(NameToken.Resources, out var resources) ? page.With(NameToken.Resources, resources) : page;
    }

    private static AppearanceContent? Read(PdfDocument copy, int pageNumber)
    {
        try
        {
            // Half a point more or less is only space around the characters.
            var page = copy.GetPage(pageNumber);
            var area = new PdfRectangle(-0.5, -0.5, page.Width + 0.5, page.Height + 0.5);
            var letters = page.Letters.Where(x => !string.IsNullOrWhiteSpace(x.Value)).ToList();
            if (!letters.All(x => area.Contains(x.StartBaseLine) && area.Contains(x.EndBaseLine)))
            {
                return null;
            }

            return new AppearanceContent(
                letters.GroupBy(x => Math.Round(x.StartBaseLine.Y)).Select(x => AppearanceContent.WithoutSpace(string.Concat(x.Select(y => y.Value)))).ToList(),
                letters.Count == 0
                    ? default
                    : new PdfRectangle(
                        letters.Min(x => x.StartBaseLine.X), letters.Min(x => x.StartBaseLine.Y), letters.Max(x => x.EndBaseLine.X), letters.Max(x => x.StartBaseLine.Y)),
                letters.Select(x => x.PointSize).DefaultIfEmpty().Max(),
                page.Paths.Where(x => x.IsFilled || x.IsStroked).Sum(x => x.Count));
        }
        catch (Exception)
        {
            return null;
        }
    }
}
