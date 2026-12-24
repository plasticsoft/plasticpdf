using PlasticPdf.Ocr.Internal;
using RapidOcrNet;
using SkiaSharp;
using UglyToad.PdfPig.Core;

namespace PlasticPdf.Ocr.Tests;

/// <summary>What the models that come with RapidOcrNet do not recognize, and so the scan does not show.</summary>
public sealed class PageRecognizerTests
{
    [Fact]
    public void CreateWords_KeepsLinesWithEastAsianCharactersTogether()
    {
        // RapidOcrNet gives a box per character there.
        var result = Result(Line("你好PDF", 0, Word("你", 0, 40), Word("好", 40, 80), Word("PDF", 80, 160)));

        var word = Assert.Single(PageRecognizer.CreateWords(result, x => new PdfPoint(x.X, 100 - x.Y)));

        Assert.Equal("你好PDF", word.Text);
        Assert.Equal((0, 160), (word.Area.Left, word.Area.Right));

        // Two characters as wide as high, and three letters, which are 2 wide together.
        Assert.Equal(160 / 4.0 * 0.925, word.Area.Height, 1.0);
    }

    [Fact]
    public void CreateWords_WithoutWordBoxes_GivesLines()
    {
        var word = Assert.Single(PageRecognizer.CreateWords(Result(Line("two words", 0)), x => new PdfPoint(x.X, 100 - x.Y)));

        Assert.Equal("two words", word.Text);
    }

    [Fact]
    public void CreateWords_GivesTheDirectionOfTheText_ForEveryWayRapidOcrNetTurnedTheLine()
    {
        PdfPoint ToPage(SKPoint point) => new(point.X, 100 - point.Y);
        TextBlock High(int angleIndex) => new()
        {
            Text = "word",
            BoxPoints = [new(0, 0), new(20, 0), new(20, 80), new(0, 80)],
            AngleIndex = angleIndex,
            Chars = null,
            CharScores = null,
        };

        var words = PageRecognizer.CreateWords(Result(Line("word", 0), Line("word", 1), High(0), High(1)), ToPage);

        Assert.Equal([0, 180, 90, -90], words.Select(x => Math.Round(x.Area.Rotation)).Select(x => x == -180 ? 180 : x));
    }

    private static OcrResult Result(params TextBlock[] lines) => new() { TextBlocks = lines, StrRes = "" };

    private static TextBlock Line(string text, int angleIndex, params WordBox[] words) => new()
    {
        Text = text,
        BoxPoints = Box(0, 160),
        AngleIndex = angleIndex,
        WordResults = words,
        Chars = null,
        CharScores = null,
    };

    private static WordBox Word(string text, int left, int right) => new() { Text = text, BoxPoints = Box(left, right), Score = 1 };

    private static SKPointI[] Box(int left, int right) => [new(left, 20), new(right, 20), new(right, 80), new(left, 80)];
}
