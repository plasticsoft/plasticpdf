using PlasticPdf.TextLayers;
using RapidOcrNet;
using SkiaSharp;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts;
using UglyToad.PdfPig.Fonts.AdobeFontMetrics;
using UglyToad.PdfPig.Fonts.Standard14Fonts;

namespace PlasticPdf.Ocr.Internal;

/// <summary>Recognizes the words in the image of a page and finds out where they are on the page.</summary>
internal static class PageRecognizer
{
    /// <summary>
    /// Up to this angle in degrees, words are made parallel to the sides of the page. Scans are hardly ever quite straight,
    /// but some readers (PdfPig's default word extractor, Poppler) take tilted words apart. With 10 degrees, the ends of a
    /// word with 12 letters move by half its height.
    /// </summary>
    private const double MaxTilt = 10;

    /// <summary>
    /// The smallest space between two words of a line, compared with the height of the text. RapidOcrNet does not find the
    /// ends of the words exactly, so they may touch, and then some readers (Poppler) take them for a single word.
    /// </summary>
    private const double MinSpace = 0.2;

    private static readonly AdobeFontMetrics Metrics = Standard14.GetAdobeFontMetrics(Standard14Font.Helvetica);

    /// <summary>The words of a page in reading order.</summary>
    /// <param name="image">The image of the page.</param>
    /// <param name="ocr">The text recognition.</param>
    /// <param name="options">The options of the recognition, with word boxes.</param>
    /// <param name="toPage">Maps the pixels of the image to the coordinates of the page.</param>
    /// <param name="cancellationToken">Cancels the recognition.</param>
    public static IEnumerable<TextLayerWord> Recognize(
        SKBitmap image, RapidOcr ocr, RapidOcrOptions options, Func<SKPoint, PdfPoint> toPage, CancellationToken cancellationToken)
    {
        var result = ocr.Detect(image, options, cancellationToken);
        var quarterTurns = GetQuarterTurns(result);
        if (quarterTurns != 0)
        {
            // The page was scanned sideways or upside down. RapidOcrNet turns long lines on its own, but it does not
            // recognize short words then, and gives the lines in the wrong order.
            using var upright = Turn(image, quarterTurns, out var toUpright);
            var uprightResult = ocr.Detect(upright, options, cancellationToken);
            if (GetQuarterTurns(uprightResult) == 0)
            {
                var toImage = toUpright.Invert();
                return CreateWords(uprightResult, x => toPage(toImage.MapPoint(x)));
            }
        }

        return CreateWords(result, toPage);
    }

    /// <summary>The words RapidOcrNet found, line by line.</summary>
    internal static IReadOnlyList<TextLayerWord> CreateWords(OcrResult result, Func<SKPoint, PdfPoint> toPage) =>
        result.TextBlocks.SelectMany(x => CreateWords(x, toPage)).ToList();

    private static IEnumerable<TextLayerWord> CreateWords(TextBlock line, Func<SKPoint, PdfPoint> toPage)
    {
        var box = GetBox(line, toPage);

        // Lines with East Asian characters have a box per character. There are no spaces between these characters, so
        // they are not separate words.
        var words = line.WordResults is { Length: > 0 } results && !line.Text.Any(IsEastAsian)
            ? results.Select(x => (x.Text, x.BoxPoints))
            : [(line.Text, line.BoxPoints)];

        // From where to where the words reach in the direction of the line.
        var toLine = GetLineMatrix(box).Inverse();
        var extents = words.Select(word =>
        {
            var x = word.BoxPoints.Select(point => toLine.Transform(toPage(point)).X).ToList();
            return (word.Text, Left: x.Min(), Right: x.Max());
        }).ToList();

        // The boxes have a margin above and below the text, which may be as high as the text itself. The width of the
        // words tells the size of the font better, though it is not known which font it is: usually within 15 percent.
        var size = extents.Sum(x => x.Right - x.Left) / extents.Sum(x => GetWidth(x.Text));
        var height = Math.Clamp(size * (Metrics.Ascender - Metrics.Descender) / 1000, box.Height / 3, box.Height);

        for (var i = 1; i < extents.Count; i++)
        {
            var missing = extents[i - 1].Right + MinSpace * height - extents[i].Left;
            if (missing > 0)
            {
                extents[i - 1] = extents[i - 1] with { Right = extents[i - 1].Right - missing / 2 };
                extents[i] = extents[i] with { Left = extents[i].Left + missing / 2 };
            }
        }

        // If the ends of the line hardly move, the line is straightened as a whole, so that its words stay on one baseline.
        var tilt = Math.Abs(Math.IEEERemainder(box.Rotation, 90));
        if (box.Width * Math.Sin(tilt * Math.PI / 180) < height / 4)
        {
            box = Straighten(box);
        }

        // The middle of the box is halfway up the capital letters, with 60 percent of the height below it.
        var fromLine = GetLineMatrix(box);
        foreach (var (text, left, right) in extents)
        {
            var area = fromLine.Transform(new PdfRectangle(left, -0.6 * height, right, 0.4 * height));
            yield return new TextLayerWord(text, tilt <= MaxTilt ? Straighten(area) : area);
        }
    }

    /// <summary>
    /// The box of a line, with the bottom side below the text. RapidOcrNet gives the corners clockwise, beginning at the
    /// top left of the image, whichever way the text runs.
    /// </summary>
    private static PdfRectangle GetBox(TextBlock line, Func<SKPoint, PdfPoint> toPage)
    {
        PdfPoint Corner(int index) => toPage(line.BoxPoints[(index + 4 - GetQuarterTurns(line)) % 4]);
        return new PdfRectangle(topLeft: Corner(0), topRight: Corner(1), bottomLeft: Corner(3), bottomRight: Corner(2));
    }

    /// <summary>
    /// Maps the coordinates of a line to those of the page. The origin of the line is the middle of the left side of its
    /// box, and the x-axis is the direction of the text.
    /// </summary>
    private static TransformationMatrix GetLineMatrix(PdfRectangle box) =>
        TransformationMatrix.GetTranslationMatrix(-box.Width / 2, 0)
            .Multiply(TransformationMatrix.GetRotationMatrix(box.Rotation))
            .Multiply(TransformationMatrix.GetTranslationMatrix(box.Centroid.X, box.Centroid.Y));

    /// <summary>Turns an area around its center, so that it is parallel to the sides of the page.</summary>
    private static PdfRectangle Straighten(PdfRectangle area) =>
        TransformationMatrix.GetRotationMatrix(Math.Round(area.Rotation / 90) * 90)
            .Multiply(TransformationMatrix.GetTranslationMatrix(area.Centroid.X, area.Centroid.Y))
            .Transform(new PdfRectangle(-area.Width / 2, -area.Height / 2, area.Width / 2, area.Height / 2));

    /// <summary>How many quarter turns clockwise make most of the text upright.</summary>
    private static int GetQuarterTurns(OcrResult result) =>
        result.TextBlocks.GroupBy(GetQuarterTurns)
            .OrderByDescending(x => x.Sum(line => line.Text.Length)).ThenBy(x => x.Key)
            .Select(x => x.Key)
            .FirstOrDefault();

    /// <summary>
    /// How many quarter turns clockwise RapidOcrNet made before it recognized the line: one if the line is high, and two
    /// more if it was upside down then.
    /// </summary>
    private static int GetQuarterTurns(TextBlock line)
    {
        var corners = line.BoxPoints;
        var isHigh = SKPointI.Distance(corners[0], corners[3]) >= 1.5 * SKPointI.Distance(corners[0], corners[1]);
        return (isHigh ? 1 : 0) + (line.AngleIndex == 1 ? 2 : 0);
    }

    private static SKBitmap Turn(SKBitmap image, int quarterTurns, out SKMatrix matrix)
    {
        var turned = quarterTurns % 2 == 0 ? new SKBitmap(image.Width, image.Height) : new SKBitmap(image.Height, image.Width);
        using var canvas = new SKCanvas(turned);
        canvas.Translate(turned.Width / 2f, turned.Height / 2f);
        canvas.RotateDegrees(90 * quarterTurns);
        canvas.Translate(-image.Width / 2f, -image.Height / 2f);
        canvas.DrawBitmap(image, 0, 0);
        matrix = canvas.TotalMatrix;
        return turned;
    }

    /// <summary>The width of a text in Helvetica with a font size of 1. Other characters get about their usual width.</summary>
    private static double GetWidth(string text) => text.Sum(x =>
        Metrics.CharacterMetrics.TryGetValue(GlyphList.AdobeGlyphList.UnicodeCodePointToName(x), out var glyph) ? glyph.Width.X
        : IsEastAsian(x) ? 1000
        : 600) / 1000;

    private static bool IsEastAsian(char character) => character >= 0x2E80;
}
