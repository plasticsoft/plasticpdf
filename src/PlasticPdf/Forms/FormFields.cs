using PlasticPdf.Internal;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace PlasticPdf.Forms;

/// <summary>A widget of a field: the annotation that shows it on a page.</summary>
internal sealed record FieldWidget(IndirectReference Reference, int? PageNumber);

/// <summary>A terminal field of the form, with what it inherits from its ancestors.</summary>
/// <param name="Name">The fully qualified name, with the partial names joined by dots.</param>
/// <param name="Reference">The field dictionary.</param>
/// <param name="FieldType"><c>Tx</c>, <c>Btn</c>, <c>Ch</c> or <c>Sig</c>.</param>
/// <param name="Flags">The field flags.</param>
/// <param name="DefaultAppearance">The default appearance string, from the field or the form.</param>
/// <param name="Alignment">The alignment of text: 0 left, 1 centered, 2 right.</param>
/// <param name="Widgets">The annotations that show the field.</param>
internal sealed record FormField(
    string Name,
    IndirectReference Reference,
    string? FieldType,
    int Flags,
    string? DefaultAppearance,
    int Alignment,
    IReadOnlyList<FieldWidget> Widgets)
{
    public bool IsCheckBox => FieldType == "Btn" && (Flags & (FieldFlags.Radio | FieldFlags.PushButton)) == 0;

    public bool IsRadio => FieldType == "Btn" && (Flags & FieldFlags.Radio) != 0;

    public bool IsPushButton => FieldType == "Btn" && (Flags & FieldFlags.PushButton) != 0;
}

/// <summary>Field flags (ISO 32000-2, 12.7.4).</summary>
internal static class FieldFlags
{
    public const int ReadOnly = 1 << 0;
    public const int Multiline = 1 << 12;
    public const int Password = 1 << 13;
    public const int Radio = 1 << 15;
    public const int PushButton = 1 << 16;
    public const int Combo = 1 << 17;
    public const int Edit = 1 << 18;
    public const int MultiSelect = 1 << 21;
    public const int Comb = 1 << 24;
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

    private readonly ObjectAccess objects;
    private readonly PageEditor pages;
    private Dictionary<string, FormField>? fields;

    public FormFields(ObjectAccess objects, PageEditor pages)
    {
        this.objects = objects;
        this.pages = pages;
    }

    /// <summary>The form dictionary as it is now, and its reference if it is an indirect object.</summary>
    public (DictionaryToken? Form, IndirectReference? Reference) ReadForm()
    {
        var catalog = objects.Get(objects.Document.Structure.Trailer.Root) as DictionaryToken;
        if (catalog is null || !catalog.TryGet(NameToken.AcroForm, out var value))
        {
            return (null, null);
        }

        return (objects.Resolve<DictionaryToken>(value), value is IndirectReferenceToken reference ? reference.Data : null);
    }

    public IReadOnlyCollection<FormField> All => Load().Values;

    public FormField Get(string name)
    {
        if (name is null)
        {
            throw new ArgumentNullException(nameof(name));
        }

        if (Load().TryGetValue(name, out var field))
        {
            return field;
        }

        var known = Load().Keys.OrderBy(x => x, StringComparer.Ordinal).Take(20).ToList();
        throw new ArgumentException(
            known.Count == 0
                ? "The document has no form fields."
                : $"The document has no field named '{name}'. Fields: {string.Join(", ", known)}{(Load().Count > known.Count ? ", …" : string.Empty)}.",
            nameof(name));
    }

    private Dictionary<string, FormField> Load()
    {
        if (fields is not null)
        {
            return fields;
        }

        fields = new Dictionary<string, FormField>(StringComparer.Ordinal);
        var (form, _) = ReadForm();
        if (form is null)
        {
            return fields;
        }

        var widgetPages = FindWidgetPages();
        var formAppearance = objects.Get<StringToken>(form, DefaultAppearanceKey)?.Data;
        var visited = new HashSet<IndirectReference>();
        foreach (var root in objects.Get<ArrayToken>(form, NameToken.Fields)?.Data ?? [])
        {
            if (root is IndirectReferenceToken reference)
            {
                Walk(reference.Data, null, new Inherited(null, 0, formAppearance, 0), widgetPages, visited);
            }
        }

        return fields;
    }

    private sealed record Inherited(string? FieldType, int Flags, string? DefaultAppearance, int Alignment);

    private void Walk(IndirectReference reference, string? parentName, Inherited inherited, Dictionary<IndirectReference, int> widgetPages, HashSet<IndirectReference> visited)
    {
        if (!visited.Add(reference) || objects.Resolve<DictionaryToken>(new IndirectReferenceToken(reference)) is not { } dictionary)
        {
            return;
        }

        var partial = objects.Get<StringToken>(dictionary, NameToken.T)?.Data;
        var name = partial is null ? parentName : parentName is null ? partial : parentName + "." + partial;
        var own = new Inherited(
            objects.Get<NameToken>(dictionary, FieldTypeKey)?.Data ?? inherited.FieldType,
            objects.Get<NumericToken>(dictionary, FlagsKey)?.Int ?? inherited.Flags,
            objects.Get<StringToken>(dictionary, DefaultAppearanceKey)?.Data ?? inherited.DefaultAppearance,
            objects.Get<NumericToken>(dictionary, AlignmentKey)?.Int ?? inherited.Alignment);

        var kids = (objects.Get<ArrayToken>(dictionary, NameToken.Kids)?.Data ?? []).OfType<IndirectReferenceToken>().ToList();
        var childFields = kids.Where(x => objects.Resolve<DictionaryToken>(x) is { } kid && kid.ContainsKey(NameToken.T)).ToList();
        if (childFields.Count > 0)
        {
            foreach (var child in childFields)
            {
                Walk(child.Data, name, own, widgetPages, visited);
            }

            return;
        }

        if (name is null)
        {
            return;
        }

        // Kids without a name are widgets; a field without kids is its own widget.
        var widgets = kids.Count > 0
            ? kids.Select(x => Widget(x.Data, widgetPages)).ToList()
            : [Widget(reference, widgetPages)];

        fields![name] = new FormField(name, reference, own.FieldType, own.Flags, own.DefaultAppearance, own.Alignment, widgets);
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
