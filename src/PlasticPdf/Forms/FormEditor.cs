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

    private static readonly NameToken SelectedIndicesKey = NameToken.Create("I");
    private static readonly NameToken AppearanceStateKey = NameToken.Create("AS");
    private static readonly NameToken BarcodeKey = NameToken.Create("PMD");
    private static readonly NameToken XfaKey = NameToken.Create("XFA");
    private static readonly NameToken NeedAppearancesKey = NameToken.Create("NeedAppearances");
    private static readonly NameToken ResourcesKey = NameToken.Create("DR");
    private static readonly NameToken Off = NameToken.Create("Off");

    private readonly ObjectAccess objects;
    private readonly PageEditor pages;
    private readonly FieldAppearance appearance;
    private readonly Action<string> requirePdfAConformance;

    /// <summary>The fields that this edit has drawn.</summary>
    private readonly HashSet<IndirectReference> drawnFields = [];

    private FormFields fields;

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

    /// <summary>Reads the fields again, as this edit has added or signed one.</summary>
    public void Reload() => fields = new FormFields(objects, pages);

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
                SetCheckBoxState(field, value);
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

        SetCheckBoxState(field, isChecked ? CheckedState(field) : Off.Data);
        RemoveXfa();
    }

    /// <summary>
    /// Draws the appearance of every visible widget into its page and removes the widgets and the form.
    /// </summary>
    public void Flatten()
    {
        if (fields.ReadForm() is not { } form)
        {
            return;
        }

        var fieldsToDraw = FindFieldsToDraw(form);
        if (fieldsToDraw.FirstOrDefault(x => x.FieldType is "Tx" or "Ch") is { } textField)
        {
            requirePdfAConformance($"The appearance of the form field '{textField.Name}', which is missing or outdated,");
        }

        fieldsToDraw.ForEach(Draw);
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

    /// <summary>
    /// Draws the fields of a form that leaves this to viewers (<c>/NeedAppearances</c>) and takes the request back, after this edit
    /// has signed the document. With the request, viewers draw all fields anew, but cannot do that for a signature: some leave
    /// its area blank, and Acrobat shows the document as if it were not signed.
    /// </summary>
    /// <remarks>
    /// Signing must not change what the document shows. So the form stays as it is if viewers may show more or something else than
    /// PlasticPdf can draw, also in fields that this edit has set. It also does if the document has an earlier signature, as
    /// validators may report the change.
    /// </remarks>
    public void DrawRequestedAppearances()
    {
        if (fields.ReadForm() is not { } form
            || !RequestsAppearances(form)
            || AllFields.Count(x => x is { FieldType: "Sig", Value: not null }) > 1
            || AllFields.Any(IsFormatted)
            || HasOtherWidgets())
        {
            return;
        }

        var fieldsToDraw = FindFieldsToDraw(form);
        if (fieldsToDraw.Concat(AllFields.Where(x => drawnFields.Contains(x.Reference))).All(CanDraw))
        {
            fieldsToDraw.ForEach(Draw);
            DrawInvisibleButtons();
            fields.ReplaceForm(fields.ReadForm()!.Without(NeedAppearancesKey));
        }
    }

    /// <summary>
    /// Gives check boxes and radio buttons that show nothing while they are off an empty appearance for that. Some viewers mark
    /// those without one with a grey box, unless they draw all fields themselves.
    /// </summary>
    private void DrawInvisibleButtons()
    {
        foreach (var widget in AllFields.Where(x => x.IsCheckBox || x.IsRadio).SelectMany(x => x.Widgets))
        {
            var dictionary = Widget(widget);
            if (IsShown(dictionary) && ShownAppearance(dictionary) is null)
            {
                var appearances = objects.Get<DictionaryToken>(dictionary, NameToken.Ap) ?? DictionaryToken.Empty;
                var states = objects.Get<DictionaryToken>(appearances, NameToken.N) ?? DictionaryToken.Empty;
                appearances = appearances.With(NameToken.N, states.With(Off, appearance.CreateEmptyBox(dictionary)));
                Replace(widget.Reference, dictionary.With(NameToken.Ap, appearances).With(AppearanceStateKey, Off));
            }
        }
    }

    /// <summary>The fields that viewers draw, also those that the form does not list.</summary>
    private IEnumerable<FormField> AllFields => fields.All.Concat(fields.Unlisted);

    /// <summary>
    /// Whether a page shows a widget that belongs to none of the fields: it has no name, for example, or is no object of its own.
    /// Viewers may draw it all the same.
    /// </summary>
    private bool HasOtherWidgets()
    {
        var known = new HashSet<IndirectReference>(AllFields.SelectMany(x => x.Widgets).Select(x => x.Reference));
        return Enumerable.Range(1, pages.Count)
            .SelectMany(x => objects.Get<ArrayToken>(pages.GetPage(x).Dictionary, NameToken.Annots)?.Data ?? [])
            .Where(x => x is not IndirectReferenceToken reference || !known.Contains(reference.Data))
            .Select(objects.Resolve<DictionaryToken>)
            .Any(x => x is not null && objects.Get<NameToken>(x, NameToken.Subtype)?.Data == NameToken.Widget.Data && IsShown(x));
    }

    private bool RequestsAppearances(DictionaryToken form) => objects.Get<BooleanToken>(form, NeedAppearancesKey)?.Data == true;

    /// <summary>
    /// The fields that have no appearance and, if the form asks viewers to draw its fields, those whose appearance shows something
    /// else than viewers do. Hidden ones do not matter, nor do those that this edit has already drawn.
    /// </summary>
    private List<FormField> FindFieldsToDraw(DictionaryToken form)
    {
        var requested = RequestsAppearances(form);
        var others = AllFields.Where(x => !drawnFields.Contains(x.Reference)).ToList();
        var contents = requested ? ReadAppearances(others) : null;
        return others.Where(field => ShownWidgets(field).Any(widget => field.FieldType switch
        {
            "Tx" or "Ch" => ShownAppearance(widget) is null || (contents is not null && !IsUpToDate(field, widget, contents)),
            "Btn" when requested => ShownAppearance(widget) is null && IsDrawnByViewers(field, widget),
            "Btn" => ShownAppearance(widget) is null && !OnStates(widget).Any(x => ShownAppearance(widget, NameToken.Create(x)) is not null),
            _ => false,
        })).ToList();
    }

    /// <summary>What the appearances of fields show. Those of lists are left out, as they do not tell which options are selected.</summary>
    private IReadOnlyDictionary<IndirectReference, AppearanceContent> ReadAppearances(IEnumerable<FormField> textFields) => AppearanceReader.Read(
        objects,
        textFields
            .Where(x => x.FieldType is "Tx" or "Ch" && !IsList(x))
            .SelectMany(ShownWidgets)
            .Where(x => ShownAppearance(x) is not null)
            .Select(x => NormalAppearance(x, State(x)))
            .OfType<IndirectReferenceToken>()
            .ToList());

    /// <summary>
    /// Whether the appearance of a text field or combo box shows the value about as viewers do. It then stays, as it may have a
    /// better font than PlasticPdf.
    /// </summary>
    private bool IsUpToDate(FormField field, DictionaryToken widget, IReadOnlyDictionary<IndirectReference, AppearanceContent> contents) =>
        NormalAppearance(widget, State(widget)) is IndirectReferenceToken reference
        && contents.TryGetValue(reference.Data, out var content)
        && content.Shows(ReadLines(field))
        && LayOut(field, widget).Resembles(content);

    /// <summary>
    /// Whether a viewer that draws a button itself shows something: a check box or radio button that is off may have neither
    /// background nor border.
    /// </summary>
    private bool IsDrawnByViewers(FormField field, DictionaryToken widget) =>
        !State(field, widget).Equals(Off)
        || appearance.HasFrame(widget)
        || (field.IsPushButton && objects.Get<DictionaryToken>(widget, NameToken.Mk)?.ContainsKey(NameToken.Ca) == true);

    /// <summary>Whether this edit shows the field, or would show it, as viewers do, with all of its text.</summary>
    private bool CanDraw(FormField field)
    {
        if (!field.Widgets.All(x => objects.CanReplace(x.Reference)))
        {
            return false;
        }

        if (field.IsCheckBox)
        {
            return ShownWidgets(field)
                .Where(x => ShownAppearance(x) is null || drawnFields.Contains(field.Reference))
                .All(x => appearance.HasSolidBorder(x) && (State(field, x).Equals(Off) || (appearance.HasCheckMark(x) && HasState(field, x))));
        }

        return field.FieldType != "Btn"
            && ReadLines(field).All(StandardFontText.CanEncode)
            && ShownWidgets(field).All(x => appearance.HasSolidBorder(x) && LayOut(field, x).IsFaithful);
    }

    /// <summary>Whether the state of a check box is one that its appearance has. If not, some viewers show the box as empty.</summary>
    private bool HasState(FormField field, DictionaryToken widget) =>
        OnStates(widget) is var states && (states.Count == 0 || states.Contains(State(field, widget).Data));

    /// <summary>
    /// Whether viewers show something else than the text of the value: rich text, a barcode, the symbols that a font has in place
    /// of letters, or what a script of the field makes of the value, for example an amount with its currency.
    /// </summary>
    private bool IsFormatted(FormField field) =>
        field.FieldType is "Tx" or "Ch"
        && ShownWidgets(field).ToList() is { Count: > 0 } widgets
        && ReadLines(field).Any(x => x.Length > 0)
        && ((field.Flags & FieldFlags.RichText) != 0
            || objects.Get<DictionaryToken>(Field(field), NameToken.Aa)?.ContainsKey(NameToken.F) == true
            || widgets.Any(x => x.ContainsKey(BarcodeKey) || !appearance.HasLetters(field, x, ReadResources())));

    /// <summary>The widgets of a field that viewers show.</summary>
    private IEnumerable<DictionaryToken> ShownWidgets(FormField field) => field.Widgets.Select(Widget).Where(IsShown);

    /// <summary>Whether viewers show a widget, if only in print.</summary>
    private bool IsShown(DictionaryToken widget) =>
        (ReadFlags(widget) & HiddenFlag) == 0 && objects.GetRectangle(widget, NameToken.Rect) is { Width: > 0, Height: > 0 };

    private int ReadFlags(DictionaryToken widget) => objects.Get<NumericToken>(widget, NameToken.F)?.Int ?? 0;

    /// <summary>Creates the appearances of a text or choice field or a check box from its current value.</summary>
    private void Draw(FormField field)
    {
        if (field.IsCheckBox)
        {
            DrawCheckBox(field);
        }
        else if (field.FieldType != "Btn")
        {
            RefreshAppearance(field);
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

            if ((ReadFlags(widget) & (HiddenFlag | NoViewFlag)) != 0 || NormalAppearance(widget, State(widget)) is not IndirectReferenceToken stream)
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
        foreach (var widget in field.Widgets)
        {
            var dictionary = Widget(widget);
            var stream = appearance.Create(LayOut(field, dictionary));
            Replace(widget.Reference, dictionary.With(NameToken.Ap, new DictionaryToken(new Dictionary<NameToken, IToken> { [NameToken.N] = stream })));
        }

        drawnFields.Add(field.Reference);
    }

    private FieldAppearance.Layout LayOut(FormField field, DictionaryToken widget)
    {
        if (!IsList(field))
        {
            return appearance.LayOutText(field, widget, ReadResources(), ReadLines(field));
        }

        var firstVisible = objects.Get<NumericToken>(Field(field), NameToken.Ti)?.Int ?? 0;
        return appearance.LayOutList(field, widget, ReadResources(), ReadLines(field), ReadSelectedOptions(field, ReadOptions(field)), firstVisible);
    }

    private DictionaryToken? ReadResources() => fields.ReadForm() is { } form ? objects.Get<DictionaryToken>(form, ResourcesKey) : null;

    private static bool IsList(FormField field) => field.FieldType == "Ch" && (field.Flags & FieldFlags.Combo) == 0;

    /// <summary>The value as it is now, from the field or an ancestor.</summary>
    private IToken? GetValue(FormField field) => objects.Get<IToken>(Field(field), NameToken.V) ?? field.Value;

    /// <summary>What a text or choice field shows: the options of a list, or the lines of its value.</summary>
    private IReadOnlyList<string> ReadLines(FormField field)
    {
        var options = field.FieldType == "Ch" ? ReadOptions(field) : [];
        if (IsList(field))
        {
            return options.Select(x => x.Display).ToList();
        }

        var selected = options.Count == 0 ? [] : ReadSelectedOptions(field, options);
        return FieldAppearance.GetLines(field, selected.Count == 0 ? ReadText(GetValue(field)) : options[selected.Min()].Display);
    }

    /// <summary>The indices of the options that the value of a choice field selects or, without a value, those that the field has.</summary>
    private HashSet<int> ReadSelectedOptions(FormField field, List<ChoiceOption> options)
    {
        var current = GetValue(field);
        var values = new HashSet<string>(current switch
        {
            null => [],
            ArrayToken several => several.Data.Select(x => ReadText(objects.Resolve(x))),
            _ => [ReadText(current)],
        });

        // The indices of the field tell apart options with the same export value. If they do not fit the value, that counts.
        var selected = new HashSet<int>(
            (objects.Get<ArrayToken>(Field(field), SelectedIndicesKey)?.Data ?? [])
                .Select(x => objects.Resolve<NumericToken>(x)?.Int ?? -1)
                .Where(x => x >= 0 && x < options.Count && (current is null || values.Contains(options[x].Export))));
        values.ExceptWith(selected.Select(x => options[x].Export));
        for (var i = 0; i < options.Count; i++)
        {
            if (values.Remove(options[i].Export))
            {
                selected.Add(i);
            }
        }

        return selected;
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

    /// <summary>The state in which all boxes of a check box are checked. Without one, they are a choice, of which viewers check one.</summary>
    private string CheckedState(FormField field)
    {
        var states = field.Widgets.Select(x => OnStates(Widget(x))).Where(x => x.Count > 0).ToList();
        return states.Count == 0
            ? NameToken.Yes.Data
            : states[0].FirstOrDefault(x => states.All(y => y.Contains(x)))
                ?? throw new ArgumentException(
                    $"The check box '{field.Name}' is a choice of several boxes. Check one of them with {nameof(PdfEditor)}.{nameof(PdfEditor.SetFieldValue)}: " +
                    $"{string.Join(", ", states.SelectMany(x => x).Distinct())}.");
    }

    /// <summary>Checks the boxes of a check box that have the given state and clears the others, or all of them if it is <c>Off</c>.</summary>
    private void SetCheckBoxState(FormField field, string value)
    {
        var states = field.Widgets.SelectMany(x => OnStates(Widget(x))).Distinct().DefaultIfEmpty(NameToken.Yes.Data).ToList();
        if (value != Off.Data && !states.Contains(value))
        {
            throw new ArgumentException($"'{value}' is not a state of the check box '{field.Name}'. States: {string.Join(", ", states)}, Off.", nameof(value));
        }

        foreach (var widget in field.Widgets)
        {
            var dictionary = Widget(widget);
            var own = OnStates(dictionary);
            if (own.Count == 0)
            {
                // An appearance without states would look the same whether the box is checked or not.
                own = [value == Off.Data ? states[0] : value];
                dictionary = dictionary.Without(NameToken.Ap);
            }

            var on = NameToken.Create(own.Contains(value) ? value : own[0]);
            if (ShownAppearance(dictionary, on) is null)
            {
                dictionary = WithCheckBoxAppearance(field, dictionary, on);
                drawnFields.Add(field.Reference);
            }

            Replace(widget.Reference, dictionary.With(AppearanceStateKey, on.Data == value ? on : Off));
        }

        Replace(field.Reference, Field(field).With(NameToken.V, NameToken.Create(value)));
    }

    /// <summary>Draws the widgets of a check box that have no appearance yet, in the state that the box has.</summary>
    private void DrawCheckBox(FormField field)
    {
        foreach (var widget in field.Widgets)
        {
            var dictionary = Widget(widget);
            if (ShownAppearance(dictionary) is not null)
            {
                continue;
            }

            var state = State(field, dictionary);
            var onState = state.Equals(Off) ? NameToken.Create(OnStates(dictionary).FirstOrDefault() ?? NameToken.Yes.Data) : state;
            Replace(widget.Reference, WithCheckBoxAppearance(field, dictionary, onState).With(AppearanceStateKey, state));
        }
    }

    /// <summary>Draws a check box in both states, except for those that already have an appearance.</summary>
    private DictionaryToken WithCheckBoxAppearance(FormField field, DictionaryToken widget, NameToken onState) =>
        widget.With(NameToken.Ap, new DictionaryToken(new Dictionary<NameToken, IToken>
        {
            [NameToken.N] = new DictionaryToken(new Dictionary<NameToken, IToken>
            {
                [onState] = ShownAppearance(widget, onState) is null ? appearance.CreateCheckedBox(field, widget) : NormalAppearance(widget, onState)!,
                [Off] = ShownAppearance(widget, Off) is null ? appearance.CreateEmptyBox(widget) : NormalAppearance(widget, Off)!,
            }),
        }));

    /// <summary>
    /// Removes the XFA form of a hybrid form: viewers that understand XFA would otherwise show its old data instead
    /// of the values that were set.
    /// </summary>
    private void RemoveXfa()
    {
        if (fields.ReadForm() is { } form && form.ContainsKey(XfaKey))
        {
            fields.ReplaceForm(form.Without(XfaKey));
        }
    }

    private sealed record ChoiceOption(string Export, string Display);

    private List<ChoiceOption> ReadOptions(FormField field)
    {
        var options = new List<ChoiceOption>();
        foreach (var option in field.Options?.Data ?? [])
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

    private string ReadText(IToken? token) => token switch
    {
        StringToken text => text.Data,
        HexToken hex => new StringToken(hex.Bytes.ToArray()).Data, // HexToken.Data does not know the encoding.
        StreamToken stream => new StringToken(objects.Decode(stream).ToArray()).Data,
        NameToken name => name.Data,
        ArrayToken array => array.Data.Select(ReadText).FirstOrDefault() ?? string.Empty,
        _ => string.Empty,
    };

    private List<string> OnStates(DictionaryToken widget) =>
        objects.Get<DictionaryToken>(widget, NameToken.Ap) is { } appearances
        && objects.Get<DictionaryToken>(appearances, NameToken.N) is { } normal
            ? normal.Data.Keys.Where(x => x != Off.Data).ToList()
            : [];

    /// <summary>
    /// The appearance that viewers show for a widget in a state, by default in its current one. <c>null</c> if there is none, or
    /// if it has no bounding box: some software writes such appearances and leaves the drawing to viewers.
    /// </summary>
    private StreamToken? ShownAppearance(DictionaryToken widget, NameToken? state = null) =>
        objects.Resolve<StreamToken>(NormalAppearance(widget, state ?? State(widget))) is { } stream
        && objects.GetRectangle(stream.StreamDictionary, NameToken.Bbox) is { Width: > 0, Height: > 0 }
            ? stream
            : null;

    private NameToken State(DictionaryToken widget) => objects.Get<NameToken>(widget, AppearanceStateKey) ?? Off;

    /// <summary>The state in which a viewer draws a button itself: if its widget names none, the value of the field.</summary>
    private NameToken State(FormField field, DictionaryToken widget) =>
        objects.Get<NameToken>(widget, AppearanceStateKey) ?? GetValue(field) as NameToken ?? Off;

    private IToken? NormalAppearance(DictionaryToken widget, NameToken state)
    {
        if (objects.Get<DictionaryToken>(widget, NameToken.Ap) is not { } appearances || !appearances.TryGet(NameToken.N, out var normal))
        {
            return null;
        }

        return objects.Resolve(normal) is not DictionaryToken states
            ? normal
            : states.TryGet(state, out var selected) ? selected : null;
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
