using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using PlasticPdf.Forms;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;
using static PlasticPdf.Tests.Forms.TestForms;

namespace PlasticPdf.Tests.Forms;

public sealed class XfdfTests
{
    private const int NoExport = 1 << 2;
    private const int Multiline = 1 << 12;
    private const int Password = 1 << 13;
    private const int NoToggleToOff = 1 << 14;
    private const int Radio = 1 << 15;
    private const int PushButton = 1 << 16;
    private const int Combo = 1 << 17;
    private const int Editable = 1 << 18;
    private const int FileSelect = 1 << 20;
    private const int MultiSelect = 1 << 21;
    private const int RichText = 1 << 25;

    private static readonly (string Export, string Display)[] Options = [("a", "First"), ("b", "Second"), ("c", "Third")];

    [Fact]
    public void ExportXfdf_WritesTheValuesThatTheFieldsHaveNow()
    {
        using var document = PdfDocument.Open(TestForms.Create());
        var editor = new PdfEditor(document);
        editor.SetFieldValue("name", "Jane \"J\" <Doe> & Söhne");
        editor.SetFieldValue("address.street", "Main Street 1");
        editor.SetFieldValue("notes", "First\nSecond");
        editor.SetCheckBox("agree", true);
        editor.SetFieldValue("color", "Blue");
        editor.SetFieldValue("country", "France");
        editor.SetFieldValue("languages", "German");

        Assert.Equal(
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><xfdf xml:space=\"preserve\" xmlns=\"http://ns.adobe.com/xfdf/\"><fields>"
            + "<field name=\"name\"><value>Jane \"J\" &lt;Doe&gt; &amp; Söhne</value></field>"
            + "<field name=\"address\"><field name=\"street\"><value>Main Street 1</value></field></field>"
            + "<field name=\"notes\"><value>First\nSecond</value></field>"
            + "<field name=\"agree\"><value>Yes</value></field>"
            + "<field name=\"newsletter\"><value>Off</value></field>"
            + "<field name=\"color\"><value>Blue</value></field>"
            + "<field name=\"country\"><value>FR</value></field>"
            + "<field name=\"languages\"><value>German</value></field>"
            + "<field name=\"secret\"><value>Hidden value</value></field>"
            + "<field name=\"prefilled\"><value>Prefilled value</value></field>"
            + "</fields></xfdf>",
            Encoding.UTF8.GetString(editor.ExportXfdf()));
    }

    [Fact]
    public void ExportXfdf_LeavesOutFieldsWithoutAValueAndThoseThatFilesShouldNotHave()
    {
        var value = new StringToken("x");
        var pdf = Form(
            Text("no value"),
            Text("number", new NumericToken(1)),
            Text("not exported", value, NoExport),
            Text("password", value, Password),
            Text("path of a file", value, FileSelect),
            Choice("no choice", 0, null, Options),
            Buttons("push button", PushButton, [], value: "On"),
            Buttons("box that is not exported", NoExport, ["On"], value: "On"),
            Field("signature", "Sig", ("V", Dictionary(("Type", Name("Sig"))))),
            Field("unknown type", "Xx", ("V", value)),
            Text("last", value));

        Assert.Equal(["last=x"], Export(pdf));
    }

    [Fact]
    public void ExportXfdf_WithoutFields_WritesAFileWithoutFields()
    {
        using var document = PdfDocument.Open(TestDocuments.WithPages(1));
        using var form = PdfDocument.Open(TestForms.Create());
        var flattened = new PdfEditor(form);
        Assert.Contains("<value>", Encoding.UTF8.GetString(flattened.ExportXfdf()));
        flattened.FlattenForm();

        Assert.EndsWith("xmlns=\"http://ns.adobe.com/xfdf/\"><fields /></xfdf>", Encoding.UTF8.GetString(new PdfEditor(document).ExportXfdf()));
        Assert.EndsWith("xmlns=\"http://ns.adobe.com/xfdf/\"><fields /></xfdf>", Encoding.UTF8.GetString(flattened.ExportXfdf()));
    }

    /// <summary>Some software copies pages without the list of their fields. Viewers draw such fields, but the form does not have them.</summary>
    [Fact]
    public void FieldsThatTheFormDoesNotList_AreNeitherExportedNorSet()
    {
        var value = new StringToken("x");
        var pdf = WithFields(TestDocuments.WithPages(1), (page, add) =>
        {
            Text("copied", value)(page, add);
            return [Text("listed", value)(page, add)];
        });

        var result = Import(pdf, Values("copied", "y") + Values("listed", "z"), out var skipped);

        Assert.Equal(["listed=x"], Export(pdf));
        Assert.Equal(["listed=z"], Export(result));
        Assert.Equal([new SkippedField("copied", "The form has no field named 'copied'.", IsUnknown: true)], skipped);
    }

    [Fact]
    public void AFormThatOnlyXfaDescribes_IsNotExportedAsIfItWereEmpty()
    {
        using var document = PdfDocument.Open(WithFields(TestDocuments.WithPages(1), (_, _) => [], ("XFA", new StringToken("<xdp:xdp/>"))));
        var editor = new PdfEditor(document);

        Assert.Contains("XFA", Assert.Throws<NotSupportedException>(editor.ExportXfdf).Message);
        Assert.Equal([new SkippedField("a", "The form has no field named 'a'.", IsUnknown: true)], editor.ImportXfdf(File(Values("a", "x"))));
    }

    [Fact]
    public void ExportXfdf_Text_ReadsEveryKindOfString()
    {
        var pdf = WithFields(TestDocuments.WithPages(1), (page, add) =>
        [
            Text("hexadecimal", new HexToken("4120852042".AsSpan()))(page, add), // 85 is an en dash in PDFDocEncoding.
            Text("name", Name("N"))(page, add),
            Text("stream", add(new StreamToken(DictionaryToken.Empty, [0xFE, 0xFF, 0x20, 0xAC])))(page, add),
            add(Dictionary(
                ("T", new StringToken("parent")), ("FT", Name("Tx")), ("V", new StringToken("inherited")), ("Kids", new ArrayToken([Text("kid")(page, add)])))),
            Text("empty", new StringToken(string.Empty))(page, add),
        ]);

        Assert.Equal(["hexadecimal=A – B", "name=N", "stream=€", "parent.kid=inherited", "empty="], Export(pdf));
    }

    [Theory]
    [InlineData(" ", " ")]
    [InlineData("a\rb\r\nc\nd\te", "a\nb\nc\nd\te")]
    [InlineData("a\u0000b\u0008c\u000Bd\u000Ce\u001Ff\uFFFEg\uFFFFh", "abcdefgh")]
    [InlineData("\u001Bde\u001BZürich \u001BfrCH\u001BGenève", "Zürich Genève")]
    [InlineData("\u001Bx\u001By", "xy")]
    [InlineData("\uD83D\uDE00", "\uD83D\uDE00")]
    public void ExportXfdf_WritesTextWithoutWhatXmlDoesNotAllow(string value, string expected)
    {
        var utf16 = new HexToken(("FEFF" + string.Concat(value.Select(x => ((int)x).ToString("X4")))).AsSpan());

        Assert.Equal(["a=" + expected], Export(Form(Text("a", utf16))));
    }

    [Fact]
    public void ExportXfdf_Choice_WritesTheExportValues()
    {
        var pdf = Form(
            Choice("export value", Combo, new StringToken("b"), Options),
            Choice("displayed text", Combo, new StringToken("Second"), Options),
            Choice("both", Combo, new StringToken("2"), ("1", "2"), ("2", "3")),
            Choice("line break", Combo, new StringToken("a\r\nb"), ("a\r\nb", "x")),
            Choice("flag of text fields", Password, new StringToken("a"), Options),
            Choice("own text", Combo | Editable, new StringToken("Fourth"), Options),
            Choice("several", MultiSelect, new ArrayToken([new StringToken("c"), new NumericToken(1), new StringToken("a")]), Options),
            Choice("empty array", MultiSelect, new ArrayToken([]), Options),
            Choice("empty", 0, new StringToken(string.Empty), Options),
            Field("only indices", "Ch", ("Ff", new NumericToken(MultiSelect)), ("Opt", OptionsOf(Options)), ("I", Numbers(2, 0, 7))));

        Assert.Equal(
        [
            "export value=b", "displayed text=b", "both=2", "line break=a\nb", "flag of text fields=a", "own text=Fourth",
            "several=c|a", "empty array=", "empty=", "only indices=a|c",
        ], Export(pdf));
    }

    [Fact]
    public void ExportXfdf_Buttons_AlwaysHaveAValue()
    {
        var pdf = Form(
            Buttons("on", 0, ["Ja"], value: "Ja"),
            Buttons("off", 0, ["Ja"], value: "Off"),
            Buttons("no value", 0, ["Ja"]),
            Buttons("only shown", 0, ["Ja"], shown: "Ja"),
            Buttons("no appearance", 0, [], value: "Yes"),
            Buttons("unknown state", 0, ["Ja"], value: "Nein"),
            Buttons("group", Radio, ["0", "1"], value: "1"),
            Buttons("group without value", Radio, ["0", "1"]));

        Assert.Equal(
            ["on=Ja", "off=Off", "no value=Off", "only shown=Ja", "no appearance=Yes", "unknown state=Nein", "group=1", "group without value=Off"],
            Export(pdf));
    }

    [Theory]
    [InlineData("0", "1", "1", "2")] // The option of the button, which is the state of another one here.
    [InlineData("1", "2", "1", "2")]
    [InlineData("1", "Visa", "Visa", "Visa")]
    [InlineData("1", "a\nb", "Visa", "a\r\nb")]
    [InlineData("1", "1", "Visa", "")]
    [InlineData("1", "1", "Visa", "Off")]
    [InlineData("1", "1", "Visa", "Cash", "Invoice")] // Nobody knows which option belongs to which button.
    [InlineData("Off", "Off", "Visa", "Cash")]
    public void ExportXfdf_Buttons_WriteTheirOptions(string state, string expected, params string[] options) =>
        Assert.Equal(["a=" + expected], Export(Form(Buttons("a", Radio, ["0", "1"], options, state))));

    [Fact]
    public void ExportXfdf_NestsFieldsAsTheFormDoes()
    {
        var pdf = WithFields(TestDocuments.WithPages(1), (page, add) =>
        [
            Parent(add, "a", Text("b", new StringToken("1"))(page, add), Text("b.c", new StringToken("2"))(page, add)),
            Text("a.d", new StringToken("3"))(page, add), // Not allowed, but some software writes it.
            Text("a", new StringToken("4"))(page, add),
            Text("e\t\"&\r", new StringToken("5"))(page, add),
            Parent(add, "a", Text("f", new StringToken("6"))(page, add)),
        ]);

        using var document = PdfDocument.Open(pdf);
        Assert.EndsWith(
            "<fields>"
            + "<field name=\"a\"><field name=\"b\"><value>1</value></field><field name=\"b.c\"><value>2</value></field><field name=\"f\"><value>6</value></field></field>"
            + "<field name=\"a.d\"><value>3</value></field>"
            + "<field name=\"a\"><value>4</value></field>"
            + "<field name=\"e&#x9;&quot;&amp;&#xA;\"><value>5</value></field>"
            + "</fields></xfdf>",
            Encoding.UTF8.GetString(new PdfEditor(document).ExportXfdf()));
        Assert.DoesNotContain(" obj", Update(pdf, Import(pdf, new PdfEditor(document).ExportXfdf())));
    }

    [Fact]
    public void ExportXfdf_OfSeveralFieldsWithTheSameName_WritesOneThatHasAValue()
    {
        var pdf = Form(
            Text("text", new StringToken(string.Empty)), Text("text"), Text("text", new StringToken("x")), Text("text", new StringToken("y")),
            Buttons("box", 0, ["1"], value: "Off"), Buttons("box", 0, ["2"], value: "2"),
            Text("empty", new StringToken(string.Empty)), Text("empty"));

        Assert.Equal(["text=x", "box=2", "empty="], Export(pdf));
    }

    [Fact]
    public void ImportXfdf_SetsTheValuesAsSetFieldValueDoes()
    {
        var pdf = TestForms.Create();
        using var document = PdfDocument.Open(pdf);
        var editor = new PdfEditor(document);
        editor.SetFieldValue("name", "Jane");
        editor.SetFieldValue("address.street", "Main Street 1");
        editor.SetFieldValue("notes", "First\nSecond");
        editor.SetFieldValue("agree", "Yes");
        editor.SetFieldValue("newsletter", "On");
        editor.SetFieldValue("color", "Blue");
        editor.SetFieldValue("country", "FR");
        editor.SetFieldValue("languages", "German");

        var imported = Import(
            pdf,
            Values("name", "Jane") + "<field name=\"address\">" + Values("street", "Main Street 1") + "</field>" + Values("notes", "First\r\nSecond")
            + Values("agree", "Yes") + Values("newsletter", "On") + Values("color", "Blue") + Values("country", "France") + Values("languages", "German"));

        Assert.Equal(Update(pdf, editor.Build()), Update(pdf, imported));
    }

    [Theory]
    [InlineData("<field name=\"address\"><field name=\"street\"><value>x</value></field></field>")]
    [InlineData("<field name=\"address.street&#1;\"><value>x</value></field>")]
    [InlineData("<field name=\"address\">text<value/><other><value>y</value></other><field name=\"street\"><value><!-- y -->x</value></field></field>")]
    [InlineData("<field name=\"address\"><field name=\"street\"\n><value\n><![CDATA[x]]></value\n></field\n></field\n>")]
    [InlineData("<value>y</value><other><field name=\"name\"><value>y</value></field></other><field name=\"address.street\"><value><b>x</b><br/><?y y?></value></field>")]
    [InlineData("<a:field name=\"address.street\" xmlns:a=\"http://ns.adobe.com/xfdf/\"><a:value>x</a:value></a:field>")]
    [InlineData("<field name=\"address.street\"><value/><value>x</value></field><field name=\"address.street\"><value>x</value></field>")]
    [InlineData("<field name=\"address.street\"><value-richtext><p>y</p></value-richtext><value>x</value></field>")]
    [InlineData("<field name=\"address.street\"/><field name=\"address\"><field name=\"street\"><value>x</value></field></field>")]
    public void ImportXfdf_ReadsFieldsAsOtherSoftwareWritesThem(string fields) =>
        Assert.Equal(["address.street=x"], Export(Import(TestForms.Create(), fields)).Where(x => x.StartsWith("address", StringComparison.Ordinal)));

    [Theory]
    [InlineData("<xfdf><fields>{0}</fields></xfdf>")]
    [InlineData("\n<!-- --><x:xfdf xmlns:x=\"http://ns.adobe.com/xfdf/\"><x:fields>{0}</x:fields></x:xfdf><!-- -->\n")]
    [InlineData("<!DOCTYPE xfdf SYSTEM \"file:///no/such/file.dtd\" [<!ENTITY e \"y\">]><xfdf><fields>{0}</fields></xfdf>")]
    [InlineData("<xfdf><f href=\"file:///no/file.pdf\"/><annots><text/><field name=\"name\"><value>y</value></field></annots><fields/><fields>{0}</fields></xfdf>")]
    [InlineData("<?xml version=\"1.0\" encoding=\"utf-8\"?><xfdf><fields>{0}</fields></xfdf>")]
    [InlineData("<?xml version=\"1.0\" encoding=\"utf-16\"?><xfdf><fields>{0}</fields></xfdf>", "utf-16")]
    [InlineData("<?xml version=\"1.0\"?><xfdf><fields>{0}</fields></xfdf>", "utf-16BE")]
    [InlineData("<?xml version=\"1.0\" encoding=\"iso-8859-1\"?><xfdf><fields>{0}</fields></xfdf>", "iso-8859-1")]
    public void ImportXfdf_ReadsFilesAsOtherSoftwareWritesThem(string xml, string encoding = "utf-8")
    {
        // Some software refers to the halves of a character, or to characters that XML does not allow.
        var encoder = Encoding.GetEncoding(encoding);
        var fields = Values("name", "Zoë &#x1F600; &#55357;&#56832; &#56832;x&#55357;&#1;") + Values("notes", " \n ");
        var text = encoder.GetBytes(string.Format(null, xml, fields));

        foreach (var file in new[] { text, [.. encoder.GetPreamble(), .. text] })
        {
            Assert.Subset(Export(Import(TestForms.Create(), file)).ToHashSet(), new HashSet<string> { "name=Zoë \uD83D\uDE00 \uD83D\uDE00 x", "notes= \n " });
        }
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("Jane", "")]
    [InlineData("%FDF-1.2", "")]
    [InlineData("<html/>", "The file is no XFDF file: its root element is 'html', not 'xfdf'.")]
    [InlineData("<fields xmlns:xfdf=\"http://ns.adobe.com/xfdf-transition/\"><name>x</name></fields>", "'fields', not 'xfdf'")]
    [InlineData("<xfdf><fields>{0}</fields>", "")]
    [InlineData("<xfdf><fields>{0}</fields></xfdf><xfdf/>", "")]
    [InlineData("<xfdf><fields>{0}</fields></xfdf>x", "")]
    [InlineData("<!DOCTYPE xfdf [<!ENTITY e \"y\">]><xfdf><fields>{0}<field name=\"notes\"><value>&e;</value></field></fields></xfdf>", "'e'")]
    [InlineData("<?xml version=\"1.0\" encoding=\"utf-16\"?><xfdf><fields>{0}</fields></xfdf>", "")]
    [InlineData("<?xml version=\"1.0é\" encoding=\"utf-8\"?>", "")]
    public void ImportXfdf_RefusesOtherFilesWithoutChangingAnything(string xml, string message)
    {
        var pdf = TestForms.Create();
        using var document = PdfDocument.Open(pdf);
        var editor = new PdfEditor(document);

        var exception = Assert.Throws<XmlException>(() => editor.ImportXfdf(Encoding.UTF8.GetBytes(xml.Replace("{0}", Values("name", "x")))));

        Assert.Contains(message, exception.Message);
        Assert.DoesNotContain(" obj", Update(pdf, editor.Build()));
        Assert.Throws<ArgumentNullException>(() => editor.ImportXfdf(null!));
    }

    [Fact]
    public void ImportXfdf_ReturnsTheFieldsThatDoNotTakeTheirValuesAndSetsTheOthers()
    {
        var pdf = Form(
            Text("first", flags: Multiline),
            Text("password", flags: Password),
            Text("path of a file", flags: FileSelect),
            Text("short", entries: ("MaxLen", new NumericToken(2))),
            Buttons("push button", PushButton, []),
            Field("signature", "Sig"),
            Choice("list", MultiSelect | Editable, null, Options), // Only combo boxes can be editable,
            Choice("combo", Combo | MultiSelect, null, Options), // and only lists can have several values.
            Buttons("box", 0, ["Ja"]),
            Buttons("group", Radio, ["0", "1"], ["Visa", "Cash"]),
            Buttons("no appearance", Radio, []),
            Text("last"));

        var result = Import(
            pdf,
            Values("first", "1") + Values("First", "x") + Values("first.kid", "x") + Values("password", "x") + Values("path of a file", "x")
            + Values("short", "abc") + Values("push button", "x") + Values("signature", "x") + Values("list", "a", "d", "e") + Values("combo", "a", "b")
            + Values("box", "Yes") + Values("group", "Card") + Values("no appearance", "Yes") + Values("last", "x", "y") + Values("last", "2")
            + "<field><value>x</value></field>",
            out var skipped);

        Assert.Equal(
        [
            new("First", "The form has no field named 'First'.", IsUnknown: true),
            new("first.kid", "The form has no field named 'first.kid'.", IsUnknown: true),
            new("password", "The value of the field 'password' is a password or the path of a file, which are not imported.", IsUnknown: false),
            new("path of a file", "The value of the field 'path of a file' is a password or the path of a file, which are not imported.", IsUnknown: false),
            new("short", "The field 'short' takes at most 2 characters.", IsUnknown: false),
            new("push button", "The field 'push button' is a push button, whose value cannot be set.", IsUnknown: false),
            new("signature", "The field 'signature' is a signature field, whose value cannot be set.", IsUnknown: false),
            new("list", "'d' is not an option of the field 'list'. Options: a, b, c.", IsUnknown: false),
            new("combo", "The field 'combo' takes only one value.", IsUnknown: false),
            new("box", "'Yes' is not a state of the check box 'box'. States: Ja, Off.", IsUnknown: false),
            new("group", "'Card' is not a button of the field 'group'. Buttons: Visa, Cash, Off.", IsUnknown: false),
            new("no appearance", "'Yes' is not a button of the field 'no appearance'. Buttons: Off.", IsUnknown: false),
            new("last", "The field 'last' takes only one value.", IsUnknown: false),
            new(string.Empty, "The form has no field named ''.", IsUnknown: true),
        ], skipped);
        Assert.Equal(["first=1", "box=Off", "group=Off", "no appearance=Off"], Export(result));
    }

    [Fact]
    public void ImportXfdf_NamesOnlySomeOfManyOptions()
    {
        // Many fields can share the same options, so all of them, or very long ones, could use up the memory.
        var names = Enumerable.Range(1, 21).Select(x => x == 1 ? new string('1', 101) : $"{x}").ToArray();
        var pdf = Form(Choice("list", 0, null, names.Select(x => (x, x)).ToArray()), Buttons("group", Radio, names));

        Import(pdf, Values("list", "x") + Values("group", "x"), out var skipped);

        var known = new string('1', 100) + "…, " + string.Join(", ", names.Skip(1).Take(19)) + ", ….";
        Assert.Equal(
            [$"'x' is not an option of the field 'list'. Options: {known}", $"'x' is not a button of the field 'group'. Buttons: {known}"],
            skipped.Select(x => x.Reason));
    }

    [Theory]
    [InlineData(98, 100)]
    [InlineData(99, 99)] // The emoji would be cut in half.
    public void ImportXfdf_NamesLongOptionsInWholeCharacters(int letters, int length)
    {
        var option = new string('a', letters) + "\U0001F600b";

        Import(Form(Choice("list", 0, null, (option, option))), Values("list", "x"), out var skipped);

        Assert.EndsWith($": {option.Substring(0, length)}….", Assert.Single(skipped).Reason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportXfdf_DoesNotMakeTheStateOfAButtonTheTextOfAField(bool isTextFirst)
    {
        // The export has only one value for a name, here the one of the check box.
        CreateField[] fields = [Buttons("a", 0, ["Ja"], value: "Ja"), Text("a", new StringToken(string.Empty))];
        var pdf = Form(isTextFirst ? [fields[1], fields[0]] : fields);
        Assert.Equal(["a=Ja"], Export(pdf));

        var result = Import(pdf, Values("a", "Ja"), out var skipped);

        Assert.Equal([new SkippedField("a", "The fields named 'a' have different types.", IsUnknown: false)], skipped);
        Assert.DoesNotContain(" obj", Update(pdf, result));
    }

    [Fact]
    public void ImportXfdf_DoesNotReportFieldsWithoutAValue()
    {
        // Some software lists push buttons and signatures that way, and nothing is lost.
        var pdf = Form(Text("password", flags: Password), Buttons("push button", PushButton, []), Field("signature", "Sig"), Choice("list", 0, null, Options));

        var result = Import(
            pdf,
            string.Concat(new[] { "unknown", "password", "push button", "signature", "list" }.Select(x => Values(x, string.Empty) + $"<field name=\"{x}\"/>")),
            out var skipped);

        Assert.Empty(skipped);
        Assert.DoesNotContain(" obj", Update(pdf, result));
    }

    [Fact]
    public void ImportXfdf_ReportsFieldsThatItCannotClear()
    {
        var x = new StringToken("x");
        var pdf = Form(Text("password", x, Password), Text("path of a file", x, FileSelect), Text("text", x));

        var result = Import(pdf, string.Concat(new[] { "password", "path of a file", "text" }.Select(name => Values(name, string.Empty))), out var skipped);

        Assert.Equal(["password", "path of a file"], skipped.Select(field => field.Name));
        Assert.Equal(["text="], Export(result));
    }

    [Fact]
    public void ImportXfdf_SetsHiddenAndReadOnlyFields()
    {
        var pdf = Form(Text("hidden", entries: ("F", new NumericToken(1 << 1))), Text("read-only", flags: 1));

        Assert.Equal(["hidden=x", "read-only=y"], Export(Import(pdf, Values("hidden", "x") + Values("read-only", "y"))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<value/>")]
    [InlineData("<value></value>")]
    public void ImportXfdf_WithoutAValue_KeepsTheOneOfTheField_AndClearsItIfTheValueIsEmpty(string value)
    {
        var pdf = Form(
            Text("text", new StringToken("x")),
            Choice("list", MultiSelect, new ArrayToken([new StringToken("a"), new StringToken("b")]), Options),
            Choice("combo", Combo, new StringToken("a"), Options),
            Buttons("box", 0, ["Ja"], value: "Ja"),
            Buttons("group", Radio | NoToggleToOff, ["0", "1"], value: "1"));

        var result = Import(pdf, string.Concat(new[] { "text", "list", "combo", "box", "group" }.Select(x => $"<field name=\"{x}\">{value}</field>")), out var skipped);

        Assert.Empty(skipped);
        Assert.Equal(
            value.Length == 0 ? ["text=x", "list=a|b", "combo=a", "box=Ja", "group=1"] : ["text=", "list=", "combo=", "box=Off", "group=Off"],
            Export(result));
        Assert.Equal(value.Length == 0, !Update(pdf, result).Contains(" obj"));
    }

    [Theory]
    [InlineData("b", "b", "1")]
    [InlineData("Second", "b", "1")]
    [InlineData("c|First", "a|c", "0 2")] // In the order of the options, as ISO 32000-2 wants it for the indices.
    [InlineData("b|b", "b", "1")]
    [InlineData("a|x", null, null)]
    public void ImportXfdf_List_SelectsOptions(string values, string? expected, string? indices)
    {
        var pdf = Form(Choice("a", MultiSelect, null, Options));

        var result = Import(pdf, Values("a", values.Split('|')), out var skipped);

        Assert.Equal(expected is null ? [] : ["a=" + expected], Export(result));
        Assert.Equal(expected is null, skipped.Count == 1);
        using var document = PdfDocument.Open(result);
        var field = Read(document, "a");
        Assert.Equal(indices, Indices(field));
        Assert.Equal(expected?.Contains('|') == true, field.Data.TryGetValue("V", out var value) && value is ArrayToken);
    }

    [Fact]
    public void ImportXfdf_Choice_PrefersExportValuesToDisplayedTexts()
    {
        var pdf = Form(
            Choice("a", MultiSelect, null, ("1", "2"), ("2", "3")),
            Choice("two with the same", MultiSelect, null, ("x", "First"), ("y", "Second"), ("x", "Third")),
            Choice("one with the same", MultiSelect, null, ("x", "First"), ("y", "Second"), ("x", "Third")),
            Choice("displayed the same", MultiSelect, null, ("x", "First"), ("y", "First")),
            Choice("only displayed as empty", Combo, new StringToken("x"), ("none", string.Empty), ("x", "X")),
            Choice("empty export value", Combo, new StringToken("x"), (string.Empty, "None"), ("x", "X")),
            Choice("line breaks", Combo, null, ("one\r\ntwo", "Three")),
            Choice("displayed line breaks", Combo, null, ("one", "Two\rthree")),
            Choice("own text", Combo | Editable, null, Options));

        var result = Import(
            pdf,
            Values("a", "2", "2") + Values("two with the same", "x", "x") + Values("one with the same", "x") + Values("displayed the same", "x", "First")
            + Values("only displayed as empty", string.Empty) + Values("empty export value", string.Empty) + Values("line breaks", "one\ntwo")
            + Values("displayed line breaks", "Two\nthree") + Values("own text", "x"));

        using var document = PdfDocument.Open(result);
        Assert.Equal("1", Indices(Read(document, "a")));
        Assert.Equal("0 2", Indices(Read(document, "two with the same")));
        Assert.Equal("0", Indices(Read(document, "one with the same")));
        Assert.Equal("0 1", Indices(Read(document, "displayed the same")));
        Assert.Null(Indices(Read(document, "only displayed as empty")));
        Assert.Equal("0", Indices(Read(document, "empty export value")));
        Assert.Equal("one\r\ntwo", ((StringToken)Read(document, "line breaks").Data["V"]).Data);
        Assert.Equal("0", Indices(Read(document, "displayed line breaks")));
        Assert.Null(Indices(Read(document, "own text")));
        Assert.Equal("x", ((StringToken)Read(document, "own text").Data["V"]).Data);
    }

    [Theory]
    [InlineData("1", "0", "1", "2")] // An option comes before the state of the same name.
    [InlineData("2", "1", "1", "2")]
    [InlineData("0", "0", "1", "2")]
    [InlineData("Cash", "1", "Visa", "Cash")]
    [InlineData("x", "0", "x", "x")]
    [InlineData("Off", "Off", "Off", "2")]
    [InlineData("Cash", null, "Visa", "Cash", "Invoice")]
    [InlineData("0", "0")]
    public void ImportXfdf_Buttons_FindsThemByTheirOptions(string value, string? expected, params string[] options)
    {
        var pdf = Form(Buttons("a", Radio, ["0", "1"], options, "1", shown: "0"));

        using var document = PdfDocument.Open(Import(pdf, Values("a", value), out var skipped));

        Assert.Equal(expected is null, skipped.Count == 1);
        Assert.Equal(expected ?? "1", ((NameToken)Read(document, "a").Data["V"]).Data);
        Assert.Equal(expected switch { null or "0" => "0 Off", "1" => "Off 1", _ => "Off Off" }, States(document));
    }

    [Fact]
    public void ImportXfdf_KeepsAButtonOffThatHasNoStates()
    {
        using var document = PdfDocument.Open(Import(Form(Buttons("a", Radio, ["0", string.Empty])), Values("a", "0")));

        Assert.Equal("0 Off", States(document));
    }

    [Fact]
    public void ImportXfdf_SetsAllFieldsWithTheSameName()
    {
        var pdf = Form(
            Text("text"), Text("text", new StringToken("x")), Text("short"), Text("short", entries: ("MaxLen", new NumericToken(1))),
            Text("text or list"), Choice("text or list", 0, null, Options),
            Buttons("box", 0, ["1"]), Buttons("box", 0, ["2"], value: "2"));

        var values = Values("text", "x") + Values("short", "xy") + Values("text or list", "b") + Values("box", "1");
        using var document = PdfDocument.Open(Import(pdf, values, out var skipped));

        Assert.Equal(["short"], skipped.Select(x => x.Name));
        Assert.True(document.TryGetForm(out var form));
        Assert.Equal(
            ["text: (x)", "text: (x)", "short: ", "short: ", "text or list: (b)", "text or list: (b)", "box: /1", "box: /1"],
            form!.Fields.Select(x => $"{x.Information.PartialName}: {(x.Dictionary.TryGet(NameToken.V, out var value) ? value : null)}"));
        Assert.Equal("1 Off", States(document));
    }

    [Fact]
    public void ImportXfdf_RemovesTheCopiesOfTheOldValue()
    {
        // Acrobat leaves them in the widgets when it combines forms, and some viewers would go on showing them.
        static CreateField Combined(string name, string type, IToken value, params (string Key, IToken Value)[] entries) => (page, add) =>
        {
            (string, IToken)[] old = [("V", value), ("I", Numbers(0)), ("RV", new StringToken("<body/>"))];
            IToken CreateWidget() => add(Dictionary([.. Widget(page), .. old]));
            return add(Dictionary([("T", new StringToken(name)), ("FT", Name(type)), ("Kids", new ArrayToken([CreateWidget(), CreateWidget()])), .. old, .. entries]));
        };
        var pdf = Form(
            Combined("text", "Tx", new StringToken("x")),
            Combined("combo", "Ch", new StringToken("a"), ("Ff", new NumericToken(Combo)), ("Opt", OptionsOf(Options))),
            Combined("box", "Btn", Name("Off")));

        var result = Import(pdf, Values("text", "y") + Values("combo", "b") + Values("box", "Yes"));

        Assert.Equal(["text=y", "combo=b", "box=Yes"], Export(result));
        using var document = PdfDocument.Open(result);
        var widgets = document.GetPage(1, TestContext.Current.CancellationToken).GetAnnotations().Select(x => x.AnnotationDictionary).ToList();
        Assert.Equal(6, widgets.Count);
        Assert.All(widgets, x => Assert.Empty(x.Data.Keys.Intersect(["V", "I", "RV"])));
        var fields = new[] { "text", "combo", "box" }.Select(x => Read(document, x)).ToList();
        Assert.All(fields, x => Assert.False(x.ContainsKey(Name("RV"))));
        Assert.Equal([null, "1", null], fields.Select(Indices));
    }

    [Fact]
    public void ImportXfdf_OfItsOwnExport_ChangesNothing()
    {
        // Setting the text would be refused for PDF/A, and an appearance of the author may be better than a new one.
        var pdf = TestDocuments.WithXmpMetadata(
            WithFields(
                TestDocuments.WithPages(1),
                (page, add) => new[]
                {
                    Text("lines", new StringToken("a\r\nb\rc"), Multiline),
                    Text("empty", new StringToken(string.Empty)),
                    Text("space", new StringToken(" ")),
                    Text("too long", new StringToken("ab"), entries: ("MaxLen", new NumericToken(1))),
                    Text("rich", new StringToken("a"), RichText, ("RV", new StringToken("<body><p><b>a</b></p></body>"))),
                    Text("password", new StringToken("a"), Password),
                    Choice("no option", 0, new StringToken("x"), Options),
                    Choice("displayed text", 0, new StringToken("Second"), Options),
                    Choice("other order", MultiSelect, new ArrayToken([new StringToken("c"), new StringToken("a")]), Options),
                    Buttons("on", 0, ["Ja"], value: "Ja"),
                    Buttons("off", 0, ["Ja"]),
                    Buttons("no appearance", 0, [], value: "Yes"),
                    Field("empty value", "Btn", ("V", new StringToken(string.Empty))),
                    Buttons("choice", 0, ["0", "1", "0"], value: "0"),
                    Buttons("group", Radio, ["0", "1"], ["Visa", "Cash"], "1"),
                }.Select(x => x(page, add)).ToList(),
                ("XFA", new StringToken("<xdp:xdp/>"))),
            TestDocuments.PdfAMetadata(2, "B"));
        using var document = PdfDocument.Open(pdf);
        var editor = new PdfEditor(document);

        Assert.Empty(editor.ImportXfdf(editor.ExportXfdf()));

        Assert.DoesNotContain(" obj", Update(pdf, editor.Build()));
    }

    [Fact]
    public void ImportXfdf_WithTheSameValuesInAnotherForm_ChangesNothing()
    {
        var pdf = Form(
            Text("text", new StringToken("x")),
            Choice("list", MultiSelect, new ArrayToken([new StringToken("c"), new StringToken("a")]), Options),
            Buttons("box", 0, ["Ja"], value: "Ja"));

        var result = Import(
            pdf,
            Values("text", "x", string.Empty, "x") + Values("list", "a") + Values("list", "c", string.Empty) + Values("box", "Ja", "Off", string.Empty, "Ja"));

        Assert.DoesNotContain(" obj", Update(pdf, result));
    }

    [Theory]
    [InlineData("ab", true)]
    [InlineData("a&#x1F600;", true)]
    [InlineData("abc", false)]
    public void ImportXfdf_Text_TakesAsManyCharactersAsTheFieldAllows(string value, bool isTaken)
    {
        Import(Form(Text("a", entries: ("MaxLen", new NumericToken(2)))), Values("a", value), out var skipped);

        Assert.Equal(isTaken, skipped.Count == 0);
    }

    [Theory]
    [InlineData("Ja", null)] // Some viewers go by the value of a check box, others by the state of its widget.
    [InlineData(null, "Ja")]
    [InlineData("Off", "Ja")]
    public void ImportXfdf_MakesValueAndStateOfACheckBoxAgree(string? value, string? shown)
    {
        var pdf = Form(Buttons("a", 0, ["Ja"], value: value, shown: shown ?? "Off"));

        foreach (var state in new[] { "Ja", "Off" })
        {
            using var document = PdfDocument.Open(Import(pdf, Values("a", state)));

            Assert.Equal((state, state), (((NameToken)Read(document, "a").Data["V"]).Data, States(document)));
        }
    }

    [Theory]
    [InlineData(
        "<value-richtext><body xmlns=\"http://www.w3.org/1999/xhtml\">\n  <p>One <b>two</b>\n  three</p>\n  <p/><p>&#160;four<br/>five </p>\n</body></value-richtext>",
        "One two three\n\n four\nfive")]
    [InlineData("<value-richtext><body>One<p>two</p></body></value-richtext>", "One\ntwo")]
    [InlineData("<value-richtext><body><p>One&#xD;two&#xD;\n&#xD;three&#xD;</p></body></value-richtext>", "One\ntwo\n\nthree\n")] // Acrobat writes line breaks so,
    [InlineData("<value-richtext><body><p>One&#xD;</p> <p>two</p></body></value-richtext>", "One\ntwo")] // also between paragraphs.
    [InlineData("<value-richtext><body><p>One\r\ntwo\rthree</p></body></value-richtext>", "One two three")]
    [InlineData("<value-richtext>  One\ntwo </value-richtext>", "  One\ntwo ")]
    [InlineData("<value-richtext/>", "")]
    [InlineData("<value/><value-richtext><p>One</p></value-richtext>", "")]
    public void ImportXfdf_TakesTheTextOfRichText(string values, string expected)
    {
        var pdf = Form(Text("a", new StringToken("x"), Multiline | RichText, ("RV", new StringToken("<body><p>x</p></body>"))));

        using var document = PdfDocument.Open(Import(pdf, $"<field name=\"a\">{values}</field>"));

        // Viewers would show the old rich text instead of the value.
        var field = Read(document, "a");
        Assert.Equal((expected, false), (((StringToken)field.Data["V"]).Data, field.ContainsKey(Name("RV"))));
    }

    [Fact]
    public void ImportXfdf_IntoAPdfADocument_RefusesOtherTextBeforeAnyChange()
    {
        var pdf = TestDocuments.WithXmpMetadata(TestForms.Create(withXfa: true), TestDocuments.PdfAMetadata(2, "B"));
        using var document = PdfDocument.Open(pdf);
        var editor = new PdfEditor(document);

        var exception = Assert.Throws<InvalidOperationException>(() => editor.ImportXfdf(File(Values("newsletter", "On") + Values("name", "Jane"))));
        Assert.Contains("'name'", exception.Message);
        Assert.DoesNotContain(" obj", Update(pdf, editor.Build()));

        Assert.Single(editor.ImportXfdf(File(Values("newsletter", "On") + Values("prefilled", "Prefilled value") + Values("country", "x"))));
        editor.AllowPdfAViolations = true;
        Assert.Empty(editor.ImportXfdf(File(Values("name", "Jane"))));
        Assert.Equal(["name=Jane", "newsletter=On"], Export(editor.Build()).Where(x => x.StartsWith("n", StringComparison.Ordinal)));
    }

    [Fact]
    public void FlattenForm_ShowsTheImportedValues()
    {
        using var document = PdfDocument.Open(TestForms.Create());
        var editor = new PdfEditor(document);
        editor.SetCheckBox("newsletter", true); // Reads all fields.
        Assert.Empty(editor.ImportXfdf(File(Values("name", "Jane"))));

        editor.FlattenForm();

        using var result = PdfDocument.Open(editor.Build());
        Assert.Contains("Jane", result.GetPage(1, TestContext.Current.CancellationToken).GetWords().Select(x => x.Text));
    }

    [Theory]
    [InlineData("Jane", false)]
    [InlineData("Prefilled value", true)]
    public void ImportXfdf_RemovesTheXfaFormIfAValueChanges(string value, bool isKept)
    {
        using var document = PdfDocument.Open(Import(TestForms.Create(withXfa: true), Values("prefilled", value)));

        Assert.True(document.TryGetForm(out var form));
        Assert.Equal(isKept, form!.Dictionary.ContainsKey(Name("XFA")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // The field can be replaced, but not its widget.
    public void ImportXfdf_IntoADamagedDocument_ReportsFieldsThatCannotBeReplaced(bool isWidget)
    {
        var pdf = TestDocuments.WithUnlistedObject(Form(Buttons("a", 0, ["Ja"]), Text("b")), x =>
        {
            Assert.True(x.TryGetForm(out var form));
            var field = (IndirectReferenceToken)((ArrayToken)form!.Dictionary.Data["Fields"]).Data[0];
            var widgets = (ArrayToken)((DictionaryToken)x.Structure.GetObject(field.Data).Data).Data["Kids"];
            return isWidget ? ((IndirectReferenceToken)widgets.Data[0]).Data : field.Data;
        });

        var result = Import(pdf, Values("a", "Ja") + Values("b", "x"), out var skipped);

        Assert.Equal([new SkippedField("a", "The document is damaged, so that the value of the field 'a' cannot be replaced.", IsUnknown: false)], skipped);
        Assert.Equal(["a=Off", "b=x"], Export(result));
    }

    [Theory]
    [InlineData("an object without content", true)]
    [InlineData("an appearance without content", true)]
    [InlineData("a widget behind a second reference", true)]
    [InlineData("a widget that is missing", true)]
    [InlineData("a widget without content", false)] // Other software may find it and show the old value.
    [InlineData("a widget without content behind a second reference", false)]
    [InlineData("a widget with a wrong end", false)]
    [InlineData("a list of widgets without content", false)]
    [InlineData("a value that cannot be decoded", true)]
    [InlineData("an option that cannot be decoded", false)]
    [InlineData("an entry that cannot be written", false)]
    public void ImportXfdf_IntoADamagedDocument_SetsAllFieldsThatItCan(string damage, bool isSet)
    {
        var undecodable = new StreamToken(Dictionary(("Filter", Name("Unknown"))), [1, 2, 3]);
        IndirectReferenceToken? wrongEnd = null;
        CreateField WithWidgets(Func<IToken, Func<IToken, IndirectReferenceToken>, IToken[]> createWidgets) => (page, add) =>
            add(Dictionary(("T", new StringToken("b")), ("FT", Name("Tx")), ("Kids", new ArrayToken(createWidgets(page, add)))));
        var form = Form(
            Text("a", new StringToken("old")),
            (page, add) => (damage switch
            {
                "an object without content" => Text("b", entries: ("BS", add(Name("Unreadable")))),
                "an appearance without content" => Text("b", entries: ("AP", add(Name("Unreadable")))),
                "a widget behind a second reference" => WithWidgets((page, add) => [add(add(Dictionary(Widget(page))))]),
                "a widget that is missing" => WithWidgets((page, add) => [add(Dictionary(Widget(page))), new IndirectReferenceToken(new IndirectReference(9999, 0))]),
                "a widget without content" => WithWidgets((page, add) => [add(Dictionary(Widget(page))), add(Name("Unreadable"))]),
                "a widget without content behind a second reference" => WithWidgets((page, add) => [add(Dictionary(Widget(page))), add(add(Name("Unreadable")))]),
                "a widget with a wrong end" => WithWidgets((page, add) => [add(Dictionary(Widget(page))), wrongEnd = add(Dictionary(Widget(page)))]),
                "a list of widgets without content" => Text("b", entries: ("Kids", add(Name("Unreadable")))),
                "a value that cannot be decoded" => Text("b", add(undecodable)),
                "an option that cannot be decoded" => Field("b", "Btn", ("Opt", new ArrayToken([add(undecodable)]))),
                _ => Text("b", entries: ("MK", Dictionary(("CA", Name("Damaged"))))),
            })(page, add),
            Text("c"));
        var latin1 = Encoding.GetEncoding("ISO-8859-1");
        var pdf = TestDocuments.WithUnreadableObjects(latin1.GetBytes(latin1.GetString(form).Replace("/Damaged", " damaged")));
        pdf = wrongEnd is null ? pdf : TestDocuments.WithWrongEnd(pdf, wrongEnd.Data);
        Assert.Equal(["a=old"], Export(pdf));

        var result = Import(pdf, Values("a", "x") + Values("b", "x") + Values("c", "x"), out var skipped);

        SkippedField damaged = new("b", "The document is damaged, so that the value of the field 'b' cannot be replaced.", IsUnknown: false);
        Assert.Equal(isSet ? [] : [damaged], skipped);
        Assert.Equal(isSet ? ["a=x", "b=x", "c=x"] : ["a=x", "c=x"], Export(result));
        using var document = PdfDocument.Open(result);
        var widgets = document.GetPage(1, TestContext.Current.CancellationToken).GetAnnotations().Select(x => x.AnnotationDictionary);
        Assert.Equal(["(a)", "(c)"], widgets.Where(x => x.ContainsKey(NameToken.T) && x.ContainsKey(NameToken.Ap)).Select(x => $"{x.Data["T"]}").Where(x => x != "(b)"));
    }

    [Fact]
    public void ImportXfdf_SetsFieldsOfWhichADamagedFileHasSeveralVersions()
    {
        IndirectReferenceToken? border = null, second = null;
        var form = Form(
            (page, add) => Text("a", entries: ("BS", border = add(Dictionary(("W", new NumericToken(2))))))(page, add),
            (page, add) => second = (IndirectReferenceToken)Text("b")(page, add));

        var result = Import(TestDocuments.WithSearch(form, border!.Data, second!.Data), Values("a", "x") + Values("b", "x"));

        Assert.Equal(["a=x", "b=x"], Export(result));
    }

    [Fact]
    public void ImportXfdf_SetsNoneOfTheFieldsWithAName_IfOneCannotBeReplaced()
    {
        CreateField WithWidget(string name) => (page, add) => add(Dictionary(
            ("T", new StringToken("a")), ("FT", Name("Tx")), ("V", new StringToken("old")), ("Kids", new ArrayToken([add(Name(name))]))));
        var pdf = TestDocuments.WithUnreadableObjects(Form(Text("a", new StringToken("old")), WithWidget("Unreadable")));

        var result = Import(pdf, Values("a", "x"), out var skipped);

        Assert.Equal("a", Assert.Single(skipped).Name);
        Assert.Equal(["a=old"], Export(result));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportXfdf_KeepsAButtonWhoseStatesCannotBeRead(bool isNormalAppearance)
    {
        var pdf = TestDocuments.WithUnreadableObjects(Form((page, add) =>
        {
            IToken unreadable = add(Name("Unreadable"));
            return Field("a", "Btn", ("V", Name("Ja")), ("AS", Name("Ja")), ("AP", isNormalAppearance ? Dictionary(("N", unreadable)) : unreadable))(page, add);
        }));

        // To clear the box, it would get a new appearance, with another name for the state in which it is on.
        var result = Import(pdf, Values("a", "Off"), out var skipped);

        Assert.Equal("a", Assert.Single(skipped).Name);
        Assert.Equal(["a=Ja"], Export(result));
    }

    [Theory]
    [InlineData("a text that cannot be decoded", "")]
    [InlineData("a text without content", "")]
    [InlineData("a selected option without content", "")]
    [InlineData("a state without content", "Off")]
    public void ImportXfdf_ClearsAValueThatCannotBeRead(string damage, string empty)
    {
        var pdf = TestDocuments.WithUnreadableObjects(Form((page, add) => (damage switch
        {
            "a text that cannot be decoded" => Text("a", add(new StreamToken(Dictionary(("Filter", Name("Unknown"))), [1, 2, 3]))),
            "a text without content" => Text("a", add(Name("Unreadable"))),
            "a selected option without content" =>
                Choice("a", MultiSelect, new ArrayToken([new StringToken("1"), add(Name("Unreadable"))]), ("1", "One"), ("2", "Two")),
            _ => Field("a", "Btn", ("V", add(Name("Unreadable")))),
        })(page, add)));
        Assert.Empty(Export(pdf));

        Assert.Equal(["a=" + empty], Export(Import(pdf, Values("a", empty))));
    }

    [Fact]
    public void ImportXfdf_ReadsFieldsAsDeepAsForms()
    {
        static string Nested(int depth) => Repeat("<field name=\"x\">", depth) + "<value>1</value>" + Repeat("</field>", depth);

        using var document = PdfDocument.Open(TestDocuments.WithPages(1));
        var editor = new PdfEditor(document);

        Assert.Equal(string.Join(".", Enumerable.Repeat("x", 64)), Assert.Single(editor.ImportXfdf(File(Nested(64)))).Name);
        Assert.Contains("nested too deep", Assert.Throws<XmlException>(() => editor.ImportXfdf(File(Nested(65)))).Message);
    }

    [Theory]
    [InlineData(100_000, "<x>", "</x>", null)] // What is no field may be as deep as it likes.
    [InlineData(20_000, "<field name=\"x\">", "</field>", "nested too deep")]
    [InlineData(20_000, "<field name=\"y\"><value>1</value></field>", "", "too long")]
    [InlineData(20_000, "<value/>", "", null)]
    public void ImportXfdf_ReadsLargeFilesWithLittleMemory(int count, string start, string end, string? message)
    {
        // A copy of the name for each of the elements below it would take 800 MB. Reading a name replaces the carriage return in it.
        var file = File($"<field name=\"&#13;{new string('x', count)}\">{Repeat(start, count)}{Repeat(end, count)}</field>");
        using var document = PdfDocument.Open(TestDocuments.WithPages(1));
        var editor = new PdfEditor(document);

        var megabytes = TestForms.MeasureMegabytes(() =>
        {
            if (message is null)
            {
                Assert.Empty(editor.ImportXfdf(file));
            }
            else
            {
                Assert.Contains(message, Assert.Throws<XmlException>(() => editor.ImportXfdf(file)).Message);
            }
        });

        Assert.InRange(megabytes, 0, 50);
    }

    [Theory]
    [InlineData(3000)]
    [InlineData(1)] // All options have the same export value.
    public void ImportXfdf_FindsManyOptionsWithLittleMemory(int differentCount)
    {
        // Reading a value replaces the carriage return in it, which would take a gigabyte if it happened to all options for each value.
        var options = Enumerable.Range(0, 3000).Select(x => ($"{x % differentCount}\r", $"Option {x}")).ToArray();
        var file = File(Values("a", [.. options.Select(x => x.Item1.Replace("\r", "&#13;"))]));
        using var document = PdfDocument.Open(Form(Choice("a", MultiSelect, null, options)));
        var editor = new PdfEditor(document);

        var megabytes = TestForms.MeasureMegabytes(() => Assert.Empty(editor.ImportXfdf(file)));

        Assert.InRange(megabytes, 0, 50);
        Assert.Equal(["a=" + string.Join("|", options.Select(x => x.Item1.Replace('\r', '\n')))], Export(editor.Build()));
    }

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    private delegate IToken CreateField(IndirectReferenceToken page, Func<IToken, IndirectReferenceToken> add);

    private static byte[] Form(params CreateField[] fields) => WithFields(TestDocuments.WithPages(1), (page, add) => fields.Select(x => x(page, add)).ToList());

    /// <summary>A field that is its own widget.</summary>
    private static CreateField Field(string name, string type, params (string Key, IToken Value)[] entries) => (page, add) =>
        add(Dictionary([.. Widget(page), ("T", new StringToken(name)), ("FT", Name(type)), .. entries]));

    private static CreateField Text(string name, IToken? value = null, int flags = 0, params (string Key, IToken Value)[] entries) =>
        Field(name, "Tx", [("Ff", new NumericToken(flags)), .. Entry("V", value), .. entries]);

    private static CreateField Choice(string name, int flags, IToken? value, params (string Export, string Display)[] options) =>
        Field(name, "Ch", [("Ff", new NumericToken(flags)), ("Opt", OptionsOf(options)), .. Entry("V", value)]);

    /// <summary>
    /// Check boxes, radio buttons or push buttons: a field with a widget for each state. One with an empty state, or the only one if there
    /// are no states, has no appearance.
    /// </summary>
    private static CreateField Buttons(string name, int flags, string[] states, string[]? options = null, string? value = null, string? shown = null) => (page, add) =>
    {
        IToken mark = add(new StreamToken(Dictionary(("BBox", Numbers(0, 0, 15, 15))), Encoding.ASCII.GetBytes("0 0 9 9 re f")));
        shown ??= value;
        var widgets = states.DefaultIfEmpty(string.Empty).Select(x => (IToken)add(Dictionary(
        [
            .. Widget(page), ("AS", Name(x == shown || states.Length == 0 ? shown ?? "Off" : "Off")),
            .. Entry("AP", x.Length == 0 ? null : Dictionary(("N", Dictionary((x, mark), ("Off", mark))))),
        ]))).ToList();
        return add(Dictionary(
        [
            ("T", new StringToken(name)), ("FT", Name("Btn")), ("Ff", new NumericToken(flags)), ("Kids", new ArrayToken(widgets)),
            .. Entry("Opt", options is { Length: > 0 } ? new ArrayToken(options.Select(x => new StringToken(x)).ToArray()) : null),
            .. Entry("V", value is null ? null : Name(value)),
        ]));
    };

    private static IToken Parent(Func<IToken, IndirectReferenceToken> add, string name, params IToken[] kids) =>
        add(Dictionary(("T", new StringToken(name)), ("Kids", new ArrayToken(kids))));

    private static (string Key, IToken Value)[] Widget(IToken page) =>
        [("Type", Name("Annot")), ("Subtype", Name("Widget")), ("P", page), ("Rect", Numbers(100, 500, 200, 520))];

    private static (string Key, IToken Value)[] Entry(string key, IToken? value) => value is null ? [] : [(key, value)];

    private static ArrayToken OptionsOf((string Export, string Display)[] options) =>
        new(options.Select(x => new ArrayToken([new StringToken(x.Export), new StringToken(x.Display)])).ToArray());

    /// <summary>The element of a field in a file.</summary>
    private static string Values(string name, params string[] values) => $"<field name=\"{name}\">{string.Concat(values.Select(x => $"<value>{x}</value>"))}</field>";

    private static byte[] File(string fields) => Encoding.UTF8.GetBytes(
        $"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<xfdf xmlns=\"http://ns.adobe.com/xfdf/\" xml:space=\"preserve\"\n><fields\n>{fields}</fields\n></xfdf>");

    private static byte[] Import(byte[] pdf, string fields) => Import(pdf, File(fields));

    private static byte[] Import(byte[] pdf, byte[] file)
    {
        using var document = PdfDocument.Open(pdf);
        var editor = new PdfEditor(document);
        Assert.Empty(editor.ImportXfdf(file));
        return editor.Build();
    }

    private static byte[] Import(byte[] pdf, string fields, out IReadOnlyList<SkippedField> skipped)
    {
        using var document = PdfDocument.Open(pdf);
        var editor = new PdfEditor(document);
        skipped = editor.ImportXfdf(File(fields));
        return editor.Build();
    }

    /// <summary>The fields of the exported file, such as <c>address.street=Main Street 1</c>, with <c>|</c> between several values.</summary>
    private static List<string> Export(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        var xml = new XmlDocument { PreserveWhitespace = true };
        xml.Load(new MemoryStream(new PdfEditor(document).ExportXfdf()));
        return ReadFields(xml.DocumentElement!["fields"]!, string.Empty).ToList();

        static IEnumerable<string> ReadFields(XmlElement parent, string prefix)
        {
            foreach (var field in parent.ChildNodes.OfType<XmlElement>().Where(x => x.LocalName == "field"))
            {
                var name = prefix + field.GetAttribute("name");
                var values = field.ChildNodes.OfType<XmlElement>().Where(x => x.LocalName == "value").Select(x => x.InnerText).ToList();
                foreach (var line in values.Count > 0 ? [name + "=" + string.Join("|", values)] : ReadFields(field, name + "."))
                {
                    yield return line;
                }
            }
        }
    }

    /// <summary>What an edit has added to the file, apart from its random identifier.</summary>
    private static string Update(byte[] input, byte[] output) =>
        Regex.Replace(Encoding.ASCII.GetString(output, input.Length, output.Length - input.Length), @"/ID ?\[[^\]]*\]", string.Empty);

    private static DictionaryToken Read(PdfDocument document, string name)
    {
        Assert.True(document.TryGetForm(out var form));
        return form!.Fields.Single(x => x.Information.PartialName == name).Dictionary;
    }

    /// <summary>The selected options of a choice field.</summary>
    private static string? Indices(DictionaryToken field) => field.Data.TryGetValue("I", out var indices) ? string.Join(" ", ((ArrayToken)indices).Data) : null;

    /// <summary>The states of all buttons on the page.</summary>
    private static string States(PdfDocument document)
    {
        var widgets = document.GetPage(1, TestContext.Current.CancellationToken).GetAnnotations().Select(x => x.AnnotationDictionary);
        return string.Join(" ", widgets.Where(x => x.ContainsKey(Name("AS"))).Select(x => ((NameToken)x.Data["AS"]).Data));
    }
}
