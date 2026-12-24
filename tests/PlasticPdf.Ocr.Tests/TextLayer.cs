using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;

namespace PlasticPdf.Ocr.Tests;

/// <summary>Edits documents and reads the text layer of the result with PdfPig.</summary>
internal static class TextLayer
{
    public static byte[] Edit(byte[] input, Action<PdfEditor> edit)
    {
        using var document = PdfDocument.Open(input);
        var editor = new PdfEditor(document);
        edit(editor);
        return editor.Build();
    }

    /// <summary>
    /// All words of the scan are there in reading order, at their places, in about their size, and run in the given
    /// direction.
    /// </summary>
    public static void AssertWords(byte[] pdf, Func<SKRect, PdfPoint> getCenter, double degreesClockwise, double scale = 1)
    {
        using var document = PdfDocument.Open(pdf);
        var words = GetWords(document.GetPage(1, TestContext.Current.CancellationToken)).ToList();

        Assert.Equal(Scan.Words.Select(x => x.Text), words.Select(x => x.Text));
        Assert.All(words.Zip(Scan.Words), x =>
        {
            // How far the word is from its place, along and across the direction of the text.
            var direction = -degreesClockwise * Math.PI / 180;
            var (expected, fontSize) = (getCenter(x.Second.Box), Scan.GetFontSize(x.Second.Box) * scale);
            var (dx, dy) = (x.First.Center.X - expected.X, x.First.Center.Y - expected.Y);
            Assert.Equal(0, (dx * Math.Cos(direction) + dy * Math.Sin(direction)) / fontSize, 0.3);
            Assert.Equal(0, (dy * Math.Cos(direction) - dx * Math.Sin(direction)) / fontSize, 0.2);
            Assert.Equal(1, x.First.FontSize / fontSize, 0.25);
            Assert.Equal(1, Math.Cos(x.First.Rotation * Math.PI / 180 - direction), 0.001);
        });
    }

    /// <summary>The words of the text layer in the order in which they were written. Each of them ends with a space.</summary>
    public static IEnumerable<(string Text, PdfPoint Center, double FontSize, double Rotation)> GetWords(Page page)
    {
        var word = new List<Letter>();
        foreach (var letter in page.Letters.Where(x => x.RenderingMode == TextRenderingMode.Neither))
        {
            if (letter.Value != " ")
            {
                word.Add(letter);
                continue;
            }

            var (start, end) = (word[0].StartBaseLine, word[^1].EndBaseLine);
            var up = word.Max(x => x.BoundingBox.Height) / 2;
            var angle = Math.Atan2(end.Y - start.Y, end.X - start.X);
            yield return (
                string.Concat(word.Select(x => x.Value)),
                new PdfPoint((start.X + end.X) / 2 - up * Math.Sin(angle), (start.Y + end.Y) / 2 + up * Math.Cos(angle)),
                word[0].PointSize,
                angle * 180 / Math.PI);
            word.Clear();
        }
    }
}
