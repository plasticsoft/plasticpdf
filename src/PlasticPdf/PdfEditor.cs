using PlasticPdf.Forms;
using PlasticPdf.Internal;
using PlasticPdf.Signing;
using PlasticPdf.Stamping;
using PlasticPdf.TextLayers;
using UglyToad.PdfPig;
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
    private FormEditor? formEditor;
    private PendingSignature? signature;

    /// <summary>Starts editing a document. The document must stay open until <see cref="Build()"/> was called.</summary>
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
    /// options, by export value or displayed text; for a radio button group the name of one of its buttons; for a
    /// check box the name of its "on" state, or <c>Off</c>.
    /// </param>
    /// <remarks>
    /// Appearances are written with the standard font closest to the field's font; characters outside Windows-1252
    /// show as <c>?</c> there, while the field's value keeps them. As that font is not embedded, text and choice fields
    /// of PDF/A documents are refused, see <see cref="AllowPdfAViolations"/>. The XFA part of a hybrid form is removed, so that
    /// viewers do not show its old data.
    /// </remarks>
    /// <exception cref="ArgumentException">There is no such field, or the value is not one of its options.</exception>
    public void SetFieldValue(string name, string value) => Forms.SetValue(name, value);

    /// <summary>Checks or clears a check box.</summary>
    /// <param name="name">The field's fully qualified name, see <see cref="SetFieldValue"/>.</param>
    /// <param name="isChecked">Whether the box is checked.</param>
    /// <exception cref="ArgumentException">There is no such field, or it is not a check box.</exception>
    public void SetCheckBox(string name, bool isChecked) => Forms.SetCheckBox(name, isChecked);

    /// <summary>
    /// Makes the form part of the page content: the appearance of every visible field is drawn onto its page, and the
    /// fields are removed, so the values can no longer be changed.
    /// </summary>
    /// <remarks>
    /// Fields set in the same edit are flattened with their new values. Other annotations stay. To sign in the same edit,
    /// flatten first.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The edit is already signed: a signature is a form field too, so flattening would remove it.
    /// </exception>
    public void FlattenForm()
    {
        if (signature is not null)
        {
            throw new InvalidOperationException("The edit is already signed, and flattening the form would remove the signature. Flatten the form before signing.");
        }

        Forms.Flatten();
    }

    /// <summary>
    /// Signs the document when it is built. The signature covers the whole document including the other changes of
    /// this edit; one signature per edit.
    /// </summary>
    /// <param name="signature">The signature.</param>
    /// <remarks>
    /// Turn pages before signing: the text of a visible signature is upright for the rotation the page has when this is
    /// called. If the page is turned later, the signature turns with it.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The edit is already signed, the field name is taken, or the signature is visible and the document claims PDF/A
    /// (its text would use a font that is not embedded; invisible signatures keep PDF/A), see <see cref="AllowPdfAViolations"/>.
    /// </exception>
    public void Sign(PdfSignature signature)
    {
        if (signature is null)
        {
            throw new ArgumentNullException(nameof(signature));
        }

        if (this.signature is not null)
        {
            throw new InvalidOperationException("The edit is already signed. Sign the result again for a further signature.");
        }

        if (signature.Area is not null)
        {
            RequirePdfAConformance("A visible signature");
        }

        this.signature = PendingSignature.Add(objects, pageEditor, stampRenderer, signature);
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

    /// <summary>The PDF/A level changes have to keep; <c>null</c> if the document claims none or may be violated.</summary>
    private PdfAIdentification? RequiredPdfA => AllowPdfAViolations ? null : pdfA.Value;

    private FormEditor Forms => formEditor ??= new FormEditor(objects, pageEditor, stampRenderer, RequirePdfAConformance);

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
