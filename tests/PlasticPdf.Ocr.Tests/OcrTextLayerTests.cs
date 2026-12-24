using PlasticPdf.TextLayers;
using RapidOcrNet;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Rendering.Skia;
using UglyToad.PdfPig.Writer;

namespace PlasticPdf.Ocr.Tests;

public sealed class OcrTextLayerTests(OcrModels models) : IClassFixture<OcrModels>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void AddOcrTextLayer_DoesNotChangeHowThePageLooks()
    {
        var input = Scan.Create();

        var result = TextLayer.Edit(input, e => e.AddOcrTextLayer(models.Ocr, cancellationToken: Token));

        using var before = Render(input);
        using var after = Render(result);
        Assert.Contains(before.Pixels, x => x.Red < 100);
        Assert.Equal(before.Bytes, after.Bytes);
    }

    [Fact]
    public void AddOcrTextLayer_ReadsJpeg2000_ThoughTheDocumentWasOpenedWithoutItsFilter()
    {
        var result = TextLayer.Edit(Scan.CreateJpeg2000(), e => Assert.Equal(Scan.Words.Count, e.AddOcrTextLayer(models.Ocr, cancellationToken: Token)));

        using var document = PdfDocument.Open(result);
        Assert.Equal(Scan.Words.Select(x => x.Text), TextLayer.GetWords(document.GetPage(1, Token)).Select(x => x.Text));
    }

    [Fact]
    public void AddOcrTextLayer_WithoutPageNumbers_SkipsPagesThatHaveText()
    {
        var input = TextLayer.Edit(Scan.Create(pages: 3), e => e.AddTextFooter("Page {page}", pageNumbers: 2));

        var result = TextLayer.Edit(input, e => Assert.Equal(2 * Scan.Words.Count, e.AddOcrTextLayer(models.Ocr, cancellationToken: Token)));

        using var document = PdfDocument.Open(result);
        Assert.StartsWith("Invoice 4711 ", document.GetPage(1, Token).Text);
        Assert.Equal("Page 2", document.GetPage(2, Token).Text);
        Assert.StartsWith("Invoice 4711 ", document.GetPage(3, Token).Text);
    }

    [Fact]
    public void AddOcrTextLayer_OnPagesThatHaveText_AddsWordsWhereThereIsNone()
    {
        // The first line already has a text layer.
        var invoice = Scan.GetCenter(Scan.Words[0].Box);
        var number = Scan.GetCenter(Scan.Words[1].Box);
        var input = TextLayer.Edit(Scan.Create(pages: 2), e => e.AddTextLayer(1,
        [
            new TextLayerWord("Rechnung", new PdfRectangle(invoice.X - 40, invoice.Y - 10, invoice.X + 40, invoice.Y + 10)),
            new TextLayerWord("0815", new PdfRectangle(number.X - 25, number.Y - 10, number.X + 25, number.Y + 10)),
        ]));

        var once = TextLayer.Edit(input, e => Assert.Equal(Scan.Words.Count - 2, e.AddOcrTextLayer(models.Ocr, cancellationToken: Token, pageNumbers: [1, 1])));
        var twice = TextLayer.Edit(once, e => Assert.Equal(0, e.AddOcrTextLayer(models.Ocr, cancellationToken: Token, pageNumbers: 1)));

        using var document = PdfDocument.Open(twice);
        Assert.Equal(
            Scan.Words.Skip(2).Select(x => x.Text).Concat(["Rechnung", "0815"]).Order(),
            document.GetPage(1, Token).Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Order());
        Assert.Empty(document.GetPage(2, Token).Text);
    }

    [Fact]
    public void AddOcrTextLayer_DoesNotRepeatVisibleText()
    {
        Assert.SkipUnless(SKTypeface.Default.GlyphCount > 0, "The font of the text is not embedded, and there is none installed to render it with.");
        var input = TextLayer.Edit(Scan.Create(), e => e.AddTextFooter("Page {page} of the scan", margin: 10));

        var result = TextLayer.Edit(input, e => Assert.Equal(Scan.Words.Count, e.AddOcrTextLayer(models.Ocr, cancellationToken: Token, pageNumbers: 1)));

        using var document = PdfDocument.Open(result);
        Assert.Single(document.GetPage(1, Token).GetWords(), x => x.Text == "Page");
    }

    [Fact]
    public void AddOcrTextLayer_LeavesOutAnnotations_WhichAreNotPartOfThePage()
    {
        TextLayer.Edit(Scan.CreateJpeg2000(inAnnotation: true), e => Assert.Equal(0, e.AddOcrTextLayer(models.Ocr, cancellationToken: Token)));
    }

    [Fact]
    public void AddOcrTextLayer_WithTheBundledModels_NeedsNothingElse()
    {
        Assert.True(File.Exists(OcrTextLayer.BundledModels.RecModelPath));

        var result = TextLayer.Edit(Scan.Create(), e => Assert.Equal(Scan.Words.Count, e.AddOcrTextLayer()));

        TextLayer.AssertWords(result, x => Scan.GetCenter(x), 0);
    }

    [Fact]
    public void AddOcrTextLayer_OnAHugePage_LimitsTheImage()
    {
        // 14,000 points are 5 meters: 58,000 pixels with 300 dpi. Such pages are made from photos with 72 dpi, for example.
        var result = TextLayer.Edit(Scan.Create(scale: 25), e => Assert.Equal(Scan.Words.Count, e.AddOcrTextLayer(models.Ocr, cancellationToken: Token)));

        TextLayer.AssertWords(result, x => Scan.GetCenter(x, scale: 25), 0, scale: 25);
    }

    [Fact]
    public void AddOcrTextLayer_OnAnEmptyPage_AddsNothing()
    {
        var builder = new PdfDocumentBuilder();
        builder.AddPage(PageSize.A6);

        var result = TextLayer.Edit(builder.Build(), e => Assert.Equal(0, e.AddOcrTextLayer(models.Ocr, cancellationToken: Token)));

        using var document = PdfDocument.Open(result);
        Assert.Empty(document.GetPage(1, Token).Letters);
    }

    [Fact]
    public void AddOcrTextLayer_ChecksItsArgumentsBeforeTheRecognition()
    {
        using var document = PdfDocument.Open(Scan.Create());
        var editor = new PdfEditor(document);
        using var withoutModels = new RapidOcr();

        Assert.Throws<ArgumentOutOfRangeException>("pageNumbers", () => editor.AddOcrTextLayer(withoutModels, cancellationToken: Token, pageNumbers: [1, 2]));
        Assert.Throws<ArgumentOutOfRangeException>("resolution", () => editor.AddOcrTextLayer(withoutModels, resolution: 0, cancellationToken: Token));
        Assert.Throws<ArgumentNullException>("ocr", () => editor.AddOcrTextLayer(ocr: null!, cancellationToken: Token));
    }

    [Fact]
    public void AddOcrTextLayer_CanBeCanceled()
    {
        using var document = PdfDocument.Open(Scan.Create());
        var editor = new PdfEditor(document);

        Assert.ThrowsAny<OperationCanceledException>(() => editor.AddOcrTextLayer(models.Ocr, cancellationToken: new CancellationToken(canceled: true)));
    }

    private static SKBitmap Render(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf, SkiaRenderingParsingOptions.Instance);
        document.AddSkiaPageFactory();
        return document.GetPageAsSKBitmap(1, 2, SKColors.White);
    }
}
