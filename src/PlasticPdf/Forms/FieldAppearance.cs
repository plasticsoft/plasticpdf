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
using UglyToad.PdfPig.PdfFonts;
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

        // A name may follow an operator without a space.
        foreach (var token in (value ?? string.Empty).Replace("/", " /").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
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
/// Creates appearance streams for form fields, drawn with PdfPig's content stream operations and the standard font closest to
/// the one that the field asks for. Sizes and positions follow the same rules as in PDFBox and pdf.js.
/// </summary>
internal sealed class FieldAppearance(ObjectAccess objects, StampRenderer renderer)
{
    private const byte Space = (byte)' ';

    /// <summary>Parts of the names of fonts that have symbols or bars instead of letters.</summary>
    private static readonly string[] FontsWithoutLetters =
        ["Symb", "Dingbats", "ZaDb", "Wingdings", "Webdings", "Barcode", "Code39", "Code128", "C39", "C128", "3of9"];

    private static readonly NameToken FontName = NameToken.Create("PlasticF1");
    private static readonly NameToken AppearanceCharacteristicsKey = NameToken.Create("MK");
    private static readonly NameToken BorderStyleKey = NameToken.Create("BS");

    /// <summary>The lines of text that a text field or a combo box shows for a value: a single one unless it is a multiline field.</summary>
    public static string[] GetLines(FormField field, string value)
    {
        // Acrobat separates lines with \r. The last two are the line and the paragraph separator of Unicode.
        var lines = value.Replace("\r\n", "\n").Replace('\t', ' ').Split('\n', '\r', '\u2028', '\u2029');
        if ((field.Flags & FieldFlags.Multiline) == 0)
        {
            lines = [string.Join(" ", lines)];
        }

        return (field.Flags & FieldFlags.Password) == 0 ? lines : [.. lines.Select(x => new string('*', x.Length))];
    }

    /// <summary>Whether the font of a widget has letters, and not symbols or bars.</summary>
    public bool HasLetters(FormField field, DictionaryToken widget, DictionaryToken? resources) =>
        FindFont(ReadDefaultAppearance(field, widget).FontName, resources).Name is not { } name
        || !FontsWithoutLetters.Any(x => name.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0);

    /// <summary>Lays out the text of a text field or a combo box, see <see cref="GetLines"/>.</summary>
    public Layout LayOutText(FormField field, DictionaryToken widget, DictionaryToken? resources, IReadOnlyList<string> lines)
    {
        var frame = Frame.Of(objects, widget);
        var area = frame.Area;
        var (font, appearance) = ResolveFont(field, widget, resources);
        var alignment = objects.Get<NumericToken>(widget, NameToken.Q)?.Int ?? field.Alignment;
        var size = appearance.FontSize;

        // With one of the other flags, the field is no comb (ISO 32000-2, 12.7.5.3). The limit is for damaged documents.
        var isComb = (field.Flags & (FieldFlags.Comb | FieldFlags.Multiline | FieldFlags.Password | FieldFlags.FileSelect)) == FieldFlags.Comb;
        var cells = isComb && field.MaxLength is > 0 and <= 1000 ? field.MaxLength : 0;
        var placed = new List<TextLine>();
        if ((field.Flags & FieldFlags.Multiline) != 0)
        {
            var paragraphs = lines.Select(font.Encode).ToList();
            List<byte[]> BreakLines() => paragraphs.SelectMany(x => Wrap(font, x, size, frame)).ToList();

            var isAutomatic = size <= 0;
            size = isAutomatic ? 12 : size;
            var wrapped = BreakLines();
            while (isAutomatic && size > 4 && wrapped.Count * font.LineHeight(size) > frame.Height - (4 * frame.Margin))
            {
                size -= 0.5;
                wrapped = BreakLines();
            }

            // From the top, or centered if there is not enough room for that. Lines that do not fit at all are cut off.
            var lineHeight = font.LineHeight(size);
            var visible = Math.Min(wrapped.Count, 1 + (int)((area.Height - font.CapHeight(size)) / lineHeight));
            var baseline = frame.Height - (2 * frame.Margin) - lineHeight;
            if (baseline - ((visible - 1) * lineHeight) - font.Descent(size) < area.Bottom)
            {
                baseline = CenterLines(visible, font, size, area);
            }

            placed.AddRange(wrapped.Select((x, i) => new TextLine(x, AlignX(font.Width(x, size), alignment, frame), baseline - (i * lineHeight))));
        }
        else
        {
            var line = font.Encode(lines[0]);
            var cell = cells > 0 ? frame.Width / cells : 0;
            if (size <= 0)
            {
                var width = font.Width(line, 1);
                var largest = cell > 0 ? cell : width > 0 ? (frame.Width - (4 * frame.Margin)) / width : double.MaxValue;
                size = Math.Max(4, Math.Min(largest, (frame.Height - (2 * frame.Margin)) / 1.35));
            }

            var baseline = CenterLines(1, font, size, area);
            if (cell > 0)
            {
                var emptyCells = Math.Max(0, cells - line.Length);
                var firstCell = alignment switch
                {
                    1 => emptyCells / 2,
                    2 => emptyCells,
                    _ => 0,
                };
                placed.AddRange(line.Select((x, i) => new TextLine([x], ((firstCell + i) * cell) + ((cell - font.Width([x], size)) / 2), baseline)));
            }
            else
            {
                placed.Add(new TextLine(line, AlignX(font.Width(line, size), alignment, frame), baseline));
            }
        }

        // Half a point more or less is only space around the characters.
        var isFaithful = placed.Where(x => !x.IsBlank).All(x =>
            x.X >= area.Left - 0.5
            && x.X + font.Width(x.Text, size) <= area.Right + 0.5
            && x.Y >= area.Bottom - 0.5
            && x.Y + font.CapHeight(size) <= area.Top + 0.5);
        return new Layout(frame, cells, font, size, appearance.Color, alignment, placed, [], isFaithful);
    }

    /// <summary>Lays out a list box: as many of its options as it has room for, the selected ones highlighted.</summary>
    /// <param name="field">The field.</param>
    /// <param name="widget">The widget.</param>
    /// <param name="resources">The resources of the form.</param>
    /// <param name="options">The options.</param>
    /// <param name="selected">The indices of the selected options.</param>
    /// <param name="firstVisible">The option to start with, unless none of the selected ones would be visible then.</param>
    public Layout LayOutList(
        FormField field, DictionaryToken widget, DictionaryToken? resources, IReadOnlyList<string> options, IReadOnlyCollection<int> selected, int firstVisible)
    {
        var frame = Frame.Of(objects, widget);
        var area = frame.Area;
        var (font, appearance) = ResolveFont(field, widget, resources);
        var size = appearance.FontSize > 0 ? appearance.FontSize : 12;
        var lineHeight = font.LineHeight(size);
        var room = Math.Max(1, (int)((frame.Height - (2 * frame.Margin)) / lineHeight));
        if (selected.Count > 0 && !selected.Any(x => x >= firstVisible && x < firstVisible + room))
        {
            firstVisible = selected.Min();
        }

        firstVisible = Math.Max(0, Math.Min(firstVisible, options.Count - room));
        var lines = new List<TextLine>();
        var highlights = new List<PdfRectangle>();
        var bottom = frame.Height - frame.Margin - lineHeight;
        for (var i = firstVisible; i < options.Count && bottom + lineHeight > area.Bottom; i++)
        {
            lines.Add(new TextLine(font.Encode(options[i]), 2 * frame.Margin, bottom + font.Descent(size)));
            if (selected.Contains(i))
            {
                highlights.Add(new PdfRectangle(frame.Margin, bottom, frame.Width - frame.Margin, bottom + lineHeight));
            }

            bottom -= lineHeight;
        }

        var isFaithful = lines.All(x => x.X + font.Width(x.Text, size) <= area.Right + 0.5);
        return new Layout(frame, 0, font, size, appearance.Color, 0, lines, highlights, isFaithful);
    }

    /// <summary>The appearance of a text or choice field.</summary>
    public IndirectReferenceToken Create(Layout layout)
    {
        var operations = new List<IGraphicsStateOperation>();
        DrawBackgroundAndBorder(operations, layout.Frame, layout.Cells);

        var area = layout.Frame.Area;
        operations.Add(new BeginMarkedContent(NameToken.Create("Tx")));
        operations.Add(Push.Value);
        operations.Add(new AppendRectangle(area.Left, area.Bottom, area.Width, area.Height));
        operations.Add(ModifyClippingByNonZeroWindingIntersect.Value);
        operations.Add(EndPath.Value);
        foreach (var highlight in layout.Highlights)
        {
            operations.Add(new SetNonStrokeColorDeviceRgb(0.6, 0.75, 0.86));
            operations.Add(new AppendRectangle(highlight.Left, highlight.Bottom, highlight.Width, highlight.Height));
            operations.Add(FillPathNonZeroWinding.Value);
        }

        operations.Add(BeginText.Value);
        operations.Add(new SetFontAndSize(FontName, layout.Size));
        operations.Add(FillColor(layout.Color));
        foreach (var line in layout.Lines)
        {
            operations.Add(new SetTextMatrix([1, 0, 0, 1, line.X, line.Y]));
            operations.Add(new ShowText(line.Text));
        }

        operations.Add(EndText.Value);
        operations.Add(Pop.Value);
        operations.Add(EndMarkedContent.Value);
        return Write(operations, layout.Frame, layout.Font);
    }

    /// <summary>Whether a widget has a solid border or none. Dashed, beveled, inset and underlined ones are drawn as solid ones.</summary>
    public bool HasSolidBorder(DictionaryToken widget) =>
        objects.Get<DictionaryToken>(widget, BorderStyleKey) is { } style
            ? objects.Get<NameToken>(style, NameToken.S)?.Data is not ("D" or "B" or "I" or "U")
            : objects.Get<ArrayToken>(widget, NameToken.Border) is not { Length: > 3 } border || objects.Resolve<ArrayToken>(border[3]) is not { Length: > 0 };

    /// <summary>Whether a widget has a background or a border.</summary>
    public bool HasFrame(DictionaryToken widget) => Frame.Of(objects, widget) is { Background: not null } or { HasBorder: true };

    /// <summary>
    /// Whether a check box asks for a check mark, and not for another character of ZapfDingbats such as the cross. It is always
    /// drawn with a check mark.
    /// </summary>
    public bool HasCheckMark(DictionaryToken widget) =>
        objects.Get<DictionaryToken>(widget, AppearanceCharacteristicsKey) is not { } characteristics
        || objects.GetText(characteristics, NameToken.Ca) is null or "" or "3" or "4";

    /// <summary>The appearance of a check box or radio button that is off: only its background and border.</summary>
    public IndirectReferenceToken CreateEmptyBox(DictionaryToken widget)
    {
        var frame = Frame.Of(objects, widget);
        var operations = new List<IGraphicsStateOperation>();
        DrawBackgroundAndBorder(operations, frame);
        return Write(operations, frame, null);
    }

    /// <summary>The appearance of a check box that is on, with a check mark.</summary>
    public IndirectReferenceToken CreateCheckedBox(FormField field, DictionaryToken widget)
    {
        var frame = Frame.Of(objects, widget);
        var operations = new List<IGraphicsStateOperation>();
        DrawBackgroundAndBorder(operations, frame);

        var (w, h) = (frame.Width, frame.Height);
        operations.Add(Push.Value);
        operations.Add(new SetLineWidth(Math.Max(1, Math.Min(w, h) / 10)));
        operations.Add(StrokeColor(ReadDefaultAppearance(field, widget).Color));
        operations.Add(new BeginNewSubpath(w * 0.2, h * 0.5));
        operations.Add(new AppendStraightLineSegment(w * 0.42, h * 0.25));
        operations.Add(new AppendStraightLineSegment(w * 0.8, h * 0.78));
        operations.Add(StrokePath.Value);
        operations.Add(Pop.Value);
        return Write(operations, frame, null);
    }

    /// <summary>
    /// The first baseline of lines whose capital letters and digits are centered. In a low field, they move up for the descenders
    /// of the last line, as far as the capital letters of the first one allow.
    /// </summary>
    private static double CenterLines(int count, StandardFontText font, double size, PdfRectangle area)
    {
        var capHeight = font.CapHeight(size);
        var toLast = (count - 1) * font.LineHeight(size);
        var centered = area.Bottom + ((area.Height - capHeight - toLast) / 2) + toLast;
        return Math.Max(centered, Math.Min(area.Bottom + font.Descent(size) + toLast, area.Top - capHeight));
    }

    /// <summary>The start of a line. One that does not fit within the margins may use them.</summary>
    private static double AlignX(double width, int alignment, Frame frame)
    {
        var x = alignment switch
        {
            1 => (frame.Width - width) / 2,
            2 => frame.Width - (2 * frame.Margin) - width,
            _ => 2 * frame.Margin,
        };

        return Math.Max(frame.Area.Left, Math.Min(x, frame.Area.Right - width));
    }

    /// <summary>
    /// Breaks a paragraph that is too wide, between words or, if a word is too wide itself, within it. A paragraph or word that
    /// fits without the margins stays in one piece: some software makes fields hardly wider than their text.
    /// </summary>
    private static IEnumerable<byte[]> Wrap(StandardFontText font, byte[] text, double size, Frame frame)
    {
        // Where each character starts, so that no part of a long text is measured twice.
        var positions = new double[text.Length + 1];
        for (var i = 0; i < text.Length; i++)
        {
            positions[i + 1] = positions[i] + font.Width([text[i]], size);
        }

        double WidthOf(int from, int to) => positions[to] - positions[from];
        bool IsBreak(int index) => index == text.Length || text[index] == Space;

        if (WidthOf(0, text.Length) <= frame.Area.Width)
        {
            yield return text;
            yield break;
        }

        for (var start = 0; start < text.Length;)
        {
            var end = start + 1;
            while (end < text.Length && WidthOf(start, end + 1) <= frame.Width - (4 * frame.Margin))
            {
                end++;
            }

            if (!IsBreak(end))
            {
                var wordEnd = end;
                while (!IsBreak(wordEnd) && WidthOf(start, wordEnd) <= frame.Area.Width)
                {
                    wordEnd++;
                }

                var space = Array.LastIndexOf(text, Space, end - 1, end - start);
                end = space > start ? space : WidthOf(start, wordEnd) <= frame.Area.Width ? wordEnd : end;
            }

            // The spaces at which the line breaks belong to neither line.
            var next = end;
            while (next < text.Length && text[next] == Space)
            {
                next++;
            }

            while (next > end && end > start + 1 && text[end - 1] == Space)
            {
                end--;
            }

            yield return text.AsSpan(start, end - start).ToArray();
            start = next;
        }
    }

    /// <summary>The font, size and color of a widget. The widgets of a field may differ in them.</summary>
    private DefaultAppearance ReadDefaultAppearance(FormField field, DictionaryToken widget) =>
        DefaultAppearance.Parse(objects.GetText(widget, NameToken.Da) ?? field.DefaultAppearance);

    private (StandardFontText Font, DefaultAppearance Appearance) ResolveFont(FormField field, DictionaryToken widget, DictionaryToken? resources)
    {
        var appearance = ReadDefaultAppearance(field, widget);
        var (name, flags) = FindFont(appearance.FontName, resources);
        return (StandardFontText.Get(ToStandardFont(name, flags)), appearance);
    }

    /// <summary>The name and the flags of the font that the resources call so. If they do not have it, the name has to do.</summary>
    private (string? Name, FontDescriptorFlags Flags) FindFont(string? name, DictionaryToken? resources)
    {
        if (name is null || resources is null
            || objects.Get<DictionaryToken>(resources, NameToken.Font) is not { } fonts
            || objects.Get<DictionaryToken>(fonts, NameToken.Create(name)) is not { } font)
        {
            return (name, FontDescriptorFlags.None);
        }

        var flags = objects.Get<DictionaryToken>(font, NameToken.FontDescriptor) is { } descriptor
            ? objects.Get<NumericToken>(descriptor, NameToken.Flags)?.Int ?? 0
            : 0;
        return (objects.Get<NameToken>(font, NameToken.BaseFont)?.Data, (FontDescriptorFlags)flags);
    }

    /// <summary>The standard font closest to a font, by its name and the flags of its descriptor.</summary>
    internal static Standard14Font ToStandardFont(string? name, FontDescriptorFlags flags = FontDescriptorFlags.None)
    {
        bool Has(string part) => name?.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;

        // Some software sets the flag for serifs in all descriptors.
        var isSans = Has("Sans") || Has("Arial") || Has("Helv");
        var bold = Has("Bold") || (flags & FontDescriptorFlags.ForceBold) != 0;
        var italic = Has("Italic") || Has("Oblique") || (flags & FontDescriptorFlags.Italic) != 0;
        if (Has("Cour") || (Has("Mono") && !Has("Monotype")) || (flags & FontDescriptorFlags.FixedPitch) != 0)
        {
            return (bold, italic) switch
            {
                (true, true) => Standard14Font.CourierBoldOblique,
                (true, false) => Standard14Font.CourierBold,
                (false, true) => Standard14Font.CourierOblique,
                _ => Standard14Font.Courier,
            };
        }

        if (!isSans && (Has("Times") || Has("TiRo") || Has("Serif") || (flags & FontDescriptorFlags.Serif) != 0))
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

    private static void DrawBackgroundAndBorder(List<IGraphicsStateOperation> operations, Frame frame, int cells = 0)
    {
        if (frame.Background is { } background)
        {
            operations.Add(FillColor(background));
            operations.Add(new AppendRectangle(0, 0, frame.Width, frame.Height));
            operations.Add(FillPathNonZeroWinding.Value);
        }

        if (frame.HasBorder)
        {
            var half = frame.BorderWidth / 2;
            operations.Add(StrokeColor(frame.BorderColor!));
            operations.Add(new SetLineWidth(frame.BorderWidth));
            operations.Add(new AppendRectangle(half, half, frame.Width - frame.BorderWidth, frame.Height - frame.BorderWidth));
            for (var i = 1; i < cells; i++)
            {
                var x = frame.Width * i / cells;
                operations.Add(new BeginNewSubpath(x, half));
                operations.Add(new AppendStraightLineSegment(x, frame.Height - half));
            }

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
            .With(NameToken.Matrix, frame.Matrix)
            .With(NameToken.Resources, font is null // Without resources, Preview on macOS ignores the colors.
                ? DictionaryToken.Empty
                : new DictionaryToken(new Dictionary<NameToken, IToken>
                {
                    [NameToken.Font] = new DictionaryToken(new Dictionary<NameToken, IToken> { [FontName] = renderer.GetFont(ToStandardFont(font.PostScriptName)) }),
                }));

        return objects.Add(new StreamToken(dictionary, stream.Data));
    }

    /// <summary>A line of text and the start of its baseline.</summary>
    internal sealed record TextLine(byte[] Text, double X, double Y)
    {
        public bool IsBlank => Text.All(x => x == Space);
    }

    /// <summary>How a text or choice field is drawn.</summary>
    /// <param name="Frame">Its size, colors and border.</param>
    /// <param name="Cells">The number of cells of a comb, which lines separate if the field has a border; otherwise 0.</param>
    /// <param name="Font">The font.</param>
    /// <param name="Size">The font size.</param>
    /// <param name="Color">The color of the text.</param>
    /// <param name="Alignment">The alignment of the text, see <see cref="FormField"/>.</param>
    /// <param name="Lines">The text.</param>
    /// <param name="Highlights">The areas behind the selected options of a list.</param>
    /// <param name="IsFaithful">
    /// Whether this shows the text as viewers do, as there is enough room for all of it. Of a list, that is only about the width.
    /// </param>
    internal sealed record Layout(
        Frame Frame,
        int Cells,
        StandardFontText Font,
        double Size,
        IReadOnlyList<double> Color,
        int Alignment,
        IReadOnlyList<TextLine> Lines,
        IReadOnlyList<PdfRectangle> Highlights,
        bool IsFaithful)
    {
        /// <summary>
        /// Whether an appearance with the same text looks about like this. Some software leaves out borders and backgrounds, or
        /// ignores the alignment, the cells of a comb or the font size. The font may be another one, whose text is narrower or
        /// wider and may have a line more or less.
        /// </summary>
        public bool Resembles(AppearanceContent appearance)
        {
            if (appearance.ShapeCount < (Frame.HasBorder ? Math.Max(1, Cells) : Frame.Background is null ? 0 : 1))
            {
                return false;
            }

            var lines = Lines.Where(x => !x.IsBlank).ToList();
            if (lines.Count == 0)
            {
                return true;
            }

            var actual = appearance.TextArea;
            var expected = new PdfRectangle(lines.Min(x => x.X), lines.Min(x => x.Y), lines.Max(x => x.X + Font.Width(x.Text, Size)), lines.Max(x => x.Y));
            bool IsNear(double x, double y) => Math.Abs(x - y) <= 5;
            var isAligned = (Cells, Alignment) switch
            {
                (> 0, _) => IsNear(actual.Left, expected.Left) && IsNear(actual.Right, expected.Right),
                (_, 1) => IsNear(actual.Centroid.X, expected.Centroid.X),
                (_, 2) => IsNear(actual.Right, expected.Right),
                _ => IsNear(actual.Left, expected.Left),
            };
            return isAligned
                && Math.Abs(appearance.FontSize - Size) <= Size / 4
                && Math.Abs(actual.Top - expected.Top) <= Math.Max(5, Size / 4)
                && Math.Abs(actual.Height - expected.Height) <= Math.Max(1.5 * Size, expected.Height / 4);
        }
    }

    /// <summary>The widget's size as its appearance is drawn (turned by <c>/MK /R</c>), its colors and border.</summary>
    internal sealed record Frame(double Width, double Height, ArrayToken Matrix, IReadOnlyList<double>? Background, IReadOnlyList<double>? BorderColor, double BorderWidth)
    {
        /// <summary>The area within the border.</summary>
        public PdfRectangle Area => new(BorderWidth, BorderWidth, Width - BorderWidth, Height - BorderWidth);

        public bool HasBorder => BorderColor is not null && BorderWidth > 0;

        /// <summary>The distance of the options of a list from the edge of the field. That of text is twice as much.</summary>
        public double Margin => Math.Max(1, BorderWidth);

        public static Frame Of(ObjectAccess objects, DictionaryToken widget)
        {
            var (width, height) = objects.GetRectangle(widget, NameToken.Rect) is { } rectangle ? (rectangle.Width, rectangle.Height) : (0, 0);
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

            // /BS has replaced /Border. Without either, a border is one point wide (ISO 32000-2, 12.5.4).
            var borderColor = Colors(objects, characteristics, "BC");
            var lineWidth = objects.Get<DictionaryToken>(widget, BorderStyleKey) is { } borderStyle
                ? objects.Get<NumericToken>(borderStyle, NameToken.W)
                : objects.Get<ArrayToken>(widget, NameToken.Border) is { Length: > 2 } border ? objects.Resolve<NumericToken>(border[2]) : null;
            var borderWidth = borderColor is null ? 0 : lineWidth?.Double ?? 1;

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
