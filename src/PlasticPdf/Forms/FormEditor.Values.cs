using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace PlasticPdf.Forms;

/// <content>Sets, exports and imports the values of the fields.</content>
internal sealed partial class FormEditor
{
    private static readonly NameToken XfaKey = NameToken.Create("XFA");
    private static readonly NameToken RichTextKey = NameToken.Create("RV");

    /// <summary>What sets a field to its new value.</summary>
    private sealed record Change(FormField Field, Action Apply);

    /// <summary>A state in which a check box or a radio button is on, and its export value.</summary>
    private sealed record Button(string State, string ExportValue);

    public void SetValue(string name, string value)
    {
        if (value is null)
        {
            throw new ArgumentNullException(nameof(value));
        }

        var same = fields.Get(name);
        if (same.FirstOrDefault(x => !x.IsFillable) is { } other)
        {
            throw new NotSupportedException(DescribeRefusal(other));
        }

        var changes = new List<Change>();
        if (FindChanges(same, [value], isImport: false, changes) is { } reason)
        {
            throw new ArgumentException(reason, nameof(value));
        }

        Apply(changes);
    }

    public void SetCheckBox(string name, bool isChecked)
    {
        var same = fields.Get(name);
        if (same.FirstOrDefault(x => !x.IsCheckBox) is { } other)
        {
            throw new ArgumentException($"The field '{name}' is a {Describe(other)}, not a check box.", nameof(name));
        }

        var state = isChecked ? CheckedState(same) : Off.Data;
        Apply(same.Select(x => new Change(x, () => SetCheckBoxState(x, state))).ToList());
    }

    /// <summary>
    /// The values of the fields as files have them, without fields that have none and those whose value does not belong into other files.
    /// </summary>
    public IEnumerable<(IReadOnlyList<string> PartialNames, IReadOnlyList<string> Values)> Export()
    {
        if (fields.All.Count == 0 && fields.ReadForm()?.ContainsKey(XfaKey) == true)
        {
            throw new NotSupportedException("The document only has an XFA form, whose fields PdfPig does not read.");
        }

        return fields.All
            .Where(x => x is { IsFillable: true, IsPrivate: false } && (x.Flags & FieldFlags.NoExport) == 0)
            .Select(x => (Field: x, Values: TryReadValues(x) ?? []))
            .Where(x => x.Values.Count > 0)
            .GroupBy(x => x.Field.Name)
            .Select(same => same.OrderBy(x => x.Values.All(y => y == NoValue(x.Field))).First()) // One that is not empty, if there is one.
            .Select(x => (x.Field.PartialNames, x.Values));
    }

    /// <summary>Sets fields to the values of a file. Those that have them already stay as they are.</summary>
    /// <returns>The fields that do not take their values.</returns>
    public IReadOnlyList<SkippedField> Import(IEnumerable<(string Name, IReadOnlyList<string> Values)> file)
    {
        var known = fields.All.ToLookup(x => Xfdf.Clean(x.Name));
        var skipped = new List<SkippedField>();
        var changes = new List<Change>();
        foreach (var (name, all) in file)
        {
            var same = known[name].ToList();

            // Some software writes a field twice, or once with an empty value and once with the right one.
            var noValue = NoValue(same.FirstOrDefault());
            var values = all.Where(x => x.Length > 0 && x != noValue).DefaultIfEmpty(noValue).ToList();
            if (!same.All(x => x.IsMultiSelect))
            {
                values = values.Distinct().ToList();
            }

            string? reason;
            try
            {
                // Some software also lists fields that take no value, such as push buttons, with an empty one.
                reason = same.Count == 0 ? (values[0].Length == 0 ? null : $"The form has no field named '{name}'.")
                    : same.All(x => HasValues(x, values)) ? null
                    : same.FirstOrDefault(x => !x.IsFillable || x.IsPrivate) is { } other ? DescribeRefusal(other)
                    : FindChanges(same, values, isImport: true, changes);
            }
            catch (Exception e) when (e is not ObjectDisposedException)
            {
                // PdfPig cannot decode an option, for example.
                reason = DescribeDamage(name);
            }

            if (reason is not null)
            {
                skipped.Add(new SkippedField(name, reason, IsUnknown: same.Count == 0));
            }
        }

        Apply(changes);
        return skipped;
    }

    /// <summary>Applies all changes, or none if one fails or the document claims PDF/A and would have to show other text.</summary>
    private void Apply(List<Change> changes)
    {
        if (changes.FirstOrDefault(x => x.Field.FieldType != "Btn") is { } text)
        {
            requirePdfAConformance($"The value of the form field '{text.Field.Name}'");
        }

        if (changes.Count == 0)
        {
            return;
        }

        var form = fields.ReadForm();
        var before = changes.SelectMany(x => References(x.Field)).Distinct().Select(x => (Reference: x, Dictionary: Dictionary(x))).ToList();
        var undrawn = before.Select(x => x.Reference).Where(x => !drawnFields.Contains(x)).ToList();
        try
        {
            RemoveXfa();
            foreach (var change in changes)
            {
                RemoveValue(change.Field);
                change.Apply();
            }
        }
        catch (Exception)
        {
            // The document is damaged. No field must stay without its value.
            before.Where(x => objects.CanReplace(x.Reference)).ToList().ForEach(x => Replace(x.Reference, x.Dictionary));
            drawnFields.ExceptWith(undrawn);
            if (form?.ContainsKey(XfaKey) == true)
            {
                fields.ReplaceForm(form);
            }

            throw;
        }
    }

    /// <summary>The objects of the widgets and the field.</summary>
    private static IEnumerable<IndirectReference> References(FormField field) => field.Widgets.Select(x => x.Reference).Concat([field.Reference]);

    /// <summary>Finds out how to give the fields with a name their values, without changing anything yet.</summary>
    /// <param name="same">The fields.</param>
    /// <param name="values">The values. Only lists can take several.</param>
    /// <param name="isImport">Whether the values come from a file. It has the export values of buttons, not the names of their states.</param>
    /// <param name="changes">Gets the changes.</param>
    /// <returns><c>null</c>, or why the fields do not take the values.</returns>
    private string? FindChanges(IReadOnlyList<FormField> same, IReadOnlyList<string> values, bool isImport, List<Change> changes)
    {
        var name = same[0].Name;
        var value = values[0];
        if (values.Count > 1 && !same.All(x => x.IsMultiSelect))
        {
            return $"The field '{name}' takes only one value.";
        }

        if (isImport && same.Select(x => x.FieldType == "Btn").Distinct().Count() > 1)
        {
            // The state of a button would become the text of the others.
            return $"The fields named '{name}' have different types.";
        }

        if (isImport && !same.All(CanChange))
        {
            return DescribeDamage(name);
        }

        var buttons = same.Where(x => x.FieldType == "Btn").SelectMany(ReadButtons).ToList();
        var state = value == Off.Data ? value
            : ((isImport ? buttons.Find(x => x.ExportValue == value) : null) ?? buttons.Find(x => x.State == value))?.State;
        var found = new List<Change>();
        foreach (var field in same)
        {
            switch (field.FieldType)
            {
                case "Tx" when isImport && field.MaxLength > 0 && value.Count(x => !char.IsLowSurrogate(x)) > field.MaxLength:
                    return $"The field '{name}' takes at most {field.MaxLength} characters.";

                case "Tx":
                    found.Add(new Change(field, () => SetText(field, value)));
                    break;

                case "Ch":
                    var options = ReadOptions(field);
                    var (selected, other) = FindOptions(options, values);
                    if (other is not null && (field.Flags & (FieldFlags.Combo | FieldFlags.Edit)) != (FieldFlags.Combo | FieldFlags.Edit))
                    {
                        return $"'{other}' is not an option of the field '{name}'. Options: {FormFields.Join(options.Select(x => x.Export))}.";
                    }

                    var exports = selected.Count == 0 ? [value] : selected.Select(x => options[x].Export);
                    found.Add(new Change(field, () => SetChoice(field, exports, selected)));
                    break;

                case "Btn" when state is null:
                    var known = FormFields.Join(buttons.Select(x => isImport ? x.ExportValue : x.State).Concat([Off.Data]).Distinct());
                    return field.IsRadio
                        ? $"'{value}' is not a button of the field '{name}'. Buttons: {known}."
                        : $"'{value}' is not a state of the check box '{name}'. States: {known}.";

                case "Btn" when field.IsRadio:
                    found.Add(new Change(field, () => SetRadio(field, state)));
                    break;

                case "Btn":
                    found.Add(new Change(field, () => SetCheckBoxState(field, state)));
                    break;
            }
        }

        changes.AddRange(found);
        return null;
    }

    /// <summary>Whether the update can change a field and all its widgets. One that PdfPig cannot read would go on showing the old value.</summary>
    private bool CanChange(FormField field) =>
        References(field).All(objects.CanReplace)
        && !IsDamaged(Field(field), NameToken.Kids)
        && (field.FieldType != "Btn" || !field.Widgets.Any(x => HasDamagedStates(Widget(x))));

    private bool HasDamagedStates(DictionaryToken button) =>
        IsDamaged(button, NameToken.Ap) || (objects.Get<DictionaryToken>(button, NameToken.Ap) is { } appearances && IsDamaged(appearances, NameToken.N));

    /// <summary>Whether PdfPig cannot read an entry, or one of several values or widgets that it has.</summary>
    private bool IsDamaged(DictionaryToken dictionary, NameToken key) =>
        dictionary.TryGet(key, out var value)
        && (objects.IsDamaged(value) || (objects.Resolve<ArrayToken>(value)?.Data ?? []).Any(objects.IsDamaged));

    /// <summary>What a file has for a field that is empty: no option, no text, or no button.</summary>
    private static string NoValue(FormField? field) => field is { FieldType: "Btn" } ? Off.Data : string.Empty;

    private static string DescribeRefusal(FormField field) => field.IsFillable
        ? $"The value of the field '{field.Name}' is a password or the path of a file, which are not imported."
        : $"The field '{field.Name}' is a {Describe(field)}, whose value cannot be set.";

    private static string DescribeDamage(string name) => $"The document is damaged, so that the value of the field '{name}' cannot be replaced.";

    /// <summary>The values of a field, see <see cref="ReadValues"/>, or <c>null</c> if they cannot be read, as the document is damaged.</summary>
    private IReadOnlyList<string>? TryReadValues(FormField field)
    {
        try
        {
            return IsDamaged(Field(field), NameToken.V) ? null : ReadValues(field);
        }
        catch (Exception e) when (e is not ObjectDisposedException)
        {
            // PdfPig cannot decode the stream of the value, for example.
            return null;
        }
    }

    /// <summary>
    /// The values of a field as files have them: the text, the export values of the selected options, or that of the button that is on,
    /// otherwise <c>Off</c>. There is none if a text or choice field has no value.
    /// </summary>
    private IReadOnlyList<string> ReadValues(FormField field)
    {
        if (field.FieldType == "Btn")
        {
            var state = ReadState(field);
            return [ReadButtons(field).Find(x => x.State == state)?.ExportValue ?? Xfdf.Clean(state)];
        }

        var options = field.FieldType == "Ch" ? ReadOptions(field) : [];
        if (GetValue(field) is not { } value)
        {
            return ReadSelectedOptions(field, options).OrderBy(x => x).Select(x => Xfdf.Clean(options[x].Export)).ToList();
        }

        // Some software writes the text that an option shows instead of its export value.
        var entries = field.FieldType == "Ch" && value is ArrayToken several ? several.Data.Select(objects.Resolve) : [value];
        var indices = IndexOptions(options);
        return entries
            .DefaultIfEmpty(new StringToken(string.Empty))
            .Where(x => x is StringToken or HexToken or StreamToken or NameToken or ArrayToken)
            .Select(x => Xfdf.Clean(ReadText(x)))
            .Select(x => indices[x].Select(i => Xfdf.Clean(options[i].Export)).FirstOrDefault() ?? x)
            .ToList();
    }

    /// <summary>Whether a field has the values of a file already.</summary>
    private bool HasValues(FormField field, IReadOnlyList<string> values)
    {
        var current = TryReadValues(field)?.DefaultIfEmpty(NoValue(field)).OrderBy(x => x, StringComparer.Ordinal);
        if (current?.SequenceEqual(values.OrderBy(x => x, StringComparer.Ordinal)) != true)
        {
            return false;
        }

        // Some viewers go by the value of a button, others by the states of its widgets.
        var state = GetValue(field) is null ? Off.Data : ReadState(field);
        return field.FieldType != "Btn" || field.Widgets.Select(Widget).All(x => State(x).Data == StateIn(field, x, state));
    }

    /// <summary>The state of a check box or a radio button group: its value or, if some software has only set that of a widget, this one.</summary>
    private string ReadState(FormField field)
    {
        var state = GetValue(field) is { } value ? ReadText(value) : field.Widgets.Select(x => State(Widget(x)).Data).FirstOrDefault(x => x != Off.Data);
        return string.IsNullOrEmpty(state) ? Off.Data : state!;
    }

    /// <summary>
    /// The buttons of a check box or a radio button group: the state in which each is on, and its export value. This is an option of the
    /// field, if it has one for each widget: names of states can only have some characters, and several buttons may have the same option.
    /// </summary>
    private List<Button> ReadButtons(FormField field)
    {
        var options = ReadOptions(field);
        var buttons = field.Widgets.SelectMany((x, i) => OnStates(Widget(x)).Select(state => CreateButton(state, i))).ToList();
        return buttons.Count == 0 && field.IsCheckBox ? [CreateButton(NameToken.Yes.Data, 0)] : buttons;

        Button CreateButton(string state, int index) => new(
            state,
            Xfdf.Clean(options.Count == field.Widgets.Count && options[index].Export is not ("" or "Off") ? options[index].Export : state));
    }

    /// <summary>The options that values select. Of several options with the same value, each value selects another one.</summary>
    /// <returns>The indices of the options, and a value that is none of them.</returns>
    private static (SortedSet<int> Selected, string? Other) FindOptions(List<ChoiceOption> options, IReadOnlyList<string> values)
    {
        var indices = IndexOptions(options);
        var selected = new SortedSet<int>();
        string? other = null;
        foreach (var same in values.GroupBy(x => x))
        {
            var matches = indices[Xfdf.Clean(same.Key)];
            selected.UnionWith(matches.Where(x => !selected.Contains(x)).Take(same.Count()).ToList());
            other ??= same.Key.Length > 0 && !matches.Any() ? same.Key : null;
        }

        return (selected, other);
    }

    /// <summary>The indices of the options by export value, and by the text that they show if it is not the export value of another one.</summary>
    private static ILookup<string, int> IndexOptions(List<ChoiceOption> options)
    {
        var exports = options.Select((x, i) => (Text: Xfdf.Clean(x.Export), Index: i)).ToList();
        var known = new HashSet<string>(exports.Select(x => x.Text)) { string.Empty };
        return exports
            .Concat(options.Select((x, i) => (Text: Xfdf.Clean(x.Display), Index: i)).Where(x => !known.Contains(x.Text)))
            .ToLookup(x => x.Text, x => x.Index);
    }

    private void SetText(FormField field, string value)
    {
        Replace(field.Reference, Field(field).With(NameToken.V, new StringToken(value)));
        RefreshAppearance(field);
    }

    private void SetChoice(FormField field, IEnumerable<string> values, IReadOnlyCollection<int> selected)
    {
        var texts = values.Select(x => new StringToken(x)).ToList();
        var dictionary = Field(field).With(NameToken.V, texts.Count == 1 ? texts[0] : new ArrayToken(texts));
        Replace(field.Reference, selected.Count > 0
            ? dictionary.With(SelectedIndicesKey, new ArrayToken(selected.Select(x => new NumericToken(x)).ToList()))
            : dictionary);
        RefreshAppearance(field);
    }

    /// <summary>Turns on the buttons that have the given state and the others off, or all of them if it is <c>Off</c>.</summary>
    private void SetRadio(FormField field, string value)
    {
        Replace(field.Reference, Field(field).With(NameToken.V, NameToken.Create(value)));
        foreach (var widget in field.Widgets)
        {
            var dictionary = Widget(widget);
            Replace(widget.Reference, dictionary.With(AppearanceStateKey, NameToken.Create(StateIn(field, dictionary, value))));
        }
    }

    /// <summary>The state of a widget if its field has the given one. A check box without an appearance can take any.</summary>
    private string StateIn(FormField field, DictionaryToken widget, string state) =>
        OnStates(widget) is var own && (own.Contains(state) || (own.Count == 0 && field.IsCheckBox)) ? state : Off.Data;

    /// <summary>The state in which all boxes of a check box are checked. Without one, they are a choice, of which viewers check one.</summary>
    private string CheckedState(IReadOnlyList<FormField> same)
    {
        var states = same.SelectMany(x => x.Widgets).Select(x => OnStates(Widget(x))).Where(x => x.Count > 0).ToList();
        return states.Count == 0
            ? NameToken.Yes.Data
            : states[0].FirstOrDefault(x => states.All(y => y.Contains(x)))
                ?? throw new ArgumentException(
                    $"The check box '{same[0].Name}' is a choice of several boxes. Check one of them with " +
                    $"{nameof(PdfEditor)}.{nameof(PdfEditor.SetFieldValue)}: {FormFields.Join(states.SelectMany(x => x).Distinct())}.");
    }

    /// <summary>Checks the boxes of a check box that have the given state and clears the others, or all of them if it is <c>Off</c>.</summary>
    private void SetCheckBoxState(FormField field, string value)
    {
        var missing = value == Off.Data ? ReadButtons(field)[0].State : value;
        foreach (var widget in field.Widgets)
        {
            var dictionary = Widget(widget);
            var own = OnStates(dictionary);
            if (own.Count == 0)
            {
                // An appearance without states would look the same whether the box is checked or not.
                own = [missing];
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

    /// <summary>
    /// Removes the value with its rich text and indices, also from the widgets: Acrobat leaves copies there when it combines forms with
    /// the same fields. Some viewers would otherwise go on showing these instead of the new value.
    /// </summary>
    private void RemoveValue(FormField field)
    {
        foreach (var reference in References(field))
        {
            Replace(reference, Dictionary(reference).Without(NameToken.V).Without(SelectedIndicesKey).Without(RichTextKey));
        }
    }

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
}
