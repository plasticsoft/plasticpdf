using System.Globalization;
using PlasticPdf.Internal;
using PlasticPdf.Stamping;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Graphics.Operations;
using UglyToad.PdfPig.Graphics.Operations.ClippingPaths;
using UglyToad.PdfPig.Graphics.Operations.General;
using UglyToad.PdfPig.Graphics.Operations.MarkedContent;
using UglyToad.PdfPig.Graphics.Operations.PathConstruction;
using UglyToad.PdfPig.Graphics.Operations.PathPainting;
using UglyToad.PdfPig.Graphics.Operations.SpecialGraphicsState;
using UglyToad.PdfPig.Graphics.Operations.TextObjects;
using UglyToad.PdfPig.Graphics.Operations.TextPositioning;
using UglyToad.PdfPig.Graphics.Operations.TextShowing;
using UglyToad.PdfPig.Graphics.Operations.TextState;
using UglyToad.PdfPig.Tokens;

namespace PlasticPdf.Forms;

/// <summary>The font, size and color of a field's default appearance string (<c>/DA</c>).</summary>
internal sealed record DefaultAppearance(string? FontName, double FontSize, IReadOnlyList<double> Color)
{
    /// <summary>
    /// Reads the operators that matter for the appearance (<c>Tf</c>, <c>g</c>, <c>rg</c>, <c>k</c>) from a string
    /// such as <c>/Helv 12 Tf 0 g</c>.
    /// </summary>
    public static DefaultAppearance Parse(string? value)
    {
        string? font = null;
        double size = 0;
        IReadOnlyList<double> color = [0];
        var operands = new List<string>();
        foreach (var token in (value ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            switch (token)
            {
                case "Tf" when operands.Count >= 2:
                    font = operands[operands.Count - 2].TrimStart('/');
                    size = Number(operands[operands.Count - 1]);
                    break;
                case "g" when operands.Count >= 1:
                    color = Numbers(operands, 1);
                    break;
                case "rg" when operands.Count >= 3:
                    color = Numbers(operands, 3);
                    break;
                case "k" when operands.Count >= 4:
                    color = Numbers(operands, 4);
                    break;
                default:
                    operands.Add(token);
                    continue;
            }

            operands.Clear();
        }

        return new DefaultAppearance(font, size, color);
    }

    private static IReadOnlyList<double> Numbers(List<string> operands, int count) =>
        operands.Skip(operands.Count - count).Select(Number).ToArray();

    private static double Number(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : 0;
}

/// <summary>
/// Creates appearance streams for form fields, drawn with PdfPig's content stream operations and one of the standard
/// fonts: the one the field asks for if it is a standard font, Helvetica otherwise.
/// </summary>
internal sealed class FieldAppearance(ObjectAccess objects, StampRenderer renderer)
{
    private const double LineSpacing = 1.15;
    private static readonly NameToken FontName = NameToken.Create("PlasticF1");
    private static readonly NameToken AppearanceCharacteristicsKey = NameToken.Create("MK");
    private static readonly NameToken BorderStyleKey = NameToken.Create("BS");

    /// <summary>The appearance of a text field or a combo box showing <paramref name="text"/>.</summary>
    public IndirectReferenceToken CreateText(FormField field, DictionaryToken widget, DictionaryToken? resources, string text, int maxLength)
    {
        var frame = Frame.Of(objects, widget);
        var (font, appearance) = ResolveFont(field, resources);
        var operations = new List<IGraphicsStateOperation>();
        DrawBackgroundAndBorder(operations, frame);

        var border = frame.BorderWidth;
        var inner = new PdfRectangle(border + 1, border + 1, frame.Width - border - 1, frame.Height - border - 1);
        if ((field.Flags & FieldFlags.Password) != 0)
        {
            text = new string('*', text.Length);
        }

        var codes = font.Encode(text.Replace("\r\n", "\n"));
        var multiline = (field.Flags & FieldFlags.Multiline) != 0;
        var comb = (field.Flags & FieldFlags.Comb) != 0 && maxLength > 0 && !multiline;

        operations.Add(new BeginMarkedContent(NameToken.Create("Tx")));
        operations.Add(Push.Value);
        operations.Add(new AppendRectangle(inner.Left, inner.Bottom, inner.Width, inner.Height));
        operations.Add(ModifyClippingByNonZeroWindingIntersect.Value);
        operations.Add(EndPath.Value);
        operations.Add(BeginText.Value);

        if (multiline)
        {
            var size = appearance.FontSize > 0 ? appearance.FontSize : 12;
            var lines = Wrap(font, text, size, inner.Width - 2);
            while (appearance.FontSize <= 0 && size > 4 && lines.Count * size * LineSpacing > inner.Height)
            {
                size -= 0.5;
                lines = Wrap(font, text, size, inner.Width - 2);
            }

            StartText(operations, size, appearance.Color);
            var baseline = inner.Top - font.Ascent(size);
            foreach (var line in lines)
            {
                operations.Add(new SetTextMatrix([1, 0, 0, 1, AlignX(font, line, size, field.Alignment, inner), baseline]));
                operations.Add(new ShowText(line));
                baseline -= size * LineSpacing;
            }
        }
        else
        {
            var line = codes.Where(x => x != (byte)'\n').ToArray();
            var size = appearance.FontSize > 0 ? appearance.FontSize : AutoSize(font, line, inner);
            StartText(operations, size, appearance.Color);
            var baseline = inner.Bottom + ((inner.Height - (font.Ascent(size) + font.Descent(size))) / 2) + font.Descent(size);
            if (comb)
            {
                var cell = frame.Width / maxLength;
                for (var i = 0; i < line.Length && i < maxLength; i++)
                {
                    var glyph = new[] { line[i] };
                    operations.Add(new SetTextMatrix([1, 0, 0, 1, (i * cell) + ((cell - font.Width(glyph, size)) / 2), baseline]));
                    operations.Add(new ShowText(glyph));
                }
            }
            else
            {
                operations.Add(new SetTextMatrix([1, 0, 0, 1, AlignX(font, line, size, field.Alignment, inner), baseline]));
                operations.Add(new ShowText(line));
            }
        }

        operations.Add(EndText.Value);
        operations.Add(Pop.Value);
        operations.Add(EndMarkedContent.Value);
        return Write(operations, frame, font);
    }

    /// <summary>The appearance of a list box: its options from the top, the selected ones highlighted.</summary>
    public IndirectReferenceToken CreateList(FormField field, DictionaryToken widget, DictionaryToken? resources, IReadOnlyList<string> options, ISet<int> selected)
    {
        var frame = Frame.Of(objects, widget);
        var (font, appearance) = ResolveFont(field, resources);
        var size = appearance.FontSize > 0 ? appearance.FontSize : 12;
        var operations = new List<IGraphicsStateOperation>();
        DrawBackgroundAndBorder(operations, frame);

        var border = frame.BorderWidth;
        var inner = new PdfRectangle(border + 1, border + 1, frame.Width - border - 1, frame.Height - border - 1);
        var lineHeight = size * LineSpacing;

        operations.Add(new BeginMarkedContent(NameToken.Create("Tx")));
        operations.Add(Push.Value);
        operations.Add(new AppendRectangle(inner.Left, inner.Bottom, inner.Width, inner.Height));
        operations.Add(ModifyClippingByNonZeroWindingIntersect.Value);
        operations.Add(EndPath.Value);

        for (var i = 0; i < options.Count; i++)
        {
            if (selected.Contains(i))
            {
                operations.Add(new SetNonStrokeColorDeviceRgb(0.6, 0.75, 0.86));
                operations.Add(new AppendRectangle(inner.Left, inner.Top - ((i + 1) * lineHeight), inner.Width, lineHeight));
                operations.Add(FillPathNonZeroWinding.Value);
            }
        }

        operations.Add(BeginText.Value);
        StartText(operations, size, appearance.Color);
        for (var i = 0; i < options.Count; i++)
        {
            var baseline = inner.Top - (i * lineHeight) - font.Ascent(size) - ((lineHeight - size) / 2);
            operations.Add(new SetTextMatrix([1, 0, 0, 1, inner.Left + 1, baseline]));
            operations.Add(new ShowText(font.Encode(options[i])));
        }

        operations.Add(EndText.Value);
        operations.Add(Pop.Value);
        operations.Add(EndMarkedContent.Value);
        return Write(operations, frame, font);
    }

    /// <summary>The "on" and "Off" appearances of a check box that has none: a check mark, and the empty box.</summary>
    public (IndirectReferenceToken On, IndirectReferenceToken Off) CreateCheckBox(DictionaryToken widget)
    {
        var frame = Frame.Of(objects, widget);
        var off = new List<IGraphicsStateOperation>();
        DrawBackgroundAndBorder(off, frame);

        var on = new List<IGraphicsStateOperation>(off);
        var (w, h) = (frame.Width, frame.Height);
        on.Add(Push.Value);
        on.Add(new SetLineWidth(Math.Max(1, Math.Min(w, h) / 10)));
        on.Add(new SetStrokeColorDeviceGray(0));
        on.Add(new BeginNewSubpath(w * 0.2, h * 0.5));
        on.Add(new AppendStraightLineSegment(w * 0.42, h * 0.25));
        on.Add(new AppendStraightLineSegment(w * 0.8, h * 0.78));
        on.Add(StrokePath.Value);
        on.Add(Pop.Value);

        return (Write(on, frame, null), Write(off, frame, null));
    }

    private static void StartText(List<IGraphicsStateOperation> operations, double size, IReadOnlyList<double> color)
    {
        operations.Add(new SetFontAndSize(FontName, size));
        operations.Add(FillColor(color));
    }

    private static double AutoSize(StandardFontText font, byte[] line, PdfRectangle inner)
    {
        var size = Math.Min(12, inner.Height / ((font.Ascent(1) + font.Descent(1)) * 1.1));
        var width = font.Width(line, size);
        if (width > inner.Width - 2 && width > 0)
        {
            size *= (inner.Width - 2) / width;
        }

        return Math.Max(4, size);
    }

    private static double AlignX(StandardFontText font, byte[] line, double size, int alignment, PdfRectangle inner) => alignment switch
    {
        1 => inner.Left + ((inner.Width - font.Width(line, size)) / 2),
        2 => inner.Right - 1 - font.Width(line, size),
        _ => inner.Left + 1,
    };

    /// <summary>Breaks text into lines at line breaks and, where a line is too wide, between words.</summary>
    private static List<byte[]> Wrap(StandardFontText font, string text, double size, double width)
    {
        var lines = new List<byte[]>();
        foreach (var paragraph in text.Replace("\r\n", "\n").Split('\n'))
        {
            var current = string.Empty;
            foreach (var word in paragraph.Split(' '))
            {
                var candidate = current.Length == 0 ? word : current + " " + word;
                if (current.Length > 0 && font.Width(font.Encode(candidate), size) > width)
                {
                    lines.Add(font.Encode(current));
                    current = word;
                }
                else
                {
                    current = candidate;
                }
            }

            lines.Add(font.Encode(current));
        }

        return lines;
    }

    private (StandardFontText Font, DefaultAppearance Appearance) ResolveFont(FormField field, DictionaryToken? resources)
    {
        var appearance = DefaultAppearance.Parse(field.DefaultAppearance);
        var baseFont = appearance.FontName is { } name && resources is not null
            && objects.Get<DictionaryToken>(resources, NameToken.Font) is { } fonts
            && objects.Get<DictionaryToken>(fonts, NameToken.Create(name)) is { } font
            ? objects.Get<NameToken>(font, NameToken.BaseFont)?.Data
            : appearance.FontName;

        return (StandardFontText.Get(ToStandardFont(baseFont)), appearance);
    }

    /// <summary>The standard font closest to a font name: its family by name, bold and italic by suffix.</summary>
    internal static Standard14Font ToStandardFont(string? name)
    {
        name ??= string.Empty;
        var bold = name.IndexOf("Bold", StringComparison.OrdinalIgnoreCase) >= 0;
        var italic = name.IndexOf("Italic", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Oblique", StringComparison.OrdinalIgnoreCase) >= 0;
        if (name.IndexOf("Cour", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return (bold, italic) switch
            {
                (true, true) => Standard14Font.CourierBoldOblique,
                (true, false) => Standard14Font.CourierBold,
                (false, true) => Standard14Font.CourierOblique,
                _ => Standard14Font.Courier,
            };
        }

        if (name.IndexOf("Times", StringComparison.OrdinalIgnoreCase) >= 0 || name.StartsWith("TiRo", StringComparison.Ordinal))
        {
            return (bold, italic) switch
            {
                (true, true) => Standard14Font.TimesBoldItalic,
                (true, false) => Standard14Font.TimesBold,
                (false, true) => Standard14Font.TimesItalic,
                _ => Standard14Font.TimesRoman,
            };
        }

        return (bold, italic) switch
        {
            (true, true) => Standard14Font.HelveticaBoldOblique,
            (true, false) => Standard14Font.HelveticaBold,
            (false, true) => Standard14Font.HelveticaOblique,
            _ => Standard14Font.Helvetica,
        };
    }

    private static void DrawBackgroundAndBorder(List<IGraphicsStateOperation> operations, Frame frame)
    {
        if (frame.Background is { Count: > 0 } background)
        {
            operations.Add(FillColor(background));
            operations.Add(new AppendRectangle(0, 0, frame.Width, frame.Height));
            operations.Add(FillPathNonZeroWinding.Value);
        }

        if (frame.BorderColor is { Count: > 0 } border && frame.BorderWidth > 0)
        {
            var half = frame.BorderWidth / 2;
            operations.Add(StrokeColor(border));
            operations.Add(new SetLineWidth(frame.BorderWidth));
            operations.Add(new AppendRectangle(half, half, frame.Width - frame.BorderWidth, frame.Height - frame.BorderWidth));
            operations.Add(StrokePath.Value);
        }
    }

    private static IGraphicsStateOperation FillColor(IReadOnlyList<double> c) => c.Count switch
    {
        3 => new SetNonStrokeColorDeviceRgb(c[0], c[1], c[2]),
        4 => new SetNonStrokeColorDeviceCmyk(c[0], c[1], c[2], c[3]),
        _ => new SetNonStrokeColorDeviceGray(c.Count > 0 ? c[0] : 0),
    };

    private static IGraphicsStateOperation StrokeColor(IReadOnlyList<double> c) => c.Count switch
    {
        3 => new SetStrokeColorDeviceRgb(c[0], c[1], c[2]),
        4 => new SetStrokeColorDeviceCmyk(c[0], c[1], c[2], c[3]),
        _ => new SetStrokeColorDeviceGray(c.Count > 0 ? c[0] : 0),
    };

    private IndirectReferenceToken Write(List<IGraphicsStateOperation> operations, Frame frame, StandardFontText? font)
    {
        using var content = new MemoryStream();
        foreach (var operation in operations)
        {
            operation.Write(content);
        }

        var stream = PageEditor.CreateStream(content.ToArray());
        var dictionary = stream.StreamDictionary
            .With(NameToken.Type, NameToken.Xobject)
            .With(NameToken.Subtype, NameToken.Form)
            .With(NameToken.Bbox, new ArrayToken([new NumericToken(0), new NumericToken(0), new NumericToken(frame.Width), new NumericToken(frame.Height)]))
            .With(NameToken.Matrix, frame.Matrix);

        if (font is not null)
        {
            var standardFont = ToStandardFont(font.PostScriptName);
            dictionary = dictionary.With(NameToken.Resources, new DictionaryToken(new Dictionary<NameToken, IToken>
            {
                [NameToken.Font] = new DictionaryToken(new Dictionary<NameToken, IToken> { [FontName] = renderer.GetFont(standardFont) }),
            }));
        }

        return objects.Add(new StreamToken(dictionary, stream.Data));
    }

    /// <summary>The widget's size as its appearance is drawn (turned by <c>/MK /R</c>), its colors and border.</summary>
    private sealed record Frame(double Width, double Height, ArrayToken Matrix, IReadOnlyList<double>? Background, IReadOnlyList<double>? BorderColor, double BorderWidth)
    {
        public static Frame Of(ObjectAccess objects, DictionaryToken widget)
        {
            var rectangle = (objects.Get<ArrayToken>(widget, NameToken.Rect)?.Data ?? [])
                .Select(x => objects.Resolve<NumericToken>(x)?.Double ?? 0)
                .ToArray();
            var (width, height) = rectangle.Length == 4
                ? (Math.Abs(rectangle[2] - rectangle[0]), Math.Abs(rectangle[3] - rectangle[1]))
                : (0d, 0d);

            var characteristics = objects.Get<DictionaryToken>(widget, AppearanceCharacteristicsKey);
            var rotation = characteristics is null ? 0 : (((objects.Get<NumericToken>(characteristics, NameToken.R)?.Int ?? 0) % 360) + 360) % 360;
            if (rotation is 90 or 270)
            {
                (width, height) = (height, width);
            }

            var (a, b, c, d) = rotation switch
            {
                90 => (0, 1, -1, 0),
                180 => (-1, 0, 0, -1),
                270 => (0, -1, 1, 0),
                _ => (1, 0, 0, 1),
            };

            var borderColor = Colors(objects, characteristics, "BC");
            var borderStyle = objects.Get<DictionaryToken>(widget, BorderStyleKey);
            var borderWidth = borderColor is null ? 0 : objects.Get<NumericToken>(borderStyle ?? DictionaryToken.Empty, NameToken.W)?.Double ?? 1;

            return new Frame(
                width,
                height,
                new ArrayToken([new NumericToken(a), new NumericToken(b), new NumericToken(c), new NumericToken(d), new NumericToken(0), new NumericToken(0)]),
                Colors(objects, characteristics, "BG"),
                borderColor,
                borderWidth);
        }

        private static IReadOnlyList<double>? Colors(ObjectAccess objects, DictionaryToken? characteristics, string key) =>
            characteristics is not null && objects.Get<ArrayToken>(characteristics, NameToken.Create(key)) is { Length: > 0 } array
                ? array.Data.Select(x => objects.Resolve<NumericToken>(x)?.Double ?? 0).ToArray()
                : null;
    }
}
