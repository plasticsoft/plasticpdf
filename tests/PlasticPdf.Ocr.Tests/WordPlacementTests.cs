using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;

namespace PlasticPdf.Ocr.Tests;

/// <summary>The words are where the scan shows them, however the paper was put into the scanner.</summary>
public sealed class WordPlacementTests(OcrModels models) : IClassFixture<OcrModels>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(0, 0)]
    [InlineData(90, 0)]
    [InlineData(180, 0)]
    [InlineData(270, 0)]
    [InlineData(0, 90)]
    [InlineData(0, 180)]
    [InlineData(270, 90)]
    [InlineData(90, 270)]
    public void AddOcrTextLayer_PutsTheWordsOntoTheScan(int imageRotation, int pageRotation)
    {
        var input = TextLayer.Edit(Scan.Create(imageRotation), e => e.SetPageRotation(1, pageRotation));

        var result = TextLayer.Edit(input, e => Assert.Equal(Scan.Words.Count, e.AddOcrTextLayer(models.Ocr, cancellationToken: Token)));

        TextLayer.AssertWords(result, x => Scan.GetCenter(x, imageRotation, pageRotation: pageRotation), imageRotation + pageRotation);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void AddOcrTextLayer_ReadsLinesThatRunInAnotherDirectionThanMost(int degrees)
    {
        var result = TextLayer.Edit(Scan.CreateWithTurnedCopy(degrees), e => e.AddOcrTextLayer(models.Ocr, cancellationToken: Token));

        using var document = PdfDocument.Open(result);
        var words = TextLayer.GetWords(document.GetPage(1, Token)).ToLookup(x => ((int)Math.Round(-x.Rotation) + 360) % 360, x => x.Text);
        Assert.Equal(Scan.Words.Concat(Scan.Words).Select(x => x.Text).Order(), words[0].Order());
        Assert.Equal(Scan.Words.Select(x => x.Text).Order(), words[degrees].Order());
    }

    [Fact]
    public void AddOcrTextLayer_OnACroppedPage_PutsTheWordsOntoTheScan()
    {
        using var document = PdfDocument.Open(Scan.Create());
        var page = document.Structure.Catalog.GetPageNode(1);
        var update = new PdfIncrementalUpdateBuilder(document);
        update.ReplaceObject(page.Reference, page.NodeDictionary.With(
            NameToken.CropBox,
            new ArrayToken([new NumericToken(20), new NumericToken(10), new NumericToken(500), new NumericToken(320)])));

        var result = TextLayer.Edit(update.Build(), e => e.AddOcrTextLayer(models.Ocr, cancellationToken: Token));

        TextLayer.AssertWords(result, x => Scan.GetCenter(x).Translate(-20, -10), 0);
    }

    [Theory]
    [InlineData(0.2f)]
    [InlineData(1)]
    [InlineData(-1)]
    [InlineData(8)]
    public void AddOcrTextLayer_OnATiltedScan_GivesWordsPdfPigCanRead(float degrees)
    {
        var result = TextLayer.Edit(Scan.Create(degrees), e => e.AddOcrTextLayer(models.Ocr, cancellationToken: Token));

        TextLayer.AssertWords(result, x => Scan.GetCenter(x, degrees), 0);
        using var document = PdfDocument.Open(result);
        Assert.Equal(Scan.Words.Select(x => x.Text).Order(), document.GetPage(1, Token).GetWords().Select(x => x.Text).Order());
    }

    [Fact]
    public void AddOcrTextLayer_OnAVeryTiltedScan_TiltsTheWords()
    {
        var result = TextLayer.Edit(Scan.Create(20), e => e.AddOcrTextLayer(models.Ocr, cancellationToken: Token));

        TextLayer.AssertWords(result, x => Scan.GetCenter(x, 20), 20);
    }

    [Fact]
    public void AddOcrTextLayer_LeavesASpaceBetweenTheWords()
    {
        var result = TextLayer.Edit(Scan.Create(), e => e.AddOcrTextLayer(models.Ocr, cancellationToken: Token));

        using var document = PdfDocument.Open(result);
        var words = document.GetPage(1, Token).GetWords().Select(x => (Box: x.BoundingBox, x.Letters[0].PointSize)).ToList();
        Assert.All(words.Zip(words.Skip(1)).Where(x => x.First.Box.Bottom < x.Second.Box.Top && x.First.Box.Left < x.Second.Box.Left), x =>
            Assert.True(x.Second.Box.Left - x.First.Box.Right > 0.1 * x.First.PointSize));
    }
}
