using PlasticPdf.Internal;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace PlasticPdf.Forms;

/// <summary>A widget of a field: the annotation that shows it on a page.</summary>
internal sealed record FieldWidget(IndirectReference Reference, int? PageNumber);

/// <summary>A terminal field of the form, with what it inherits from its ancestors.</summary>
/// <param name="PartialNames">The names of its ancestors and its own.</param>
/// <param name="Reference">The field dictionary.</param>
/// <param name="FieldType"><c>Tx</c>, <c>Btn</c>, <c>Ch</c> or <c>Sig</c>.</param>
/// <param name="Flags">The field flags.</param>
/// <param name="DefaultAppearance">The default appearance string, from the field or the form.</param>
/// <param name="Alignment">The alignment of text, from the field or the form: 0 left, 1 centered, 2 right.</param>
/// <param name="MaxLength">The largest number of characters of a text field, or 0.</param>
/// <param name="Options">
/// The options of a choice field, or the export values of check boxes and radio buttons. ISO 32000-2 lets only buttons inherit them, but
/// viewers let choice fields do so too.
/// </param>
/// <param name="Value">The value in the document, from the field or an ancestor; a signature field with one is signed.</param>
/// <param name="Widgets">The annotations that show the field.</param>
internal sealed record FormField(
    IReadOnlyList<string> PartialNames,
    IndirectReference Reference,
    string? FieldType,
    int Flags,
    string? DefaultAppearance,
    int Alignment,
    int MaxLength,
    ArrayToken? Options,
    IToken? Value,
    IReadOnlyList<FieldWidget> Widgets)
{
    /// <summary>The fully qualified name, with the partial names joined by dots.</summary>
    public string Name { get; } = string.Join(".", PartialNames);

    public bool IsCheckBox => FieldType == "Btn" && (Flags & (FieldFlags.Radio | FieldFlags.PushButton)) == 0;

    public bool IsRadio => FieldType == "Btn" && (Flags & FieldFlags.Radio) != 0;

    public bool IsPushButton => FieldType == "Btn" && (Flags & FieldFlags.PushButton) != 0;

    /// <summary>Whether the field takes a value: a push button does not, and that of a signature field is the signature.</summary>
    public bool IsFillable => FieldType is "Tx" or "Ch" || IsCheckBox || IsRadio;

    /// <summary>Whether the value stays out of other files: it is a password, or the path of a file that viewers send with the form.</summary>
    public bool IsPrivate => FieldType == "Tx" && (Flags & (FieldFlags.Password | FieldFlags.FileSelect)) != 0;

    /// <summary>Whether several options can be selected.</summary>
    public bool IsMultiSelect => FieldType == "Ch" && (Flags & (FieldFlags.Combo | FieldFlags.MultiSelect)) == FieldFlags.MultiSelect;
}

/// <summary>Field flags (ISO 32000-2, 12.7.4).</summary>
internal static class FieldFlags
{
    public const int ReadOnly = 1 << 0;
    public const int NoExport = 1 << 2;
    public const int Multiline = 1 << 12;
    public const int Password = 1 << 13;
    public const int Radio = 1 << 15;
    public const int PushButton = 1 << 16;
    public const int Combo = 1 << 17;
    public const int Edit = 1 << 18;
    public const int FileSelect = 1 << 20;
    public const int MultiSelect = 1 << 21;
    public const int Comb = 1 << 24;
    public const int RichText = 1 << 25;
}

/// <summary>
/// Finds the fields of the document's interactive form by walking <c>/Fields</c>, so that they can be replaced in the
/// update. PdfPig reads forms, but its fields do not carry their object references.
/// </summary>
internal sealed class FormFields
{
    private static readonly NameToken FieldTypeKey = NameToken.Create("FT");
    private static readonly NameToken FlagsKey = NameToken.Create("Ff");
    private static readonly NameToken DefaultAppearanceKey = NameToken.Create("DA");
    private static readonly NameToken AlignmentKey = NameToken.Create("Q");
    private static readonly NameToken MaxLengthKey = NameToken.Create("MaxLen");
    private static readonly NameToken OptionsKey = NameToken.Create("Opt");
    private static readonly NameToken NeedAppearancesKey = NameToken.Create("NeedAppearances");

    /// <summary>How deep fields may be nested. PdfPig has the same limit, as a document could otherwise use up the stack.</summary>
    private const int MaxDepth = 64;

    private readonly ObjectAccess objects;
    private readonly PageEditor pages;
    private (List<FormField> Listed, List<FormField> Unlisted)? fields;

    public FormFields(ObjectAccess objects, PageEditor pages)
    {
        this.objects = objects;
        this.pages = pages;
    }

    /// <summary>The form dictionary as it is now, or <c>null</c> if the document has none.</summary>
    /// <remarks>
    /// Some software lets the catalog refer to any stream, whose dictionary then asks viewers to draw the fields. They do so.
    /// </remarks>
    public DictionaryToken? ReadForm() => objects.Get<IToken>(Catalog, NameToken.AcroForm) switch
    {
        DictionaryToken form => form,
        StreamToken stream when stream.StreamDictionary.TryGet(NeedAppearancesKey, out var request) => DictionaryToken.Empty.With(NeedAppearancesKey, request),
        _ => null,
    };

    /// <summary>Whether <see cref="ReplaceForm"/> can change the form, or add one.</summary>
    public bool CanReplaceForm => FormReference is not null || objects.CanReplace(CatalogReference);

    /// <summary>Replaces the form dictionary, or adds one.</summary>
    public void ReplaceForm(DictionaryToken form)
    {
        if (FormReference is { } reference)
        {
            objects.Replace(reference, form);
        }
        else
        {
            objects.Replace(CatalogReference, Catalog.With(NameToken.AcroForm, form));
        }
    }

    /// <summary>All fields of the form. Several may have the same name, see <see cref="Get"/>.</summary>
    public IReadOnlyList<FormField> All => (fields ??= Load()).Listed;

    /// <summary>
    /// Fields that only the pages have, as some software copies pages without the list of the form. Viewers draw them all the same.
    /// </summary>
    public IReadOnlyList<FormField> Unlisted => (fields ??= Load()).Unlisted;

    /// <summary>
    /// The fields with a name. Mostly it is one, but some software writes a field that several pages show as several fields. They then
    /// have the same value (ISO 32000-2, 12.7.4.2).
    /// </summary>
    public IReadOnlyList<FormField> Get(string name)
    {
        if (name is null)
        {
            throw new ArgumentNullException(nameof(name));
        }

        if (All.Where(x => x.Name == name).ToList() is { Count: > 0 } found)
        {
            return found;
        }

        var known = All.Select(x => x.Name).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
        throw new ArgumentException(
            known.Count == 0 ? "The document has no form fields." : $"The document has no field named '{name}'. Fields: {Join(known)}.",
            nameof(name));
    }

    /// <summary>The names or options that a message offers, but not more than 20 and only the start of long ones, as a form can have very many.</summary>
    public static string Join(IEnumerable<string> known)
    {
        var first = known.Take(21).Select(x => x.Length > 100 ? x.Substring(0, char.IsHighSurrogate(x[99]) ? 99 : 100) + "…" : x).ToList();
        return string.Join(", ", first.Take(20)) + (first.Count > 20 ? ", …" : string.Empty);
    }

    private IndirectReference CatalogReference => objects.Document.Structure.Trailer.Root;

    private DictionaryToken Catalog =>
        objects.Get(CatalogReference) as DictionaryToken ?? throw new NotSupportedException("The document catalog is not a dictionary.");

    /// <summary>
    /// The form's own object; <c>null</c> if the catalog has the form itself or none, or refers to something else: some software
    /// lets it refer to the content of a page.
    /// </summary>
    private IndirectReference? FormReference =>
        Catalog.TryGet(NameToken.AcroForm, out var value) && value is IndirectReferenceToken reference
        && objects.Resolve<DictionaryToken>(reference) is not null && objects.CanReplace(reference.Data)
            ? reference.Data
            : null;

    private (List<FormField> Listed, List<FormField> Unlisted) Load()
    {
        List<FormField> listed = [], unlisted = [];
        if (ReadForm() is not { } form)
        {
            return (listed, unlisted);
        }

        var widgetPages = FindWidgetPages();
        var defaults = new Inherited(null, 0, objects.GetText(form, DefaultAppearanceKey), objects.Get<NumericToken>(form, AlignmentKey)?.Int ?? 0, 0, null, null);
        var visited = new HashSet<IndirectReference>();
        foreach (var root in objects.Get<ArrayToken>(form, NameToken.Fields)?.Data ?? [])
        {
            if (root is IndirectReferenceToken reference)
            {
                Walk(listed, reference.Data, [], defaults, widgetPages, visited, 1);
            }
        }

        foreach (var annotation in widgetPages.Keys.Where(x => !visited.Contains(x)))
        {
            if (objects.Resolve<DictionaryToken>(new IndirectReferenceToken(annotation)) is { } widget
                && objects.Get<NameToken>(widget, NameToken.Subtype)?.Data == NameToken.Widget.Data)
            {
                Walk(unlisted, FindRoot(annotation, widget), [], defaults, widgetPages, visited, 1);
            }
        }

        return (listed, unlisted);
    }

    /// <summary>The topmost ancestor of a widget: its name, type and value may come from there.</summary>
    private IndirectReference FindRoot(IndirectReference reference, DictionaryToken dictionary)
    {
        for (var depth = 1; depth < MaxDepth && dictionary.TryGet(NameToken.Parent, out var value) && value is IndirectReferenceToken parent; depth++)
        {
            if (objects.Resolve<DictionaryToken>(parent) is not { } ancestor)
            {
                break;
            }

            (reference, dictionary) = (parent.Data, ancestor);
        }

        return reference;
    }

    private sealed record Inherited(string? FieldType, int Flags, string? DefaultAppearance, int Alignment, int MaxLength, ArrayToken? Options, IToken? Value);

    private void Walk(
        List<FormField> found,
        IndirectReference reference,
        IReadOnlyList<string> parentNames,
        Inherited inherited,
        Dictionary<IndirectReference, int> widgetPages,
        HashSet<IndirectReference> visited,
        int depth)
    {
        if (depth > MaxDepth || !visited.Add(reference) || objects.Resolve<DictionaryToken>(new IndirectReferenceToken(reference)) is not { } dictionary)
        {
            return;
        }

        var partialNames = objects.GetText(dictionary, NameToken.T) is { } name ? [.. parentNames, name] : parentNames;
        var own = new Inherited(
            objects.Get<NameToken>(dictionary, FieldTypeKey)?.Data ?? inherited.FieldType,
            objects.Get<NumericToken>(dictionary, FlagsKey)?.Int ?? inherited.Flags,
            objects.GetText(dictionary, DefaultAppearanceKey) ?? inherited.DefaultAppearance,
            objects.Get<NumericToken>(dictionary, AlignmentKey)?.Int ?? inherited.Alignment,
            objects.Get<NumericToken>(dictionary, MaxLengthKey)?.Int ?? inherited.MaxLength,
            objects.Get<ArrayToken>(dictionary, OptionsKey) ?? inherited.Options,
            objects.Get<IToken>(dictionary, NameToken.V) ?? inherited.Value);

        // Damaged documents may refer to kids that are missing.
        var kids = (objects.Get<ArrayToken>(dictionary, NameToken.Kids)?.Data ?? [])
            .OfType<IndirectReferenceToken>()
            .Where(x => objects.Resolve<DictionaryToken>(x) is not null)
            .ToList();
        var childFields = kids.Where(x => objects.Resolve<DictionaryToken>(x)!.ContainsKey(NameToken.T)).ToList();
        if (childFields.Count > 0)
        {
            foreach (var child in childFields)
            {
                Walk(found, child.Data, partialNames, own, widgetPages, visited, depth + 1);
            }

            return;
        }

        if (partialNames.Count == 0)
        {
            return;
        }

        // Kids without a name are widgets; a field without kids is its own widget.
        var widgets = kids.Count > 0
            ? kids.Select(x => Widget(x.Data, widgetPages)).ToList()
            : [Widget(reference, widgetPages)];

        found.Add(new FormField(partialNames, reference, own.FieldType, own.Flags, own.DefaultAppearance, own.Alignment, own.MaxLength, own.Options, own.Value, widgets));
    }

    private FieldWidget Widget(IndirectReference reference, Dictionary<IndirectReference, int> widgetPages)
    {
        if (widgetPages.TryGetValue(reference, out var pageNumber))
        {
            return new FieldWidget(reference, pageNumber);
        }

        // Not in any page's /Annots: the page it names, if any.
        if (objects.Resolve<DictionaryToken>(new IndirectReferenceToken(reference)) is { } widget
            && widget.TryGet(NameToken.P, out var page) && page is IndirectReferenceToken pageReference)
        {
            for (var i = 1; i <= pages.Count; i++)
            {
                if (pages.GetPage(i).Reference.Equals(pageReference.Data))
                {
                    return new FieldWidget(reference, i);
                }
            }
        }

        return new FieldWidget(reference, null);
    }

    private Dictionary<IndirectReference, int> FindWidgetPages()
    {
        var result = new Dictionary<IndirectReference, int>();
        for (var i = 1; i <= pages.Count; i++)
        {
            foreach (var annotation in objects.Get<ArrayToken>(pages.GetPage(i).Dictionary, NameToken.Annots)?.Data ?? [])
            {
                if (annotation is IndirectReferenceToken reference && !result.ContainsKey(reference.Data))
                {
                    result[reference.Data] = i;
                }
            }
        }

        return result;
    }
}
