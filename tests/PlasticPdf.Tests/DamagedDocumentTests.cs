using System.Text;
using PlasticPdf.Signing;
using PlasticPdf.Tests.Signing;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;
using static PlasticPdf.Tests.Forms.TestForms;

namespace PlasticPdf.Tests;

/// <summary>
/// Documents with an object that PdfPig cannot read. Other software may be able to read it, so a change must not write an object that
/// lacks this content.
/// </summary>
public sealed class DamagedDocumentTests
{
    private static readonly PdfRectangle Area = new(10, 10, 100, 50);

    private static readonly byte[] Xfdf =
        Encoding.UTF8.GetBytes("<xfdf xmlns=\"http://ns.adobe.com/xfdf/\"><fields><field name=\"name\"><value>Ada</value></field></fields></xfdf>");

    [Theory]
    [InlineData("AcroForm")]
    [InlineData("Fields")]
    [InlineData("Annots")]
    public void Changes_AreRefused_IfPdfPigCannotReadTheForm(string entry) => AssertRefused(
        WithUnreadable(entry),
        x => x.AddSignatureField("Buyer", 1, Area),
        x => x.Sign(new PdfSignature(TestCertificates.Signer)),
        x => x.SetFieldValue("name", "Ada"),
        x => x.SetCheckBox("agree", true),
        x => x.FlattenForm());

    [Theory]
    [InlineData("Resources")]
    [InlineData("Contents")]
    public void Changes_AreRefused_IfPdfPigCannotReadThePage(string entry) => AssertRefused(
        WithUnreadable(entry),
        x => x.AddTextFooter("Footer"),
        x => x.FlattenForm());

    [Fact]
    public void Stamps_AreRefused_IfPdfPigCannotReadTheFonts() => AssertRefused(WithUnreadable("Font"), x => x.AddTextFooter("Footer"));

    [Theory]
    [InlineData("Tx")] // Flattening would show the field without its value,
    [InlineData("Sig")] // and signing would replace the signature.
    public void Changes_AreRefused_IfPdfPigCannotReadAValue(string type) => AssertRefused(
        TestDocuments.WithUnreadableObjects(WithFields(TestDocuments.WithPages(1), (page, add) =>
            [add(Dictionary([.. Widget(page, "field", type), ("V", add(Name("Unreadable")))]))])),
        x => x.FlattenForm(),
        x => x.SignField("field", new PdfSignature(TestCertificates.Signer)));

    [Fact]
    public void Changes_AreRefused_IfPdfPigCannotReplaceAField() => AssertRefused(
        TestDocuments.WithUnlistedObject(Create(), x =>
        {
            Assert.True(x.TryGetForm(out var form));
            var fields = (ArrayToken)x.Structure.GetObject(((IndirectReferenceToken)form!.Dictionary.Data["Fields"]).Data).Data;
            return ((IndirectReferenceToken)fields.Data[0]).Data;
        }),
        x => x.SetFieldValue("name", "Ada"),
        x => x.FlattenForm());

    [Fact]
    public void SetFieldValue_SetsAField_IfPdfPigDoesNotFindAnother()
    {
        IndirectReferenceToken? other = null;
        var input = WithFields(TestDocuments.WithPages(1), (page, add) =>
        [
            add(Dictionary([.. Widget(page, "name", "Tx"), ("V", new StringToken("old"))])),
            other = add(Dictionary([.. Widget(page, "other", "Tx"), ("V", new StringToken("kept"))])),
        ]);
        input = TestDocuments.WithWrongEnd(input, other!.Data);
        using var document = PdfDocument.Open(input);
        var editor = new PdfEditor(document);

        editor.SetFieldValue("name", "Ada");

        var output = editor.Build();
        Assert.Equal(ReadFormObjects(input).Count, ReadFormObjects(output).Count);
        using var result = PdfDocument.Open(output);
        Assert.Contains("<field name=\"name\"><value>Ada</value></field>", Encoding.UTF8.GetString(new PdfEditor(result).ExportXfdf()));
    }

    [Fact]
    public void Changes_AreRefusedAsAWhole()
    {
        var input = TestDocuments.WithUnreadableObjects(WithFields(
            TestDocuments.WithPages(1),
            (page, add) =>
            [
                add(Dictionary([.. Widget(page, "text", "Tx"), ("V", new StringToken("old"))])),
                add(Dictionary([.. Widget(page, "text", "Tx"), ("V", new StringToken("old")), ("MK", add(Name("Unreadable")))])),
                add(Dictionary([.. Widget(page, "box", "Btn"), ("V", Name("Yes")), ("AS", Name("Yes")), ("AP", Dictionary(("N", Dictionary(("Yes", add(Name("Unreadable")))))))])),
            ],
            ("XFA", new StringToken("<xdp:xdp/>"))));

        AssertRefused(
            input,
            x => x.SetFieldValue("text", "new"),
            x => x.SetCheckBox("box", false));
    }

    [Fact]
    public void Changes_AreRefusedAsAWhole_IfAFieldHasSeveralWidgets() => AssertRefused(
        TestDocuments.WithUnreadableObjects(WithFields(TestDocuments.WithPages(1), (page, add) =>
        [
            add(Dictionary(("T", new StringToken("text")), ("FT", Name("Tx")), ("Kids", new ArrayToken(
            [
                add(Dictionary(("Subtype", Name("Widget")), ("P", page), ("Rect", Numbers(100, 500, 200, 520)), ("V", new StringToken("old")))),
                add(Dictionary(("Subtype", Name("Widget")), ("P", page), ("Rect", Numbers(100, 400, 200, 420)), ("MK", add(Name("Unreadable"))))),
            ])))),
        ])),
        x => x.SetFieldValue("text", "new"));

    [Fact]
    public void Changes_AreRefusedAsAWhole_AlsoIfPdfPigCannotReplaceAnotherField()
    {
        IndirectReferenceToken? unlisted = null;
        var input = TestDocuments.WithUnreadableObjects(WithFields(
            TestDocuments.WithPages(1),
            (page, add) =>
            [
                add(Dictionary([.. Widget(page, "text", "Tx"), ("V", new StringToken("old"))])),
                unlisted = add(Dictionary([.. Widget(page, "text", "Tx"), ("V", new StringToken("old"))])),
            ],
            ("XFA", new StringToken("<xdp:xdp/>"))));

        AssertRefused(TestDocuments.WithUnlistedObject(input, _ => unlisted!.Data), x => x.SetFieldValue("text", "new"));
    }

    [Fact]
    public void FlattenForm_DrawsAFieldWhoseNewValueWasRefused()
    {
        var input = TestDocuments.WithUnreadableObjects(WithFields(TestDocuments.WithPages(1), (page, add) =>
        [
            add(Dictionary([.. Widget(page, "text", "Tx"), ("V", new StringToken("old"))])),
            add(Dictionary([.. Widget(page, "text", "Tx"), ("MK", add(Name("Unreadable"))), ("AP", Dictionary(("N", add(new StreamToken(Dictionary(("BBox", Numbers(0, 0, 9, 9))), [])))))])),
        ]));
        using var document = PdfDocument.Open(input);
        var editor = new PdfEditor(document);
        Assert.Throws<NotSupportedException>(() => editor.SetFieldValue("text", "new"));

        editor.FlattenForm();

        using var result = PdfDocument.Open(editor.Build());
        Assert.Equal(["Body", "1", "old"], result.GetPage(1, TestContext.Current.CancellationToken).GetWords().Select(x => x.Text));
    }

    [Fact]
    public void FlattenForm_ShowsTheImportedValue_IfAnotherWasRefused()
    {
        var input = TestDocuments.WithUnreadableObjects(WithFields(
            TestDocuments.WithPages(1),
            (page, add) => [add(Dictionary([.. Widget(page, "name", "Tx"), ("MK", add(Name("Unreadable")))]))],
            ("NeedAppearances", BooleanToken.True)));
        using var document = PdfDocument.Open(input);
        var editor = new PdfEditor(document);
        Assert.Empty(editor.ImportXfdf(Xfdf)); // Unlike other changes, the import does without what cannot be read.
        Assert.Throws<NotSupportedException>(() => editor.SetFieldValue("name", "Eve"));

        editor.FlattenForm();

        using var result = PdfDocument.Open(editor.Build());
        Assert.Equal(["Body", "1", "Ada"], result.GetPage(1, TestContext.Current.CancellationToken).GetWords().Select(x => x.Text));
    }

    [Fact]
    public void Changes_WriteTheRightVersionsOfObjects_AfterValuesWereExported()
    {
        IndirectReferenceToken? value = null;
        var input = WithFields(TestDocuments.WithPages(1), (page, add) =>
            [add(Dictionary([.. Widget(page, "text", "Tx"), ("V", value = add(new StringToken("Ada")))]))]);
        using var document = PdfDocument.Open(TestDocuments.WithSearch(input, value!.Data, GetPage(input)));
        var editor = new PdfEditor(document);
        Assert.Contains("<value>Ada</value>", Encoding.UTF8.GetString(editor.ExportXfdf()));

        editor.AddTextFooter("Footer");

        using var result = PdfDocument.Open(editor.Build());
        var page = result.GetPage(1, TestContext.Current.CancellationToken);
        Assert.Equal(["Body", "1", "Footer"], page.GetWords().Select(x => x.Text));
        Assert.Single(page.GetAnnotations());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FlattenForm_DrawsAField_IfNewObjectsGetTheNumbersOfOthers(bool isSet)
    {
        // The last two objects are in the file, but the cross-reference table neither lists nor counts them.
        IndirectReferenceToken? border = null, colors = null;
        var input = WithFields(TestDocuments.WithPages(1), (page, add) =>
        {
            var number = add(NullToken.Instance).Data.ObjectNumber;
            var field = add(Dictionary(
            [
                .. Widget(page, "text", "Tx"), ("V", new StringToken("old")),
                ("BS", new IndirectReferenceToken(new IndirectReference(number + 2, 0))),
                ("MK", new IndirectReferenceToken(new IndirectReference(number + 3, 0))),
            ]));
            (border, colors) = (add(Dictionary(("W", new NumericToken(1)))), add(Dictionary(("BC", Numbers(1)))));
            return [field];
        });
        input = TestDocuments.WithUnlistedObject(TestDocuments.WithUnlistedObject(input, _ => border!.Data), _ => colors!.Data);
        var latin1 = Encoding.GetEncoding("ISO-8859-1");
        input = latin1.GetBytes(latin1.GetString(input).Replace($"/Size {colors!.Data.ObjectNumber + 1}", $"/Size {border!.Data.ObjectNumber}"));
        using var document = PdfDocument.Open(input);
        var editor = new PdfEditor(document);
        if (isSet)
        {
            editor.SetFieldValue("text", "new");
        }

        editor.FlattenForm();

        using var result = PdfDocument.Open(editor.Build());
        Assert.Equal(["Body", "1", isSet ? "new" : "old"], result.GetPage(1, TestContext.Current.CancellationToken).GetWords().Select(x => x.Text));
    }

    [Fact]
    public void Text_IsRefused_IfPdfPigCannotDecodeTheMetadata()
    {
        var input = TestDocuments.WithCatalogEntry(Create(), "Metadata", new StreamToken(Dictionary(("Filter", Name("Unknown"))), [1, 2, 3]));
        Action<PdfEditor>[] changes =
        [
            x => x.AddTextFooter("Footer"),
            x => x.AddTextLayer(1, []),
            x => x.SetFieldValue("name", "Ada"),
            x => Assert.Empty(x.ImportXfdf(Xfdf)),
        ];

        Assert.All(changes, change =>
        {
            using var document = PdfDocument.Open(input);
            var editor = new PdfEditor(document);
            Assert.Contains("AllowPdfAViolations", Assert.Throws<NotSupportedException>(() => change(editor)).Message);

            editor.AllowPdfAViolations = true;
            change(editor);
        });
    }

    [Fact]
    public void ADocumentThatWasClosed_IsNeitherDamagedNorEmpty()
    {
        var document = PdfDocument.Open(Create());
        var editor = new PdfEditor(document);
        document.Dispose();

        Assert.Throws<ObjectDisposedException>(() => editor.AddTextFooter("Footer"));
        Assert.Throws<ObjectDisposedException>(() => editor.SetFieldValue("name", "Ada"));
        Assert.Throws<ObjectDisposedException>(() => editor.FlattenForm());
        Assert.Throws<ObjectDisposedException>(() => editor.ExportXfdf());
        Assert.Throws<ObjectDisposedException>(() => editor.ImportXfdf(Xfdf));
    }

    [Fact]
    public void ADocumentThatWasClosed_IsNotDamaged_AfterAFieldWasSet()
    {
        var document = PdfDocument.Open(WithFields(TestDocuments.WithPages(1), (page, add) =>
        [
            add(Dictionary(Widget(page, "other", "Tx"))),
            add(Dictionary(Widget(page, "name", "Tx"))),
            add(Dictionary([.. Widget(page, "box", "Btn"), ("V", Name("Yes")), ("AP", add(Dictionary(("N", Dictionary(("Yes", Name("Shown")))))))])),
        ]));
        var editor = new PdfEditor(document);
        editor.SetFieldValue("other", "value");
        document.Dispose();

        Assert.Throws<ObjectDisposedException>(() => editor.ExportXfdf());
        Assert.Throws<ObjectDisposedException>(() => editor.ImportXfdf(Xfdf));
    }

    [Fact]
    public void Changes_AreRefused_AlsoAfterValuesWereExchanged()
    {
        using var document = PdfDocument.Open(WithUnreadable("Annots"));
        var editor = new PdfEditor(document);

        Assert.Empty(editor.ImportXfdf(Xfdf));
        Assert.Contains("<value>Ada</value>", Encoding.UTF8.GetString(editor.ExportXfdf()));

        Assert.Throws<NotSupportedException>(() => editor.FlattenForm());
    }

    /// <summary>Checks that changes are refused, and that nothing of the form and the annotations is lost if the edit is built all the same.</summary>
    private static void AssertRefused(byte[] input, params Action<PdfEditor>[] changes) => Assert.All(changes, change =>
    {
        using var document = PdfDocument.Open(input);
        var editor = new PdfEditor(document);
        var exception = Assert.Throws<NotSupportedException>(() => change(editor));
        Assert.Matches("The document is damaged, so that PdfPig cannot (read|replace) the object [0-9]+ 0", exception.Message);
        Assert.NotNull(exception.InnerException);

        // Flattening may already have given fields an appearance.
        var (before, after) = (ReadFormObjects(input), ReadFormObjects(editor.Build()));
        Assert.Equal(before.Count, after.Count);
        Assert.All(before.Zip(after, (x, y) => (Before: x, After: y)), x => Assert.StartsWith(x.Before, x.After, StringComparison.Ordinal));
    });

    /// <summary>The form, its fields and the annotations of the page, as far as PdfPig can read them.</summary>
    private static List<string> ReadFormObjects(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        var found = new List<string>();
        Read(document.Structure.Catalog.CatalogDictionary, "AcroForm");
        Read((DictionaryToken)document.Structure.GetObject(document.Structure.Catalog.GetPageNode(1).Reference).Data, "Annots");
        return found;

        void Read(DictionaryToken owner, string key)
        {
            if (owner.TryGet(Name(key), out var value))
            {
                ReadToken(value);
            }
        }

        void ReadToken(IToken token)
        {
            found.Add($"{token}");
            try
            {
                token = token is IndirectReferenceToken reference ? document.Structure.GetObject(reference.Data).Data : token;
            }
            catch (Exception)
            {
                return; // The damaged object.
            }

            found.Add($"{token}");
            if (token is DictionaryToken dictionary)
            {
                Read(dictionary, "Fields");
            }
            else if (token is ArrayToken several)
            {
                several.Data.ToList().ForEach(ReadToken);
            }
        }
    }

    private static IndirectReference GetPage(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return document.Structure.Catalog.GetPageNode(1).Reference;
    }

    private static (string Key, IToken Value)[] Widget(IToken page, string name, string type) =>
    [
        ("Type", Name("Annot")), ("Subtype", Name("Widget")), ("P", page), ("Rect", Numbers(100, 500, 200, 520)),
        ("T", new StringToken(name)), ("FT", Name(type)),
    ];

    /// <summary>A form in which an entry of the catalog, the form or the page is an object that PdfPig cannot read.</summary>
    private static byte[] WithUnreadable(string entry)
    {
        using var document = PdfDocument.Open(Create());
        var builder = new PdfIncrementalUpdateBuilder(document);
        var root = document.Structure.Trailer.Root;
        var owner = entry switch
        {
            "AcroForm" => root,
            "Fields" => ((IndirectReferenceToken)document.Structure.Catalog.CatalogDictionary.Data["AcroForm"]).Data,
            _ => document.Structure.Catalog.GetPageNode(1).Reference,
        };
        IToken unreadable = builder.AddObject(Name("Unreadable"));
        var dictionary = (DictionaryToken)document.Structure.GetObject(owner).Data;
        builder.ReplaceObject(owner, entry == "Font"
            ? dictionary.With(NameToken.Resources, Dictionary((entry, unreadable)))
            : dictionary.With(Name(entry), unreadable));
        return TestDocuments.WithUnreadableObjects(builder.Build());
    }
}
