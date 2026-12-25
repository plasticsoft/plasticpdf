using System.Globalization;
using PlasticPdf.Internal;
using PlasticPdf.Stamping;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Graphics.Operations;
using UglyToad.PdfPig.Graphics.Operations.SpecialGraphicsState;
using UglyToad.PdfPig.Graphics.Operations.TextObjects;
using UglyToad.PdfPig.Graphics.Operations.TextPositioning;
using UglyToad.PdfPig.Graphics.Operations.TextShowing;
using UglyToad.PdfPig.Graphics.Operations.TextState;
using UglyToad.PdfPig.Tokens;

namespace PlasticPdf.Signing;

/// <summary>What a signature field shows on its page: nothing, or the text of a visible signature.</summary>
internal static class SignatureAppearance
{
    /// <summary>The text of a visible signature when the signer gives none.</summary>
    public static string DefaultText(PdfSignature signature, string signerName, DateTimeOffset signingTime)
    {
        var lines = new List<string>
        {
            "Digitally signed by " + signerName,
            "Date: " + signingTime.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
        };

        if (!string.IsNullOrEmpty(signature.Reason))
        {
            lines.Add("Reason: " + signature.Reason);
        }

        if (!string.IsNullOrEmpty(signature.Location))
        {
            lines.Add("Location: " + signature.Location);
        }

        return string.Join("\n", lines);
    }

    /// <summary>The rectangle of a widget in user space, for an area in PdfPig's coordinates, mapped back as PdfPig mapped it.</summary>
    public static PdfRectangle ToUserSpace(EditablePage page, PdfRectangle area)
    {
        if (!IsVisible(area))
        {
            // Without reading the page, as PdfPig cannot read all of them.
            return new PdfRectangle(0, 0, 0, 0);
        }

        var (crop, rotation) = page.PdfPigView;
        var toUserSpace = StampRenderer.VisibleToUserSpace(crop, rotation);
        var corners = new[] { area.BottomLeft, area.BottomRight, area.TopLeft, area.TopRight }.Select(toUserSpace.Transform).ToList();
        return new PdfRectangle(corners.Min(x => x.X), corners.Min(x => x.Y), corners.Max(x => x.X), corners.Max(x => x.Y));
    }

    /// <summary>Whether a widget with this rectangle is shown. Invisible signatures have one without width and height.</summary>
    public static bool IsVisible(PdfRectangle rectangle) => rectangle.Width > 0 && rectangle.Height > 0;

    /// <summary>Creates the appearance of a widget: the text as large as it fits, or nothing.</summary>
    /// <param name="objects">The objects of the update.</param>
    /// <param name="renderer">Provides the standard font.</param>
    /// <param name="rectangle">The rectangle of the widget in user space.</param>
    /// <param name="rotation">
    /// How far the text is turned counter-clockwise on the page, in degrees: the rotation of the page, so that the text is
    /// upright as the page is shown.
    /// </param>
    /// <param name="text">The text, or <c>null</c> for an appearance without content.</param>
    public static IndirectReferenceToken Create(ObjectAccess objects, StampRenderer renderer, PdfRectangle rectangle, int rotation, string? text)
    {
        if (!IsVisible(rectangle))
        {
            text = null;
        }

        // The width and height of the rectangle change places for text that runs up or down the page.
        var (width, height) = rotation is 90 or 270 ? (rectangle.Height, rectangle.Width) : (rectangle.Width, rectangle.Height);
        var stream = text is null ? new StreamToken(DictionaryToken.Empty, []) : PageEditor.CreateStream(WriteText(text, width, height));
        var dictionary = stream.StreamDictionary
            .With(NameToken.Type, NameToken.Xobject)
            .With(NameToken.Subtype, NameToken.Form)
            .With(NameToken.Bbox, ToArray(new PdfRectangle(0, 0, width, height)))
            .With(NameToken.Matrix, RotationMatrix(rotation));
        if (text is not null)
        {
            dictionary = dictionary.With(NameToken.Resources, new DictionaryToken(new Dictionary<NameToken, IToken>
            {
                [NameToken.Font] = new DictionaryToken(new Dictionary<NameToken, IToken>
                {
                    [NameToken.Create("F1")] = renderer.GetFont(Standard14Font.Helvetica),
                }),
            }));
        }

        return objects.Add(new StreamToken(dictionary, stream.Data));
    }

    public static ArrayToken ToArray(PdfRectangle rectangle) => new(
    [
        new NumericToken(rectangle.Left),
        new NumericToken(rectangle.Bottom),
        new NumericToken(rectangle.Right),
        new NumericToken(rectangle.Top),
    ]);

    private static byte[] WriteText(string text, double width, double height)
    {
        var font = StandardFontText.Get(Standard14Font.Helvetica);
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(font.Encode).ToList();
        const double Padding = 2;
        const double LineSpacing = 1.15;
        var widest = lines.Max(x => font.Width(x, 1));
        var heightPerPoint = ((lines.Count - 1) * LineSpacing) + font.Top(1) + font.Descent(1);
        var size = Math.Min(
            widest > 0 ? (width - (2 * Padding)) / widest : double.MaxValue,
            (height - (2 * Padding)) / heightPerPoint);
        size = Math.Max(1, Math.Min(24, size));

        var operations = new List<IGraphicsStateOperation>
        {
            Push.Value,
            BeginText.Value,
            new SetFontAndSize(NameToken.Create("F1"), size),
            new SetNonStrokeColorDeviceGray(0),
        };

        var baseline = height - Padding - font.Top(size);
        for (var i = 0; i < lines.Count; i++)
        {
            operations.Add(new SetTextMatrix([1, 0, 0, 1, Padding, baseline - (i * size * LineSpacing)]));
            operations.Add(new ShowText(lines[i]));
        }

        operations.Add(EndText.Value);
        operations.Add(Pop.Value);

        return StampRenderer.Write(operations);
    }

    private static ArrayToken RotationMatrix(int rotation)
    {
        var matrix = TransformationMatrix.GetRotationMatrix(rotation);
        return new ArrayToken([new NumericToken(matrix.A), new NumericToken(matrix.B), new NumericToken(matrix.C), new NumericToken(matrix.D), new NumericToken(0), new NumericToken(0)]);
    }
}
