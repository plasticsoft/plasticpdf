using System.Globalization;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.AcroForms;
using UglyToad.PdfPig.AcroForms.Fields;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace PlasticPdf.Tests.Forms;

public sealed class FormTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void SetFieldValue_Text_SetsTheValueAndItsAppearance()
    {
        var result = Edit(TestForms.Create(), e => e.SetFieldValue("name", "Jane Doe"));

        using var document = PdfDocument.Open(result);
        var field = Assert.IsType<AcroTextField>(Field(document, "name"));
        Assert.Equal("Jane Doe", field.Value);
        Assert.Contains(Hex("Jane Doe") + " Tj", Appearance(document, field.Dictionary));
    }

    [Fact]
    public void SetFieldValue_FindsFieldsByTheirFullName()
    {
        var result = Edit(TestForms.Create(), e => e.SetFieldValue("address.street", "Main Street 1"));

        using var document = PdfDocument.Open(result);
        var widget = Widgets(document).Single(x => x.Data.TryGetValue("T", out var name) && name is StringToken { Data: "street" });
        var appearance = Appearance(document, widget);
        Assert.Contains(Hex("Main Street 1") + " Tj", appearance);
        Assert.Contains("0 0 1 rg", appearance);
        Assert.Contains("/PlasticF1 10 Tf", appearance);
    }

    [Fact]
    public void SetFieldValue_Multiline_WrapsTheText()
    {
        var text = "The quick brown fox jumps over the lazy dog, again and again and again.\nSecond paragraph";

        var result = Edit(TestForms.Create(), e => e.SetFieldValue("notes", text));

        using var document = PdfDocument.Open(result);
        var appearance = Appearance(document, Field(document, "notes").Dictionary);
        Assert.True(CountOf(appearance, " Tj") >= 3, appearance);
        Assert.Contains(Hex("Second paragraph") + " Tj", appearance);

        // The field has no default appearance of its own, so the text looks as the form says.
        Assert.Contains("0 0.5 0 rg", appearance);
    }

    [Theory]
    [InlineData("First\nSecond")]
    [InlineData("First\rSecond")]
    [InlineData("First\r\nSecond")]
    [InlineData("First\u2028Second")]
    [InlineData("First\u2029Second")]
    public void SetFieldValue_Multiline_StartsANewLineAtEveryKindOfLineBreak(string text)
    {
        var result = Edit(TestForms.Create(), e => e.SetFieldValue("notes", text));

        using var document = PdfDocument.Open(result);
        var appearance = Appearance(document, Field(document, "notes").Dictionary);
        Assert.Contains(Hex("First") + " Tj", appearance);
        Assert.Contains(Hex("Second") + " Tj", appearance);
    }

    [Fact]
    public void SetFieldValue_SingleLine_ShowsLineBreaksAndTabsAsSpaces()
    {
        var result = Edit(TestForms.Create(), e => e.SetFieldValue("name", "Main Street 1\r\n12345\tBerlin"));

        using var document = PdfDocument.Open(result);
        Assert.Contains(Hex("Main Street 1 12345 Berlin") + " Tj", Appearance(document, Field(document, "name").Dictionary));
    }

    [Fact]
    public void SetFieldValue_DrawsEveryWidgetInItsOwnFontAndAlignment()
    {
        var input = TestForms.WithFields(TestDocuments.WithPages(1), (page, add) =>
        [
            add(TestForms.Dictionary(
                ("FT", TestForms.Name("Tx")), ("T", new StringToken("twice")), ("DA", TestForms.HexText("/Helv 10 Tf 0 g")), ("Q", new NumericToken(1)),
                ("Kids", new ArrayToken([add(Kid(page)), add(Kid(page, ("DA", new StringToken("/Cour 8 Tf 1 0 0 rg")), ("Q", new NumericToken(2))))])))),
        ]);

        using var document = PdfDocument.Open(Edit(input, e => e.SetFieldValue("twice", "12")));

        var appearances = Widgets(document).Select(x => Appearance(document, x)).ToList();
        Assert.Contains(" 10 Tf\n0 g\n1 0 0 1 44.44 ", appearances[0]); // The field is 100 wide and each digit 5.56.
        Assert.Contains(" 8 Tf\n1 0 0 rg\n1 0 0 1 88.4 ", appearances[1]); // The padding is 2 and each digit 4.8 wide.

        static DictionaryToken Kid(IToken page, params (string Key, IToken Value)[] entries) => TestForms.Dictionary(
        [
            ("Type", TestForms.Name("Annot")), ("Subtype", TestForms.Name("Widget")), ("P", page), ("Rect", TestForms.Numbers(100, 500, 200, 520)), .. entries,
        ]);
    }

    [Fact]
    public void SetFieldValue_Password_DoesNotShowTheText()
    {
        var input = TestForms.WithFields(TestDocuments.WithPages(1), (page, add) =>
        [
            add(TestForms.Dictionary(
                ("Type", TestForms.Name("Annot")), ("Subtype", TestForms.Name("Widget")), ("FT", TestForms.Name("Tx")), ("T", new StringToken("password")),
                ("Ff", new NumericToken(1 << 13)), ("Rect", TestForms.Numbers(100, 500, 200, 520)), ("P", page))),
        ]);

        using var document = PdfDocument.Open(Edit(input, e => e.SetFieldValue("password", "secret")));

        var field = Field(document, "password").Dictionary;
        Assert.Equal("secret", ((StringToken)field.Data["V"]).Data);
        Assert.Contains(Hex("******") + " Tj", Appearance(document, field));
    }

    [Fact]
    public void SetFieldValue_Comb_PutsEachCharacterIntoItsCell()
    {
        var result = Edit(TestForms.Create(), e => e.SetFieldValue("pin", "1234"));

        using var document = PdfDocument.Open(result);
        var appearance = Appearance(document, Field(document, "pin").Dictionary);
        Assert.Equal(4, CountOf(appearance, " Tj"));
    }

    [Fact]
    public void SetFieldValue_Combo_TakesTheDisplayedTextOrTheExportValue()
    {
        var byText = Edit(TestForms.Create(), e => e.SetFieldValue("country", "France"));
        var byExport = Edit(TestForms.Create(), e => e.SetFieldValue("country", "FR"));

        foreach (var result in new[] { byText, byExport })
        {
            using var document = PdfDocument.Open(result);
            var field = Field(document, "country");
            Assert.Equal("FR", ((StringToken)field.Dictionary.Data["V"]).Data);
            Assert.Contains(Hex("France") + " Tj", Appearance(document, field.Dictionary));
        }
    }

    [Fact]
    public void SetFieldValue_EditableCombo_TakesTextThatIsNoOption()
    {
        var input = TestForms.WithFields(TestDocuments.WithPages(1), (page, add) =>
        [
            add(TestForms.Dictionary(
                ("Type", TestForms.Name("Annot")), ("Subtype", TestForms.Name("Widget")), ("FT", TestForms.Name("Ch")), ("T", new StringToken("color")),
                ("Ff", new NumericToken((1 << 17) | (1 << 18))), ("Opt", new ArrayToken([new StringToken("Red")])), ("I", TestForms.Numbers(0)),
                ("Rect", TestForms.Numbers(100, 500, 200, 520)), ("P", page))),
        ]);

        using var document = PdfDocument.Open(Edit(input, e => e.SetFieldValue("color", "Own text")));

        var field = Field(document, "color").Dictionary;
        Assert.Equal("Own text", ((StringToken)field.Data["V"]).Data);
        Assert.False(field.ContainsKey(TestForms.Name("I")));
        Assert.Contains(Hex("Own text") + " Tj", Appearance(document, field));
    }

    [Fact]
    public void SetFieldValue_ListBox_HighlightsTheSelectedOption()
    {
        var result = Edit(TestForms.Create(), e => e.SetFieldValue("languages", "German"));

        using var document = PdfDocument.Open(result);
        var field = Assert.IsType<AcroListBoxField>(Field(document, "languages"));
        Assert.Equal(new[] { 1 }, field.SelectedOptionIndices);
        var appearance = Appearance(document, field.Dictionary);
        Assert.Contains("0.6 0.75 0.86 rg", appearance);
        Assert.Contains(Hex("English") + " Tj", appearance);
    }

    [Theory]
    [InlineData("2", "2", 1, "3")] // Export values come before displayed texts.
    [InlineData("3", "2", 1, "3")]
    [InlineData("a\r\nb", "a\r\nb", 2, "4")]
    public void SetFieldValue_FindsOptions(string value, string expected, int index, string shown)
    {
        var options = new ArrayToken([Texts("1", "2"), Texts("2", "3"), Texts("a\r\nb", "4")]);
        var input = WithField(new StringToken("field"), "Ch", ("Ff", new NumericToken(1 << 17)), ("Opt", options));

        using var document = PdfDocument.Open(Edit(input, e => e.SetFieldValue("field", value)));

        var field = Field(document, "field").Dictionary;
        Assert.Equal((expected, $"[ {index} ]"), (((StringToken)field.Data["V"]).Data, field.Data["I"].ToString()));
        Assert.Contains(Hex(shown) + " Tj", Appearance(document, field));

        static ArrayToken Texts(params string[] texts) => new(texts.Select(x => new StringToken(x)).ToArray());
    }

    [Fact]
    public void SetFieldValue_ClearsChoicesAndRadioButtons()
    {
        var filled = Edit(TestForms.Create(), e =>
        {
            e.SetFieldValue("country", "France");
            e.SetFieldValue("languages", "German");
            e.SetFieldValue("color", "Blue");
        });

        using var document = PdfDocument.Open(Edit(filled, e =>
        {
            e.SetFieldValue("country", string.Empty);
            e.SetFieldValue("languages", string.Empty);
            e.SetFieldValue("color", "Off");
        }));

        foreach (var field in new[] { "country", "languages" }.Select(x => Field(document, x).Dictionary))
        {
            Assert.Equal((string.Empty, false), (((StringToken)field.Data["V"]).Data, field.ContainsKey(TestForms.Name("I"))));
            Assert.DoesNotContain(Hex("France"), Appearance(document, field));
            Assert.DoesNotContain("0.6 0.75 0.86 rg", Appearance(document, field));
        }

        Assert.Equal("Off", ((NameToken)Field(document, "color").Dictionary.Data["V"]).Data);
        Assert.All(Widgets(document).Where(x => x.Data.ContainsKey("AS")), x => Assert.Equal("Off", ((NameToken)x.Data["AS"]).Data));
    }

    [Fact]
    public void SetFieldValue_RemovesTheOldRichText()
    {
        // Viewers that support rich text would show it instead of the value.
        var input = WithField(new StringToken("field"), "Tx", ("Ff", new NumericToken(1 << 25)), ("RV", new StringToken("<body><p>Old</p></body>")));

        using var document = PdfDocument.Open(Edit(input, e => e.SetFieldValue("field", "New")));

        Assert.False(Field(document, "field").Dictionary.ContainsKey(TestForms.Name("RV")));
    }

    [Fact]
    public void SetFieldValue_FindsNamesInHexadecimalStrings()
    {
        // 85 is an en dash in PDFDocEncoding.
        var input = WithField(new HexToken("4120852042".AsSpan()), "Tx");

        using var document = PdfDocument.Open(Edit(input, e => e.SetFieldValue("A \u2013 B", "Found")));

        Assert.True(document.TryGetForm(out var form));
        Assert.Equal("Found", ((StringToken)Assert.Single(form.Fields).Dictionary.Data["V"]).Data);
    }

    [Theory]
    [InlineData("Yes", "Yes", "/Yes /Yes")]
    [InlineData("Yes", "On", null)] // Boxes to choose from, although they are several fields.
    public void AllFieldsWithTheSameName_GetTheValue(string firstState, string secondState, string? expected)
    {
        var input = TestForms.WithFields(TestDocuments.WithPages(1), (page, add) =>
        {
            IToken mark = add(new StreamToken(TestForms.Dictionary(("BBox", TestForms.Numbers(0, 0, 15, 15))), Encoding.ASCII.GetBytes("0 0 9 9 re f")));
            IToken Text() => add(TestForms.Dictionary(
                ("Type", TestForms.Name("Annot")), ("Subtype", TestForms.Name("Widget")), ("FT", TestForms.Name("Tx")), ("T", new StringToken("text")),
                ("Rect", TestForms.Numbers(100, 600, 200, 620)), ("P", page)));
            IToken Box(string state) => add(CheckBox(page, ("AP", TestForms.Dictionary(("N", TestForms.Dictionary((state, mark)))))));
            return [Text(), Text(), Box(firstState), Box(secondState)];
        });

        using var document = PdfDocument.Open(Edit(input, e =>
        {
            e.SetFieldValue("text", "Same");
            if (expected is null)
            {
                Assert.Throws<ArgumentException>(() => e.SetCheckBox("box", true));
                e.SetFieldValue("box", secondState);
            }
            else
            {
                e.SetCheckBox("box", true);
            }
        }));

        Assert.True(document.TryGetForm(out var form));
        Assert.Equal(["(Same)", "(Same)", $"/{secondState}", $"/{secondState}"], form.Fields.Select(x => x.Dictionary.Data["V"].ToString()));
        Assert.Equal(expected ?? $"/Off /{secondState}", string.Join(" ", form.Fields.Skip(2).Select(x => x.Dictionary.Data["AS"])));
        Assert.All(form.Fields.Take(2), x => Assert.Contains(Hex("Same") + " Tj", Appearance(document, x.Dictionary)));
    }

    [Fact]
    public void FieldsWithTheSameName_StayAsTheyAre_IfOneIsOfAnotherKind()
    {
        var input = TestForms.WithFields(TestDocuments.WithPages(1), (page, add) =>
        {
            IToken Field(string name, string type, int flags = 0) => add(TestForms.Dictionary(
                ("FT", TestForms.Name(type)), ("T", new StringToken(name)), ("Ff", new NumericToken(flags)), ("Rect", TestForms.Numbers(100, 500, 200, 520)), ("P", page)));
            return [Field("text", "Tx"), Field("text", "Btn", 1 << 16), Field("box", "Btn"), Field("box", "Tx")];
        });

        var result = Edit(input, e =>
        {
            Assert.Throws<NotSupportedException>(() => e.SetFieldValue("text", "x"));
            Assert.Throws<ArgumentException>(() => e.SetCheckBox("box", true));
        });

        Assert.DoesNotContain(" obj", Encoding.ASCII.GetString(result, input.Length, result.Length - input.Length));
    }

    [Fact]
    public void SetFieldValue_DoesNotCheckTheLengthOfText()
    {
        var input = WithField(new StringToken("field"), "Tx", ("MaxLen", new NumericToken(2)));

        using var document = PdfDocument.Open(Edit(input, e => e.SetFieldValue("field", "Longer")));

        Assert.Equal("Longer", ((StringToken)Field(document, "field").Dictionary.Data["V"]).Data);
    }

    [Fact]
    public void SetFieldValue_Radio_TakesTheNamesOfButtonsButNotTheirExportValues()
    {
        IToken appearance = TestForms.Dictionary(("N", TestForms.Dictionary(("0", NullToken.Instance))));
        var input = WithField(
            new StringToken("field"), "Btn", ("Ff", new NumericToken(1 << 15)), ("Opt", new ArrayToken([new StringToken("Visa")])), ("AP", appearance));

        Edit(input, e =>
        {
            e.SetFieldValue("field", "0");
            Assert.Contains("Buttons: 0, Off.", Assert.Throws<ArgumentException>(() => e.SetFieldValue("field", "Visa")).Message);
        });
    }

    [Fact]
    public void SetFieldValue_RejectsValuesThatAreNoOption()
    {
        using var document = PdfDocument.Open(TestForms.Create());
        var editor = new PdfEditor(document);

        var exception = Assert.Throws<ArgumentException>(() => editor.SetFieldValue("country", "Spain"));
        Assert.Contains("DE, FR", exception.Message);
        Assert.Throws<ArgumentException>(() => editor.SetFieldValue("color", "Green"));
    }

    [Fact]
    public void SetFieldValue_RejectsUnknownFieldsAndNamesTheKnownOnes()
    {
        using var document = PdfDocument.Open(TestForms.Create());
        var editor = new PdfEditor(document);

        var exception = Assert.Throws<ArgumentException>(() => editor.SetFieldValue("street", "x"));
        Assert.Contains("address.street", exception.Message);
    }

    [Fact]
    public void Messages_NameAtMost20FieldsOrStates()
    {
        var names = Enumerable.Range(10, 21).Select(x => $"{x}").ToArray();
        var fields = TestForms.WithFields(TestDocuments.WithPages(1), (_, add) =>
            [.. names.Select(x => add(TestForms.Dictionary(("FT", TestForms.Name("Tx")), ("T", new StringToken(x)))))]);

        var known = $": {string.Join(", ", names.Take(20))}, ….";
        Edit(fields, e => Assert.Contains(known, Assert.Throws<ArgumentException>(() => e.SetFieldValue("x", "y")).Message));
        Edit(Boxes(names), e => Assert.Contains(known, Assert.Throws<ArgumentException>(() => e.SetCheckBox("status", true)).Message));
    }

    [Theory]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(20_000)]
    public void SetFieldValue_FindsFieldsAsDeepAsPdfPigDoes(int depth)
    {
        var input = TestForms.WithFields(TestDocuments.WithPages(1), (page, add) =>
        {
            // The objects are numbered one after the other, and the parent of each field comes next.
            static IToken Parent(IndirectReferenceToken previous) => new IndirectReferenceToken(new IndirectReference(previous.Data.ObjectNumber + 2, 0));

            var field = add(NullToken.Instance);
            field = add(TestForms.Dictionary(
                ("Type", TestForms.Name("Annot")), ("Subtype", TestForms.Name("Widget")), ("FT", TestForms.Name("Tx")), ("T", new StringToken("deep")),
                ("Rect", TestForms.Numbers(100, 500, 200, 520)), ("P", page), ("Parent", Parent(field))));
            for (var i = 1; i < depth; i++)
            {
                field = add(TestForms.Dictionary(
                    [("T", new StringToken("x")), ("Kids", new ArrayToken([field])), .. i < depth - 1 ? new[] { ("Parent", Parent(field)) } : []]));
            }

            return [field];
        });

        using var document = PdfDocument.Open(input);
        Assert.True(document.TryGetForm(out var form));
        var isFound = Flatten(form.Fields).Any(x => x.Information.PartialName == "deep");
        Assert.Equal(depth <= 64, isFound);

        var editor = new PdfEditor(document);
        var name = string.Concat(Enumerable.Repeat("x.", depth - 1)) + "deep";
        if (isFound)
        {
            editor.SetFieldValue(name, "Found");
        }
        else
        {
            Assert.Throws<ArgumentException>(() => editor.SetFieldValue(name, "Found"));
        }
    }

    [Fact]
    public void SetFieldValue_Radio_SelectsOneButton()
    {
        var result = Edit(TestForms.Create(), e => e.SetFieldValue("color", "Blue"));

        using var document = PdfDocument.Open(result);
        var group = Field(document, "color");
        Assert.Equal("Blue", ((NameToken)group.Dictionary.Data["V"]).Data);
        var states = Widgets(document).Where(x => x.Data.ContainsKey("Parent") && x.Data.ContainsKey("AS")).Select(x => ((NameToken)x.Data["AS"]).Data).ToList();
        Assert.Equal(new[] { "Off", "Blue" }, states);
    }

    [Fact]
    public void SetCheckBox_WithoutAppearance_CreatesOne()
    {
        var result = Edit(TestForms.Create(), e => e.SetCheckBox("agree", true));

        using var document = PdfDocument.Open(result);
        var field = Assert.IsType<AcroCheckboxField>(Field(document, "agree"));
        Assert.True(field.IsChecked);
        Assert.Equal("Yes", ((NameToken)field.Dictionary.Data["AS"]).Data);
        var normal = (DictionaryToken)((DictionaryToken)field.Dictionary.Data["AP"]).Data["N"];
        Assert.True(normal.Data.ContainsKey("Yes") && normal.Data.ContainsKey("Off"));
    }

    [Fact]
    public void SetCheckBox_UsesTheBoxesOwnOnState()
    {
        var checkedOnce = Edit(TestForms.Create(), e => e.SetCheckBox("newsletter", true));
        var clearedAgain = Edit(checkedOnce, e => e.SetCheckBox("newsletter", false));

        using (var document = PdfDocument.Open(checkedOnce))
        {
            var field = Field(document, "newsletter");
            Assert.Equal("On", ((NameToken)field.Dictionary.Data["V"]).Data);
            Assert.Equal("On", ((NameToken)field.Dictionary.Data["AS"]).Data);
        }

        using (var document = PdfDocument.Open(clearedAgain))
        {
            Assert.Equal("Off", ((NameToken)Field(document, "newsletter").Dictionary.Data["AS"]).Data);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SetCheckBox_ReplacesAnAppearanceThatViewersCannotShow(bool isChecked)
    {
        // Without a bounding box, as some software writes it.
        var input = TestForms.WithFields(TestDocuments.WithPages(1), (page, add) =>
        {
            var mark = add(new StreamToken(DictionaryToken.Empty, Encoding.ASCII.GetBytes("BT /ZaDb 10 Tf (4) Tj ET")));
            return [add(CheckBox(page, ("AP", TestForms.Dictionary(("N", TestForms.Dictionary(("terms", mark)))))))];
        });

        using var document = PdfDocument.Open(Edit(input, e => e.SetCheckBox("box", isChecked)));

        var box = Field(document, "box").Dictionary;
        Assert.Equal(isChecked ? "terms" : "Off", ((NameToken)box.Data["AS"]).Data);
        var states = (DictionaryToken)((DictionaryToken)box.Data["AP"]).Data["N"];
        Assert.Equal(["Off", "terms"], states.Data.Keys.OrderBy(x => x, StringComparer.Ordinal));
        foreach (var state in states.Data.Values)
        {
            Assert.True(((StreamToken)document.Structure.GetObject(((IndirectReferenceToken)state).Data).Data).StreamDictionary.ContainsKey(NameToken.Bbox));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SetCheckBox_ReplacesAnAppearanceWithoutStates(bool isChecked)
    {
        // It would show the same whether the box is checked or not.
        var input = TestForms.WithFields(TestDocuments.WithPages(1), (page, add) =>
        {
            var mark = add(new StreamToken(TestForms.Dictionary(("BBox", TestForms.Numbers(0, 0, 15, 15))), Encoding.ASCII.GetBytes("0 0 9 9 re f")));
            return [add(CheckBox(page, ("AP", TestForms.Dictionary(("N", mark)))))];
        });

        using var document = PdfDocument.Open(Edit(input, e => e.SetCheckBox("box", isChecked)));

        var box = Field(document, "box").Dictionary;
        Assert.Equal(isChecked ? "Yes" : "Off", ((NameToken)box.Data["AS"]).Data);
        var states = (DictionaryToken)((DictionaryToken)box.Data["AP"]).Data["N"];
        Assert.Equal((2, 0), (CountOf(Content(document, states.Data["Yes"]), " l "), CountOf(Content(document, states.Data["Off"]), " l ")));
    }

    [Theory]
    [InlineData("/ZaDb 0 Tf 1 0 0 rg", "1 0 0 RG")]
    [InlineData("/ZaDb 0 Tf 0 1 1 0 k", "0 1 1 0 K")]
    [InlineData(null, "0 G")]
    public void SetCheckBox_DrawsTheMarkInTheColorOfTheField(string? defaultAppearance, string expected)
    {
        var input = TestForms.WithFields(TestDocuments.WithPages(1), (page, add) =>
            [add(CheckBox(page, defaultAppearance is null ? [] : [("DA", new StringToken(defaultAppearance))]))]);

        using var document = PdfDocument.Open(Edit(input, e => e.SetCheckBox("box", true)));

        var states = (DictionaryToken)((DictionaryToken)Field(document, "box").Dictionary.Data["AP"]).Data["N"];
        Assert.Contains(expected + "\n", Content(document, states.Data["Yes"]));

        // Without resources, some viewers ignore the colors.
        var mark = (StreamToken)document.Structure.GetObject(((IndirectReferenceToken)states.Data["Yes"]).Data).Data;
        Assert.True(mark.StreamDictionary.ContainsKey(NameToken.Resources));
    }

    [Fact]
    public void SetFieldValue_ChecksOnlyTheBoxWithTheState()
    {
        // One of several choices, such as the filing status in a tax form: a single field whose boxes have different states.
        string[] states = ["single", "married", "widowed"];
        var pdf = Boxes(states);

        foreach (var value in new[] { "married", "widowed", "Off", "single" })
        {
            pdf = Edit(pdf, e =>
            {
                e.SetFieldValue("status", value);
                Assert.Throws<ArgumentException>(() => e.SetFieldValue("status", "divorced"));
                Assert.Throws<ArgumentException>(() => e.SetFieldValue("status", string.Empty));
                Assert.Throws<ArgumentException>(() => e.SetCheckBox("status", true));
            });

            Assert.Equal((value, string.Join(" ", states.Select(x => x == value ? x : "Off"))), ReadBoxes(pdf));
        }

        Assert.Equal(("Off", "Off Off Off"), ReadBoxes(Edit(pdf, e => e.SetCheckBox("status", false))));
    }

    [Theory]
    [InlineData("On On", "On", "On")]
    [InlineData("On On", "Yes On", "On")] // The first state that both have.
    [InlineData("Yes", "Yes On")]
    [InlineData("On On", "", "On")]
    [InlineData("On On On", "Yes On", "On", "")]
    [InlineData("Yes Yes", "", "")]
    public void SetCheckBox_ChecksEveryBoxOfTheField(string expected, params string[] states)
    {
        var pdf = Edit(Boxes(states), e => e.SetCheckBox("status", true));

        Assert.Equal((expected.Split(' ')[0], expected), ReadBoxes(pdf));
    }

    [Fact]
    public void SetCheckBox_ClearsManyBoxesWithLittleMemory()
    {
        using var document = PdfDocument.Open(Boxes([.. Enumerable.Repeat(string.Empty, 1000)]));
        var editor = new PdfEditor(document);

        var megabytes = TestForms.MeasureMegabytes(() => editor.SetCheckBox("status", false));

        // It takes 20 MB, but 200 on .NET Framework, which needs more to compress the appearances. Reading all boxes for each one takes 340.
        Assert.InRange(megabytes, 0, 250);
        Assert.Equal(("Off", string.Join(" ", Enumerable.Repeat("Off", 1000))), ReadBoxes(editor.Build()));
    }

    /// <summary>A form with a single field that has several check boxes, given by the names of their "on" states.</summary>
    private static byte[] Boxes(params string[] states) => TestForms.WithFields(TestDocuments.WithPages(1), (page, add) =>
    {
        IToken mark = add(new StreamToken(TestForms.Dictionary(("BBox", TestForms.Numbers(0, 0, 15, 15))), Encoding.ASCII.GetBytes("0 0 9 9 re f")));
        var boxes = states.Select(x => (IToken)add(TestForms.Dictionary(
            ("Type", TestForms.Name("Annot")), ("Subtype", TestForms.Name("Widget")), ("P", page), ("Rect", TestForms.Numbers(100, 500, 115, 515)),
            ("AS", TestForms.Name("Off")),
            ("AP", TestForms.Dictionary(("N", TestForms.Dictionary([.. x.Split([' '], StringSplitOptions.RemoveEmptyEntries).Select(y => (y, mark))]))))))).ToList();
        return [add(TestForms.Dictionary(("FT", TestForms.Name("Btn")), ("T", new StringToken("status")), ("Kids", new ArrayToken(boxes))))];
    });

    private static (string Value, string States) ReadBoxes(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        var states = document.GetPage(1, Token).GetAnnotations().Select(x => ((NameToken)x.AnnotationDictionary.Data["AS"]).Data);
        return (((NameToken)Field(document, "status").Dictionary.Data["V"]).Data, string.Join(" ", states));
    }

    [Fact]
    public void SetCheckBox_RejectsOtherFields()
    {
        using var document = PdfDocument.Open(TestForms.Create());
        var editor = new PdfEditor(document);

        Assert.Throws<ArgumentException>(() => editor.SetCheckBox("name", true));
    }

    [Fact]
    public void SetFieldValue_RemovesTheXfaForm()
    {
        var result = Edit(TestForms.Create(withXfa: true), e => e.SetFieldValue("name", "Jane"));

        using var document = PdfDocument.Open(result);
        Assert.True(document.TryGetForm(out var form));
        Assert.False(form.Dictionary.Data.ContainsKey("XFA"));
    }

    [Fact]
    public void FlattenForm_DrawsTheValuesIntoThePageAndRemovesTheForm()
    {
        var result = Edit(TestForms.Create(), e =>
        {
            e.SetFieldValue("name", "Jane Doe");
            e.SetFieldValue("country", "Germany");
            e.SetCheckBox("newsletter", true);
            e.FlattenForm();
        });

        using var document = PdfDocument.Open(result);
        Assert.False(document.TryGetForm(out _));
        var page = document.GetPage(1, Token);
        Assert.Empty(page.GetAnnotations());
        Assert.Contains("Jane Doe", page.Text);
        Assert.Contains("Germany", page.Text);
        Assert.Contains("Prefilled value", page.Text);
        Assert.DoesNotContain("Hidden value", page.Text);
        Assert.Contains("Body 1", page.Text);
    }

    [Fact]
    public void FlattenForm_PutsTheAppearanceIntoTheWidgetsRectangle()
    {
        var result = Edit(TestForms.Create(), e =>
        {
            e.SetFieldValue("name", "Jane Doe");
            e.FlattenForm();
        });

        using var document = PdfDocument.Open(result);
        var letters = document.GetPage(1, Token).Letters.Where(x => x.Value == "J").ToList();
        var letter = Assert.Single(letters);
        Assert.InRange(letter.BoundingBox.Left, 100, 110);
        Assert.InRange(letter.BoundingBox.Bottom, 700, 720);
    }

    [Fact]
    public void FlattenForm_WithNeedAppearances_CreatesTheAppearancesFromTheValues()
    {
        var result = Edit(TestForms.Create(needAppearances: true), e => e.FlattenForm());

        using var document = PdfDocument.Open(result);
        Assert.Contains("Prefilled value", document.GetPage(1, Token).Text);
    }

    [Theory]
    [InlineData("Yes", 2)]
    [InlineData("Off", 0)]
    public void FlattenForm_DrawsCheckBoxesWithoutAppearance(string value, int lines)
    {
        var input = TestForms.WithFields(TestDocuments.WithPages(2), (page, add) =>
            [add(CheckBox(page, ("V", TestForms.Name(value)), ("MK", TestForms.Dictionary(("BC", TestForms.Numbers(0))))))]);

        using var document = PdfDocument.Open(Edit(input, e => e.FlattenForm()));

        var resources = (DictionaryToken)document.GetPage(2, Token).Dictionary.Data["Resources"];
        var box = Assert.Single(((DictionaryToken)resources.Data["XObject"]).Data).Value;
        var content = Content(document, box);
        Assert.Contains(" re\nS", content);
        Assert.Equal(lines, CountOf(content, " l "));
    }

    [Theory]
    [InlineData(false, 1)] // Without a request, viewers do not draw the box.
    [InlineData(true, 0)]
    public void FlattenForm_DrawsNothing_ForABoxThatShowsNothingWhileItIsOff(bool needAppearances, int borderWidth)
    {
        var input = TestForms.WithFields(TestDocuments.WithPages(1), (page, add) =>
        {
            var mark = add(new StreamToken(TestForms.Dictionary(("BBox", TestForms.Numbers(0, 0, 15, 15))), Encoding.ASCII.GetBytes("0 0 9 9 re f")));
            return
            [
                add(CheckBox(
                    page,
                    ("AS", TestForms.Name("Off")),
                    ("MK", TestForms.Dictionary(("BC", TestForms.Numbers(0)))),
                    ("Border", TestForms.Numbers(0, 0, borderWidth)),
                    ("AP", TestForms.Dictionary(("N", TestForms.Dictionary(("On", mark))))))),
            ];
        }, ("NeedAppearances", needAppearances ? BooleanToken.True : BooleanToken.False));

        using var document = PdfDocument.Open(Edit(input, e => e.FlattenForm()));

        Assert.False(((DictionaryToken)document.GetPage(1, Token).Dictionary.Data["Resources"]).Data.ContainsKey("XObject"));
        Assert.Empty(document.GetPage(1, Token).GetAnnotations());
    }

    [Fact]
    public void SetFieldValue_OnAPdfADocument_RefusesTextButNotCheckBoxes()
    {
        using var document = PdfDocument.Open(TestDocuments.WithXmpMetadata(TestForms.Create(), TestDocuments.PdfAMetadata(3, "B")));
        var editor = new PdfEditor(document);

        var exception = Assert.Throws<InvalidOperationException>(() => editor.SetFieldValue("name", "Jane"));
        Assert.Contains("'name'", exception.Message);
        Assert.Throws<InvalidOperationException>(() => editor.SetFieldValue("country", "Germany"));
        Assert.Throws<InvalidOperationException>(() => editor.FlattenForm());

        editor.SetCheckBox("newsletter", true);
        editor.SetFieldValue("color", "Red");
    }

    [Fact]
    public void SetFieldValue_OnAPdfADocument_IsDoneWhenAllowed()
    {
        var result = Edit(TestDocuments.WithXmpMetadata(TestForms.Create(), TestDocuments.PdfAMetadata(3, "B")), e =>
        {
            e.AllowPdfAViolations = true;
            e.SetFieldValue("name", "Jane");
            e.FlattenForm();
        });

        using var document = PdfDocument.Open(result);
        Assert.Contains("Jane", document.GetPage(1, Token).Text);
    }

    private static byte[] WithField(IToken name, string type, params (string Key, IToken Value)[] entries) =>
        TestForms.WithFields(TestDocuments.WithPages(1), (page, add) =>
        [
            add(TestForms.Dictionary(
            [
                ("Type", TestForms.Name("Annot")), ("Subtype", TestForms.Name("Widget")), ("FT", TestForms.Name(type)), ("T", name),
                ("Rect", TestForms.Numbers(100, 500, 200, 520)), ("P", page), .. entries,
            ])),
        ]);

    private static DictionaryToken CheckBox(IToken page, params (string Key, IToken Value)[] entries) => TestForms.Dictionary(
    [
        ("Type", TestForms.Name("Annot")), ("Subtype", TestForms.Name("Widget")), ("FT", TestForms.Name("Btn")), ("T", new StringToken("box")),
        ("Rect", TestForms.Numbers(100, 500, 115, 515)), ("P", page), ("F", new NumericToken(4)), .. entries,
    ]);

    private static byte[] Edit(byte[] input, Action<PdfEditor> edit)
    {
        using var document = PdfDocument.Open(input);
        var editor = new PdfEditor(document);
        edit(editor);
        return editor.Build();
    }

    private static AcroFieldBase Field(PdfDocument document, string partialName)
    {
        Assert.True(document.TryGetForm(out AcroForm form));
        return Flatten(form.Fields).Single(x => x.Information.PartialName == partialName);
    }

    private static IEnumerable<AcroFieldBase> Flatten(IEnumerable<AcroFieldBase> fields)
    {
        foreach (var field in fields)
        {
            yield return field;
            if (field is AcroNonTerminalField parent)
            {
                foreach (var child in Flatten(parent.Children))
                {
                    yield return child;
                }
            }
        }
    }

    private static IEnumerable<DictionaryToken> Widgets(PdfDocument document)
    {
        var page = document.GetPage(1, Token);
        return page.GetAnnotations().Select(x => x.AnnotationDictionary);
    }

    private static string Appearance(PdfDocument document, DictionaryToken widget) => Content(document, ((DictionaryToken)widget.Data["AP"]).Data["N"]);

    private static string Content(PdfDocument document, IToken reference)
    {
        var stream = (StreamToken)document.Structure.GetObject(((IndirectReferenceToken)reference).Data).Data;
        return Encoding.ASCII.GetString(stream.Decode(document.Structure.FilterProvider).ToArray());
    }

    private static string Hex(string text) => "<" + string.Concat(Encoding.ASCII.GetBytes(text).Select(x => x.ToString("X2", CultureInfo.InvariantCulture))) + ">";

    private static int CountOf(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + 1, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
