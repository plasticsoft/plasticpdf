using PlasticPdf.Stamping;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace PlasticPdf.Tests;

public class PdfEditorTests
{
    [Fact]
    public void Build_KeepsOriginalBytesAndAppendsUpdate()
    {
        var original = TestDocuments.WithPages(1);

        using var document = PdfDocument.Open(original);
        var editor = new PdfEditor(document);
        editor.SetPageRotation(1, 90);
        var result = editor.Build();

        Assert.True(result.Length > original.Length);
        Assert.Equal(original, result.Take(original.Length).ToArray());
    }

    [Fact]
    public void SetPageRotation_ChangesOnlyTheGivenPage()
    {
        var result = Edit(TestDocuments.WithPages(2), e => e.SetPageRotation(2, -90));

        using var document = PdfDocument.Open(result);
        Assert.Equal(0, document.GetPage(1, TestContext.Current.CancellationToken).Rotation.Value);
        Assert.Equal(270, document.GetPage(2, TestContext.Current.CancellationToken).Rotation.Value);
    }

    [Fact]
    public void RotatePages_AddsToTheCurrentRotation()
    {
        var once = Edit(TestDocuments.WithPages(2), e => e.SetPageRotation(1, 90));
        var twice = Edit(once, e => e.RotatePages(180));

        using var document = PdfDocument.Open(twice);
        Assert.Equal(270, document.GetPage(1, TestContext.Current.CancellationToken).Rotation.Value);
        Assert.Equal(180, document.GetPage(2, TestContext.Current.CancellationToken).Rotation.Value);
    }

    [Fact]
    public void SetPageRotation_RejectsAnglesThatAreNoMultipleOf90()
    {
        using var document = PdfDocument.Open(TestDocuments.WithPages(1));
        var editor = new PdfEditor(document);

        Assert.Throws<ArgumentOutOfRangeException>(() => editor.SetPageRotation(1, 45));
    }

    [Fact]
    public void AddTextFooter_ReplacesPagePlaceholders()
    {
        var result = Edit(TestDocuments.WithPages(3), e => e.AddTextFooter("Page {page} of {total-pages}"));

        using var document = PdfDocument.Open(result);
        for (var i = 1; i <= 3; i++)
        {
            var page = document.GetPage(i, TestContext.Current.CancellationToken);
            Assert.Contains($"Page {i} of 3", page.Text);
            Assert.Contains($"Body {i}", page.Text);
        }
    }

    [Fact]
    public void ApplyStamp_FirstPageNumber_OffsetsThePageNumber()
    {
        var result = Edit(TestDocuments.WithPages(2), e => e.ApplyStamp(new TextStamp("Page {page}") { FirstPageNumber = 5 }));

        using var document = PdfDocument.Open(result);
        Assert.Contains("Page 5", document.GetPage(1, TestContext.Current.CancellationToken).Text);
        Assert.Contains("Page 6", document.GetPage(2, TestContext.Current.CancellationToken).Text);
    }

    [Fact]
    public void AddTextFooter_IsCenteredAtTheBottom()
    {
        var result = Edit(TestDocuments.WithPages(1), e => e.AddTextFooter("Footer", margin: 20));

        using var document = PdfDocument.Open(result);
        var page = document.GetPage(1, TestContext.Current.CancellationToken);
        var footer = FindWord(page, "Footer");

        Assert.InRange(footer.BoundingBox.Bottom, 15, 30);
        Assert.InRange(footer.BoundingBox.Centroid.X, page.Width / 2 - 2, page.Width / 2 + 2);
    }

    [Fact]
    public void AddTextHeader_ReplacesTheTitle()
    {
        var result = Edit(TestDocuments.WithPages(1, title: "Quarterly Report"), e => e.AddTextHeader("{title}"));

        using var document = PdfDocument.Open(result);
        var page = document.GetPage(1, TestContext.Current.CancellationToken);
        var word = FindWord(page, "Quarterly");

        Assert.True(word.BoundingBox.Top > page.Height - 30);
    }

    [Fact]
    public void AddTextFooter_OnRotatedPage_IsAtTheBottomAsShown()
    {
        var rotated = Edit(TestDocuments.WithPages(1), e => e.SetPageRotation(1, 90));
        var result = Edit(rotated, e => e.AddTextFooter("Footer", margin: 20));

        using var document = PdfDocument.Open(result);
        var page = document.GetPage(1, TestContext.Current.CancellationToken);

        // PdfPig reports positions as the rotated page is shown, so the footer is at the bottom center
        // of a landscape page.
        Assert.Equal(90, page.Rotation.Value);
        var footer = FindWord(page, "Footer");
        Assert.InRange(footer.BoundingBox.Bottom, 15, 30);
        Assert.InRange(footer.BoundingBox.Centroid.X, page.Width / 2 - 2, page.Width / 2 + 2);
        Assert.True(page.Width > page.Height);
    }

    [Fact]
    public void ApplyStamp_WithOpacity_AddsGraphicsState()
    {
        var result = Edit(TestDocuments.WithPages(1), e => e.AddWatermark("DRAFT"));

        using var document = PdfDocument.Open(result);
        var page = document.GetPage(1, TestContext.Current.CancellationToken);
        Assert.Contains("DRAFT", page.Text.Replace(" ", string.Empty));

        var resources = (UglyToad.PdfPig.Tokens.DictionaryToken)page.Dictionary.Data["Resources"];
        Assert.True(resources.ContainsKey(UglyToad.PdfPig.Tokens.NameToken.ExtGState));
    }

    [Fact]
    public void ApplyStamp_WritesCompressedContent()
    {
        var result = Edit(TestDocuments.WithPages(1), e => e.AddWatermark("DRAFT"));

        using var document = PdfDocument.Open(result);
        var page = document.GetPage(1, TestContext.Current.CancellationToken);
        var contents = (UglyToad.PdfPig.Tokens.ArrayToken)page.Dictionary.Data["Contents"];
        var stamp = (UglyToad.PdfPig.Tokens.StreamToken)document.Structure.GetObject(
            ((UglyToad.PdfPig.Tokens.IndirectReferenceToken)contents.Data[contents.Length - 1]).Data).Data;

        Assert.Equal(UglyToad.PdfPig.Tokens.NameToken.FlateDecode, stamp.StreamDictionary.Data["Filter"]);
        Assert.Contains("DRAFT", page.Text.Replace(" ", string.Empty));
    }

    [Fact]
    public void ApplyStamp_BehindContent_IsDrawnFirst()
    {
        var result = Edit(TestDocuments.WithPages(1), e => e.ApplyStamp(new TextStamp("Background") { IsBehindContent = true }));

        using var document = PdfDocument.Open(result);
        var text = document.GetPage(1, TestContext.Current.CancellationToken).Text;
        Assert.True(text.IndexOf("Background", StringComparison.Ordinal) < text.IndexOf("Body", StringComparison.Ordinal));
    }

    [Fact]
    public void ApplyStamp_OnSelectedPagesOnly()
    {
        var result = Edit(TestDocuments.WithPages(3), e => e.ApplyStamp(new TextStamp("Selected"), 2));

        using var document = PdfDocument.Open(result);
        Assert.DoesNotContain("Selected", document.GetPage(1, TestContext.Current.CancellationToken).Text);
        Assert.Contains("Selected", document.GetPage(2, TestContext.Current.CancellationToken).Text);
        Assert.DoesNotContain("Selected", document.GetPage(3, TestContext.Current.CancellationToken).Text);
    }

    [Fact]
    public void ApplyStamp_WritesUnsupportedCharactersAsQuestionMark()
    {
        var result = Edit(TestDocuments.WithPages(1), e => e.ApplyStamp(new TextStamp("Grüße 中")));

        using var document = PdfDocument.Open(result);
        Assert.Contains("Grüße ?", document.GetPage(1, TestContext.Current.CancellationToken).Text);
    }

    [Fact]
    public void ApplyStamp_MultipleStampsOnOnePage_ShareTheFont()
    {
        var result = Edit(TestDocuments.WithPages(1), e =>
        {
            e.AddTextHeader("Header");
            e.AddTextFooter("Footer");
        });

        using var document = PdfDocument.Open(result);
        var page = document.GetPage(1, TestContext.Current.CancellationToken);
        Assert.Contains("Header", page.Text);
        Assert.Contains("Footer", page.Text);

        var resources = (UglyToad.PdfPig.Tokens.DictionaryToken)page.Dictionary.Data["Resources"];
        var fonts = (UglyToad.PdfPig.Tokens.DictionaryToken)resources.Data["Font"];
        Assert.Single(fonts.Data.Keys, x => x.StartsWith("PlasticF", StringComparison.Ordinal));
    }

    [Fact]
    public void ApplyStamp_RejectsPagesOutsideTheDocument()
    {
        using var document = PdfDocument.Open(TestDocuments.WithPages(1));
        var editor = new PdfEditor(document);

        Assert.Throws<ArgumentOutOfRangeException>(() => editor.ApplyStamp(new TextStamp("x"), 2));
    }

    private static byte[] Edit(byte[] input, Action<PdfEditor> edit)
    {
        using var document = PdfDocument.Open(input);
        var editor = new PdfEditor(document);
        edit(editor);
        return editor.Build();
    }

    private static Word FindWord(Page page, string text) =>
        page.GetWords().Single(x => x.Text == text);
}
