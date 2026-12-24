using PlasticPdf.TextLayers;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics.Operations.TextObjects;
using UglyToad.PdfPig.Graphics.Operations.TextShowing;
using UglyToad.PdfPig.Tokens;

namespace PlasticPdf.Tests;

public sealed class TextLayerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(0, false)]
    [InlineData(90, false)]
    [InlineData(180, false)]
    [InlineData(270, false)]
    [InlineData(0, true)]
    [InlineData(90, true)]
    [InlineData(180, true)]
    [InlineData(270, true)]
    public void AddTextLayer_PutsEveryWordIntoItsArea(int rotation, bool cropped)
    {
        var input = TestDocuments.WithPages(1);
        if (cropped)
        {
            input = TestDocuments.WithCropBox(input, new PdfRectangle(30, 40, 560, 800));
        }

        input = Edit(input, e => e.SetPageRotation(1, rotation));
        var hello = new TextLayerWord("Hello", new PdfRectangle(100, 200, 180, 220));
        var wide = new TextLayerWord("ii", new PdfRectangle(190, 200, 290, 220));

        var result = Edit(input, e => e.AddTextLayer(1, [hello, wide]));

        AssertInArea(hello, LayerLetters(result).Where(x => "Helo".Contains(x.Value)));
        AssertInArea(wide, LayerLetters(result).Where(x => x.Value == "i"));
    }

    [Fact]
    public void AddTextLayer_IsInvisibleAndKeepsTheOtherText()
    {
        var result = Edit(TestDocuments.WithPages(1), e => e.AddTextLayer(1, [new TextLayerWord("Scan", new PdfRectangle(100, 200, 180, 220))]));

        using var document = PdfDocument.Open(result);
        var letters = document.GetPage(1, Token).Letters;
        Assert.All(letters.Where(x => "Scan".Contains(x.Value)), x => Assert.Equal(TextRenderingMode.Neither, x.RenderingMode));
        var body = letters.Where(x => x.RenderingMode == TextRenderingMode.Fill).ToList();
        Assert.Equal("Body 1", string.Concat(body.Select(x => x.Value)));
        Assert.All(body, x => Assert.Equal(12, x.FontSize));
    }

    [Fact]
    public void AddTextLayer_SeparatesWords()
    {
        // The areas touch each other, so only a space can tell the words apart.
        var result = Edit(TestDocuments.WithPages(1), e => e.AddTextLayer(1,
        [
            new TextLayerWord("two", new PdfRectangle(100, 200, 130, 212)),
            new TextLayerWord("words", new PdfRectangle(130, 200, 180, 212)),
            new TextLayerWord(" a  whole\tline\n", new PdfRectangle(100, 180, 180, 192)),
        ]));

        using var document = PdfDocument.Open(result);
        var page = document.GetPage(1, Token);
        Assert.Contains("two words a whole line ", page.Text);
        Assert.Equal(["two", "words", "a", "whole", "line"], page.GetWords().Select(x => x.Text).Where(x => x is not ("Body" or "1")));
    }

    [Fact]
    public void AddTextLayer_KeepsCharactersOfAllScripts()
    {
        string[] texts = ["Größe", "Łódź", "Čeština", "ığdır", "Tiếng", "Привет", "Αθήνα", "ΩΔµ", "你好世界", "€42", "x→y", "∖⌈❶", "a😀b"];

        var result = Edit(TestDocuments.WithPages(1), e => e.AddTextLayer(1, texts.Select((x, i) =>
            new TextLayerWord(x, new PdfRectangle(100, 700 - i * 30, 200, 715 - i * 30)))));

        using var document = PdfDocument.Open(result);
        var words = document.GetPage(1, Token).GetWords().Where(x => x.BoundingBox.Bottom < 720).ToList();
        Assert.Equal(texts, words.Select(x => x.Text));
        Assert.All(words, x => Assert.Equal(100, x.Letters[0].StartBaseLine.X, 0.05));
        Assert.All(words, x => Assert.Equal(200, x.Letters[x.Letters.Count - 1].EndBaseLine.X, 0.05));
        Assert.All(words, x => Assert.InRange(x.BoundingBox.Height, 5, 17));
    }

    [Fact]
    public void AddTextLayer_WithMoreCharactersThanAFontHas_UsesFurtherFonts()
    {
        // 700 characters, 10 per word: 22 words fill a font.
        var words = Enumerable.Range(0, 70)
            .Select(i => new TextLayerWord(Characters(i * 10, 10), new PdfRectangle(100, 780 - i * 11, 200, 790 - i * 11)))
            .ToList();

        var result = Edit(TestDocuments.WithPages(1), e => e.AddTextLayer(1, words));

        using var document = PdfDocument.Open(result);
        Assert.Contains(string.Concat(words.Select(x => x.Text + " ")), document.GetPage(1, Token).Text);
        Assert.Equal(4, LayerFonts(document, 1).Count);
    }

    [Fact]
    public void AddTextLayer_WritesAWordInOnePiece()
    {
        // The first two words fill a font each, the third has characters of both. Chrome does not find single characters
        // that are written on their own.
        var texts = new[] { Characters(0, 223), Characters(223, 223), Characters(0, 1) + Characters(223, 1) + Characters(1, 1) };

        var result = Edit(TestDocuments.WithPages(1), e => e.AddTextLayer(1, texts.Select((x, i) =>
            new TextLayerWord(x, new PdfRectangle(100, 700 - i * 30, 500, 715 - i * 30)))));

        using var document = PdfDocument.Open(result);
        var page = document.GetPage(1, Token);
        Assert.Contains(string.Concat(texts.Select(x => x + " ")), page.Text);
        Assert.Equal([224, 224, 4], LayerPieces(page));
    }

    [Fact]
    public void AddTextLayer_WithMoreCharactersInAWordThanAFontHas_SplitsTheWord()
    {
        var text = Characters(0, 300) + " " + Characters(0, 300);

        var result = Edit(TestDocuments.WithPages(1), e => e.AddTextLayer(1, [new TextLayerWord(text, new PdfRectangle(50, 700, 550, 715))]));

        using var document = PdfDocument.Open(result);
        var page = document.GetPage(1, Token);
        Assert.Contains(text + " ", page.Text);
        Assert.All(LayerPieces(page), x => Assert.InRange(x, 2, 602));
        Assert.Equal(550, page.Letters.Where(x => x.RenderingMode == TextRenderingMode.Neither && x.Value != " ").Max(x => x.EndBaseLine.X), 0.1);
    }

    [Fact]
    public void AddTextLayer_OnSeveralPages_SharesTheFont()
    {
        var area = new PdfRectangle(100, 200, 180, 220);

        var result = Edit(TestDocuments.WithPages(2), e =>
        {
            e.AddTextLayer(1, [new TextLayerWord("First", area)]);
            e.AddTextLayer(2, [new TextLayerWord("Second", area)]);
            e.AddTextLayer(1, [new TextLayerWord("Third", area.Translate(0, 40))]);
        });

        using var document = PdfDocument.Open(result);
        Assert.Contains("First ", document.GetPage(1, Token).Text);
        Assert.Contains("Third ", document.GetPage(1, Token).Text);
        Assert.Contains("Second ", document.GetPage(2, Token).Text);
        Assert.Equal(Assert.Single(LayerFonts(document, 1)), Assert.Single(LayerFonts(document, 2)));
    }

    [Theory]
    [InlineData(30)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(-90)]
    public void AddTextLayer_InARotatedArea_FollowsItsRotation(double degrees)
    {
        var (sin, cos) = (Math.Sin(degrees * Math.PI / 180), Math.Cos(degrees * Math.PI / 180));
        PdfPoint Turn(double x, double y) => new(300 + x * cos - y * sin, 400 + x * sin + y * cos);
        var area = new PdfRectangle(topLeft: Turn(0, 20), topRight: Turn(100, 20), bottomLeft: Turn(0, 0), bottomRight: Turn(100, 0));

        var result = Edit(TestDocuments.WithPages(1), e => e.AddTextLayer(1, [new TextLayerWord("HHHH", area)]));

        var letters = LayerLetters(result).Where(x => x.Value == "H").ToList();
        Assert.Equal(4, letters.Count);
        Assert.All(letters, x => Assert.Equal(sin, Math.Sin(x.BoundingBox.Rotation * Math.PI / 180), 0.001));
        Assert.All(letters, x => Assert.Equal(cos, Math.Cos(x.BoundingBox.Rotation * Math.PI / 180), 0.001));
        Assert.Equal(area.Centroid.X, letters.Average(x => x.BoundingBox.Centroid.X), 3.0);
        Assert.Equal(area.Centroid.Y, letters.Average(x => x.BoundingBox.Centroid.Y), 3.0);
        Assert.True(letters[0].BoundingBox.Centroid.X * cos + letters[0].BoundingBox.Centroid.Y * sin
            < letters[3].BoundingBox.Centroid.X * cos + letters[3].BoundingBox.Centroid.Y * sin);
    }

    [Fact]
    public void AddTextLayer_AfterRotatingThePage_UsesTheCoordinatesOfTheDocument()
    {
        var word = new TextLayerWord("Hello", new PdfRectangle(100, 200, 180, 220));

        var result = Edit(TestDocuments.WithPages(1), e =>
        {
            e.SetPageRotation(1, 90);
            e.AddTextLayer(1, [word]);
        });

        // Without the new rotation, the word is where the document has it.
        AssertInArea(word, LayerLetters(Edit(result, e => e.SetPageRotation(1, 0))).Where(x => "Helo".Contains(x.Value)));
    }

    [Fact]
    public void AddTextLayer_WithoutAnythingToWrite_ChangesNothing()
    {
        var input = TestDocuments.WithPages(1);
        var area = new PdfRectangle(100, 200, 180, 220);

        var result = Edit(input, e => e.AddTextLayer(1,
        [
            new TextLayerWord(string.Empty, area),
            new TextLayerWord(" \n", area),
            new TextLayerWord("point", new PdfRectangle(100, 200, 100, 200)),
            new TextLayerWord("line", new PdfRectangle(100, 200, 180, 200)),
            new TextLayerWord("\uD83D", area),
        ]));

        using var before = PdfDocument.Open(input);
        using var after = PdfDocument.Open(result);
        var page = before.Structure.Catalog.GetPageNode(1).Reference;
        Assert.Equal(before.Structure.GetObject(page).Data.ToString(), after.Structure.GetObject(page).Data.ToString());
    }

    [Fact]
    public void AddTextLayer_RejectsMissingWordsAndPages()
    {
        using var document = PdfDocument.Open(TestDocuments.WithPages(1));
        var editor = new PdfEditor(document);

        Assert.Throws<ArgumentNullException>(() => editor.AddTextLayer(1, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => editor.AddTextLayer(2, []));
    }

    [Theory]
    [InlineData(1, "B", "Größe Привет 你好")]
    [InlineData(3, "B", "Größe Привет 你好")]
    [InlineData(4, "", "Größe Привет 你好")]
    [InlineData(2, "U", "Größe Привет Αθήνα")]
    [InlineData(1, "A", "Größe Привет Αθήνα")]
    public void AddTextLayer_ThatKeepsPdfA_IsAllowed(int part, string conformance, string text)
    {
        using var document = PdfDocument.Open(TestDocuments.WithXmpMetadata(TestDocuments.WithPages(1), TestDocuments.PdfAMetadata(part, conformance)));
        var editor = new PdfEditor(document);

        editor.AddTextLayer(1, [new TextLayerWord(text, new PdfRectangle(100, 200, 180, 220))]);

        using var result = PdfDocument.Open(editor.Build());
        Assert.Contains(text, result.GetPage(1, Token).Text);
    }

    [Theory]
    [InlineData(2, "U")]
    [InlineData(1, "A")]
    [InlineData(3, "a")]
    public void AddTextLayer_WithCharactersThatNeedAUnicodeMapping_IsRefusedForPdfAThatRequiresOne(int part, string conformance)
    {
        using var document = PdfDocument.Open(TestDocuments.WithXmpMetadata(TestDocuments.WithPages(1), TestDocuments.PdfAMetadata(part, conformance)));
        var editor = new PdfEditor(document);
        TextLayerWord[] words = [new("ab", new PdfRectangle(100, 200, 180, 220)), new("c你d", new PdfRectangle(200, 200, 280, 220))];

        var exception = Assert.Throws<InvalidOperationException>(() => editor.AddTextLayer(1, words));

        Assert.Contains($"PDF/A-{part}{conformance.ToLowerInvariant()}", exception.Message);
        Assert.Contains("U+4F60", exception.Message);
        Assert.Contains(nameof(PdfEditor.AllowPdfAViolations), exception.Message);

        editor.AllowPdfAViolations = true;
        editor.AddTextLayer(1, words);
        using var result = PdfDocument.Open(editor.Build());
        Assert.Contains("ab c你d ", result.GetPage(1, Token).Text);
    }

    private static byte[] Edit(byte[] input, Action<PdfEditor> edit)
    {
        using var document = PdfDocument.Open(input);
        var editor = new PdfEditor(document);
        edit(editor);
        return editor.Build();
    }

    private static IReadOnlyList<Letter> LayerLetters(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return document.GetPage(1, Token).Letters.Where(x => x.RenderingMode == TextRenderingMode.Neither).ToList();
    }

    /// <summary>Different characters that are not in Helvetica.</summary>
    private static string Characters(int start, int count) => string.Concat(Enumerable.Range(0x4E00 + start, count).Select(x => (char)x));

    /// <summary>How many characters are written together in the text layer, which is in front of the other content.</summary>
    private static IEnumerable<int> LayerPieces(Page page) =>
        page.Operations.TakeWhile(x => x is not EndText).OfType<ShowText>().Select(x => x.Bytes.Length);

    /// <summary>The object numbers of the fonts PlasticPdf added to the page.</summary>
    private static IReadOnlyList<long> LayerFonts(PdfDocument document, int pageNumber)
    {
        var page = (DictionaryToken)document.Structure.GetObject(document.Structure.Catalog.GetPageNode(pageNumber).Reference).Data;
        var resources = (DictionaryToken)page.Data[NameToken.Resources];
        var fonts = (DictionaryToken)resources.Data[NameToken.Font];
        return fonts.Data.Where(x => x.Key.StartsWith("PlasticF", StringComparison.Ordinal))
            .Select(x => ((IndirectReferenceToken)x.Value).Data.ObjectNumber).ToList();
    }

    /// <summary>The letters run from the left to the right side of the area, upright, and are as high as the area.</summary>
    private static void AssertInArea(TextLayerWord word, IEnumerable<Letter> letters)
    {
        var found = letters.ToList();
        Assert.Equal(word.Text.Length, found.Count);
        Assert.Equal(word.Area.Left, found.Min(x => x.StartBaseLine.X), 0.05);
        Assert.Equal(word.Area.Right, found.Max(x => x.EndBaseLine.X), 0.05);
        Assert.InRange(found.Min(x => x.BoundingBox.Bottom), word.Area.Bottom - 0.01, word.Area.Centroid.Y);
        Assert.InRange(found.Max(x => x.BoundingBox.Top), word.Area.Centroid.Y, word.Area.Top + 0.01);
        Assert.All(found, x => Assert.Equal(0, x.BoundingBox.Rotation, 0.001));
    }
}
