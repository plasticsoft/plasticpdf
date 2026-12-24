using System.Globalization;
using PlasticPdf.Internal;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Graphics.Operations;
using UglyToad.PdfPig.Graphics.Operations.SpecialGraphicsState;
using UglyToad.PdfPig.Graphics.Operations.TextObjects;
using UglyToad.PdfPig.Graphics.Operations.TextPositioning;
using UglyToad.PdfPig.Graphics.Operations.TextShowing;
using UglyToad.PdfPig.Graphics.Operations.TextState;
using UglyToad.PdfPig.Tokens;

namespace PlasticPdf.Stamping;

/// <summary>Values for the placeholders of a text stamp on one page.</summary>
internal sealed record StampContext(int TotalPages, DateTimeOffset Now, string? Title)
{
    public int PageNumber { get; init; }
}

/// <summary>
/// Draws stamps with PdfPig's content stream operations. Fonts and graphics states are created once per edit and
/// shared by all pages.
/// </summary>
internal sealed class StampRenderer(ObjectAccess objects)
{
    private readonly Dictionary<Standard14Font, IndirectReferenceToken> fonts = [];
    private readonly Dictionary<double, IndirectReferenceToken> graphicsStates = [];

    public void Apply(EditablePage page, Stamp stamp, StampContext context)
    {
        switch (stamp)
        {
            case TextStamp text:
                ApplyText(page, text, context);
                break;
            default:
                throw new NotSupportedException($"Stamps of type {stamp.GetType().Name} are not supported.");
        }
    }

    private void ApplyText(EditablePage page, TextStamp stamp, StampContext context)
    {
        var font = StandardFontText.Get(stamp.Font);
        var lines = ReplacePlaceholders(stamp, context).Replace("\r\n", "\n").Split('\n').Select(font.Encode).ToList();

        var size = stamp.FontSize;
        var leading = size * stamp.LineSpacing;
        var widths = lines.Select(x => font.Width(x, size)).ToList();
        var width = widths.Count == 0 ? 0 : widths.Max();
        var height = font.Ascent(size) + font.Descent(size) + (lines.Count - 1) * leading;

        var fontName = page.AddResource("Font", "PlasticF", GetFont(stamp.Font));
        NameToken? stateName = stamp.Opacity < 1 ? page.AddResource("ExtGState", "PlasticGS", GetGraphicsState(stamp.Opacity)) : null;

        var operations = new List<IGraphicsStateOperation>
        {
            Push.Value,
            ToOperation(PlaceBlock(page, stamp, width, height)),
        };

        if (stateName is not null)
        {
            operations.Add(new SetGraphicsStateParametersFromDictionary(stateName));
        }

        operations.Add(BeginText.Value);
        operations.Add(new SetFontAndSize(fontName, size));
        operations.Add(new SetNonStrokeColorDeviceRgb(stamp.Color.R, stamp.Color.G, stamp.Color.B));

        var baseline = height - font.Ascent(size);
        for (var i = 0; i < lines.Count; i++)
        {
            var x = stamp.HorizontalAlignment switch
            {
                HorizontalAlignment.Left => 0,
                HorizontalAlignment.Right => width - widths[i],
                _ => (width - widths[i]) / 2,
            };

            operations.Add(new SetTextMatrix([1, 0, 0, 1, x, baseline - i * leading]));
            operations.Add(new ShowText(lines[i]));
        }

        operations.Add(EndText.Value);
        operations.Add(Pop.Value);

        page.AddContent(Write(operations), stamp.IsBehindContent);
    }

    /// <summary>
    /// The matrix that maps the stamp's box (0,0)-(width,height) onto the page: aligned in the page as the viewer
    /// sees it, or in the stamp's area, rotated around its center, then mapped through the page rotation into the
    /// page's user space.
    /// </summary>
    internal static TransformationMatrix PlaceBlock(EditablePage page, Stamp stamp, double width, double height)
    {
        var crop = page.CropBox;
        var rotation = page.Rotation;

        // The frame the stamp is aligned in, and where that frame is in the page as shown.
        double frameWidth, frameHeight;
        TransformationMatrix frameToVisible;
        if (stamp.Area is { } area)
        {
            // The area is in PdfPig's coordinates, so it is mapped back as PdfPig mapped it.
            (crop, rotation) = page.PdfPigView;
            (frameWidth, frameHeight) = (area.Width, area.Height);
            frameToVisible = TransformationMatrix.GetRotationMatrix(GetRotation(area))
                .Multiply(TransformationMatrix.GetTranslationMatrix(area.BottomLeft.X, area.BottomLeft.Y));
        }
        else
        {
            (frameWidth, frameHeight) = rotation is 90 or 270 ? (crop.Height, crop.Width) : (crop.Width, crop.Height);
            frameToVisible = TransformationMatrix.Identity;
        }

        var x = stamp.HorizontalAlignment switch
        {
            HorizontalAlignment.Left => 0,
            HorizontalAlignment.Right => frameWidth - width,
            _ => (frameWidth - width) / 2,
        } + stamp.HorizontalOffset;

        var y = stamp.VerticalAlignment switch
        {
            VerticalAlignment.Bottom => 0,
            VerticalAlignment.Top => frameHeight - height,
            _ => (frameHeight - height) / 2,
        } + stamp.VerticalOffset;

        var block = TransformationMatrix.GetTranslationMatrix(-width / 2, -height / 2)
            .Multiply(TransformationMatrix.GetRotationMatrix(stamp.Rotation))
            .Multiply(TransformationMatrix.GetTranslationMatrix(x + width / 2, y + height / 2));

        return block.Multiply(frameToVisible).Multiply(VisibleToUserSpace(crop, rotation));
    }

    /// <summary>
    /// The direction of the area's bottom side, counter-clockwise in degrees. Unlike <see cref="PdfRectangle.Rotation"/>,
    /// which is -90 for a rectangle without width and height, a point is not rotated.
    /// </summary>
    internal static double GetRotation(PdfRectangle area)
    {
        if (!area.BottomRight.Equals(area.BottomLeft))
        {
            return area.Rotation;
        }

        var left = new PdfPoint(area.TopLeft.X - area.BottomLeft.X, area.TopLeft.Y - area.BottomLeft.Y);
        return left.X == 0 && left.Y == 0 ? 0 : (Math.Atan2(left.Y, left.X) * 180 / Math.PI) - 90;
    }

    /// <summary>Maps coordinates of the page as shown (origin bottom left of the visible area) to user space.</summary>
    internal static TransformationMatrix VisibleToUserSpace(PdfRectangle crop, int rotation) => rotation switch
    {
        90 => TransformationMatrix.FromValues(0, 1, -1, 0, crop.Left + crop.Width, crop.Bottom),
        180 => TransformationMatrix.FromValues(-1, 0, 0, -1, crop.Left + crop.Width, crop.Bottom + crop.Height),
        270 => TransformationMatrix.FromValues(0, -1, 1, 0, crop.Left, crop.Bottom + crop.Height),
        _ => TransformationMatrix.FromValues(1, 0, 0, 1, crop.Left, crop.Bottom),
    };

    private static string ReplacePlaceholders(TextStamp stamp, StampContext context) =>
        stamp.Text
            .Replace("{page}", (context.PageNumber - 1 + stamp.FirstPageNumber).ToString(CultureInfo.InvariantCulture))
            .Replace("{total-pages}", context.TotalPages.ToString(CultureInfo.InvariantCulture))
            .Replace("{date}", context.Now.ToString(stamp.DateFormat, CultureInfo.InvariantCulture))
            .Replace("{time}", context.Now.ToString(stamp.TimeFormat, CultureInfo.InvariantCulture))
            .Replace("{title}", context.Title ?? string.Empty);

    internal IndirectReferenceToken GetFont(Standard14Font font)
    {
        if (!fonts.TryGetValue(font, out var reference))
        {
            reference = objects.Add(new DictionaryToken(new Dictionary<NameToken, IToken>
            {
                [NameToken.Type] = NameToken.Font,
                [NameToken.Subtype] = NameToken.Type1,
                [NameToken.BaseFont] = NameToken.Create(StandardFontText.Get(font).PostScriptName),
                [NameToken.Encoding] = NameToken.WinAnsiEncoding,
            }));
            fonts[font] = reference;
        }

        return reference;
    }

    private IndirectReferenceToken GetGraphicsState(double opacity)
    {
        if (!graphicsStates.TryGetValue(opacity, out var reference))
        {
            reference = objects.Add(new DictionaryToken(new Dictionary<NameToken, IToken>
            {
                [NameToken.Type] = NameToken.ExtGState,
                [NameToken.Ca] = new NumericToken(opacity),
                [NameToken.CaNs] = new NumericToken(opacity),
            }));
            graphicsStates[opacity] = reference;
        }

        return reference;
    }

    private static ModifyCurrentTransformationMatrix ToOperation(TransformationMatrix m) => new([m.A, m.B, m.C, m.D, m.E, m.F]);

    internal static byte[] Write(IEnumerable<IGraphicsStateOperation> operations)
    {
        using var output = new MemoryStream();
        foreach (var operation in operations)
        {
            operation.Write(output);
        }

        return output.ToArray();
    }
}
