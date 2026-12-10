using System.Globalization;
using System.Text;
using PlasticPdf.Internal;
using PlasticPdf.Stamping;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace PlasticPdf.Forms;

/// <summary>Fills form fields and flattens the form, as part of the incremental update.</summary>
internal sealed class FormEditor
{
    private const int HiddenFlag = 1 << 1;
    private const int NoViewFlag = 1 << 5;

    private static readonly NameToken OptionsKey = NameToken.Create("Opt");
    private static readonly NameToken SelectedIndicesKey = NameToken.Create("I");
    private static readonly NameToken AppearanceStateKey = NameToken.Create("AS");
    private static readonly NameToken MaxLengthKey = NameToken.Create("MaxLen");
    private static readonly NameToken XfaKey = NameToken.Create("XFA");
    private static readonly NameToken NeedAppearancesKey = NameToken.Create("NeedAppearances");
    private static readonly NameToken ResourcesKey = NameToken.Create("DR");
    private static readonly NameToken Off = NameToken.Create("Off");

    private readonly ObjectAccess objects;
    private readonly PageEditor pages;
    private readonly FormFields fields;
    private readonly FieldAppearance appearance;
    private readonly Action<string> requirePdfAConformance;

    /// <param name="objects">The objects of the update.</param>
    /// <param name="pages">The pages of the document.</param>
    /// <param name="renderer">Provides the standard fonts.</param>
    /// <param name="requirePdfAConformance">Refuses text appearances for PDF/A documents, see <see cref="PdfEditor.AllowPdfAViolations"/>.</param>
    public FormEditor(ObjectAccess objects, PageEditor pages, StampRenderer renderer, Action<string> requirePdfAConformance)
    {
        this.objects = objects;
        this.pages = pages;
        this.requirePdfAConformance = requirePdfAConformance;
        fields = new FormFields(objects, pages);
        appearance = new FieldAppearance(objects, renderer);
    }

    public void SetValue(string name, string value)
    {
        if (value is null)
        {
            throw new ArgumentNullException(nameof(value));
        }

        var field = fields.Get(name);
        if (field.FieldType is "Tx" or "Ch")
        {
            requirePdfAConformance($"The value of the form field '{name}'");
        }

        switch (field.FieldType)
        {
            case "Tx":
                SetText(field, value);
                break;
            case "Ch":
                SetChoice(field, value);
                break;
            case "Btn" when field.IsRadio:
                SetRadio(field, value);
                break;
            case "Btn" when field.IsCheckBox:
                SetCheckBoxState(field, value == Off.Data ? null : value);
                break;
            default:
                throw new NotSupportedException($"The field '{name}' is a {Describe(field)}, whose value cannot be set.");
        }

        RemoveXfa();
    }

    public void SetCheckBox(string name, bool isChecked)
    {
        var field = fields.Get(name);
        if (!field.IsCheckBox)
        {
            throw new ArgumentException($"The field '{name}' is a {Describe(field)}, not a check box.", nameof(name));
        }

        SetCheckBoxState(field, isChecked ? string.Empty : null);
        RemoveXfa();
    }

    /// <summary>
    /// Draws the appearance of every visible widget into its page and removes the widgets and the form.
    /// </summary>
    public void Flatten()
    {
        var (form, _) = fields.ReadForm();
        if (form is null)
        {
            return;
        }

        // Fields without appearance, or all of them when the form asks viewers to create appearances, get one from their value.
        var regenerateAll = objects.Get<BooleanToken>(form, NeedAppearancesKey)?.Data == true;
        foreach (var field in fields.All.Where(x => x.FieldType is "Tx" or "Ch"))
        {
            if (regenerateAll || field.Widgets.Any(x => NormalAppearance(Widget(x)) is null))
            {
                requirePdfAConformance($"The appearance of the form field '{field.Name}', which has none yet,");
                RefreshAppearance(field);
            }
        }

        for (var pageNumber = 1; pageNumber <= pages.Count; pageNumber++)
        {
            FlattenPage(pages.GetPage(pageNumber));
        }

        var root = objects.Document.Structure.Trailer.Root;
        if (objects.Get(root) is DictionaryToken catalog)
        {
            objects.Replace(root, catalog.Without(NameToken.AcroForm));
        }
    }

    private void FlattenPage(EditablePage page)
    {
        var annotations = objects.Get<ArrayToken>(page.Dictionary, NameToken.Annots)?.Data ?? [];
        var kept = new List<IToken>();
        var content = new StringBuilder();
        foreach (var annotation in annotations)
        {
            if (objects.Resolve<DictionaryToken>(annotation) is not { } widget
                || objects.Get<NameToken>(widget, NameToken.Subtype)?.Data != NameToken.Widget.Data)
            {
                kept.Add(annotation);
                continue;
            }

            var flags = objects.Get<NumericToken>(widget, NameToken.F)?.Int ?? 0;
            if ((flags & (HiddenFlag | NoViewFlag)) != 0 || NormalAppearance(widget) is not IndirectReferenceToken stream)
            {
                continue;
            }

            if (PlaceAppearance(widget, stream) is { } placement)
            {
                var name = page.AddResource("XObject", "PlasticFm", stream);
                content.Append(string.Format(
                    CultureInfo.InvariantCulture,
                    "q {0:0.#####} {1:0.#####} {2:0.#####} {3:0.#####} {4:0.#####} {5:0.#####} cm /{6} Do Q\n",
                    placement.A,
                    placement.B,
                    placement.C,
                    placement.D,
                    placement.E,
                    placement.F,
                    name.Data));
            }
        }

        if (kept.Count == annotations.Count)
        {
            return;
        }

        var dictionary = page.Dictionary;
        page.Update(kept.Count == 0 ? dictionary.Without(NameToken.Annots) : dictionary.With(NameToken.Annots, new ArrayToken(kept)));
        if (content.Length > 0)
        {
            page.AddContent(Encoding.ASCII.GetBytes(content.ToString()), behindExistingContent: false);
        }
    }

    /// <summary>
    /// The matrix that puts the appearance into the widget's rectangle (ISO 32000-2, 12.5.5): its bounding box,
    /// transformed by its own matrix, is scaled and moved onto the rectangle. Makes sure the stream is a form XObject.
    /// </summary>
    private TransformationMatrix? PlaceAppearance(DictionaryToken widget, IndirectReferenceToken reference)
    {
        if (objects.Resolve<StreamToken>(reference) is not { } stream)
        {
            return null;
        }

        var dictionary = stream.StreamDictionary;
        if (objects.Get<NameToken>(dictionary, NameToken.Subtype)?.Data != NameToken.Form.Data)
        {
            dictionary = dictionary.With(NameToken.Type, NameToken.Xobject).With(NameToken.Subtype, NameToken.Form);
            objects.Replace(reference.Data, new StreamToken(dictionary, stream.Data));
        }

        var box = Numbers(objects.Get<ArrayToken>(dictionary, NameToken.Bbox));
        var rectangle = Numbers(objects.Get<ArrayToken>(widget, NameToken.Rect));
        if (box.Length != 4 || rectangle.Length != 4)
        {
            return null;
        }

        var matrix = Numbers(objects.Get<ArrayToken>(dictionary, NameToken.Matrix)) is { Length: 6 } m
            ? TransformationMatrix.FromValues(m[0], m[1], m[2], m[3], m[4], m[5])
            : TransformationMatrix.Identity;

        var corners = new[]
        {
            matrix.Transform(new PdfPoint(box[0], box[1])),
            matrix.Transform(new PdfPoint(box[2], box[1])),
            matrix.Transform(new PdfPoint(box[0], box[3])),
            matrix.Transform(new PdfPoint(box[2], box[3])),
        };
        var (left, bottom) = (corners.Min(x => x.X), corners.Min(x => x.Y));
        var (width, height) = (corners.Max(x => x.X) - left, corners.Max(x => x.Y) - bottom);
        var (targetLeft, targetBottom) = (Math.Min(rectangle[0], rectangle[2]), Math.Min(rectangle[1], rectangle[3]));
        var (targetWidth, targetHeight) = (Math.Abs(rectangle[2] - rectangle[0]), Math.Abs(rectangle[3] - rectangle[1]));
        if (width <= 0 || height <= 0 || targetWidth <= 0 || targetHeight <= 0)
        {
            return null;
        }

        return TransformationMatrix.GetTranslationMatrix(-left, -bottom)
            .Multiply(TransformationMatrix.GetScaleMatrix(targetWidth / width, targetHeight / height))
            .Multiply(TransformationMatrix.GetTranslationMatrix(targetLeft, targetBottom));
    }

    private void SetText(FormField field, string value)
    {
        Replace(field.Reference, Field(field).With(NameToken.V, new StringToken(value)));
        RefreshAppearance(field);
    }

    private void SetChoice(FormField field, string value)
    {
        var options = ReadOptions(field);
        var index = options.FindIndex(x => x.Export == value || x.Display == value);
        var isCombo = (field.Flags & FieldFlags.Combo) != 0;
        if (index < 0 && !(isCombo && (field.Flags & FieldFlags.Edit) != 0))
        {
            throw new ArgumentException(
                $"'{value}' is not an option of the field '{field.Name}'. Options: {string.Join(", ", options.Select(x => x.Export))}.",
                nameof(value));
        }

        var dictionary = Field(field).With(NameToken.V, new StringToken(index >= 0 ? options[index].Export : value));
        dictionary = index >= 0
            ? dictionary.With(SelectedIndicesKey, new ArrayToken([new NumericToken(index)]))
            : dictionary.Without(SelectedIndicesKey);
        Replace(field.Reference, dictionary);
        RefreshAppearance(field);
    }

    /// <summary>Creates the appearances of a text or choice field from its current value.</summary>
    private void RefreshAppearance(FormField field)
    {
        var (form, _) = fields.ReadForm();
        var resources = form is null ? null : objects.Get<DictionaryToken>(form, ResourcesKey);
        var dictionary = Field(field);
        var value = ReadText(objects.Resolve(dictionary.TryGet(NameToken.V, out var v) ? v : null));

        foreach (var widget in field.Widgets)
        {
            var widgetDictionary = Widget(widget);
            IndirectReferenceToken stream;
            if (field.FieldType == "Ch" && (field.Flags & FieldFlags.Combo) == 0)
            {
                var options = ReadOptions(field);
                var selected = new HashSet<int>(
                    (objects.Get<ArrayToken>(dictionary, SelectedIndicesKey)?.Data ?? [])
                        .Select(x => objects.Resolve<NumericToken>(x)?.Int ?? -1));
                if (selected.Count == 0)
                {
                    var index = options.FindIndex(x => x.Export == value);
                    if (index >= 0)
                    {
                        selected.Add(index);
                    }
                }

                stream = appearance.CreateList(field, widgetDictionary, resources, options.Select(x => x.Display).ToList(), selected);
            }
            else
            {
                var shown = field.FieldType == "Ch"
                    ? ReadOptions(field).FirstOrDefault(x => x.Export == value)?.Display ?? value
                    : value;
                var maxLength = objects.Get<NumericToken>(dictionary, MaxLengthKey)?.Int ?? 0;
                stream = appearance.CreateText(field, widgetDictionary, resources, shown, maxLength);
            }

            Replace(widget.Reference, Widget(widget).With(NameToken.Ap, new DictionaryToken(new Dictionary<NameToken, IToken> { [NameToken.N] = stream })));
        }
    }

    private void SetRadio(FormField field, string value)
    {
        var states = field.Widgets.SelectMany(x => OnStates(Widget(x))).Distinct().ToList();
        if (!states.Contains(value))
        {
            throw new ArgumentException($"'{value}' is not a button of the field '{field.Name}'. Buttons: {string.Join(", ", states)}.", nameof(value));
        }

        var state = NameToken.Create(value);
        Replace(field.Reference, Field(field).With(NameToken.V, state));
        foreach (var widget in field.Widgets)
        {
            var dictionary = Widget(widget);
            Replace(widget.Reference, dictionary.With(AppearanceStateKey, OnStates(dictionary).Contains(value) ? state : Off));
        }
    }

    /// <summary>Checks (with the given state, or the widget's own "on" state when empty) or clears a check box.</summary>
    private void SetCheckBoxState(FormField field, string? onState)
    {
        NameToken? value = null;
        foreach (var widget in field.Widgets)
        {
            var dictionary = Widget(widget);
            var states = OnStates(dictionary);
            if (states.Count == 0)
            {
                var (on, off) = appearance.CreateCheckBox(dictionary);
                dictionary = dictionary.With(NameToken.Ap, new DictionaryToken(new Dictionary<NameToken, IToken>
                {
                    [NameToken.N] = new DictionaryToken(new Dictionary<NameToken, IToken> { [NameToken.Create("Yes")] = on, [Off] = off }),
                }));
                states = ["Yes"];
            }

            if (onState is { Length: > 0 } && !states.Contains(onState))
            {
                throw new ArgumentException($"'{onState}' is not a state of the check box '{field.Name}'. States: {string.Join(", ", states)}, Off.", nameof(onState));
            }

            var state = onState is null ? Off : NameToken.Create(onState.Length > 0 ? onState : states[0]);
            value ??= state;
            Replace(widget.Reference, dictionary.With(AppearanceStateKey, state));
        }

        Replace(field.Reference, Field(field).With(NameToken.V, value ?? Off));
    }

    /// <summary>
    /// Removes the XFA form of a hybrid form: viewers that understand XFA would otherwise show its old data instead
    /// of the values that were set.
    /// </summary>
    private void RemoveXfa()
    {
        var (form, reference) = fields.ReadForm();
        if (form is null || !form.ContainsKey(XfaKey))
        {
            return;
        }

        var updated = form.Without(XfaKey);
        if (reference is { } formReference)
        {
            objects.Replace(formReference, updated);
            return;
        }

        var root = objects.Document.Structure.Trailer.Root;
        if (objects.Get(root) is DictionaryToken catalog)
        {
            objects.Replace(root, catalog.With(NameToken.AcroForm, updated));
        }
    }

    private sealed record ChoiceOption(string Export, string Display);

    private List<ChoiceOption> ReadOptions(FormField field)
    {
        var options = new List<ChoiceOption>();
        foreach (var option in objects.Get<ArrayToken>(Field(field), OptionsKey)?.Data ?? [])
        {
            switch (objects.Resolve(option))
            {
                case ArrayToken { Length: >= 2 } pair:
                    options.Add(new ChoiceOption(ReadText(objects.Resolve(pair.Data[0])), ReadText(objects.Resolve(pair.Data[1]))));
                    break;
                case { } single:
                    var text = ReadText(single);
                    options.Add(new ChoiceOption(text, text));
                    break;
            }
        }

        return options;
    }

    private static string ReadText(IToken? token) => token switch
    {
        StringToken text => text.Data,
        HexToken hex => hex.Data,
        NameToken name => name.Data,
        ArrayToken array => array.Data.Select(ReadText).FirstOrDefault() ?? string.Empty,
        _ => string.Empty,
    };

    private List<string> OnStates(DictionaryToken widget) =>
        objects.Get<DictionaryToken>(widget, NameToken.Ap) is { } appearances
        && objects.Get<DictionaryToken>(appearances, NameToken.N) is { } normal
            ? normal.Data.Keys.Where(x => x != Off.Data).ToList()
            : [];

    private IToken? NormalAppearance(DictionaryToken widget)
    {
        if (objects.Get<DictionaryToken>(widget, NameToken.Ap) is not { } appearances || !appearances.TryGet(NameToken.N, out var normal))
        {
            return null;
        }

        if (objects.Resolve(normal) is DictionaryToken states)
        {
            var state = objects.Get<NameToken>(widget, AppearanceStateKey) ?? Off;
            return states.TryGet(state, out var selected) ? selected : null;
        }

        return normal;
    }

    private DictionaryToken Field(FormField field) => Dictionary(field.Reference);

    private DictionaryToken Widget(FieldWidget widget) => Dictionary(widget.Reference);

    private DictionaryToken Dictionary(IndirectReference reference) =>
        objects.Get(reference) as DictionaryToken ?? throw new InvalidOperationException($"The form object {reference} is not a dictionary.");

    private void Replace(IndirectReference reference, DictionaryToken dictionary) => objects.Replace(reference, dictionary);

    private double[] Numbers(ArrayToken? array) =>
        (array?.Data ?? []).Select(x => objects.Resolve<NumericToken>(x)?.Double ?? 0).ToArray();

    private static string Describe(FormField field) => field switch
    {
        { FieldType: "Sig" } => "signature field",
        { IsPushButton: true } => "push button",
        _ => $"field of type {field.FieldType ?? "unknown"}",
    };
}
