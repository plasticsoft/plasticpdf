using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;

namespace PlasticPdf.Ocr.Tests;

/// <summary>
/// Builds documents with a scan: a page that shows the image Files/scan.png, but has no text. The image has a resolution
/// of 150 dpi and was made with the font Liberation Serif; Files/scan.jp2 is the same as JPEG 2000.
/// </summary>
internal static class Scan
{
    private const int Width = 1000;
    private const int Height = 560;
    private const double PointsPerPixel = 72 / 150.0;

    /// <summary>The space around the image on the page.</summary>
    private const double Margin = 36;

    /// <summary>The words in the image in reading order, and where they are in pixels, without descenders.</summary>
    public static readonly IReadOnlyList<(string Text, SKRect Box)> Words =
    [
        ("Invoice", new SKRect(60, 72, 228, 110)),
        ("4711", new SKRect(242, 72, 354, 110)),
        ("Größe:", new SKRect(60, 188, 149, 210)),
        ("42", new SKRect(157, 188, 189, 210)),
        ("cm,", new SKRect(197, 188, 244, 210)),
        ("Gewicht:", new SKRect(252, 188, 369, 210)),
        ("3,5", new SKRect(377, 188, 417, 210)),
        ("kg", new SKRect(425, 188, 457, 210)),
        ("Total", new SKRect(60, 268, 128, 290)),
        ("amount", new SKRect(136, 268, 232, 290)),
        ("due:", new SKRect(240, 268, 295, 290)),
        ("1,234.56", new SKRect(303, 268, 415, 290)),
        ("EUR", new SKRect(423, 268, 487, 290)),
        ("Payable", new SKRect(60, 348, 161, 370)),
        ("within", new SKRect(169, 348, 251, 370)),
        ("30", new SKRect(259, 348, 291, 370)),
        ("days", new SKRect(299, 348, 358, 370)),
        ("without", new SKRect(366, 348, 464, 370)),
        ("deduction.", new SKRect(472, 348, 606, 370)),
        ("Thank", new SKRect(60, 468, 142, 490)),
        ("you", new SKRect(150, 468, 198, 490)),
        ("for", new SKRect(206, 468, 243, 490)),
        ("your", new SKRect(251, 468, 310, 490)),
        ("order!", new SKRect(318, 468, 396, 490)),
    ];

    /// <summary>A document whose pages show the image, turned clockwise.</summary>
    /// <param name="degrees">By how much the image is turned, like paper that is not straight in the scanner.</param>
    /// <param name="scale">By how much the page is larger than the paper.</param>
    /// <param name="pages">The number of pages.</param>
    public static byte[] Create(float degrees = 0, double scale = 1, int pages = 1)
    {
        using var image = Turn(degrees);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        var (width, height) = (image.Width * PointsPerPixel * scale, image.Height * PointsPerPixel * scale);

        var builder = new PdfDocumentBuilder();
        for (var i = 0; i < pages; i++)
        {
            var page = builder.AddPage(width + 2 * Margin * scale, height + 2 * Margin * scale);
            page.AddPng(png.ToArray(), new PdfRectangle(Margin * scale, Margin * scale, Margin * scale + width, Margin * scale + height));
        }

        return builder.Build();
    }

    /// <summary>
    /// A document whose page shows the image three times: twice upright, one above the other, and to the right of them
    /// turned clockwise.
    /// </summary>
    public static byte[] CreateWithTurnedCopy(float degrees)
    {
        var builder = new PdfDocumentBuilder();
        var page = builder.AddPage(2 * Width * PointsPerPixel, 2 * Height * PointsPerPixel);
        foreach (var (turn, left, bottom) in new[] { (0, 0, 0), (0, 0, Height), (degrees, Width, 0) })
        {
            using var image = Turn(turn);
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            page.AddPng(png.ToArray(), new PdfRectangle(
                left * PointsPerPixel, bottom * PointsPerPixel, (left + image.Width) * PointsPerPixel, (bottom + image.Height) * PointsPerPixel));
        }

        return builder.Build();
    }

    /// <summary>A document with the image as JPEG 2000, which PdfPig does not decode without a further filter.</summary>
    /// <param name="inAnnotation">Whether a stamp annotation shows the image, instead of the page itself.</param>
    public static byte[] CreateJpeg2000(bool inAnnotation = false)
    {
        var builder = new PdfDocumentBuilder();
        builder.AddPage(Width * PointsPerPixel, Height * PointsPerPixel);
        using var document = PdfDocument.Open(builder.Build());
        var update = new PdfIncrementalUpdateBuilder(document);
        var image = update.AddObject(new StreamToken(
            new DictionaryToken(new Dictionary<NameToken, IToken>
            {
                [NameToken.Type] = NameToken.Xobject,
                [NameToken.Subtype] = NameToken.Image,
                [NameToken.Width] = new NumericToken(Width),
                [NameToken.Height] = new NumericToken(Height),
                [NameToken.ColorSpace] = NameToken.Devicegray,
                [NameToken.BitsPerComponent] = new NumericToken(8),
                [NameToken.Filter] = NameToken.JpxDecode,
            }),
            Read("scan.jp2")));
        var resources = new DictionaryToken(new Dictionary<NameToken, IToken>
        {
            [NameToken.Xobject] = new DictionaryToken(new Dictionary<NameToken, IToken> { [NameToken.Create("Im0")] = image }),
        });
        var content = "480 0 0 268.8 0 0 cm /Im0 Do"u8.ToArray();

        var page = document.Structure.Catalog.GetPageNode(1);
        update.ReplaceObject(page.Reference, inAnnotation
            ? page.NodeDictionary.With(NameToken.Annots, new ArrayToken([update.AddObject(CreateStamp())]))
            : page.NodeDictionary
                .With(NameToken.Contents, update.AddObject(new StreamToken(DictionaryToken.Empty, content)))
                .With(NameToken.Resources, resources));
        return update.Build();

        DictionaryToken CreateStamp()
        {
            var area = new ArrayToken([new NumericToken(0), new NumericToken(0), new NumericToken(480), new NumericToken(268.8)]);
            var appearance = update.AddObject(new StreamToken(
                new DictionaryToken(new Dictionary<NameToken, IToken>
                {
                    [NameToken.Type] = NameToken.Xobject,
                    [NameToken.Subtype] = NameToken.Form,
                    [NameToken.Bbox] = area,
                    [NameToken.Resources] = resources,
                }),
                content));
            return new DictionaryToken(new Dictionary<NameToken, IToken>
            {
                [NameToken.Type] = NameToken.Annot,
                [NameToken.Subtype] = NameToken.Create("Stamp"),
                [NameToken.Rect] = area,
                [NameToken.F] = new NumericToken(4), // printed
                [NameToken.Ap] = new DictionaryToken(new Dictionary<NameToken, IToken> { [NameToken.N] = appearance }),
            });
        }
    }

    /// <summary>The font size of a word in points: the boxes are 0.68 times as high.</summary>
    public static double GetFontSize(SKRect box) => box.Height / 0.68 * PointsPerPixel;

    /// <summary>
    /// Where the center of a word is on a page made by <see cref="Create"/>, in the coordinates of PdfPig, when the page
    /// is turned clockwise by the given rotation.
    /// </summary>
    public static PdfPoint GetCenter(SKRect box, float degrees = 0, double scale = 1, int pageRotation = 0)
    {
        var (matrix, size) = GetTurn(degrees);
        var pixel = matrix.MapPoint(box.MidX, box.MidY);
        var (x, y) = ((pixel.X * PointsPerPixel + Margin) * scale, ((size.Height - pixel.Y) * PointsPerPixel + Margin) * scale);
        var (width, height) = ((size.Width * PointsPerPixel + 2 * Margin) * scale, (size.Height * PointsPerPixel + 2 * Margin) * scale);
        return pageRotation switch
        {
            90 => new PdfPoint(y, width - x),
            180 => new PdfPoint(width - x, height - y),
            270 => new PdfPoint(height - y, x),
            _ => new PdfPoint(x, y),
        };
    }

    private static SKBitmap Turn(float degrees)
    {
        var (matrix, size) = GetTurn(degrees);
        using var image = SKImage.FromEncodedData(Read("scan.png"));
        var turned = new SKBitmap(size.Width, size.Height);
        using var canvas = new SKCanvas(turned);
        canvas.Clear(SKColors.White);
        canvas.SetMatrix(matrix);
        canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKCubicResampler.Mitchell));
        return turned;
    }

    /// <summary>Where the pixels of the image are after it was turned, and how large it is then.</summary>
    private static (SKMatrix Matrix, SKSizeI Size) GetTurn(float degrees)
    {
        var rotation = SKMatrix.CreateRotationDegrees(degrees);
        var bounds = rotation.MapRect(SKRect.Create(Width, Height));
        return (
            rotation.PostConcat(SKMatrix.CreateTranslation(-bounds.Left, -bounds.Top)),
            new SKSizeI((int)Math.Round(bounds.Width), (int)Math.Round(bounds.Height)));
    }

    private static byte[] Read(string name)
    {
        using var stream = typeof(Scan).Assembly.GetManifestResourceStream(name)!;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
