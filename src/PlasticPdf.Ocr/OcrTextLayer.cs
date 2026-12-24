using PlasticPdf.Ocr.Internal;
using RapidOcrNet;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Geometry;
using UglyToad.PdfPig.Rendering.Skia;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;

namespace PlasticPdf.Ocr;

/// <summary>
/// Makes scans searchable: PdfPig.Rendering.Skia renders the pages, RapidOcrNet recognizes their text, and
/// <see cref="PdfEditor.AddTextLayer"/> adds it to the document as invisible text.
/// </summary>
/// <example>
/// <code>
/// using var document = PdfDocument.Open("scan.pdf");
/// var editor = new PdfEditor(document);
/// editor.AddOcrTextLayer();
/// File.WriteAllBytes("searchable.pdf", editor.Build());
/// </code>
/// </example>
public static class OcrTextLayer
{
    private const double DefaultResolution = 300;

    /// <summary>The longest side of a page's image in pixels, unless a resolution is given: enough for A3 with 300 dpi.</summary>
    private const double MaxImageSide = 5000;

    // How sure RapidOcrNet has to be that a line is upside down. With its default of 0.9, it turns some short lines that are
    // upright, and reads 890 as 068, for example. 0.95 avoids more than half of these mistakes and costs few of the lines
    // that really are upside down. MostAngle is no way out: all lines that run in another direction than most are lost then.
    private static readonly RapidOcrOptions DefaultOptions = RapidOcrOptions.Default with { ClsThresh = 0.95f };

    /// <summary>
    /// The models for languages with Latin script that come with RapidOcrNet, in the folder of the application.
    /// </summary>
    /// <remarks>
    /// <c>RapidOcr.InitModels()</c> uses the same models but looks for them in the current directory, which is often a
    /// different one, for example with <c>dotnet run</c> or in a Windows service.
    /// </remarks>
    public static RapidOcrModelSet BundledModels { get; } = RapidOcrModelSet.PPOCRv5Latin with
    {
        DetModelPath = InApplicationFolder(RapidOcrModelSet.PPOCRv5Latin.DetModelPath),
        ClsModelPath = InApplicationFolder(RapidOcrModelSet.PPOCRv5Latin.ClsModelPath),
        RecModelPath = InApplicationFolder(RapidOcrModelSet.PPOCRv5Latin.RecModelPath),
        KeysPath = InApplicationFolder(RapidOcrModelSet.PPOCRv5Latin.KeysPath),
    };

    /// <summary>
    /// Recognizes the text of pages in a language with Latin script and adds it as invisible text, so that it can be
    /// searched, selected, copied and read with PdfPig.
    /// </summary>
    /// <param name="editor">The editor of the document.</param>
    /// <param name="pageNumbers">The 1-based page numbers; all pages that have no text yet when none are given.</param>
    /// <returns>The number of words added.</returns>
    /// <remarks>
    /// This loads the <see cref="BundledModels"/> every time. For several documents, other models or other options, use
    /// the overload that takes a <see cref="RapidOcr"/>.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The document would no longer conform to the PDF/A level it claims, see <see cref="PdfEditor.AddTextLayer"/>.
    /// </exception>
    public static int AddOcrTextLayer(this PdfEditor editor, params int[] pageNumbers)
    {
        using var ocr = new RapidOcr();
        ocr.InitModels(BundledModels);
        return editor.AddOcrTextLayer(ocr, pageNumbers: pageNumbers);
    }

    /// <summary>
    /// Recognizes the text of pages and adds it as invisible text, so that it can be searched, selected, copied and read
    /// with PdfPig.
    /// </summary>
    /// <param name="editor">The editor of the document.</param>
    /// <param name="ocr">The text recognition, with its models loaded, for example <see cref="BundledModels"/>.</param>
    /// <param name="options">
    /// The options of the recognition. Default: <see cref="RapidOcrOptions.Default"/> with a
    /// <see cref="RapidOcrOptions.ClsThresh"/> of 0.95, so that fewer short lines are taken for upside down.
    /// </param>
    /// <param name="resolution">
    /// The resolution in dpi in which the pages are rendered for the recognition. Default: 300, or less for pages larger
    /// than A3, so that the images do not get too large.
    /// </param>
    /// <param name="cancellationToken">Cancels the recognition. Pages that are done keep their text.</param>
    /// <param name="pageNumbers">The 1-based page numbers; all pages that have no text yet when none are given.</param>
    /// <returns>The number of words added.</returns>
    /// <remarks>
    /// <para>
    /// On pages that already have text, words are only added where there is none, for example in an image between
    /// paragraphs. The pages are recognized as they are in <see cref="PdfEditor.Document"/>, without the changes of this
    /// edit. Comments, stamps and form fields are not part of a page, so their text is left out.
    /// </para>
    /// <para>
    /// The words are in the order in which RapidOcrNet gives the lines: from top to bottom. On pages with several columns,
    /// the lines of the columns alternate; the layout analysis of PdfPig can tell them apart.
    /// </para>
    /// <para>
    /// On Linux, pages with visible text whose font is not embedded can only be recognized if a font is installed, for
    /// example with the package <c>fonts-liberation</c>. Scans do not need one.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The document would no longer conform to the PDF/A level it claims, see <see cref="PdfEditor.AddTextLayer"/>.
    /// </exception>
    public static int AddOcrTextLayer(
        this PdfEditor editor,
        RapidOcr ocr,
        RapidOcrOptions? options = null,
        double? resolution = null,
        CancellationToken cancellationToken = default,
        params int[] pageNumbers)
    {
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(ocr);
        ArgumentNullException.ThrowIfNull(pageNumbers);
        if (resolution is not (null or > 0))
        {
            throw new ArgumentOutOfRangeException(nameof(resolution), resolution, "The resolution must be greater than 0.");
        }

        // Before the first page is recognized, which takes a while.
        foreach (var pageNumber in pageNumbers)
        {
            if (pageNumber < 1 || pageNumber > editor.NumberOfPages)
            {
                throw new ArgumentOutOfRangeException(nameof(pageNumbers), pageNumber, $"The document has {editor.NumberOfPages} pages.");
            }
        }

        options = (options ?? DefaultOptions) with { ReturnWordBox = true, ReturnSingleCharBox = false };

        // Opened with the filters for JPEG 2000 and JBIG2 images. Without them, which is the default of PdfPig, pages with
        // such scans would be rendered empty.
        using var document = PdfDocument.Open(CopyWithoutAnnotations(editor.Document), SkiaRenderingParsingOptions.Instance);
        document.AddSkiaPageFactory();

        var count = 0;
        foreach (var pageNumber in pageNumbers.Length > 0 ? pageNumbers.Distinct() : Enumerable.Range(1, editor.NumberOfPages))
        {
            var page = document.GetPage(pageNumber, cancellationToken);
            var letters = page.Letters.Where(x => !string.IsNullOrWhiteSpace(x.Value)).Select(x => x.BoundingBox.Centroid).ToList();
            if (pageNumbers.Length == 0 && letters.Count > 0)
            {
                continue;
            }

            var scale = (float)(resolution / 72 ?? Math.Min(DefaultResolution / 72, MaxImageSide / Math.Max(page.Width, page.Height)));
            using var image = document.GetPageAsSKBitmap(pageNumber, scale, SKColors.White);
            var words = PageRecognizer
                .Recognize(image, ocr, options, x => new PdfPoint(x.X / scale, page.Height - x.Y / scale), cancellationToken)
                .Where(word => !letters.Any(letter => word.Area.Contains(letter)))
                .ToList();
            editor.AddTextLayer(pageNumber, words);
            count += words.Count;
        }

        return count;
    }

    /// <summary>Comments, stamps and form fields are not part of the page, so their text must not get into its text layer.</summary>
    private static byte[] CopyWithoutAnnotations(PdfDocument document)
    {
        var copy = new PdfIncrementalUpdateBuilder(document);
        for (var pageNumber = 1; pageNumber <= document.NumberOfPages; pageNumber++)
        {
            var page = document.Structure.Catalog.GetPageNode(pageNumber);
            if (page.NodeDictionary.ContainsKey(NameToken.Annots))
            {
                copy.ReplaceObject(page.Reference, page.NodeDictionary.Without(NameToken.Annots));
            }
        }

        return copy.Build();
    }

    private static string InApplicationFolder(string path) => Path.Combine(AppContext.BaseDirectory, path);
}
