using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace PlasticPdf.Internal;

/// <summary>A page whose dictionary is replaced in the update when it changes.</summary>
internal sealed class EditablePage
{
    private readonly PageEditor owner;
    private readonly ObjectAccess objects;
    private readonly IReadOnlyDictionary<NameToken, IToken> inherited;
    private (PdfRectangle CropBox, int Rotation)? pdfPigView;

    public EditablePage(PageEditor owner, ObjectAccess objects, IndirectReference reference, IReadOnlyDictionary<NameToken, IToken> inherited, int pageNumber)
    {
        this.owner = owner;
        this.objects = objects;
        this.inherited = inherited;
        Reference = reference;
        PageNumber = pageNumber;
    }

    public IndirectReference Reference { get; }

    public int PageNumber { get; }

    /// <summary>The page dictionary including the changes made so far.</summary>
    public DictionaryToken Dictionary =>
        objects.Get(Reference) as DictionaryToken ?? throw new InvalidOperationException($"The page object {Reference} is not a dictionary.");

    /// <summary>The rotation in degrees clockwise, normalized to 0, 90, 180 or 270.</summary>
    public int Rotation => Normalize(objects.Resolve<NumericToken>(GetInheritable(NameToken.Rotate))?.Int ?? 0);

    public PdfRectangle MediaBox => ReadRectangle(GetInheritable(NameToken.MediaBox)) ?? new PdfRectangle(0, 0, 612, 792);

    /// <summary>The visible area: the crop box, or the media box when there is none.</summary>
    public PdfRectangle CropBox => ReadRectangle(GetInheritable(NameToken.CropBox)) ?? MediaBox;

    /// <summary>
    /// The visible area and rotation PdfPig gives the coordinates of letters, words and images in, so that an area
    /// PdfPig found is mapped back to user space as PdfPig mapped it. They differ from <see cref="CropBox"/> when the
    /// crop box is inherited from the page tree, which PdfPig does not do yet (docs/pdfpig-upstream.md, 3d).
    /// </summary>
    public (PdfRectangle CropBox, int Rotation) PdfPigView => pdfPigView ??= ReadPdfPigView();

    public void Update(DictionaryToken dictionary) => objects.Replace(Reference, dictionary);

    private (PdfRectangle CropBox, int Rotation) ReadPdfPigView()
    {
        var page = objects.Document.GetPage(PageNumber);
        return (page.CropBox.Bounds, Normalize(page.Rotation.Value));
    }

    private static int Normalize(int degrees) => ((degrees % 360) + 360) % 360 / 90 * 90;

    /// <summary>Adds a resource to the page's own resource dictionary and returns the name it was given.</summary>
    /// <param name="category">The resource category, for example <c>Font</c> or <c>ExtGState</c>.</param>
    /// <param name="prefix">The start of the name.</param>
    /// <param name="value">The resource, usually an indirect reference.</param>
    public NameToken AddResource(string category, string prefix, IToken value)
    {
        var page = Dictionary;
        var resources = objects.Resolve<DictionaryToken>(GetInheritable(NameToken.Resources)) ?? DictionaryToken.Empty;
        var categoryKey = NameToken.Create(category);
        var entries = objects.Get<DictionaryToken>(resources, categoryKey) ?? DictionaryToken.Empty;

        // Reuse the name if the same resource is already there (several stamps with the same font).
        foreach (var (key, existing) in entries.Data)
        {
            if (existing.Equals(value) && key.StartsWith(prefix, StringComparison.Ordinal))
            {
                return NameToken.Create(key);
            }
        }

        var index = 1;
        while (entries.Data.ContainsKey(prefix + index))
        {
            index++;
        }

        var name = NameToken.Create(prefix + index);
        resources = resources.With(categoryKey, entries.With(name, value));
        Update(page.With(NameToken.Resources, resources));
        return name;
    }

    /// <summary>Adds a content stream in front of or behind the existing content.</summary>
    public void AddContent(byte[] content, bool behindExistingContent)
    {
        var page = Dictionary;
        var existing = ReadContents(page);
        var stream = objects.Add(PageEditor.CreateStream([(byte)'\n', .. content, (byte)'\n']));

        IReadOnlyList<IToken> contents = behindExistingContent
            ? [stream, .. existing]
            : [.. owner.WrapExistingContent(Reference, existing), stream];

        Update(page.With(NameToken.Contents, new ArrayToken(contents)));
    }

    private IReadOnlyList<IToken> ReadContents(DictionaryToken page)
    {
        if (!page.TryGet(NameToken.Contents, out var contents))
        {
            return [];
        }

        if (contents is IndirectReferenceToken reference && objects.Resolve(reference) is ArrayToken referencedArray)
        {
            return referencedArray.Data;
        }

        return contents switch
        {
            ArrayToken array => array.Data,
            IndirectReferenceToken => [contents],
            _ => [],
        };
    }

    private IToken? GetInheritable(NameToken key)
    {
        if (Dictionary.TryGet(key, out var value))
        {
            return value;
        }

        return inherited.TryGetValue(key, out var inheritedValue) ? inheritedValue : null;
    }

    private PdfRectangle? ReadRectangle(IToken? token)
    {
        if (objects.Resolve<ArrayToken>(token) is not { Length: 4 } array)
        {
            return null;
        }

        var values = array.Data.Select(x => objects.Resolve<NumericToken>(x)?.Double ?? 0).ToArray();
        return new PdfRectangle(
            Math.Min(values[0], values[2]),
            Math.Min(values[1], values[3]),
            Math.Max(values[0], values[2]),
            Math.Max(values[1], values[3]));
    }
}
