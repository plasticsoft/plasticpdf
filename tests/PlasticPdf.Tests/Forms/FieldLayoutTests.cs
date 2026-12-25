using System.Globalization;
using System.Text;
using PlasticPdf.Forms;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Geometry;
using UglyToad.PdfPig.Graphics.Colors;
using UglyToad.PdfPig.PdfFonts;
using UglyToad.PdfPig.Tokens;
using static PlasticPdf.Tests.Forms.TestForms;

namespace PlasticPdf.Tests.Forms;

/// <summary>
/// Where, how large and in which font the text of a field is drawn. In Helvetica at 10 points, capital letters are 7.18 high,
/// descenders reach down to 2.07, and lines have a distance of 11.56. "Some text" is 45.02 wide.
/// </summary>
public sealed class FieldLayoutTests
{
    private const int Multiline = 1 << 12;
    private const int Password = 1 << 13;
    private const int Comb = 1 << 24;

    [Theory]
    [InlineData(20, 6.41)] // Capital letters are centered.
    [InlineData(11, 2.07)] // The line moves up for the descenders …
    [InlineData(8, 0.82)] // … as far as the capital letters allow.
    [InlineData(6, -0.59)] // Not even those fit.
    public void SingleLine_IsCentered(double height, double baseline)
    {
        var line = Assert.Single(Draw(200, height, "Hg").Lines);

        Assert.Equal(baseline, line.Y, 3);
    }

    [Theory]
    [InlineData(40, "Äg", 26.44)] // A line and 2 points below the top.
    [InlineData(38, "Äg", 24.44)]
    [InlineData(40, "Äg\nÄg", 26.44, 14.88)]
    [InlineData(25, "Äg\nÄg", 14.69, 3.13)] // Without enough room for that, the lines are centered …
    [InlineData(20, "Äg\nÄg", 12.82, 1.26)] // … and move up for the descenders as far as the capital letters allow.
    [InlineData(6, "Äg", -0.59)]
    [InlineData(40, "1\n2\n3\n4", 26.44, 14.88, 3.32, -8.24)] // Lines that do not fit are cut off at the bottom.
    [InlineData(38, "1\n2\n3\n4", 26.97, 15.41, 3.85, -7.71)]
    public void Multiline_StartsAtTheTop(double height, string text, params double[] baselines)
    {
        var lines = Draw(200, height, text, ("Ff", new NumericToken(Multiline))).Lines;

        Assert.Equal(baselines, lines.Select(x => Math.Round(x.Y, 3)));
    }

    [Theory]
    [InlineData(0, 60, 2)]
    [InlineData(1, 60, 7.49)]
    [InlineData(2, 60, 12.98)]
    [InlineData(0, 46, 0.98)] // Some software makes fields hardly wider than their text, so the text may use the padding.
    [InlineData(1, 46, 0.49)]
    [InlineData(2, 46, 0)]
    [InlineData(0, 30, 0)] // What does not fit is cut off at the right.
    [InlineData(1, 30, 0)]
    [InlineData(2, 30, 0)]
    public void Line_KeepsItsPaddingIfItHasRoomForIt(int alignment, double width, double left)
    {
        var line = Assert.Single(Draw(width, 20, "Some text", ("Q", new NumericToken(alignment))).Lines);

        Assert.Equal("Some text", line.Text);
        Assert.Equal(left, line.X, 3);
    }

    [Fact]
    public void Line_IsAlignedAsTheFormSays_UnlessTheFieldSaysOtherwise()
    {
        (string, IToken)[] right = [("Q", new NumericToken(2))];

        Assert.Equal(12.98, Assert.Single(Draw(60, 20, "Some text", formEntries: right).Lines).X, 3);
        Assert.Equal(2, Assert.Single(Draw(60, 20, "Some text", right, ("Q", new NumericToken(0))).Lines).X, 3);
    }

    [Theory]
    [InlineData(46, "Some text", "Some text")]
    [InlineData(45, "Some text", "Some", "text")]
    [InlineData(28, "Some text", "Some", "text")] // "Some" is 26.12 wide.
    [InlineData(48, "Some text more", "Some", "text more")]
    [InlineData(20, "Some text", "So", "me", "text")]
    [InlineData(45, "Some   text", "Some", "text")] // Spaces disappear where the line breaks …
    [InlineData(28, "Some ", "Some")]
    [InlineData(60, "  Some text more", "  Some text", "more")] // … but not where the paragraph starts.
    public void Multiline_BreaksOnlyTextThatIsWiderThanTheField(double width, string text, params string[] expected)
    {
        var lines = Draw(width, 60, text, ("Ff", new NumericToken(Multiline))).Lines;

        Assert.Equal(expected, lines.Select(x => x.Text));
    }

    [Fact]
    public void Text_StaysWithinTheBorder()
    {
        var drawing = Draw(60, 20, "Some text", ("MK", Dictionary(("BC", Numbers(0)))), ("BS", Dictionary(("W", new NumericToken(3)))));

        Assert.Equal(6, Assert.Single(drawing.Lines).X, 3);
        Assert.Contains("3 3 54 14 re\nW", drawing.Content);
    }

    [Theory]
    [InlineData("3", "2", 3)]
    [InlineData("without a width", "2", 1)]
    [InlineData(null, "2", 2)] // Older documents have the width here.
    [InlineData(null, "0", 0)]
    [InlineData(null, null, 1)]
    public void Border_HasTheWidthOfTheField(string? style, string? border, int expected)
    {
        var drawing = Draw(
            100,
            20,
            "Some text",
            [
                ("MK", Dictionary(("BC", Numbers(0)))),
                .. style is null ? [] : new[] { ("BS", (IToken)(style == "3" ? Dictionary(("W", new NumericToken(3))) : Dictionary(("S", Name("S"))))) },
                .. border is null ? [] : new[] { ("Border", (IToken)Numbers(0, 0, int.Parse(border, CultureInfo.InvariantCulture))) },
            ]);

        Assert.Contains($"{expected} {expected} {100 - (2 * expected)} {20 - (2 * expected)} re\nW", drawing.Content);
        Assert.Equal(expected > 0, drawing.Content.Contains(" re\nS"));
    }

    [Theory]
    [InlineData("0 0 1 rg /Helv 12 Tf")]
    [InlineData("0 0 1 rg/Helv 12 Tf")] // A name may follow an operator without a space.
    public void Text_HasTheSizeAndColorOfItsField(string defaultAppearance)
    {
        var drawing = Draw(200, 20, "Hello", ("DA", new StringToken(defaultAppearance)));

        Assert.Equal(12, drawing.FontSize);
        Assert.Contains("0 0 1 rg\n", drawing.Content);
    }

    [Theory]
    [InlineData(0, TextOrientation.Horizontal)]
    [InlineData(90, TextOrientation.Rotate270)]
    [InlineData(180, TextOrientation.Rotate180)]
    [InlineData(270, TextOrientation.Rotate90)]
    [InlineData(-90, TextOrientation.Rotate90)]
    public void TurnedField_ShowsItsTextTurnedAndInItsColors(int degrees, TextOrientation expected)
    {
        using var original = PdfDocument.Open(Field(
            40,
            100,
            [],
            ("DA", new StringToken("/Helv 10 Tf 0 1 0 0 k")),
            ("MK", Dictionary(("R", new NumericToken(degrees)), ("BC", Numbers(1, 0, 0)), ("BG", Numbers(1, 1, 0))))));
        var editor = new PdfEditor(original);
        editor.SetFieldValue("field", "Turn");
        editor.FlattenForm();

        using var document = PdfDocument.Open(editor.Build());
        var page = document.GetPage(1, TestContext.Current.CancellationToken);
        var area = new PdfRectangle(100, 500, 140, 600);
        var letters = page.Letters.Where(x => area.Contains(x.StartBaseLine)).ToList();
        Assert.Equal("Turn", string.Concat(letters.Select(x => x.Value)));
        Assert.All(letters, x => Assert.Equal((expected, new CMYKColor(0, 1, 0, 0)), (x.TextOrientation, x.Color)));

        // "Tur" is 15 wide, if nothing is stretched.
        var (first, last) = (letters[0].StartBaseLine, letters[3].StartBaseLine);
        Assert.Equal(15, Math.Abs(last.X - first.X) + Math.Abs(last.Y - first.Y), 2);
        Assert.Contains(page.Paths, x => x.IsFilled && x.FillColor!.Equals(new RGBColor(1, 1, 0)) && x.GetBoundingRectangle() == area);
        Assert.Contains(page.Paths, x => x.IsStroked && x.StrokeColor!.Equals(new RGBColor(1, 0, 0)));
    }

    [Theory]
    [InlineData(200, 20, "Hello", 13.333)] // As high as the field, as viewers do it.
    [InlineData(200, 40, "Hello", 28.148)]
    [InlineData(200, 20, "", 13.333)]
    [InlineData(4, 20, "", 13.333)]
    [InlineData(24, 20, "Hello", 8.78)] // As wide as the field.
    [InlineData(10, 20, "Hello", 4)]
    [InlineData(200, 5, "Hello", 4)]
    public void SingleLine_WithAutomaticSize_FillsTheField(double width, double height, string text, double size) =>
        Assert.Equal(size, Draw(width, height, text, AutomaticSize).FontSize, 3);

    [Theory]
    [InlineData(5, 13.333)]
    [InlineData(20, 10)] // As wide as a cell.
    public void Comb_WithAutomaticSize_FillsTheCells(int cells, double size) =>
        Assert.Equal(size, Draw(200, 20, "12", AutomaticSize, ("Ff", new NumericToken(Comb)), ("MaxLen", new NumericToken(cells))).FontSize, 3);

    [Theory]
    [InlineData(0, "12", 7.22, 27.22)] // Digits are 5.56 wide, and cells 20.
    [InlineData(1, "12", 27.22, 47.22)]
    [InlineData(2, "12", 67.22, 87.22)]
    [InlineData(2, "123456", 7.22, 27.22, 47.22, 67.22, 87.22, 107.22)] // What does not fit is cut off at the right.
    public void Comb_AlignsTheTextByWholeCells(int alignment, string text, params double[] left)
    {
        var lines = Draw(100, 20, text, ("Ff", new NumericToken(Comb)), ("MaxLen", new NumericToken(5)), ("Q", new NumericToken(alignment))).Lines;

        Assert.Equal(text, string.Concat(lines.Select(x => x.Text)));
        Assert.Equal(left, lines.Select(x => Math.Round(x.X, 3)));
    }

    [Theory]
    [InlineData(Comb, 4, " re\n25 0.5 m\n25 19.5 l 50 0.5 m\n50 19.5 l 75 0.5 m\n75 19.5 l S")]
    [InlineData(Comb, 0, " re\nS")]
    [InlineData(Comb, 1001, " re\nS")]
    [InlineData(Comb | Multiline, 4, " re\nS")]
    [InlineData(Comb | Password, 4, " re\nS")]
    [InlineData(0, 4, " re\nS")]
    public void Comb_WithABorder_HasLinesBetweenItsCells(int flags, int maxLength, string expected)
    {
        var drawing = Draw(100, 20, "12", ("Ff", new NumericToken(flags)), ("MaxLen", new NumericToken(maxLength)), ("MK", Dictionary(("BC", Numbers(0)))));

        Assert.Contains("0.5 0.5 99 19" + expected, drawing.Content);
        Assert.Equal(maxLength == 4 && flags == Comb ? 2 : 1, drawing.Lines.Count);
    }

    [Theory]
    [InlineData(100, "1", 12)]
    [InlineData(40, "1\n2\n3\n4", 7.5)]
    [InlineData(10, "1\n2\n3\n4", 4)]
    public void Multiline_WithAutomaticSize_ShrinksUntilItFits(double height, string text, double size) =>
        Assert.Equal(size, Draw(200, height, text, AutomaticSize, ("Ff", new NumericToken(Multiline))).FontSize, 3);

    [Theory]
    [InlineData("a", 0, "a")]
    [InlineData("b", 0, "a")] // Two options are completely visible.
    [InlineData("c", 0, "c")]
    [InlineData("c", 1, "b")]
    [InlineData("b", 2, "b")]
    [InlineData("f", 0, "e")] // Nothing but options, also at the end.
    [InlineData("f", 9, "e")]
    public void List_ShowsTheSelectedOption(string selected, int topIndex, string first)
    {
        var options = new ArrayToken("abcdef".Select(x => (IToken)new StringToken(x.ToString())).ToList());

        var drawing = Draw(200, 26, selected, ("FT", Name("Ch")), ("Opt", options), ("TI", new NumericToken(topIndex)));

        Assert.Equal(first, drawing.Lines[0].Text);
        Assert.Equal(15.51, drawing.Lines[0].Y, 3);
        Assert.Equal(first == "e" ? 2 : 3, drawing.Lines.Count); // A third one is partly visible.
        var line = Assert.Single(drawing.Lines, x => x.Text == selected);
        Assert.Contains($"1 {(line.Y - 2.07).ToString("0.##", CultureInfo.InvariantCulture)} 198 11.56 re", drawing.Content);
    }

    [Theory]
    [InlineData(null, FontDescriptorFlags.None, Standard14Font.Helvetica)]
    [InlineData("Helvetica-Bold", FontDescriptorFlags.None, Standard14Font.HelveticaBold)]
    [InlineData("TimesNewRomanPS-ItalicMT", FontDescriptorFlags.None, Standard14Font.TimesItalic)]
    [InlineData("TiRo", FontDescriptorFlags.None, Standard14Font.TimesRoman)]
    [InlineData("Liberation Serif", FontDescriptorFlags.Symbolic, Standard14Font.TimesRoman)]
    [InlineData("Microsoft Sans Serif", FontDescriptorFlags.None, Standard14Font.Helvetica)]
    [InlineData("CourierNewPS-BoldMT", FontDescriptorFlags.Serif, Standard14Font.CourierBold)]
    [InlineData("DejaVu Sans Mono", FontDescriptorFlags.None, Standard14Font.Courier)]
    [InlineData("MonotypeCorsiva", FontDescriptorFlags.Script, Standard14Font.Helvetica)]
    [InlineData("Garamond", FontDescriptorFlags.Serif, Standard14Font.TimesRoman)]
    [InlineData("Garamond", FontDescriptorFlags.Serif | FontDescriptorFlags.ForceBold | FontDescriptorFlags.Italic, Standard14Font.TimesBoldItalic)]
    [InlineData("ArialMT", FontDescriptorFlags.Serif, Standard14Font.Helvetica)]
    [InlineData("Consolas", FontDescriptorFlags.FixedPitch, Standard14Font.Courier)]
    public void Font_IsTheClosestStandardFont(string? name, FontDescriptorFlags flags, Standard14Font expected) =>
        Assert.Equal(expected, FieldAppearance.ToStandardFont(name, flags));

    [Fact]
    public void Font_IsTheOneThatTheFormCallsSo()
    {
        var descriptor = Dictionary(("Type", Name("FontDescriptor")), ("Flags", new NumericToken((int)FontDescriptorFlags.Serif)));
        var font = Dictionary(("Type", Name("Font")), ("Subtype", Name("TrueType")), ("BaseFont", Name("Garamond")), ("FontDescriptor", descriptor));

        var drawing = Draw(200, 20, "Hello", [("DR", Dictionary(("Font", Dictionary(("F3", font)))))], ("DA", new StringToken("/F3 10 Tf 0 g")));

        Assert.Equal("Times-Roman", drawing.Font);
    }

    private static readonly (string Key, IToken Value) AutomaticSize = ("DA", new StringToken("/Helv 0 Tf 0 g"));

    private sealed record Drawing(string Content, string Font, double FontSize, IReadOnlyList<(double X, double Y, string Text)> Lines);

    private static Drawing Draw(double width, double height, string value, params (string Key, IToken Value)[] entries) => Draw(width, height, value, [], entries);

    /// <summary>Sets the value of a field, by default a single line in Helvetica at 10 points, and reads what is drawn.</summary>
    private static Drawing Draw(double width, double height, string value, (string Key, IToken Value)[] formEntries, params (string Key, IToken Value)[] entries)
    {
        using var original = PdfDocument.Open(Field(width, height, formEntries, entries));
        var editor = new PdfEditor(original);
        editor.SetFieldValue("field", value);

        using var document = PdfDocument.Open(editor.Build());
        Assert.True(document.TryGetForm(out var form));
        var reference = (IndirectReferenceToken)((DictionaryToken)Assert.Single(form.Fields).Dictionary.Data["AP"]).Data["N"];
        var stream = (StreamToken)document.Structure.GetObject(reference.Data).Data;
        var fonts = (DictionaryToken)((DictionaryToken)stream.StreamDictionary.Data["Resources"]).Data["Font"];
        var font = (DictionaryToken)document.Structure.GetObject(((IndirectReferenceToken)Assert.Single(fonts.Data).Value).Data).Data;

        var content = Encoding.ASCII.GetString(stream.Decode(document.Structure.FilterProvider).ToArray());
        var operations = content.Split('\n').Select(x => x.Split(' ')).ToList();
        var positions = operations.Where(x => x[x.Length - 1] == "Tm");
        var texts = operations.Where(x => x[x.Length - 1] == "Tj");
        return new Drawing(
            content,
            ((NameToken)font.Data["BaseFont"]).Data,
            Number(Assert.Single(operations, x => x[x.Length - 1] == "Tf")[1]),
            positions.Zip(texts, (position, text) => (Number(position[4]), Number(position[5]), FromHex(text[0]))).ToList());
    }

    private static byte[] Field(double width, double height, (string Key, IToken Value)[] formEntries, params (string Key, IToken Value)[] entries) => WithFields(
        TestDocuments.WithPages(1),
        (page, add) =>
        [
            add(Dictionary(
            [
                ("Type", Name("Annot")), ("Subtype", Name("Widget")), ("P", page), ("FT", Name("Tx")), ("T", new StringToken("field")),
                ("Rect", Numbers(100, 500, 100 + width, 500 + height)), ("DA", new StringToken("/Helv 10 Tf 0 g")), .. entries,
            ])),
        ],
        formEntries);

    private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);

    private static string FromHex(string text) =>
        string.Concat(Enumerable.Range(0, (text.Length - 2) / 2).Select(i => (char)Convert.ToByte(text.Substring(1 + (i * 2), 2), 16)));
}
