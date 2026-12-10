using System.Globalization;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.AcroForms;
using UglyToad.PdfPig.AcroForms.Fields;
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
        var widget = Widgets(document).Single(x => x.Data.TryGetValue("T", out var name) && ((StringToken)name).Data == "street");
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

    private static string Appearance(PdfDocument document, DictionaryToken widget)
    {
        var appearances = (DictionaryToken)widget.Data["AP"];
        var reference = (IndirectReferenceToken)appearances.Data["N"];
        var stream = (StreamToken)document.Structure.GetObject(reference.Data).Data;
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
