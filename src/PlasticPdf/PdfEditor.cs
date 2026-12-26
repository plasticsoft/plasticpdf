using System.Xml;
using PlasticPdf.Forms;
using PlasticPdf.Internal;
using PlasticPdf.Signing;
using PlasticPdf.Stamping;
using PlasticPdf.TextLayers;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics.Colors;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;

namespace PlasticPdf;

/// <summary>
/// Changes a document that was opened with PdfPig. All changes are collected in PdfPig's
/// <see cref="PdfIncrementalUpdateBuilder"/> and written as one incremental update, so the original bytes,
/// existing signatures and everything PlasticPdf does not touch stay as they are.
/// </summary>
/// <remarks>
/// PlasticPdf only adds what PdfPig cannot do. Read text, images, forms or bookmarks with PdfPig, create new
/// documents with PdfPig's <see cref="PdfDocumentBuilder"/>, and merge documents with PdfPig's <see cref="PdfMerger"/>.
/// Page numbers are 1-based, as in PdfPig.
/// </remarks>
/// <example>
/// <code>
/// using var document = PdfDocument.Open("in.pdf");
/// var editor = new PdfEditor(document);
/// editor.AddWatermark("DRAFT");
/// editor.AddTextFooter("Page {page} of {total-pages}");
/// File.WriteAllBytes("out.pdf", editor.Build());
/// </code>
/// </example>
public sealed class PdfEditor
{
    private readonly PdfIncrementalUpdateBuilder builder;
    private readonly ObjectAccess objects;
    private readonly PageEditor pageEditor;
    private readonly StampRenderer stampRenderer;
    private readonly TextLayerRenderer textLayerRenderer;
    private readonly Lazy<PdfAIdentification?> pdfA;
    // The fields of the form that this edit has drawn.
    private readonly HashSet<IndirectReference> drawnFields = [];
    // Knows the fields of the form.
    private FormEditor? formEditor;
    private PendingSignature? signature;
    private bool hasNewSignatureField;

    /// <summary>Starts editing a document. The document must stay open as long as the editor is used.</summary>
    /// <param name="document">A document opened with PdfPig.</param>
    /// <exception cref="NotSupportedException">PdfPig cannot write an incremental update for the document, for example because it is encrypted.</exception>
    public PdfEditor(PdfDocument document)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        builder = new PdfIncrementalUpdateBuilder(document);
        objects = new ObjectAccess(document, builder);
        pageEditor = new PageEditor(objects);
        stampRenderer = new StampRenderer(objects);
        textLayerRenderer = new TextLayerRenderer(objects);
        pdfA = new Lazy<PdfAIdentification?>(() => PdfAIdentification.Read(document));
    }

    /// <summary>The document being edited.</summary>
    public PdfDocument Document { get; }

    /// <summary>The number of pages.</summary>
    public int NumberOfPages => pageEditor.Count;

    /// <summary>
    /// Allows changes that make a PDF/A document no longer conform to PDF/A. Default: <c>false</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// PDF/A (and so ZUGFeRD and Factur-X invoices) requires every font that is used to be embedded. PlasticPdf
    /// writes text with standard fonts that it cannot embed yet, so for a document whose XMP metadata claims PDF/A,
    /// changes that write text (stamps, watermarks, headers and footers, values of text and choice fields, visible
    /// signatures) throw an <see cref="InvalidOperationException"/>. Changes that keep PDF/A, such as rotating pages,
    /// are always allowed. So are text layers, as fonts of invisible text need not be embedded, unless the document
    /// requires Unicode values that PlasticPdf cannot write, see <see cref="AddTextLayer"/>.
    /// </para>
    /// <para>
    /// Set this to make such changes anyway. The document then still claims PDF/A in its metadata, but validators
    /// such as veraPDF reject it, and so may the receivers of an invoice.
    /// </para>
    /// </remarks>
    public bool AllowPdfAViolations { get; set; }

    /// <summary>Sets the rotation of a page as shown by viewers.</summary>
    /// <param name="pageNumber">The 1-based page number.</param>
    /// <param name="degreesClockwise">A multiple of 90.</param>
    public void SetPageRotation(int pageNumber, int degreesClockwise)
    {
        if (degreesClockwise % 90 != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(degreesClockwise), degreesClockwise, "The rotation must be a multiple of 90 degrees.");
        }

        var page = pageEditor.GetPage(pageNumber);
        var normalized = ((degreesClockwise % 360) + 360) % 360;
        page.Update(page.Dictionary.With(NameToken.Rotate, new NumericToken(normalized)));
    }

    /// <summary>Turns pages by a multiple of 90 degrees relative to their current rotation.</summary>
    /// <param name="degreesClockwise">A multiple of 90.</param>
    /// <param name="pageNumbers">The 1-based page numbers; all pages when none are given.</param>
    public void RotatePages(int degreesClockwise, params int[] pageNumbers)
    {
        foreach (var pageNumber in SelectPages(pageNumbers))
        {
            SetPageRotation(pageNumber, pageEditor.GetPage(pageNumber).Rotation + degreesClockwise);
        }
    }

    /// <summary>Draws a stamp on pages.</summary>
    /// <param name="stamp">The stamp.</param>
    /// <param name="pageNumbers">The 1-based page numbers; all pages when none are given.</param>
    public void ApplyStamp(Stamp stamp, params int[] pageNumbers)
    {
        if (stamp is null)
        {
            throw new ArgumentNullException(nameof(stamp));
        }

        RequirePdfAConformance("A stamp");
        var selected = SelectPages(pageNumbers);
        var context = new StampContext(NumberOfPages, DateTimeOffset.Now, Document.Information.Title);
        foreach (var pageNumber in selected)
        {
            stampRenderer.Apply(pageEditor.GetPage(pageNumber), stamp, context with { PageNumber = pageNumber });
        }
    }

    /// <summary>Draws a large, semi-transparent, diagonal text across the middle of pages.</summary>
    /// <param name="text">The text. It may contain the placeholders described at <see cref="TextStamp.Text"/>.</param>
    /// <param name="pageNumbers">The 1-based page numbers; all pages when none are given.</param>
    public void AddWatermark(string text, params int[] pageNumbers) =>
        ApplyStamp(new TextStamp(text) { FontSize = 60, Opacity = 0.3, Rotation = 45, Color = new RGBColor(0.5, 0.5, 0.5) }, pageNumbers);

    /// <summary>Writes a line of text centered at the top of pages, for example <c>"{title}"</c>.</summary>
    /// <param name="text">The text. It may contain the placeholders described at <see cref="TextStamp.Text"/>.</param>
    /// <param name="margin">Distance from the top edge in points.</param>
    /// <param name="pageNumbers">The 1-based page numbers; all pages when none are given.</param>
    public void AddTextHeader(string text, double margin = 20, params int[] pageNumbers) =>
        ApplyStamp(new TextStamp(text) { FontSize = 9, VerticalAlignment = VerticalAlignment.Top, VerticalOffset = -margin }, pageNumbers);

    /// <summary>Writes a line of text centered at the bottom of pages, for example <c>"Page {page} of {total-pages}"</c>.</summary>
    /// <param name="text">The text. It may contain the placeholders described at <see cref="TextStamp.Text"/>.</param>
    /// <param name="margin">Distance from the bottom edge in points.</param>
    /// <param name="pageNumbers">The 1-based page numbers; all pages when none are given.</param>
    public void AddTextFooter(string text, double margin = 20, params int[] pageNumbers) =>
        ApplyStamp(new TextStamp(text) { FontSize = 9, VerticalAlignment = VerticalAlignment.Bottom, VerticalOffset = margin }, pageNumbers);

    /// <summary>
    /// Adds invisible text to a page, so that the text of a scan can be searched, selected, copied and read with PdfPig.
    /// The page looks the same as before.
    /// </summary>
    /// <param name="pageNumber">The 1-based page number.</param>
    /// <param name="words">
    /// The words in reading order, each with its area on the page of <see cref="Document"/>. For a word an OCR engine
    /// found in an image of the page, rendered with <c>scale</c> pixels per point, the area is
    /// <c>new PdfRectangle(left / scale, page.Height - bottom / scale, right / scale, page.Height - top / scale)</c>.
    /// </param>
    /// <remarks>
    /// <para>
    /// The package PlasticPdf.Ocr recognizes the text of scans and adds it with this method. Use the method itself with
    /// the results of other OCR engines. Leave a space between the areas of neighboring words: if they touch, some
    /// readers, such as Poppler, take the words for a single one.
    /// </para>
    /// <para>
    /// The text may have characters of all scripts. They are written from left to right, so words of right-to-left
    /// scripts have to be given in the order in which their letters are on the page. Some viewers do not find characters
    /// outside the Basic Multilingual Plane, such as emoji.
    /// </para>
    /// <para>
    /// A text layer keeps PDF/A, except for characters without a name in the Adobe Glyph List, such as Chinese ones, in
    /// documents that require a Unicode value for every character: PDF/A-1a, 2a, 2u, 3a and 3u.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The document would no longer conform to the PDF/A level it claims, see <see cref="AllowPdfAViolations"/>.
    /// </exception>
    public void AddTextLayer(int pageNumber, IEnumerable<TextLayerWord> words)
    {
        if (words is null)
        {
            throw new ArgumentNullException(nameof(words));
        }

        var editablePage = pageEditor.GetPage(pageNumber);
        var layer = words.ToList();
        if (RequiredPdfA is { RequiresUnicode: true } identification)
        {
            foreach (var codePoint in layer.SelectMany(x => TextLayerRenderer.GetCodePoints(x.Text)))
            {
                if (!TextLayerFont.HasAdobeName(codePoint))
                {
                    throw new InvalidOperationException(
                        $"The document is {identification}, which requires a Unicode value for every character. PlasticPdf cannot " +
                        $"write it for U+{codePoint:X4} yet, so with this text layer the document would no longer be {identification}. " +
                        $"Set {nameof(PdfEditor)}.{nameof(AllowPdfAViolations)} to add it anyway.");
                }
            }
        }

        // The areas are in the coordinates of the document, also if the page was rotated in this edit.
        var page = Document.GetPage(pageNumber);
        textLayerRenderer.Apply(editablePage, layer, StampRenderer.VisibleToUserSpace(page.CropBox.Bounds, page.Rotation.Value));
    }

    /// <summary>
    /// Sets the value of a form field and creates its appearance, so that every viewer shows the value.
    /// </summary>
    /// <param name="name">
    /// The field's fully qualified name: the names of its parents and its own, joined by dots, for example
    /// <c>address.city</c>. PdfPig lists the fields with <c>PdfDocument.TryGetForm</c>.
    /// </param>
    /// <param name="value">
    /// For a text field the text (<c>\n</c> starts a new line in a multiline field); for a list or combo box one of its
    /// options, by export value or displayed text, or an empty text for none; for a radio button group the name of one of
    /// its buttons, or <c>Off</c>; for a check box the name of its "on" state, or <c>Off</c>. If a check box is a choice of
    /// several boxes with different states, only the box with this state is checked.
    /// </param>
    /// <remarks>
    /// Appearances are written with the standard font closest to the field's font; characters outside Windows-1252
    /// show as <c>?</c> there, and those of a symbol font as letters, while the field's value keeps them. As that font is not
    /// embedded, text and choice fields of PDF/A documents are refused, see <see cref="AllowPdfAViolations"/>. The scripts of a
    /// field do not run, so an amount that a viewer would show with its currency shows as it is given. The XFA part of a hybrid
    /// form is removed, so that viewers do not show its old data. If several fields have the same name, all of them get the value.
    /// </remarks>
    /// <exception cref="ArgumentException">There is no such field, or the value is not one of its options.</exception>
    /// <exception cref="InvalidOperationException">
    /// It is a text or choice field, and the document claims PDF/A, see <see cref="AllowPdfAViolations"/>.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// It is a push button or a signature field, or the document is damaged so that PdfPig cannot read or replace what this needs. The form
    /// then stays as it was.
    /// </exception>
    public void SetFieldValue(string name, string value) => Forms.SetValue(name, value);

    /// <summary>Checks or clears a check box.</summary>
    /// <param name="name">The field's fully qualified name, see <see cref="SetFieldValue"/>.</param>
    /// <param name="isChecked">Whether the box is checked.</param>
    /// <exception cref="ArgumentException">
    /// There is no such field, or it is not a check box. Or it should be checked, but is a choice of several boxes with different
    /// states: name one of them with <see cref="SetFieldValue"/>.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The document is damaged so that PdfPig cannot read or replace what this needs. The form then stays as it was.
    /// </exception>
    public void SetCheckBox(string name, bool isChecked) => Forms.SetCheckBox(name, isChecked);

    /// <summary>
    /// Writes the values of the form as an XFDF file (ISO 19444-1), the XML format in which PDF software exchanges form data.
    /// <see cref="ImportXfdf"/> reads such files.
    /// </summary>
    /// <returns>The file, in UTF-8.</returns>
    /// <remarks>
    /// <para>
    /// The file has the values that the fields have now, with those set in this edit. So export them before <see cref="FlattenForm"/>,
    /// which removes the fields. List and combo boxes, check boxes and radio buttons have their export values, and <c>Off</c> stands for
    /// no button. Rich text loses its formatting, and characters that XML does not allow are left out.
    /// </para>
    /// <para>
    /// Not in the file are text and choice fields without a value, push buttons, signatures, passwords, paths of files that a viewer
    /// sends with the form, fields that their author has excluded from exports, values that cannot be read because the document is
    /// damaged, and comments and other annotations. If a damaged document has several revisions, PdfPig may only find older versions of
    /// some fields, and the file then has their older values.
    /// </para>
    /// </remarks>
    /// <exception cref="NotSupportedException">The document only has an XFA form.</exception>
    public byte[] ExportXfdf() => Xfdf.Write(CreateValueEditor().Export());

    /// <summary>
    /// Sets the fields of the form to the values of an XFDF file (ISO 19444-1), the XML format in which PDF software exchanges form
    /// data, and creates their appearances, as <see cref="SetFieldValue"/> does for a single field.
    /// </summary>
    /// <param name="xfdf">The content of the file.</param>
    /// <returns>
    /// The fields of the file whose value was not set, because the form does not have them, they do not take the value, or the document is
    /// damaged. All others have the value of the file. A field that PdfPig does not find in the form is only returned if the file has a
    /// value for it that is not empty.
    /// </returns>
    /// <remarks>
    /// A field without a value in the file stays as it is. So does one that has the value already, except for buttons that show something
    /// else, which are corrected. An empty value clears the field. Hidden and read-only fields are set too, but passwords and paths of
    /// files are not. Rich text becomes plain text. Comments and other annotations in the file are ignored, so a file that has nothing else
    /// changes nothing. If a damaged document has several revisions, PdfPig may only find older versions of some fields, and the import
    /// goes on with these.
    /// </remarks>
    /// <exception cref="XmlException">The file is no XFDF file, or it is damaged. Nothing was changed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The file has another value for a text or choice field, and the document claims PDF/A, see <see cref="AllowPdfAViolations"/>.
    /// Nothing was changed.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The same, but PdfPig cannot read the metadata of the document, which may claim PDF/A. Nothing was changed.
    /// </exception>
    public IReadOnlyList<SkippedField> ImportXfdf(byte[] xfdf) =>
        CreateValueEditor().Import(Xfdf.Read(xfdf ?? throw new ArgumentNullException(nameof(xfdf))));

    /// <summary>
    /// Makes the form part of the page content: the appearance of every visible field is drawn onto its page, and the
    /// fields are removed, so the values can no longer be changed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Fields set in the same edit are flattened with their new values. Other annotations stay.
    /// </para>
    /// <para>
    /// This removes all fields, also those for signatures, whether they are signed or not. So flatten a form before it is signed
    /// for the first time, and before adding signature fields.
    /// </para>
    /// <para>
    /// Fields without an appearance are drawn first, and outdated ones too if the form leaves it to the viewer to draw its fields
    /// (<c>/NeedAppearances</c>), with the limits described at <see cref="SetFieldValue"/>. Radio and push buttons without an
    /// appearance are left out.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The edit is already signed or has a new signature field: both are form fields too, so flattening would remove them. Or a
    /// text or choice field has to be drawn, and the document claims PDF/A, see <see cref="AllowPdfAViolations"/>.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The document is damaged so that PdfPig cannot read or replace what this needs. Some of the pages may be flattened all the same.
    /// </exception>
    public void FlattenForm()
    {
        if (signature is not null)
        {
            throw new InvalidOperationException("The edit is already signed, and flattening the form would remove the signature. Flatten the form before signing.");
        }

        if (hasNewSignatureField)
        {
            throw new InvalidOperationException("Flattening the form would remove the signature field that was added in this edit. Flatten the form before adding it.");
        }

        Forms.Flatten();
        formEditor = null;
    }

    /// <summary>
    /// Signs the document when it is built, in a new signature field. The signature covers the whole document including the
    /// other changes of this edit; one signature per edit. To sign an empty field of the document, use <see cref="SignField"/>.
    /// </summary>
    /// <param name="signature">The signature.</param>
    /// <remarks>
    /// <para>
    /// Turn pages before signing: the text of a visible signature is upright for the rotation the page has when this is
    /// called. If the page is turned later, the signature turns with it.
    /// </para>
    /// <para>
    /// Some forms leave it to the viewer to draw their fields (<c>/NeedAppearances</c>), for example those made with
    /// LibreOffice. Acrobat and other viewers then may not show signatures. The first signature therefore ends this:
    /// fields whose appearance is missing or outdated are drawn as by <see cref="SetFieldValue"/>. Signing must not change
    /// what the document shows, though. If PlasticPdf cannot draw the form as viewers do, it stays as it is, and these viewers
    /// still may not show the signature. This is so, for example, with an amount that a script formats, characters outside
    /// Windows-1252, a symbol font, more text than the field has room for, or a radio button without an appearance, and if
    /// the document claims PDF/A, see <see cref="AllowPdfAViolations"/>. PdfPig's <c>AcroForm.NeedAppearances</c> of the signed
    /// document tells whether the form has stayed.
    /// </para>
    /// <para>
    /// If nobody has to fill in the form any more, call <see cref="FlattenForm"/> before the first signature. Its remarks say what
    /// the fields then look like.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// <see cref="PdfSignature.FieldName"/> is empty or has a period, or the document has no page <see cref="PdfSignature.PageNumber"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The edit is already signed, the field name is taken, or the signature is visible and the document claims PDF/A
    /// (its text would use a font that is not embedded; invisible signatures and those with an empty
    /// <see cref="PdfSignature.AppearanceText"/> keep PDF/A), see <see cref="AllowPdfAViolations"/>.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The document is damaged so that PdfPig cannot read or replace what this needs, or this version of .NET does not support what the
    /// signature needs, see <see cref="PdfSignature"/>.
    /// </exception>
    public void Sign(PdfSignature signature)
    {
        RequireFirstSignature(signature);
        this.signature = PendingSignature.SignNewField(objects, pageEditor, stampRenderer, signature, RequirePdfAConformance);
        formEditor?.Reload();
    }

    /// <summary>
    /// Signs the document like <see cref="Sign"/>, but in an empty signature field that it already has, or that was added
    /// with <see cref="AddSignatureField"/>.
    /// </summary>
    /// <param name="name">The field's fully qualified name, see <see cref="SetFieldValue"/>.</param>
    /// <param name="signature">
    /// The signature. The field has its own name, page and area, so <see cref="PdfSignature.FieldName"/>,
    /// <see cref="PdfSignature.PageNumber"/> and <see cref="PdfSignature.Area"/> must not be set. If the area is visible, so is
    /// the signature.
    /// </param>
    /// <remarks>
    /// <para>
    /// If the author of the field chose fields to lock when it is signed, the signature says so, and validators report later
    /// changes to them. What the author only recommends for the signature, such as its format, is not applied; set it yourself.
    /// Forms that leave it to the viewer to draw their fields are treated as described at <see cref="Sign"/>. Flattening such a
    /// form would remove the field, though: use <see cref="Sign"/> after that.
    /// </para>
    /// <para>
    /// PlasticPdf does not check whether the signatures that the document already has allow another one. The author can
    /// certify a document so that every change breaks the certification, and a signature can lock the field of the next one.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// The document has no signature field with this name, or the signature has a name, page or area for a new field.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The edit or the field is already signed, several fields have this name, the field requires a time stamp and the
    /// signature has no <see cref="PdfSignature.TimestampServer"/>, or the signature is visible and the document claims PDF/A,
    /// see <see cref="Sign"/>.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The field has requirements for its signature (required seed values) that PlasticPdf cannot check, for example a list of
    /// allowed reasons, or one of the reasons at <see cref="Sign"/>.
    /// </exception>
    public void SignField(string name, PdfSignature signature)
    {
        if (name is null)
        {
            throw new ArgumentNullException(nameof(name));
        }

        RequireFirstSignature(signature);
        this.signature = PendingSignature.SignExistingField(objects, pageEditor, stampRenderer, name, signature, RequirePdfAConformance);
        formEditor?.Reload();
    }

    /// <summary>
    /// Adds an empty signature field for someone else to sign, in a viewer or with <see cref="SignField"/>. A document can
    /// have several, one for each signer.
    /// </summary>
    /// <param name="name">The name of the field. It must not have a period.</param>
    /// <param name="pageNumber">The 1-based page number.</param>
    /// <param name="area">
    /// Where the signature will be shown, in the same coordinates as <see cref="PdfSignature.Area"/>. Without width and height,
    /// the field is invisible, and so will be the signature.
    /// </param>
    /// <remarks>
    /// Add the fields for all signers before the first one signs: after that, a new field is a change that validators may
    /// report. The page looks the same until the field is signed, but viewers in which it can be signed may mark it. Turn pages
    /// before adding fields, as with <see cref="Sign"/>.
    /// </remarks>
    /// <exception cref="ArgumentException">The name is empty or has a period, or the document has no such page.</exception>
    /// <exception cref="InvalidOperationException">The document already has a field with this name.</exception>
    /// <exception cref="NotSupportedException">The document is damaged so that PdfPig cannot read or replace what this needs.</exception>
    public void AddSignatureField(string name, int pageNumber, PdfRectangle area)
    {
        if (name is null)
        {
            throw new ArgumentNullException(nameof(name));
        }

        var page = pageEditor.GetPage(pageNumber);
        var fields = new SignatureFields(objects, pageEditor, stampRenderer);
        var fieldName = fields.ChooseName(name);
        fields.RequireReplaceable(page.Reference);
        fields.Add(fieldName, page, SignatureAppearance.ToUserSpace(page, area), text: null, signature: null);
        hasNewSignatureField = true;
        formEditor?.Reload();
    }

    /// <summary>Writes the original document followed by the incremental update.</summary>
    /// <returns>The bytes of the edited document.</returns>
    /// <remarks>
    /// With a signature that uses a time stamp server, this waits for it; prefer <see cref="BuildAsync(CancellationToken)"/>.
    /// Prefer that also if the private key needs the UI thread, for example to ask for a PIN: here, the key signs on
    /// another thread while the calling thread waits.
    /// </remarks>
    public byte[] Build() => signature is null ? builder.Build() : Task.Run(() => BuildAsync()).GetAwaiter().GetResult();

    /// <summary>Writes the original document followed by the incremental update to a stream.</summary>
    /// <param name="output">The stream to write to.</param>
    /// <remarks>
    /// With a signature that uses a time stamp server, this waits for it; prefer <see cref="BuildAsync(Stream, CancellationToken)"/>.
    /// Prefer that also if the private key needs the UI thread, for example to ask for a PIN: here, the key signs on
    /// another thread while the calling thread waits.
    /// </remarks>
    public void Build(Stream output)
    {
        if (signature is null)
        {
            builder.Build(output);
            return;
        }

        var pdf = Build();
        output.Write(pdf, 0, pdf.Length);
    }

    /// <summary>Writes the original document followed by the incremental update, signing it if requested.</summary>
    /// <param name="cancellationToken">Cancels the request to a time stamp server.</param>
    /// <returns>The bytes of the edited document.</returns>
    public async Task<byte[]> BuildAsync(CancellationToken cancellationToken = default)
    {
        if (signature is not { } pending)
        {
            return builder.Build();
        }

        PrepareForm();

        // A signature larger than the room reserved for it makes the update be written once more with enough room.
        for (var attempt = 0; ; attempt++)
        {
            var pdf = builder.Build();
            var contents = pending.FillByteRange(pdf);
            var signed = new byte[pdf.Length - (contents.End - contents.Start)];
            Buffer.BlockCopy(pdf, 0, signed, 0, contents.Start);
            Buffer.BlockCopy(pdf, contents.End, signed, contents.Start, pdf.Length - contents.End);

            var cms = await CmsSignature.CreateAsync(signed, pending.Signature, pending.Format, pending.SigningTime, cancellationToken).ConfigureAwait(false);
            if (cms.Length <= pending.ContentsLength)
            {
                PendingSignature.FillContents(pdf, contents, cms);
                return pdf;
            }

            if (attempt > 0)
            {
                throw new InvalidOperationException("The signature does not fit into the room reserved for it.");
            }

            pending.Enlarge(cms.Length + 2048);
        }
    }

    /// <summary>Writes the original document followed by the incremental update to a stream, signing it if requested.</summary>
    /// <param name="output">The stream to write to.</param>
    /// <param name="cancellationToken">Cancels the request to a time stamp server and the writing.</param>
    /// <returns>A task that completes when the document is written.</returns>
    public async Task BuildAsync(Stream output, CancellationToken cancellationToken = default)
    {
        if (output is null)
        {
            throw new ArgumentNullException(nameof(output));
        }

        var pdf = await BuildAsync(cancellationToken).ConfigureAwait(false);
        await output.WriteAsync(pdf, 0, pdf.Length, cancellationToken).ConfigureAwait(false);
    }

    private void RequireFirstSignature(PdfSignature signature)
    {
        if (signature is null)
        {
            throw new ArgumentNullException(nameof(signature));
        }

        if (this.signature is not null)
        {
            throw new InvalidOperationException("The edit is already signed. Sign the result again for a further signature.");
        }
    }

    /// <summary>
    /// Lets viewers show the signature if it is the first one, see <see cref="Sign"/>. PDF/A does not allow the text that this may
    /// need. Only done when the document is built, as fields can also be set after signing.
    /// </summary>
    private void PrepareForm()
    {
        try
        {
            if (RequiredPdfA is null)
            {
                Forms.DrawRequestedAppearances();
            }
        }
        catch (Exception)
        {
            // The signature does not need this, so damaged fields or metadata must not prevent it. Viewers then still draw the fields,
            // as the request for that goes last.
        }
    }

    /// <summary>The PDF/A level changes have to keep; <c>null</c> if the document claims none or may be violated.</summary>
    private PdfAIdentification? RequiredPdfA => AllowPdfAViolations ? null : pdfA.Value;

    private FormEditor Forms => formEditor ??= new FormEditor(objects, pageEditor, stampRenderer, RequirePdfAConformance, drawnFields);

    /// <summary>Exchanges the values of all fields that PdfPig can read, also if other parts of the document are damaged.</summary>
    private FormEditor CreateValueEditor() =>
        new(objects.IgnoringDamage(), pageEditor, stampRenderer, RequirePdfAConformance, drawnFields);

    /// <summary>
    /// Refuses a change that writes text with a font that is not embedded, if the document claims PDF/A and
    /// <see cref="AllowPdfAViolations"/> is not set.
    /// </summary>
    /// <param name="change">What would be written, for the message, for example "A stamp".</param>
    internal void RequirePdfAConformance(string change)
    {
        if (RequiredPdfA is not { } identification)
        {
            return;
        }

        throw new InvalidOperationException(
            $"The document is {identification}. {change} would be written with a standard font that PlasticPdf cannot embed yet, " +
            $"and PDF/A requires all fonts to be embedded, so the document would no longer be {identification}. " +
            $"Set {nameof(PdfEditor)}.{nameof(AllowPdfAViolations)} to make the change anyway.");
    }

    private IReadOnlyList<int> SelectPages(int[] pageNumbers)
    {
        if (pageNumbers is null || pageNumbers.Length == 0)
        {
            return Enumerable.Range(1, NumberOfPages).ToList();
        }

        foreach (var pageNumber in pageNumbers)
        {
            if (pageNumber < 1 || pageNumber > NumberOfPages)
            {
                throw new ArgumentOutOfRangeException(nameof(pageNumbers), pageNumber, $"The document has {NumberOfPages} pages.");
            }
        }

        return pageNumbers.Distinct().ToList();
    }
}
