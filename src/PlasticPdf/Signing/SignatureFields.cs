using System.Globalization;
using PlasticPdf.Forms;
using PlasticPdf.Internal;
using PlasticPdf.Stamping;
using UglyToad.PdfPig.AcroForms;
using UglyToad.PdfPig.Annotations;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace PlasticPdf.Signing;

/// <summary>Adds signature fields to the form and their widgets to the pages, and signs existing empty ones.</summary>
internal sealed class SignatureFields(ObjectAccess objects, PageEditor pages, StampRenderer renderer)
{
    private static readonly NameToken ActionKey = NameToken.Create("Action");

    private readonly FormFields form = new(objects, pages);

    /// <summary>
    /// The name for a new field: the requested one, or <c>Signature1</c> or the next free number.
    /// </summary>
    /// <exception cref="ArgumentException">The name is empty or has a period.</exception>
    /// <exception cref="InvalidOperationException">The name is taken.</exception>
    public string ChooseName(string? requested)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in ReadFields(form.ReadForm()))
        {
            if (objects.Resolve<DictionaryToken>(field) is { } dictionary && objects.GetText(dictionary, NameToken.T) is { } name)
            {
                names.Add(name);
            }
        }

        if (requested is not null)
        {
            if (requested.Length == 0 || requested.Contains('.'))
            {
                throw new ArgumentException("The name of a new field must not be empty or have a period, which separates the names of nested fields.");
            }

            return names.Contains(requested)
                ? throw new InvalidOperationException(
                    $"The document already has a field named '{requested}'. To sign an existing signature field, use {nameof(PdfEditor)}.{nameof(PdfEditor.SignField)}.")
                : requested;
        }

        var index = 1;
        while (names.Contains("Signature" + index.ToString(CultureInfo.InvariantCulture)))
        {
            index++;
        }

        return "Signature" + index.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Checks that the update can change the objects, and the form too. PdfPig also reads objects that the cross-reference table of
    /// a damaged file does not list, but it cannot replace them.
    /// </summary>
    /// <exception cref="NotSupportedException">One of them cannot be changed.</exception>
    public void RequireReplaceable(params IndirectReference[] references)
    {
        if (!form.CanReplaceForm || !references.All(objects.CanReplace))
        {
            throw new NotSupportedException(
                "The document is damaged: its cross-reference table lacks an object that a signature field has to change, so PdfPig cannot replace it.");
        }
    }

    /// <summary>Adds a field with one widget.</summary>
    /// <param name="name">The name, see <see cref="ChooseName"/>.</param>
    /// <param name="page">The page of the widget.</param>
    /// <param name="rectangle">The rectangle of the widget in user space.</param>
    /// <param name="text">The text the widget shows, or <c>null</c> for none.</param>
    /// <param name="signature">The signature dictionary, or <c>null</c> for an empty field.</param>
    public void Add(string name, EditablePage page, PdfRectangle rectangle, string? text, IndirectReferenceToken? signature)
    {
        var entries = new Dictionary<NameToken, IToken>
        {
            [NameToken.Type] = NameToken.Annot,
            [NameToken.Subtype] = NameToken.Widget,
            [NameToken.Ft] = NameToken.Sig,
            [NameToken.T] = new StringToken(name),
            [NameToken.Rect] = SignatureAppearance.ToArray(rectangle),
            [NameToken.F] = new NumericToken((int)(AnnotationFlags.Print | AnnotationFlags.Locked)),
            [NameToken.P] = new IndirectReferenceToken(page.Reference),
            [NameToken.Ap] = CreateAppearance(rectangle, page.Rotation, text),
        };

        if (signature is not null)
        {
            entries[NameToken.V] = signature;
        }
        else if (page.Rotation != 0)
        {
            // Tells whoever signs the field how to turn the signature, so that it is upright as the page is shown.
            entries[NameToken.Mk] = new DictionaryToken(new Dictionary<NameToken, IToken> { [NameToken.R] = new NumericToken(page.Rotation) });
        }

        var widget = objects.Add(new DictionaryToken(entries));
        var annotations = objects.Get<ArrayToken>(page.Dictionary, NameToken.Annots)?.Data ?? [];
        page.Update(page.Dictionary.With(NameToken.Annots, new ArrayToken([.. annotations, widget])));

        UpdateForm(newField: widget, signature is not null);
    }

    /// <summary>Finds an empty signature field by its fully qualified name. Its widgets are only those that are annotations.</summary>
    /// <exception cref="ArgumentException">There is no such field, or it is not a signature field.</exception>
    /// <exception cref="InvalidOperationException">The field is signed, or there are several with the name.</exception>
    /// <exception cref="NotSupportedException">The field cannot be changed, see <see cref="RequireReplaceable"/>.</exception>
    public FormField GetEmpty(string name)
    {
        var signatureFields = form.All.Where(x => x.FieldType == "Sig").ToList();
        if (signatureFields.FirstOrDefault(x => x.Name == name) is not { } field)
        {
            var empty = signatureFields.Where(x => x.Value is null).Select(x => x.Name).ToList();
            throw new ArgumentException(
                $"The document has no signature field named '{name}'. " +
                (empty.Count == 0 ? "It has no empty signature fields." : $"Empty signature fields: {string.Join(", ", empty)}."),
                nameof(name));
        }

        if (form.All.Count(x => x.Name == name) > 1)
        {
            throw new InvalidOperationException($"The document has several fields named '{name}'.");
        }

        if (field.Value is not null)
        {
            throw new InvalidOperationException($"The signature field '{name}' is already signed.");
        }

        RequireReplaceable([field.Reference, .. field.Widgets.Select(x => x.Reference)]);
        return field with { Widgets = field.Widgets.Where(IsWidget).ToList() };
    }

    /// <summary>
    /// Checks what the author of the field requires of its signature, the seed values (ISO 32000-1, 12.7.4.5). Those that are
    /// only recommended are left to the signer, also the format, although the standard asks for the first supported one of
    /// <c>/SubFilter</c>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The field requires a time stamp and the signature has none.</exception>
    /// <exception cref="NotSupportedException">The field has other requirements, which PlasticPdf cannot check.</exception>
    public void CheckSeedValues(FormField field, PdfSignature signature)
    {
        if (objects.Get<DictionaryToken>(Dictionary(field.Reference), NameToken.Sv) is not { } seedValues)
        {
            return;
        }

        int Number(string key, NameToken entry) =>
            objects.Get<DictionaryToken>(seedValues, NameToken.Create(key)) is { } dictionary ? objects.Get<NumericToken>(dictionary, entry)?.Int ?? 0 : 0;

        var requirements = objects.Get<NumericToken>(seedValues, NameToken.Ff)?.Int ?? 0;
        var certificateRequirements = Number("Cert", NameToken.Ff);
        var certificationLevel = Number("MDP", NameToken.P);
        if (requirements != 0 || certificateRequirements != 0 || certificationLevel != 0)
        {
            throw new NotSupportedException(
                $"The signature field '{field.Name}' has requirements for its signature (seed values) that PlasticPdf does not support yet.");
        }

        if (Number("TimeStamp", NameToken.Ff) != 0 && signature.TimestampServer is null)
        {
            throw new InvalidOperationException($"The signature field '{field.Name}' requires a time stamp. Set {nameof(PdfSignature.TimestampServer)}.");
        }
    }

    /// <summary>
    /// The signature reference for a field that locks other fields when it is signed: it tells validators which fields must
    /// not change any more (ISO 32000-1, 12.8.2.4). <c>null</c> if the field locks nothing.
    /// </summary>
    public DictionaryToken? CreateLockReference(FormField field)
    {
        if (objects.Get<DictionaryToken>(Dictionary(field.Reference), NameToken.Create("Lock")) is not { } fieldLock
            || objects.Get<NameToken>(fieldLock, ActionKey) is not { } action)
        {
            return null;
        }

        var parameters = new Dictionary<NameToken, IToken>
        {
            [NameToken.Type] = NameToken.Create("TransformParams"),
            [ActionKey] = action,
            [NameToken.V] = NameToken.Create("1.2"),
        };
        if (action.Data != "All")
        {
            // Copied, as a signature dictionary must not refer to other objects, except for /Data.
            var names = objects.Get<ArrayToken>(fieldLock, NameToken.Fields)?.Data ?? [];
            parameters[NameToken.Fields] = new ArrayToken(names.Select(objects.Resolve).OfType<IToken>().ToList());
        }

        return new DictionaryToken(new Dictionary<NameToken, IToken>
        {
            [NameToken.Type] = NameToken.Create("SigRef"),
            [NameToken.Create("TransformMethod")] = NameToken.Create("FieldMDP"),
            [NameToken.Create("TransformParams")] = new DictionaryToken(parameters),
            [NameToken.Create("Data")] = new IndirectReferenceToken(objects.Document.Structure.Trailer.Root),
        });
    }

    /// <summary>The rectangle of a widget in user space.</summary>
    public PdfRectangle GetRectangle(FieldWidget widget) =>
        objects.GetRectangle(Dictionary(widget.Reference), NameToken.Rect) ?? new PdfRectangle(0, 0, 0, 0);

    /// <summary>
    /// How far the content of a widget is turned counter-clockwise on its page, in degrees: as the field says, otherwise so
    /// that it is upright as the page is shown.
    /// </summary>
    private int GetRotation(FieldWidget widget)
    {
        var characteristics = objects.Get<DictionaryToken>(Dictionary(widget.Reference), NameToken.Mk);
        var rotation = (characteristics is null ? null : objects.Get<NumericToken>(characteristics, NameToken.R)?.Int)
            ?? (widget.PageNumber is { } pageNumber ? pages.GetPage(pageNumber).Rotation : 0);
        return EditablePage.Normalize(rotation);
    }

    /// <summary>Puts a signature into an empty field.</summary>
    /// <param name="field">The field.</param>
    /// <param name="signature">The signature dictionary.</param>
    /// <param name="text">The text its widgets show, or <c>null</c> for none.</param>
    public void Sign(FormField field, IndirectReferenceToken signature, string? text)
    {
        objects.Replace(field.Reference, Dictionary(field.Reference).With(NameToken.V, signature));
        foreach (var widget in field.Widgets)
        {
            var appearance = CreateAppearance(GetRectangle(widget), GetRotation(widget), text);
            objects.Replace(widget.Reference, Dictionary(widget.Reference).With(NameToken.Ap, appearance));
        }

        UpdateForm(newField: null, signed: true);
    }

    /// <summary>A field without kids may have no widget at all.</summary>
    private bool IsWidget(FieldWidget widget) =>
        objects.Get<NameToken>(Dictionary(widget.Reference), NameToken.Subtype)?.Data == NameToken.Widget.Data;

    private DictionaryToken CreateAppearance(PdfRectangle rectangle, int rotation, string? text) =>
        new(new Dictionary<NameToken, IToken> { [NameToken.N] = SignatureAppearance.Create(objects, renderer, rectangle, rotation, text) });

    private IReadOnlyList<IToken> ReadFields(DictionaryToken? form) =>
        form is null ? [] : objects.Get<ArrayToken>(form, NameToken.Fields)?.Data ?? [];

    private void UpdateForm(IndirectReferenceToken? newField, bool signed)
    {
        var updated = form.ReadForm() ?? DictionaryToken.Empty;
        var oldFlags = objects.Get<NumericToken>(updated, NameToken.SigFlags)?.Int ?? 0;
        var flags = oldFlags | (int)(signed ? SignatureFlags.SignaturesExist | SignatureFlags.AppendOnly : SignatureFlags.SignaturesExist);
        if (newField is null && flags == oldFlags)
        {
            return;
        }

        updated = updated.With(NameToken.SigFlags, new NumericToken(flags));
        if (newField is not null)
        {
            updated = updated.With(NameToken.Fields, new ArrayToken([.. ReadFields(updated), newField]));
        }

        form.ReplaceForm(updated);
    }

    private DictionaryToken Dictionary(IndirectReference reference) =>
        objects.Get(reference) as DictionaryToken ?? throw new InvalidOperationException($"The form object {reference} is not a dictionary.");
}
