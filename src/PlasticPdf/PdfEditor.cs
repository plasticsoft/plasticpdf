using PlasticPdf.Internal;
using PlasticPdf.Stamping;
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
    }

    /// <summary>The document being edited.</summary>
    public PdfDocument Document { get; }

    /// <summary>The number of pages.</summary>
    public int NumberOfPages => pageEditor.Count;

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

    /// <summary>Writes the original document followed by the incremental update.</summary>
    /// <returns>The bytes of the edited document.</returns>
    public byte[] Build() => builder.Build();

    /// <summary>Writes the original document followed by the incremental update to a stream.</summary>
    /// <param name="output">The stream to write to.</param>
    public void Build(Stream output) => builder.Build(output);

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
