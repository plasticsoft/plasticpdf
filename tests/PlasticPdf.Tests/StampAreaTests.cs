using PlasticPdf.Stamping;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;

namespace PlasticPdf.Tests;

public sealed class StampAreaTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(0, false)]
    [InlineData(90, false)]
    [InlineData(180, false)]
    [InlineData(270, false)]
    [InlineData(0, true)]
    [InlineData(90, true)]
    [InlineData(270, true)]
    public void ApplyStamp_InTheAreaOfAWord_IsCenteredOnTheWord(int rotation, bool cropped)
    {
        var input = TestDocuments.WithPages(1);
        if (cropped)
        {
            input = TestDocuments.WithCropBox(input, new PdfRectangle(30, 40, 560, 800));
        }

        var rotated = Edit(input, e => e.SetPageRotation(1, rotation));
        var word = FindWord(rotated, "Body");

        var result = Edit(rotated, e => e.ApplyStamp(new TextStamp("XX") { Area = word }));

        var stamp = Bounds(StampLetters(result));
        Assert.Equal(word.Centroid.X, stamp.Centroid.X, 0.5);
        Assert.Equal(word.Centroid.Y, stamp.Centroid.Y, 2.0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public void ApplyStamp_InTheAreaOfAWord_OnAPageThatInheritsItsCropBox_IsCenteredOnTheWord(int rotation)
    {
        // PdfPig gives the word relative to the media box, as it does not inherit the crop box yet; the stamp must be
        // mapped back the same way to land on the word.
        var input = TestDocuments.WithInheritedCropBox(TestDocuments.WithPages(1), new PdfRectangle(30, 40, 560, 800));
        var rotated = Edit(input, e => e.SetPageRotation(1, rotation));
        var word = FindWord(rotated, "Body");

        var result = Edit(rotated, e => e.ApplyStamp(new TextStamp("XX") { Area = word }));

        var stamp = Bounds(StampLetters(result));
        Assert.Equal(word.Centroid.X, stamp.Centroid.X, 0.5);
        Assert.Equal(word.Centroid.Y, stamp.Centroid.Y, 2.0);
    }

    [Fact]
    public void ApplyStamp_AtAPoint_PutsTheAlignedSideThere()
    {
        var input = Edit(TestDocuments.WithPages(1), e => e.SetPageRotation(1, 90));
        var word = FindWord(input, "Body");

        var result = Edit(input, e => e.ApplyStamp(new TextStamp("XX")
        {
            Area = new PdfRectangle(word.BottomRight, word.BottomRight),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalOffset = 10,
        }));

        var stamp = Bounds(StampLetters(result));
        Assert.Equal(word.Right + 10, stamp.Left, 1.0);
        Assert.InRange(stamp.Bottom, word.Bottom, word.Bottom + 4);
    }

    [Fact]
    public void ApplyStamp_InARotatedArea_FollowsItsRotation()
    {
        // A rectangle 100 points long and 50 points high whose bottom side points up.
        var area = new PdfRectangle(
            topLeft: new PdfPoint(250, 300),
            topRight: new PdfPoint(250, 400),
            bottomLeft: new PdfPoint(300, 300),
            bottomRight: new PdfPoint(300, 400));
        Assert.Equal(90, area.Rotation, 0.001);

        var result = Edit(TestDocuments.WithPages(1), e => e.ApplyStamp(new TextStamp("XX") { Area = area }));

        var letters = StampLetters(result);
        Assert.All(letters, x => Assert.Equal(90, x.BoundingBox.Rotation, 0.5));
        Assert.Equal(area.Centroid.X, letters.Average(x => x.BoundingBox.Centroid.X), 2.0);
        Assert.Equal(area.Centroid.Y, letters.Average(x => x.BoundingBox.Centroid.Y), 0.5);
    }

    [Fact]
    public void ApplyStamp_WithoutArea_UsesTheWholePage()
    {
        var result = Edit(TestDocuments.WithPages(1), e => e.ApplyStamp(new TextStamp("XX")));

        var stamp = Bounds(StampLetters(result));
        Assert.Equal(595.0 / 2, stamp.Centroid.X, 0.5);
    }

    [Fact]
    public void Area_OfAPointOrALineWithoutWidth_IsNotRotated()
    {
        Assert.Equal(0, StampRenderer.GetRotation(new PdfRectangle(new PdfPoint(10, 10), new PdfPoint(10, 10))), 0.001);
        Assert.Equal(0, StampRenderer.GetRotation(new PdfRectangle(new PdfPoint(10, 10), new PdfPoint(10, 50))), 0.001);
        Assert.Equal(0, StampRenderer.GetRotation(new PdfRectangle(10, 10, 60, 30)), 0.001);
    }

    private static byte[] Edit(byte[] input, Action<PdfEditor> edit)
    {
        using var document = PdfDocument.Open(input);
        var editor = new PdfEditor(document);
        edit(editor);
        return editor.Build();
    }

    /// <summary>
    /// The area of a word as the page is shown. PdfPig's default word extraction splits text that the page rotation
    /// turned, so the area is built from the corners of the word's letters.
    /// </summary>
    private static PdfRectangle FindWord(byte[] pdf, string text)
    {
        using var document = PdfDocument.Open(pdf);
        var letters = document.GetPage(1, Token).Letters.ToList();
        var start = Enumerable.Range(0, letters.Count - text.Length + 1)
            .Single(i => string.Concat(letters.Skip(i).Take(text.Length).Select(x => x.Value)) == text);
        var corners = letters.Skip(start).Take(text.Length)
            .SelectMany(x => new[] { x.BoundingBox.TopLeft, x.BoundingBox.TopRight, x.BoundingBox.BottomLeft, x.BoundingBox.BottomRight })
            .ToList();
        return new PdfRectangle(corners.Min(x => x.X), corners.Min(x => x.Y), corners.Max(x => x.X), corners.Max(x => x.Y));
    }

    private static IReadOnlyList<Letter> StampLetters(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        var letters = document.GetPage(1, Token).Letters.Where(x => x.Value == "X").ToList();
        Assert.Equal(2, letters.Count);
        return letters;
    }

    private static PdfRectangle Bounds(IEnumerable<Letter> letters)
    {
        var boxes = letters.Select(x => x.BoundingBox).ToList();
        return new PdfRectangle(boxes.Min(x => x.Left), boxes.Min(x => x.Bottom), boxes.Max(x => x.Right), boxes.Max(x => x.Top));
    }
}
