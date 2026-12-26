using System.Text;
using PlasticPdf.Internal;
using PlasticPdf.Signing;
using PlasticPdf.Tests.Signing;
using UglyToad.PdfPig;
using UglyToad.PdfPig.AcroForms.Fields;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;
using static PlasticPdf.Tests.Forms.TestForms;
using static PlasticPdf.Tests.Signing.SignatureReader;

namespace PlasticPdf.Tests.Forms;

/// <summary>
/// Forms that leave it to viewers to draw their fields (<c>/NeedAppearances</c>). Viewers may not show the signature of a
/// document with this request, so the first signature takes it back, but only if the document still shows the same.
/// </summary>
public sealed class RequestedAppearancesTests
{
    private const string LibreOfficeBackground = "1 1 0.6 rg 0 0 200 20 re f* /Tx BMC\nEMC";

    private static readonly PdfRectangle Area = new(50, 40, 250, 100);

    private static readonly DictionaryToken Helvetica =
        Dictionary(("Type", Name("Font")), ("Subtype", Name("Type1")), ("BaseFont", Name("Helvetica")), ("Encoding", Name("WinAnsiEncoding")));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Signing_DrawsTheFieldsAndTakesTheRequestBack(bool existingField)
    {
        var signed = await EditAsync(TestForms.Create(needAppearances: true), x =>
        {
            x.AddSignatureField("Seller", 1, Area);
            if (existingField)
            {
                x.AddSignatureField("Buyer", 1, Area);
                x.SignField("Buyer", new PdfSignature(TestCertificates.Signer));
            }
            else
            {
                x.Sign(new PdfSignature(TestCertificates.Signer) { FieldName = "Buyer", Area = Area });
            }
        });

        Assert.Single(ReadSignatures(signed)).Cms.CheckSignature(verifySignatureOnly: true);
        using var document = PdfDocument.Open(signed);
        Assert.False(RequestsAppearances(document));
        Assert.Contains(Hex("Prefilled value"), Appearance(document, Field(document, "prefilled")));
        Assert.Contains(Hex("German"), Appearance(document, Field(document, "languages")));
        Assert.Contains("Digitally signed by", Encoding.ASCII.GetString(FromHex(Appearance(document, Field(document, "Buyer")))));
    }

    [Theory]
    [InlineData("Hello World", "BT /F1 10 Tf 2 6 Td (Hello World) Tj ET")]
    [InlineData("Hello World", "BT /F1 10 Tf 2 6 Td (Hello) Tj 26 0 Td <576F726C64> Tj ET")]
    [InlineData("Hello World", "BT /F1 10 Tf 2 6 Td [(Hel) -20 (lo) 200 <576F726C64>] TJ ET")]
    [InlineData("Hello World", "BT /F1 10 Tf 60 Tz 2 6 Td (Hello World) Tj ET")] // The font may be narrower or wider.
    [InlineData("Hello World", "BT /F1 10 Tf 160 Tz 2 6 Td (Hello World) Tj ET")]
    [InlineData("Hello World", "BT /F1 10 Tf 2 6 Td (Hello ) Tj 26 0.3 Td (Wor) Tj 18 -0.3 Td (ld) Tj ET")] // The baseline may vary a little.
    [InlineData("Hello World", "BT /F1 10 Tf -0.4 6 Td (Hello World) Tj 197 0 Td (    ) Tj ET")] // Only space is cut off.
    [InlineData("", LibreOfficeBackground)]
    public async Task Signing_KeepsAppearancesThatShowTheValue(string value, string content)
    {
        var input = Form(add => [Text("text", value, ("AP", Dictionary(("N", add(Stream(content))))))]);

        var signed = await SignAsync(input);

        using var before = PdfDocument.Open(input);
        using var after = PdfDocument.Open(signed);
        Assert.False(RequestsAppearances(after));
        Assert.Equal(NormalAppearance(before, "text"), NormalAppearance(after, "text"));
        Assert.DoesNotContain("/Helvetica", Encoding.ASCII.GetString(signed, input.Length, signed.Length - input.Length));
    }

    [Theory]
    [InlineData("a border", "1 1 198 18 re W n BT /F1 10 Tf 2 6 Td (Hello World) Tj ET", false)]
    [InlineData("a border", "0.5 0.5 199 19 re S BT /F1 10 Tf 2 6 Td (Hello World) Tj ET", true)]
    [InlineData("a border and no text", "/Tx BMC EMC", false)]
    [InlineData("a border without color", "/Tx BMC EMC", true)]
    [InlineData("a border without width", "/Tx BMC EMC", true)]
    [InlineData("a background", "BT /F1 10 Tf 2 6 Td (Hello World) Tj ET", false)]
    [InlineData("a background", "1 1 0 rg 0 0 200 20 re f 0 g BT /F1 10 Tf 2 6 Td (Hello World) Tj ET", true)]
    [InlineData("text at the right", "BT /F1 10 Tf 2 6 Td (Hello World) Tj ET", false)]
    [InlineData("text at the right", "BT /F1 10 Tf 146 6 Td (Hello World) Tj ET", true)]
    [InlineData("text at the right", "BT /F1 10 Tf 60 Tz 167 6 Td (Hello World) Tj ET", true)]
    [InlineData("no text at the right", "/Tx BMC EMC", true)]
    [InlineData("centered text", "BT /F1 10 Tf 2 6 Td (Hello World) Tj ET", false)]
    [InlineData("centered text", "BT /F1 10 Tf 146 6 Td (Hello World) Tj ET", false)]
    [InlineData("centered text", "BT /F1 10 Tf 60 Tz 85 6 Td (Hello World) Tj ET", true)]
    [InlineData("a comb", "BT /F1 10 Tf 2 6 Td (Hello World) Tj ET", false)]
    [InlineData("a comb", "BT /F1 10 Tf 146 6 Td (Hello World) Tj ET", false)]
    [InlineData("a comb", "BT /F1 10 Tf 13.7 Tc 5 6 Td (Hello World) Tj ET", true)]
    [InlineData("a comb without text", "/Tx BMC EMC", true)]
    [InlineData("a comb with a border", "0.5 0.5 199 19 re S BT /F1 10 Tf 36 Tc 16 6 Td (Hello) Tj ET", false)]
    [InlineData("a comb with a border", "0.5 0.5 199 19 re S 40 0 m 40 20 l 80 0 m 80 20 l 120 0 m 120 20 l 160 0 m 160 20 l S BT /F1 10 Tf 36 Tc 16 6 Td (Hello) Tj ET", true)]
    [InlineData("small text", "BT /F1 12 Tf 2 5 Td (Hello World) Tj ET", true)]
    [InlineData("small text", "BT /F1 13 Tf 2 5 Td (Hello World) Tj ET", false)]
    [InlineData("small text", "BT /F1 1 Tf 7 0 0 7 2 5 Tm (Hello World) Tj ET", false)]
    [InlineData("text in the middle", "BT /F1 10 Tf 2 11 Td (Hello World) Tj ET", true)]
    [InlineData("text in the middle", "BT /F1 10 Tf 2 12 Td (Hello World) Tj ET", false)]
    [InlineData("large text in the middle", "BT /F1 30 Tf 2 32.5 Td (Hello World) Tj ET", true)]
    [InlineData("large text in the middle", "BT /F1 30 Tf 2 31 Td (Hello World) Tj ET", false)]
    [InlineData("two lines", "BT /F1 10 Tf 14 TL 2 89 Td (Hello) Tj T* (World) Tj ET", true)]
    [InlineData("two lines", "BT /F1 10 Tf 14 TL 2 89 Td (Hello) Tj T* T* (World) Tj ET", false)] // Some software draws \r\n as two line breaks
    [InlineData("two lines", "BT /F1 10 Tf 2 89 Td (Hello World) Tj ET", false)] // and some draws none.
    [InlineData("two lines", "BT /F1 10 Tf 14 TL 2 89 Td (Hello) Tj ET", false)]
    [InlineData("two lines", "BT /F1 10 Tf 14 TL 2 103 Td T* (Hello) Tj T* (World) Tj T* (!) Tj ET", false)]
    [InlineData("two lines in a low field", "BT /F1 10 Tf 14 TL 2 14 Td (Hello) Tj T* (World) Tj ET", true)]
    [InlineData("two lines in a low field", "BT /F1 10 Tf 14 TL 2 13 Td (Hello) Tj T* (World) Tj ET", false)] // The second line is cut off.
    [InlineData("nine lines", "BT /F1 10 Tf 13.5 TL 2 187 Td (1) Tj T* (2) Tj T* (3) Tj T* (4) Tj T* (5) Tj T* (6) Tj T* (7) Tj T* (8) Tj T* (9) Tj ET", true)]
    [InlineData("a paragraph", "BT /F1 10 Tf 12 TL 2 88 Td (Hello World Hello World Hello World) Tj T* (Hello) Tj T* (World) Tj ET", true)] // It may break elsewhere.
    public async Task Signing_KeepsAppearances_OnlyIfTheyHaveWhatTheFieldAsksFor(string feature, string content, bool isKept)
    {
        (string Key, IToken Value) border = ("MK", Dictionary(("BC", Numbers(0))));
        (string Value, double Height, (string Key, IToken Value)[] Entries) field = feature switch
        {
            "a border" => ("Hello World", 20, [border]),
            "a border and no text" => ("", 20, [border]),
            "a border without color" => ("", 20, [("MK", Dictionary(("BC", Numbers())))]),
            "a border without width" => ("", 20, [border, ("BS", Dictionary(("W", new NumericToken(0))))]),
            "a background" => ("Hello World", 20, [("MK", Dictionary(("BG", Numbers(1, 1, 0))))]),
            "text at the right" => ("Hello World", 20, [("Q", new NumericToken(2))]),
            "no text at the right" => ("", 20, [("Q", new NumericToken(2))]),
            "centered text" => ("Hello World", 20, [("Q", new NumericToken(1))]),
            "a comb" => ("Hello World", 20, [("Ff", new NumericToken(1 << 24)), ("MaxLen", new NumericToken(11))]),
            "a comb without text" => ("", 20, [("Ff", new NumericToken(1 << 24)), ("MaxLen", new NumericToken(11))]),
            "a comb with a border" => ("Hello", 20, [("Ff", new NumericToken(1 << 24)), ("MaxLen", new NumericToken(5)), border]),
            "large text in the middle" => ("Hello World", 100, [("DA", new StringToken("/Helv 30 Tf 0 g"))]),
            "two lines" => ("Hello\nWorld", 100, [("Ff", new NumericToken(1 << 12))]),
            "two lines in a low field" => ("Hello\nWorld", 30, [("Ff", new NumericToken(1 << 12))]),
            "nine lines" => ("1\n2\n3\n4\n5\n6\n7\n8\n9", 200, [("Ff", new NumericToken(1 << 12))]),
            "a paragraph" => ("Hello World Hello World Hello World Hello World", 100, [("Ff", new NumericToken(1 << 12))]),
            _ => ("Hello World", 20, []),
        };
        var input = Form(add =>
        [
            Text("text", field.Value, [.. field.Entries, ("Rect", Numbers(50, 600, 250, 600 + field.Height)), ("AP", Dictionary(("N", add(Stream(content, field.Height)))))]),
        ]);

        var signed = await SignAsync(input);

        using var before = PdfDocument.Open(input);
        using var after = PdfDocument.Open(signed);
        Assert.False(RequestsAppearances(after));
        Assert.Equal(isKept, NormalAppearance(before, "text").Equals(NormalAppearance(after, "text")));
    }

    [Fact]
    public async Task Signing_KeepsAppearancesThatShowTheValueInAFormOfTheirOwn()
    {
        var input = Form(add =>
        {
            var inner = Dictionary(("XObject", Dictionary(("Inner", add(Stream("BT /F1 10 Tf 2 6 Td (Hello) Tj ET"))))));
            var outer = Stream("q 1 0 0 1 50 700 cm /Inner Do Q");
            var dictionary = outer.StreamDictionary.With(NameToken.Resources, inner).With(NameToken.Bbox, Numbers(50, 700, 250, 720));
            return [Text("text", "Hello", ("AP", Dictionary(("N", add(new StreamToken(dictionary, outer.Data))))))];
        });

        var signed = await SignAsync(input);

        using var before = PdfDocument.Open(input);
        using var after = PdfDocument.Open(signed);
        Assert.False(RequestsAppearances(after));
        Assert.Equal(NormalAppearance(before, "text"), NormalAppearance(after, "text"));
    }

    [Fact]
    public async Task Signing_KeepsAppearances_WithCharactersThatTheStandardFontsDoNotHave()
    {
        // In this font, the codes of Latin letters stand for Cyrillic ones.
        const string Letters = "begincmap 1 begincodespacerange <00> <FF> endcodespacerange 1 beginbfrange <41> <43> <0410> endbfrange endcmap";
        var input = Form(add =>
        {
            var font = Dictionary(
                ("Type", Name("Font")),
                ("Subtype", Name("Type1")),
                ("BaseFont", Name("Cyrillic")),
                ("FontDescriptor", Dictionary(("Type", Name("FontDescriptor")), ("FontName", Name("Cyrillic")), ("Flags", new NumericToken(4)))),
                ("FirstChar", new NumericToken(65)),
                ("LastChar", new NumericToken(67)),
                ("Widths", Numbers(700, 600, 650)),
                ("ToUnicode", add(new StreamToken(Dictionary(), Encoding.ASCII.GetBytes(Letters)))));
            var appearance = Stream("BT /F1 10 Tf 2 6 Td (ABC) Tj ET");
            var dictionary = appearance.StreamDictionary.With(NameToken.Resources, Dictionary(("Font", Dictionary(("F1", font)))));
            return [Text("text", "\u0410\u0411\u0412", ("AP", Dictionary(("N", add(new StreamToken(dictionary, appearance.Data))))))];
        });

        var signed = await SignAsync(input);

        using var before = PdfDocument.Open(input);
        using var after = PdfDocument.Open(signed);
        Assert.False(RequestsAppearances(after));
        Assert.Equal(NormalAppearance(before, "text"), NormalAppearance(after, "text"));
    }

    [Theory]
    [InlineData("Hello World", null)]
    [InlineData("Hello World", LibreOfficeBackground)]
    [InlineData("Hello World", "BT /F1 10 Tf 2 6 Td (World Hello) Tj ET")]
    [InlineData("Hello World", "BT /F1 10 Tf 2 6 Td (Hello World) Tj (!) Tj ET")]
    [InlineData("Hello World", "BT /F1 10 Tf -2 6 Td (Hello World) Tj ET")] // Some software cuts off text that does not fit.
    [InlineData("Hello World, Hello World, Hello World", "BT /F1 12 Tf 2 6 Td (Hello World, Hello World, Hello World) Tj ET")]
    [InlineData("Hello World", "BT /Missing 10 Tf 2 6 Td (Hello World) Tj ET")]
    [InlineData("Hello World", "BT /F1 10 Tf 2 6 Td (Hello World) Tj ET", false)]
    [InlineData("", "BT /F1 10 Tf 2 4 Td (I) Tj ET")]
    public async Task Signing_DrawsFieldsThatDoNotShowTheirValue(string value, string? content, bool hasBox = true)
    {
        var signed = await SignAsync(Form(add => [Text("text", value, content is null ? [] : [("AP", Dictionary(("N", add(Stream(content, hasBox ? 20 : null)))))])]));

        using var document = PdfDocument.Open(signed);
        Assert.False(RequestsAppearances(document));
        Assert.Contains(Hex(value) + " Tj", Appearance(document, Field(document, "text")));
    }

    [Fact]
    public async Task Signing_ComparesEveryFieldWithItsOwnAppearance()
    {
        (string Field, string Value, StreamToken Appearance)[] fields =
        [
            ("first", "One", Stream("BT /F1 10 Tf 2 6 Td (One) Tj ET")),
            ("unreadable", "Two", Unreadable),
            ("outdated", "Three", Stream("BT /F1 10 Tf 2 6 Td (Goodbye) Tj ET")),
            ("cut off", "Four", Stream("BT /F1 10 Tf 190 6 Td (Four) Tj ET")),
            ("last", "Five", Stream("BT /F1 10 Tf 2 6 Td (Five) Tj ET")),
        ];
        var input = Form(add => fields.Select(x => Text(x.Field, x.Value, ("AP", Dictionary(("N", add(x.Appearance)))))).ToArray());

        var signed = await SignAsync(input);

        using var before = PdfDocument.Open(input);
        using var after = PdfDocument.Open(signed);
        Assert.False(RequestsAppearances(after));
        Assert.Equal(NormalAppearance(before, "first"), NormalAppearance(after, "first"));
        Assert.Equal(NormalAppearance(before, "last"), NormalAppearance(after, "last"));
        Assert.All(fields.Skip(1).Take(3), x => Assert.Contains(Hex(x.Value) + " Tj", Appearance(after, Field(after, x.Field))));
    }

    [Theory]
    [InlineData("Ada", false)]
    [InlineData("Łódź", true)]
    public async Task Signing_LeavesTheForm_OnlyIfAValueOfTheSameEditCannotBeShown(string value, bool leavesForm)
    {
        var input = Form(_ => [Text("set", "Old"), Text("other", "Hello")]);
        var alreadySet = await EditAsync(input, x => x.SetFieldValue("set", value));
        byte[][] results =
        [
            await SignAsync(alreadySet),
            await EditAsync(input, x =>
            {
                x.SetFieldValue("set", value);
                x.Sign(new PdfSignature(TestCertificates.Signer));
            }),
            await EditAsync(input, x =>
            {
                x.AddSignatureField("Buyer", 1, Area);
                x.SetFieldValue("set", value);
                x.SignField("Buyer", new PdfSignature(TestCertificates.Signer));
            }),
            await EditAsync(input, x =>
            {
                x.Sign(new PdfSignature(TestCertificates.Signer));
                x.SetFieldValue("set", value);
            }),
        ];

        foreach (var signed in results)
        {
            using var document = PdfDocument.Open(signed);
            Assert.Equal(leavesForm, RequestsAppearances(document));
            Assert.Equal(!leavesForm, Field(document, "other").Dictionary.Data.ContainsKey("AP"));
            Assert.Contains(Hex(leavesForm ? "?" : value).TrimEnd('>'), Appearance(document, Field(document, "set")));
        }
    }

    [Theory]
    [InlineData("8", true)] // a cross
    [InlineData("4", false)]
    public async Task Signing_LeavesTheForm_OnlyIfABoxCheckedInTheSameEditAsksForAnotherMark(string mark, bool leavesForm)
    {
        var input = Form(_ => [[("FT", Name("Btn")), ("T", new StringToken("box")), ("MK", Dictionary(("CA", new StringToken(mark))))]]);
        byte[][] results =
        [
            await EditAsync(input, x =>
            {
                x.SetCheckBox("box", true);
                x.AddSignatureField("Buyer", 1, Area);
                x.SignField("Buyer", new PdfSignature(TestCertificates.Signer));
            }),
            await EditAsync(input, x =>
            {
                x.Sign(new PdfSignature(TestCertificates.Signer));
                x.SetCheckBox("box", true);
            }),
            await EditAsync(input, x =>
            {
                Assert.Empty(x.ImportXfdf(Encoding.UTF8.GetBytes(
                    "<xfdf xmlns=\"http://ns.adobe.com/xfdf/\"><fields><field name=\"box\"><value>Yes</value></field></fields></xfdf>")));
                x.Sign(new PdfSignature(TestCertificates.Signer));
            }),
        ];

        foreach (var signed in results)
        {
            using var document = PdfDocument.Open(signed);
            Assert.Equal(leavesForm, RequestsAppearances(document));
            Assert.Equal("Yes", ((NameToken)Field(document, "box").Dictionary.Data["AS"]).Data);
        }
    }

    [Fact]
    public async Task Signing_AfterAValueWasSet_KeepsItsDrawing()
    {
        var input = Form(_ => [Text("text", "Old")]);

        var signed = await EditAsync(input, x =>
        {
            x.SetFieldValue("text", "New");
            x.AddSignatureField("Buyer", 1, Area);
            x.Sign(new PdfSignature(TestCertificates.Signer));
        });

        Assert.Equal(1, CountOf(Encoding.ASCII.GetString(signed, input.Length, signed.Length - input.Length), "/PlasticF1"));
    }

    [Fact]
    public async Task Signing_DrawsEveryFieldWithTheValueThatItHas()
    {
        // Two fields with the same name, and one that takes the value from its parent.
        var signed = await SignAsync(WithFields(
            TestDocuments.WithPages(1),
            (page, add) =>
            [
                add(Widget(page, 700, Text("same", "First"))),
                add(Widget(page, 670, Text("same", "Second"))),
                add(Dictionary(("T", new StringToken("parent")), ("FT", Name("Tx")), ("V", new StringToken("Inherited")), ("Kids", new ArrayToken(
                [
                    add(Widget(page, 640, ("T", new StringToken("child")))),
                ])))),
            ],
            ("NeedAppearances", BooleanToken.True)));

        using var document = PdfDocument.Open(signed);
        Assert.False(RequestsAppearances(document));
        var shown = document.GetPage(1, TestContext.Current.CancellationToken).GetAnnotations().Take(3).Select(x => Appearance(document, x.AnnotationDictionary)).ToList();
        Assert.Contains(Hex("First"), shown[0]);
        Assert.Contains(Hex("Second"), shown[1]);
        Assert.Contains(Hex("Inherited"), shown[2]);
    }

    [Fact]
    public async Task Signing_DrawsFieldsWithWhatTheyInherit()
    {
        var signed = await SignAsync(WithFields(
            TestDocuments.WithPages(1),
            (page, add) =>
            [
                .. new (string Key, IToken Value)[][]
                {
                    Text("comb", "123", ("Ff", new NumericToken(1 << 24)), ("MaxLen", new NumericToken(5))),
                    [("FT", Name("Ch")), ("T", new StringToken("list")), ("Opt", new ArrayToken([new StringToken("A"), new StringToken("B")])), ("V", new StringToken("B"))],
                }.Select((x, i) => add(Dictionary([.. x, ("Kids", new ArrayToken([add(Widget(page, 700 - (i * 30), ("T", new StringToken("child"))))]))]))),
            ],
            ("NeedAppearances", BooleanToken.True),
            ("DA", new StringToken("/Helv 7 Tf 0 g"))));

        using var document = PdfDocument.Open(signed);
        Assert.False(RequestsAppearances(document));
        var shown = document.GetPage(1, TestContext.Current.CancellationToken).GetAnnotations().Take(2).Select(x => Appearance(document, x.AnnotationDictionary)).ToList();
        Assert.Equal(3, CountOf(shown[0], " Tj"));
        Assert.Equal((2, 1), (CountOf(shown[1], " Tj"), CountOf(shown[1], "0.6 0.75 0.86 rg")));
    }

    [Fact]
    public async Task Signing_DrawsAValueThatIsAStream()
    {
        var signed = await SignAsync(Form(add => [Text("long", string.Empty, ("V", add(new StreamToken(Dictionary(), Encoding.BigEndianUnicode.GetBytes("\uFEFFGrün")))))]));

        using var document = PdfDocument.Open(signed);
        Assert.False(RequestsAppearances(document));
        Assert.Contains("<4772FC6E> Tj", Appearance(document, Field(document, "long")));
    }

    [Fact]
    public async Task Signing_DrawsAValueThatIsHexadecimal()
    {
        var signed = await SignAsync(Form(_ => [Text("amount", string.Empty, ("V", new HexToken("3130A0".AsSpan())))])); // "10€" in PDFDocEncoding

        using var document = PdfDocument.Open(signed);
        Assert.False(RequestsAppearances(document));
        Assert.Contains("<313080> Tj", Appearance(document, Field(document, "amount")));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(1, "Red")]
    public async Task Signing_DrawsAnOptionWithoutValue_OnlyIfTheFieldSelectsIt(int? index, string? shown)
    {
        var options = new ArrayToken(
        [
            new ArrayToken([new StringToken(string.Empty), new StringToken("Choose a color")]),
            new ArrayToken([new StringToken("r"), new StringToken("Red")]),
        ]);

        var signed = await SignAsync(Form(_ =>
        [
            [
                ("FT", Name("Ch")), ("Ff", new NumericToken(1 << 17)), ("T", new StringToken("color")), ("Opt", options),
                .. index is { } i ? new[] { ("I", (IToken)Numbers(i)) } : [],
            ],
        ]));

        using var document = PdfDocument.Open(signed);
        Assert.False(RequestsAppearances(document));
        Assert.Contains(Hex(shown ?? string.Empty) + " Tj", Appearance(document, Field(document, "color")));
    }

    [Theory]
    [InlineData("Yes", "Yes", null, null, "Yes")]
    [InlineData("Off", "Off", null, null, "Yes")]
    [InlineData("Yes", null, null, null, "Yes")]
    [InlineData("agb", "agb", "agb", null, "agb")]
    [InlineData("Off", "Off", "agb", null, "agb")]
    [InlineData("Off", "Off", null, "agb", "agb")]
    public async Task Signing_DrawsCheckBoxesWithoutUsableAppearance(string value, string? state, string? brokenState, string? usableState, string expectedOnState)
    {
        // Some software writes the states without a bounding box or as null and relies on viewers.
        const string OwnMark = "1 0 0 RG 0 0 m 200 20 l S";
        var input = Form(add =>
        {
            var states = Dictionary(
                [.. brokenState is null ? [] : new[] { (brokenState, (IToken)add(Stream("BT /ZaDb 10 Tf (4) Tj ET", height: null))), ("Off", Name("Off")) },
                 .. usableState is null ? [] : new[] { (usableState, (IToken)add(Stream(OwnMark))), ("Off", NullToken.Instance) }]);
            return
            [
                [
                    ("FT", Name("Btn")), ("T", new StringToken("box")), ("V", Name(value)), ("MK", Dictionary(("BC", Numbers(0)))),
                    .. state is null ? [] : new[] { ("AS", (IToken)Name(state)) },
                    .. states.Data.Count == 0 ? [] : new[] { ("AP", (IToken)Dictionary(("N", states))) },
                ],
            ];
        });

        var signed = await SignAsync(input);

        using var document = PdfDocument.Open(signed);
        Assert.False(RequestsAppearances(document));
        var box = Field(document, "box").Dictionary;
        Assert.Equal(value, ((NameToken)box.Data["AS"]).Data);
        var normal = (DictionaryToken)((DictionaryToken)box.Data["AP"]).Data["N"];
        Assert.Equal(new[] { "Off", expectedOnState }, normal.Data.Keys.OrderBy(x => x != "Off"));
        var (on, off) = (Content(document, normal.Data[expectedOnState]), Content(document, normal.Data["Off"]));

        // The empty box, and the box with the two lines of the check mark.
        Assert.Equal((1, 0), (CountOf(off, " re\nS"), CountOf(off, " l ")));
        if (usableState is null)
        {
            Assert.Equal((1, 2), (CountOf(on, " re\nS"), CountOf(on, " l ")));
        }
        else
        {
            Assert.Equal(OwnMark, on);
        }
    }

    [Fact]
    public async Task Signing_DrawsOnlyWhatACheckBoxLacks()
    {
        const string EmptyBox = "1 0 0 RG 1 1 18 18 re S";
        var signed = await SignAsync(WithFields(
            TestDocuments.WithPages(1),
            (page, add) =>
            {
                var (on, off) = (add(Stream("0 0 9 9 re f")), add(Stream(EmptyBox)));
                var complete = Dictionary(("N", Dictionary(("On", on), ("Off", off))), ("D", Dictionary(("On", on))));
                var withoutMark = Dictionary(("N", Dictionary(("Off", off))));
                return
                [
                    add(Dictionary(("FT", Name("Btn")), ("T", new StringToken("box")), ("V", Name("On")), ("Kids", new ArrayToken(
                    [
                        add(Widget(page, 700, ("AS", Name("On")), ("AP", complete), ("MK", Dictionary(("CA", new StringToken("8")))))),
                        add(Widget(page, 670, ("AS", Name("On")), ("AP", withoutMark))),
                    ])))),
                ];
            },
            ("NeedAppearances", BooleanToken.True)));

        using var document = PdfDocument.Open(signed);
        Assert.False(RequestsAppearances(document));
        var appearances = document.GetPage(1, TestContext.Current.CancellationToken).GetAnnotations().Take(2)
            .Select(x => (DictionaryToken)x.AnnotationDictionary.Data["AP"]).ToList();
        Assert.True(appearances[0].Data.ContainsKey("D"));
        var drawn = (DictionaryToken)appearances[1].Data["N"];
        Assert.Equal(EmptyBox, Content(document, drawn.Data["Off"]));
        Assert.Equal(2, CountOf(Content(document, drawn.Data["On"]), " l "));
    }

    [Fact]
    public async Task Signing_DrawsFieldsWhoseAppearanceCannotBeRead()
    {
        var signed = await SignAsync(Form(add => [Text("text", "Hello", ("AP", Dictionary(("N", add(Unreadable)))))]));

        using var document = PdfDocument.Open(signed);
        Assert.False(RequestsAppearances(document));
        Assert.Contains(Hex("Hello") + " Tj", Appearance(document, Field(document, "text")));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData((1 << 15) | (1 << 25), false)]
    [InlineData((1 << 15) | (1 << 25), true)]
    public async Task Signing_GivesButtonsThatShowNothingWhileTheyAreOff_AnEmptyAppearance(int flags, bool hasBorderWithoutWidth)
    {
        // Otherwise PDFium marks them with a grey box.
        const string OnMark = "0 0 9 9 re f";
        var signed = await SignAsync(Form(add =>
        [
            [
                ("FT", Name("Btn")), ("Ff", new NumericToken(flags)), ("T", new StringToken("button")), ("V", Name("Off")),
                ("AP", Dictionary(("N", Dictionary(("A", add(Stream(OnMark))))), ("D", Dictionary(("A", add(Stream(OnMark))))))),
                ("MK", Dictionary([("CA", new StringToken("l")), .. hasBorderWithoutWidth ? new[] { ("BC", (IToken)Numbers(0)) } : []])),
                ("Border", Numbers(0, 0, 0)),
            ],
            [("FT", Name("Btn")), ("Ff", new NumericToken(1 << 16)), ("T", new StringToken("push button"))],
        ]));

        using var document = PdfDocument.Open(signed);
        Assert.False(RequestsAppearances(document));
        var button = Field(document, "button").Dictionary;
        Assert.Equal("Off", ((NameToken)button.Data["AS"]).Data);
        var appearances = (DictionaryToken)button.Data["AP"];
        Assert.True(appearances.Data.ContainsKey("D"));
        var normal = (DictionaryToken)appearances.Data["N"];
        Assert.Equal((OnMark, string.Empty), (Content(document, normal.Data["A"]), Content(document, normal.Data["Off"]).Trim()));
        Assert.False(Field(document, "push button").Dictionary.Data.ContainsKey("AP"));
    }

    /// <summary>
    /// Some software copies pages without the list of their fields, and lets the document refer to another object as the form, where
    /// it asks viewers to draw the fields.
    /// </summary>
    [Theory]
    [InlineData("a form without fields")]
    [InlineData("a field")]
    [InlineData("a page")]
    [InlineData("a content stream")]
    public async Task FieldsThatTheFormDoesNotList_AreDrawn(string form)
    {
        var listed = TestForms.Create(needAppearances: true);
        var input = WithoutFieldList(listed, form);

        Assert.Equal(Show(await EditAsync(listed, x => x.FlattenForm())), Show(await EditAsync(input, x => x.FlattenForm())));

        using var prepared = PdfDocument.Open(await EditAsync(input, x => x.AddSignatureField("Buyer", 1, Area)));
        Assert.True(RequestsAppearances(prepared));

        var signed = await SignAsync(input);
        Assert.Single(ReadSignatures(signed)).Cms.CheckSignature(verifySignatureOnly: true);
        using var document = PdfDocument.Open(signed);
        Assert.False(RequestsAppearances(document));
        var page = document.GetPage(1, TestContext.Current.CancellationToken);
        Assert.Equal("Body 1", page.Text);
        var widgets = page.GetAnnotations().Select(x => x.AnnotationDictionary).ToList();
        Assert.All(widgets, x => Assert.True(x.ContainsKey(NameToken.Ap)));
        Assert.Contains(Hex("Prefilled value"), Appearance(document, widgets.Single(x => x.TryGet(NameToken.T, out var name) && name is StringToken { Data: "prefilled" })));

        static string Show(byte[] pdf)
        {
            using var document = PdfDocument.Open(pdf);
            Assert.False(document.TryGetForm(out _));
            return document.GetPage(1, TestContext.Current.CancellationToken).Text;
        }
    }

    private static byte[] WithoutFieldList(byte[] input, string form)
    {
        using var document = PdfDocument.Open(input);
        var builder = new PdfIncrementalUpdateBuilder(document);
        var objects = new ObjectAccess(document, builder);
        var page = new PageEditor(objects).GetPage(1);
        var request = Name("NeedAppearances");
        IndirectReferenceToken reference;
        if (form == "a field")
        {
            reference = (IndirectReferenceToken)objects.Get<ArrayToken>(page.Dictionary, NameToken.Annots)!.Data.Last();
            objects.Replace(reference.Data, ((DictionaryToken)objects.Get(reference.Data)).With(request, BooleanToken.True));
        }
        else if (form == "a page")
        {
            reference = new IndirectReferenceToken(page.Reference);
            page.Update(page.Dictionary.With(request, BooleanToken.True));
        }
        else if (form == "a content stream")
        {
            reference = (IndirectReferenceToken)page.Dictionary.Data["Contents"];
            var content = (StreamToken)objects.Get(reference.Data);
            objects.Replace(reference.Data, new StreamToken(content.StreamDictionary.With(request, BooleanToken.True), content.Data));
        }
        else
        {
            reference = objects.Add(Dictionary((request.Data, BooleanToken.True)));
        }

        var root = document.Structure.Trailer.Root;
        objects.Replace(root, ((DictionaryToken)objects.Get(root)).With(NameToken.AcroForm, reference));
        return builder.Build();
    }

    [Theory]
    [InlineData(3, "Option D", 72.76)]
    [InlineData(null, "Option B", 95.88)]
    public async Task Signing_ShowsTheSelectedOptionAmongThoseWithTheSameValue(int? index, string expected, double highlight)
    {
        var options = new ArrayToken(new[] { ("100", "Option A"), ("200", "Option B"), ("300", "Option C"), ("200", "Option D") }
            .Select(x => (IToken)new ArrayToken([new StringToken(x.Item1), new StringToken(x.Item2)])).ToList());
        (string Key, IToken Value)[] Choice(string name, int flags) =>
        [
            ("FT", Name("Ch")), ("Ff", new NumericToken(flags)), ("T", new StringToken(name)), ("Opt", options), ("V", new StringToken("200")),
            ("Rect", Numbers(50, 600, 250, 720)), .. index is { } i ? new[] { ("I", (IToken)Numbers(i)) } : [],
        ];

        var signed = await SignAsync(Form(_ => [Choice("combo", 1 << 17), Choice("list", 0)]));

        using var document = PdfDocument.Open(signed);
        var combo = Appearance(document, Field(document, "combo"));
        Assert.Equal(1, CountOf(combo, " Tj"));
        Assert.Contains(Hex(expected) + " Tj", combo);

        // Only its line of the list is highlighted.
        var list = Appearance(document, Field(document, "list"));
        Assert.Equal(1, CountOf(list, "0.6 0.75 0.86 rg"));
        Assert.Contains(FormattableString.Invariant($"1 {highlight} 198 11.56 re"), list);
    }

    [Theory]
    [InlineData("ac", null, 47.44, 24.32)]
    [InlineData("c", 0, 24.32)]
    [InlineData("x", null)]
    public async Task Signing_HighlightsTheOptionsThatTheValueNames(string value, int? index, params double[] highlights)
    {
        // The list already has an appearance, which shows all options but not which of them are selected.
        var signed = await SignAsync(Form(add =>
        [
            [
                ("FT", Name("Ch")), ("Ff", new NumericToken(1 << 21)), ("T", new StringToken("list")),
                ("AP", Dictionary(("N", add(Stream("BT /F1 10 Tf 11.56 TL 2 49.5 Td (a) Tj T* (b) Tj T* (c) Tj ET", height: 60))))),
                ("Opt", new ArrayToken([new StringToken("a"), new StringToken("b"), new StringToken("c")])),
                ("V", new ArrayToken(value.Select(x => (IToken)new StringToken(x.ToString())).ToList())),
                ("Rect", Numbers(50, 600, 250, 660)), .. index is { } i ? new[] { ("I", (IToken)Numbers(i)) } : [],
            ],
        ]));

        using var document = PdfDocument.Open(signed);
        var appearance = Appearance(document, Field(document, "list"));
        Assert.Equal(highlights.Length, CountOf(appearance, "0.6 0.75 0.86 rg"));
        Assert.All(highlights, x => Assert.Contains(FormattableString.Invariant($"1 {x} 198 11.56 re"), appearance));
    }

    [Theory]
    [MemberData(nameof(NamesOfFieldsThatCannotBeDrawn))]
    public async Task Signing_LeavesTheForm_IfAFieldCannotBeDrawnAsViewersDo(string field)
    {
        var signed = await SignAsync(Form(_ => [Text("text", "Hello"), FieldsThatCannotBeDrawn[field]]));

        Assert.Single(ReadSignatures(signed)).Cms.CheckSignature(verifySignatureOnly: true);
        using var document = PdfDocument.Open(signed);
        Assert.True(RequestsAppearances(document));
        Assert.False(Field(document, "text").Dictionary.Data.ContainsKey("AP"));
    }

    public static TheoryData<string> NamesOfFieldsThatCannotBeDrawn => new(FieldsThatCannotBeDrawn.Keys);

    private static readonly DictionaryToken Script = Dictionary(("S", Name("JavaScript")), ("JS", new StringToken("AFNumber_Format(2, 0, 0, 0, \"$\", true);")));

    private static readonly Dictionary<string, (string Key, IToken Value)[]> FieldsThatCannotBeDrawn = new()
    {
        ["characters that the standard fonts do not have"] = Text("odd", "Łódź"),
        ["an option with such characters"] =
            [("FT", Name("Ch")), ("T", new StringToken("odd")), ("Opt", new ArrayToken([new StringToken("a"), new StringToken("π")]))],
        ["an amount that a script formats"] = Text("odd", "1234.5", ("AA", Dictionary(("F", Script)))),
        ["rich text"] = Text("odd", "Hello", ("Ff", new NumericToken(1 << 25))),
        ["a barcode"] = Text("odd", "Hello", ("PMD", Dictionary(("Symbology", Name("QRCode"))))),
        ["a line that is too long"] = Text("odd", new string('m', 25)),
        ["more lines than there is room for"] = Text("odd", "1\n2\n3", ("Ff", new NumericToken(1 << 12))),
        ["more characters than cells"] = Text("odd", "123", ("Ff", new NumericToken(1 << 24)), ("MaxLen", new NumericToken(2))),
        ["an option that is too long"] =
            [("FT", Name("Ch")), ("T", new StringToken("odd")), ("Opt", new ArrayToken([new StringToken("a"), new StringToken(new string('m', 25))]))],
        ["symbols"] = Text("odd", "4", ("DA", new StringToken("/ZaDb 10 Tf 0 g"))),
        ["symbols of a font with another name"] = Text("odd", "4", ("DA", new StringToken("/F2 10 Tf 0 g"))),
        ["options that are symbols"] =
            [("FT", Name("Ch")), ("T", new StringToken("odd")), ("Opt", new ArrayToken([new StringToken("4")])), ("DA", new StringToken("/ZaDb 10 Tf 0 g"))],
        ["bars"] = Text("odd", "*123*", ("DA", new StringToken("/Free3of9 10 Tf 0 g"))),
        ["a dashed border"] = Text("odd", "Hello", ("MK", Dictionary(("BC", Numbers(0)))), ("BS", Dictionary(("S", Name("D"))))),
        ["a dashed border of an older document"] =
            Text("odd", "Hello", ("MK", Dictionary(("BC", Numbers(0)))), ("Border", new ArrayToken([.. Numbers(0, 0, 1).Data, Numbers(3)]))),
        ["a check box with a cross"] =
            [("FT", Name("Btn")), ("T", new StringToken("odd")), ("AS", Name("Yes")), ("MK", Dictionary(("CA", new StringToken("8"))))],
        ["a check box with a cross that is hexadecimal"] =
            [("FT", Name("Btn")), ("T", new StringToken("odd")), ("AS", Name("Yes")), ("MK", Dictionary(("CA", HexText("8"))))],
        ["a check box in a state that it does not have"] =
            [("FT", Name("Btn")), ("T", new StringToken("odd")), ("AS", Name("On")), ("AP", Dictionary(("N", Dictionary(("Yes", Name("None"))))))],
        ["a check box with an inset border"] =
            [("FT", Name("Btn")), ("T", new StringToken("odd")), ("MK", Dictionary(("BC", Numbers(0)))), ("BS", Dictionary(("S", Name("I"))))],
        ["a radio button"] = [("FT", Name("Btn")), ("Ff", new NumericToken(1 << 15)), ("T", new StringToken("odd")), ("AS", Name("A"))],
        ["a radio button with a border"] = [("FT", Name("Btn")), ("Ff", new NumericToken(1 << 15)), ("T", new StringToken("odd")), ("MK", Dictionary(("BC", Numbers(0))))],
        ["a radio button with a background"] = [("FT", Name("Btn")), ("Ff", new NumericToken(1 << 15)), ("T", new StringToken("odd")), ("MK", Dictionary(("BG", Numbers(1))))],
        ["a push button"] =
            [("FT", Name("Btn")), ("Ff", new NumericToken(1 << 16)), ("T", new StringToken("odd")), ("MK", Dictionary(("CA", new StringToken("Print"))))],
    };

    [Theory]
    [InlineData("an amount that a script formats")]
    [InlineData("symbols")]
    [InlineData("rich text")]
    public async Task Signing_LeavesTheForm_IfAFieldShowsItsValueButViewersDrawItDifferently(string field)
    {
        var fields = FieldsThatCannotBeDrawn[field];
        var value = ((StringToken)fields.Single(x => x.Key == "V").Value).Data;

        var signed = await SignAsync(Form(add => [[.. fields, ("AP", Dictionary(("N", add(Stream($"BT /F1 10 Tf ({value}) Tj ET")))))]]));

        using var document = PdfDocument.Open(signed);
        Assert.True(RequestsAppearances(document));
    }

    [Theory]
    [InlineData("a field that the form does not list", false)]
    [InlineData("a link", false)]
    [InlineData("in the page itself", true)]
    [InlineData("without a name", true)]
    [InlineData("without a name, hidden", false)]
    [InlineData("missing in its field", true)]
    [InlineData("its own parent", true)]
    public async Task Signing_LeavesTheForm_IfAPageShowsAWidgetOfNoField(string widget, bool leavesForm)
    {
        var input = WithFields(
            TestDocuments.WithPages(2),
            (page, add) =>
            {
                var text = add(Widget(page, 700, Text("text", "Hello")));
                var other = add(Widget(
                    page,
                    670,
                    widget switch
                    {
                        "a field that the form does not list" => Text("other", "Hello"),
                        "a link" or "in the page itself" => [("Subtype", Name("Link"))],
                        "without a name" => [("FT", Name("Tx")), ("V", new StringToken("Hello"))],
                        "without a name, hidden" => [("FT", Name("Tx")), ("V", new StringToken("Hello")), ("F", new NumericToken(2))],
                        "its own parent" => [("Parent", new IndirectReferenceToken(new IndirectReference(text.Data.ObjectNumber + 1, 0)))],
                        _ => [],
                    }));
                return widget switch
                {
                    "without a name" or "without a name, hidden" => [text, other],
                    "missing in its field" =>
                    [
                        text,
                        add(Dictionary([.. Text("parent", "Hello"), ("Kids", new ArrayToken([add(Widget(page, 640))]))])),
                    ],
                    _ => [text],
                };
            },
            ("NeedAppearances", BooleanToken.True));
        if (widget == "in the page itself")
        {
            input = WithWidgetInPage(input);
        }

        var signed = await SignAsync(input);

        Assert.Single(ReadSignatures(signed)).Cms.CheckSignature(verifySignatureOnly: true);
        using var document = PdfDocument.Open(signed);
        Assert.Equal(leavesForm, RequestsAppearances(document));
        Assert.Equal(!leavesForm, Field(document, "text").Dictionary.Data.ContainsKey("AP"));
    }

    [Theory]
    [InlineData("a value that refers to itself", false)]
    [InlineData("a value that cannot be read", true)]
    [InlineData("a value without content", true)]
    [InlineData("options without content", true)]
    [InlineData("metadata that cannot be read", true)]
    public async Task Signing_IsNotPreventedByADamagedForm(string damage, bool leavesForm)
    {
        var unreadable = new StreamToken(Dictionary(("Type", Name("Metadata")), ("Subtype", Name("XML")), ("Filter", Name("Unknown"))), [1, 2, 3]);
        var input = Form(add =>
        {
            // The objects are numbered one after the other.
            var next = new IndirectReferenceToken(new IndirectReference(add(NullToken.Instance).Data.ObjectNumber + 1, 0));
            return
            [
                Text("text", "Hello", damage switch
                {
                    "a value that refers to itself" => [("V", add(next))],
                    "a value that cannot be read" => [("V", add(unreadable))],
                    "a value without content" => [("V", add(Name("Unreadable")))],
                    "options without content" => [("FT", Name("Ch")), ("Ff", new NumericToken(1 << 17)), ("Opt", add(Name("Unreadable")))],
                    _ => [],
                }),
            ];
        });
        if (damage == "metadata that cannot be read")
        {
            input = TestDocuments.WithCatalogEntry(input, "Metadata", unreadable);
        }

        var signed = await SignAsync(TestDocuments.WithUnreadableObjects(input));

        Assert.Single(ReadSignatures(signed)).Cms.CheckSignature(verifySignatureOnly: true);
        using var document = PdfDocument.Open(signed);
        var form = (DictionaryToken)document.Structure.Catalog.CatalogDictionary.Data["AcroForm"];
        Assert.Equal(leavesForm, form.ContainsKey(Name("NeedAppearances")));
    }

    [Fact]
    public async Task Signing_DrawsTheForm_IfOnlyFieldsThatNeedNotBeDrawnCannotBe()
    {
        var signed = await SignAsync(Form(add =>
        [
            Text("text", "Hello"),
            Text("empty amount", string.Empty, ("AA", Dictionary(("F", Script)))),
            Text("empty and low", string.Empty, ("Rect", Numbers(50, 600, 250, 605))),
            Text("checked amount", "12", ("AA", Dictionary(("K", Script)))),
            Text("hidden", "Łódź", ("F", new NumericToken(2))),
            Text("hidden amount", "12", ("F", new NumericToken(2)), ("AA", Dictionary(("F", Script)))),
            Text("without area", "Łódź", ("Rect", Numbers(50, 600, 50, 600))),
            Text("dashed", "Hello", ("AP", Dictionary(("N", add(Stream("BT /F1 10 Tf 2 6 Td (Hello) Tj ET"))))), ("BS", Dictionary(("S", Name("D"))))),
            [
                ("FT", Name("Btn")), ("T", new StringToken("cross")), ("AS", Name("Yes")), ("MK", Dictionary(("CA", new StringToken("8")))),
                ("AP", Dictionary(("N", Dictionary(("Yes", add(Stream("0 0 m 9 9 l S"))))))),
            ],
            [("FT", Name("Btn")), ("T", new StringToken("cross that is off")), ("AS", Name("Off")), ("MK", Dictionary(("BC", Numbers(0)), ("CA", new StringToken("8"))))],
            [("FT", Name("Btn")), ("T", new StringToken("check mark")), ("AS", Name("Yes")), ("MK", Dictionary(("CA", new StringToken("4"))))],
            [("FT", Name("Btn")), ("T", new StringToken("hidden box")), ("F", new NumericToken(2))],
        ]));

        using var document = PdfDocument.Open(signed);
        Assert.False(RequestsAppearances(document));
        Assert.Contains(Hex("Hello"), Appearance(document, Field(document, "text")));
        Assert.Contains(Hex("12"), Appearance(document, Field(document, "checked amount")));
        Assert.False(Field(document, "hidden").Dictionary.Data.ContainsKey("AP"));
        Assert.False(Field(document, "hidden box").Dictionary.Data.ContainsKey("AP"));
    }

    [Fact]
    public async Task Signing_DrawsFieldsThatAreOnlyPrinted()
    {
        var signed = await SignAsync(Form(_ => [Text("printed", "Hello", ("F", new NumericToken(4 | 32)))]));

        using var document = PdfDocument.Open(signed);
        Assert.False(RequestsAppearances(document));
        Assert.Contains(Hex("Hello"), Appearance(document, Field(document, "printed")));
    }

    [Fact]
    public async Task Signing_LeavesTheForm_ThatDoesNotAskForDrawing()
    {
        var signed = await SignAsync(Form(_ => [Text("text", "Hello")], needAppearances: false));

        using var document = PdfDocument.Open(signed);
        Assert.False(Field(document, "text").Dictionary.Data.ContainsKey("AP"));
    }

    [Fact]
    public async Task Signing_LeavesTheForm_IfADamagedFileLacksAFieldInItsTable()
    {
        var input = TestDocuments.WithUnlistedObject(
            Form(_ => [Text("text", "Hello"), Text("unlisted", "Hello")]),
            x => ((IndirectReferenceToken)((ArrayToken)x.GetPage(1, TestContext.Current.CancellationToken).Dictionary.Data["Annots"]).Data[1]).Data);

        var signed = await SignAsync(input);

        Assert.Single(ReadSignatures(signed)).Cms.CheckSignature(verifySignatureOnly: true);
        using var document = PdfDocument.Open(signed);
        Assert.True(RequestsAppearances(document));
        Assert.False(Field(document, "text").Dictionary.Data.ContainsKey("AP"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Signing_LeavesTheForm_OfADocumentThatIsAlreadySigned(bool setsValue)
    {
        var signed = await EditAsync(
            WithFields(
                TestDocuments.WithPages(1),
                (page, add) =>
                [
                    add(Widget(page, 700, Text("text", "Hello"))),
                    add(Widget(page, 670, ("FT", Name("Sig")), ("T", new StringToken("First")), ("V", add(Dictionary(("Type", Name("Sig"))))))),
                    add(Widget(page, 640, ("FT", Name("Sig")), ("T", new StringToken("Second")))),
                ],
                ("NeedAppearances", BooleanToken.True)),
            x =>
            {
                if (setsValue)
                {
                    x.SetFieldValue("text", "World");
                }

                x.SignField("Second", new PdfSignature(TestCertificates.Signer));
            });

        using var document = PdfDocument.Open(signed);
        Assert.True(RequestsAppearances(document));
        Assert.Equal(setsValue, Field(document, "text").Dictionary.Data.ContainsKey("AP"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Signing_LeavesTheForm_OfAPdfADocumentUnlessViolationsAreAllowed(bool allowViolations)
    {
        var signed = await EditAsync(TestDocuments.WithXmpMetadata(Form(_ => [Text("text", "Hello")]), TestDocuments.PdfAMetadata(2, "B")), x =>
        {
            x.AllowPdfAViolations = allowViolations;
            x.Sign(new PdfSignature(TestCertificates.Signer));
        });

        Assert.Single(ReadSignatures(signed)).Cms.CheckSignature(verifySignatureOnly: true);
        using var document = PdfDocument.Open(signed);
        Assert.Equal(!allowViolations, RequestsAppearances(document));
        Assert.Equal(allowViolations, Field(document, "text").Dictionary.Data.ContainsKey("AP"));
    }

    [Fact]
    public void Signing_WhenRefused_LeavesTheForm()
    {
        var input = Form(_ => [Text("text", "Hello")]);
        using var document = PdfDocument.Open(input);
        var editor = new PdfEditor(document);

        Assert.Throws<InvalidOperationException>(() => editor.Sign(new PdfSignature(TestCertificates.Signer) { FieldName = "text" }));
        Assert.Throws<ArgumentException>(() => editor.SignField("text", new PdfSignature(TestCertificates.Signer)));

        var output = editor.Build();
        Assert.DoesNotContain(" obj", Encoding.ASCII.GetString(output, input.Length, output.Length - input.Length));
    }

    [Theory]
    [InlineData(true, "Hello")]
    [InlineData(false, "Goodbye")]
    public void FlattenForm_KeepsTheLookOfFields_ThatNeedNotBeDrawn(bool needAppearances, string shown)
    {
        var ownLook = $"1 0 0 rg BT /F1 10 Tf 2 6 Td ({shown}) Tj ET";
        using var original = PdfDocument.Open(Form(add => [Text("text", "Hello", ("AP", Dictionary(("N", add(Stream(ownLook))))))], needAppearances));
        var editor = new PdfEditor(original);
        editor.FlattenForm();

        using var document = PdfDocument.Open(editor.Build());
        var resources = (DictionaryToken)document.GetPage(1, TestContext.Current.CancellationToken).Dictionary.Data["Resources"];
        var drawn = Assert.Single(((DictionaryToken)resources.Data["XObject"]).Data);
        Assert.Equal(ownLook, Content(document, drawn.Value));
    }

    [Fact]
    public void FlattenForm_DrawsFieldsThatDoNotShowTheirValue_IfTheFormAsksForIt()
    {
        using var original = PdfDocument.Open(Form(add =>
        [
            Text("outdated", "Hello", ("AP", Dictionary(("N", add(Stream("BT /F1 10 Tf 2 6 Td (Bye) Tj ET")))))),
            Text("cut off", "World", ("AP", Dictionary(("N", add(Stream("BT /F1 10 Tf 190 6 Td (World) Tj ET")))))),
        ]));
        var editor = new PdfEditor(original);
        editor.FlattenForm();

        using var document = PdfDocument.Open(editor.Build());
        var page = document.GetPage(1, TestContext.Current.CancellationToken);
        Assert.Equal("Body 1HelloWorld", page.Text);
        Assert.Equal(52, page.Letters.Single(x => x.Value == "W").StartBaseLine.X, 3);
    }

    [Fact]
    public async Task FlattenForm_AndSigning_DrawFields_IfAnAppearanceIsDamaged()
    {
        // Its font has an entry without a proper value. PdfPig can read that, but not write it.
        var font = Helvetica.With(Name("Name"), Name("Damaged"));
        var form = Form(add =>
        {
            var appearance = Stream("BT /F1 10 Tf (Hello) Tj ET");
            var dictionary = appearance.StreamDictionary.With(NameToken.Resources, Dictionary(("Font", Dictionary(("F1", font)))));
            return [Text("text", "Hello", ("AP", Dictionary(("N", add(new StreamToken(dictionary, appearance.Data))))))];
        });
        var latin1 = Encoding.GetEncoding("ISO-8859-1");
        var input = latin1.GetBytes(latin1.GetString(form).Replace("/Damaged", " damaged"));

        using var signed = PdfDocument.Open(await SignAsync(input));
        Assert.False(RequestsAppearances(signed));
        Assert.Contains(Hex("Hello") + " Tj", Appearance(signed, Field(signed, "text")));

        using var original = PdfDocument.Open(input);
        var editor = new PdfEditor(original);
        editor.FlattenForm();
        using var flattened = PdfDocument.Open(editor.Build());
        Assert.Equal("Body 1Hello", flattened.GetPage(1, TestContext.Current.CancellationToken).Text);
    }

    private static byte[] Form(Func<Func<IToken, IndirectReferenceToken>, (string Key, IToken Value)[][]> createFields, bool needAppearances = true) => WithFields(
        TestDocuments.WithPages(1),
        (page, add) => createFields(add).Select((x, i) => (IToken)add(Widget(page, 700 - (i * 30), x))).ToList(),
        ("NeedAppearances", needAppearances ? BooleanToken.True : BooleanToken.False),
        ("DA", new StringToken("/Helv 10 Tf 0 g")),
        ("DR", Dictionary(("Font", Dictionary(("F2", Dictionary(("Type", Name("Font")), ("Subtype", Name("Type1")), ("BaseFont", Name("ZapfDingbats")))))))));

    /// <summary>Gives the first page a widget that is no object of its own.</summary>
    private static byte[] WithWidgetInPage(byte[] input)
    {
        using var document = PdfDocument.Open(input);
        var builder = new PdfIncrementalUpdateBuilder(document);
        var page = new PageEditor(new ObjectAccess(document, builder)).GetPage(1);
        var widget = Widget(new IndirectReferenceToken(page.Reference), 640, Text("other", "Hello"));
        page.Update(page.Dictionary.With(NameToken.Annots, new ArrayToken([widget])));
        return builder.Build();
    }

    private static DictionaryToken Widget(IToken page, double bottom, params (string Key, IToken Value)[] entries) => Dictionary(
    [
        ("Type", Name("Annot")), ("Subtype", Name("Widget")), ("P", page), ("F", new NumericToken(4)), ("Rect", Numbers(50, bottom, 250, bottom + 20)), .. entries,
    ]);

    private static (string Key, IToken Value)[] Text(string name, string value, params (string Key, IToken Value)[] entries) =>
        [("FT", Name("Tx")), ("T", new StringToken(name)), ("V", new StringToken(value)), .. entries];

    /// <summary>An appearance as wide as the fields. Without a height, it has no bounding box.</summary>
    private static StreamToken Stream(string content, double? height = 20) => new(
        Dictionary(
        [
            ("Type", Name("XObject")), ("Subtype", Name("Form")), ("Resources", Dictionary(("Font", Dictionary(("F1", Helvetica))))),
            .. height is { } top ? new[] { ("BBox", (IToken)Numbers(0, 0, 200, top)) } : [],
        ]),
        Encoding.ASCII.GetBytes(content));

    /// <summary>An appearance with a filter that nobody knows.</summary>
    private static StreamToken Unreadable => new(Stream(string.Empty).StreamDictionary.With(NameToken.Filter, Name("Unknown")), [1, 2, 3]);

    private static Task<byte[]> SignAsync(byte[] input) => EditAsync(input, x => x.Sign(new PdfSignature(TestCertificates.Signer)));

    private static async Task<byte[]> EditAsync(byte[] input, Action<PdfEditor> edit)
    {
        using var document = PdfDocument.Open(input);
        var editor = new PdfEditor(document);
        edit(editor);
        return await editor.BuildAsync(TestContext.Current.CancellationToken);
    }

    private static bool RequestsAppearances(PdfDocument document)
    {
        Assert.True(document.TryGetForm(out var form));
        return form.NeedAppearances;
    }

    private static AcroFieldBase Field(PdfDocument document, string name)
    {
        Assert.True(document.TryGetForm(out var form));
        return Assert.Single(form.Fields, x => x.Information.PartialName == name);
    }

    private static IndirectReference NormalAppearance(PdfDocument document, string field) =>
        ((IndirectReferenceToken)((DictionaryToken)Field(document, field).Dictionary.Data["AP"]).Data["N"]).Data;

    private static string Content(PdfDocument document, IToken stream) => Encoding.ASCII.GetString(
        ((StreamToken)document.Structure.GetObject(((IndirectReferenceToken)stream).Data).Data).Decode(document.Structure.FilterProvider).ToArray());

    /// <summary>The bytes of all hexadecimal strings in a content stream.</summary>
    private static byte[] FromHex(string content) => content.Split('<').Skip(1).Select(x => x.Substring(0, x.IndexOf('>')))
        .SelectMany(x => Enumerable.Range(0, x.Length / 2).Select(i => Convert.ToByte(x.Substring(i * 2, 2), 16))).ToArray();

    private static int CountOf(string text, string value) => (text.Length - text.Replace(value, string.Empty).Length) / value.Length;
}
