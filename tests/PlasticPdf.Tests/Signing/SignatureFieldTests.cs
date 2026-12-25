using System.Globalization;
using System.Text;
using PlasticPdf.Signing;
using PlasticPdf.Tests.Forms;
using UglyToad.PdfPig;
using UglyToad.PdfPig.AcroForms;
using UglyToad.PdfPig.AcroForms.Fields;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;
using static PlasticPdf.Tests.Forms.TestForms;
using static PlasticPdf.Tests.Signing.SignatureReader;

namespace PlasticPdf.Tests.Signing;

public sealed class SignatureFieldTests
{
    private static readonly PdfRectangle Area = new(50, 40, 250, 100);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void AddSignatureField_AddsAnEmptyFieldThatPdfPigReads()
    {
        var original = TestDocuments.WithPages(2);

        var result = Edit(original, x => x.AddSignatureField("Buyer", 2, Area));

        Assert.Equal(original, result.Take(original.Length).ToArray());
        using var document = PdfDocument.Open(result);
        Assert.True(document.TryGetForm(out var form));
        Assert.Equal(SignatureFlags.SignaturesExist, form.SignatureFlags);
        var field = Assert.IsType<AcroSignatureField>(Assert.Single(form.Fields));
        Assert.Equal("Buyer", field.Information.PartialName);
        Assert.Equal(2, field.PageNumber);
        Assert.Equal(new[] { 50.0, 40, 250, 100 }, Rectangle(field));
        Assert.False(field.Dictionary.ContainsKey(NameToken.V));

        // PDF/A requires the print flag and an appearance, even if it is empty.
        Assert.Equal(4, ((NumericToken)field.Dictionary.Data["F"]).Int & 4);
        Assert.Empty(Appearance(document, field));
        Assert.Equal(new[] { 0.0, 0, 200, 60 }, Numbers(AppearanceStream(document, field).StreamDictionary.Data["BBox"]));
    }

    [Fact]
    public void AddSignatureField_KeepsTheOtherFieldsAndAnnotations()
    {
        var input = TestForms.Create();

        var result = Edit(input, x =>
        {
            x.AddSignatureField("Seller", 1, Area);
            x.AddSignatureField("Buyer", 1, new PdfRectangle(300, 40, 500, 100));
        });

        using var before = PdfDocument.Open(input);
        using var after = PdfDocument.Open(result);
        Assert.Equal([.. FieldNames(before), "Seller", "Buyer"], FieldNames(after));
        Assert.Equal(before.GetPage(1, Token).GetAnnotations().Count() + 2, after.GetPage(1, Token).GetAnnotations().Count());
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(90, 90)]
    [InlineData(180, 180)]
    [InlineData(270, 270)]
    [InlineData(0, 90)]
    [InlineData(270, 0)]
    public async Task AddSignatureField_IsWhereSignPutsTheSameArea(int before, int rotation)
    {
        var input = TestDocuments.WithCropBox(Edit(TestDocuments.WithPages(1), x => x.SetPageRotation(1, before)), new PdfRectangle(20, 30, 500, 700));

        using var empty = PdfDocument.Open(Edit(input, x =>
        {
            x.SetPageRotation(1, rotation);
            x.AddSignatureField("Signature1", 1, Area);
        }));
        using var signed = PdfDocument.Open(await EditAsync(input, x =>
        {
            x.SetPageRotation(1, rotation);
            x.Sign(new PdfSignature(TestCertificates.Signer) { Area = Area });
        }));

        var field = SignatureField(empty);
        Assert.Equal(Rectangle(SignatureField(signed)), Rectangle(field));
        Assert.Equal(
            Numbers(AppearanceStream(signed, SignatureField(signed)).StreamDictionary.Data["BBox"]),
            Numbers(AppearanceStream(empty, field).StreamDictionary.Data["BBox"]));

        // Other software that signs the field finds here how to turn the signature.
        var turned = field.Dictionary.TryGet(NameToken.Create("MK"), out var characteristics)
            ? ((NumericToken)((DictionaryToken)characteristics).Data["R"]).Int
            : 0;
        Assert.Equal(rotation, turned);
    }

    [Theory]
    [InlineData("")]
    [InlineData("contract.buyer")]
    public void AddSignatureField_RejectsNamesThatAFieldCannotHave(string name)
    {
        var input = TestDocuments.WithPages(1);
        using var document = PdfDocument.Open(input);
        var editor = new PdfEditor(document);

        Assert.Throws<ArgumentException>(() => editor.AddSignatureField(name, 1, Area));
        Assert.Throws<ArgumentNullException>(() => editor.AddSignatureField(null!, 1, Area));
        Assert.Throws<ArgumentException>(() => editor.Sign(new PdfSignature(TestCertificates.Signer) { FieldName = name }));
        Assert.DoesNotContain("/Sig", Update(input, editor.Build()));
    }

    [Theory]
    [InlineData("name")]
    [InlineData("address")]
    [InlineData("notes")]
    [InlineData("Added")]
    public void AddSignatureField_RejectsTakenNames(string name)
    {
        using var document = PdfDocument.Open(TestForms.Create());
        var editor = new PdfEditor(document);
        editor.AddSignatureField("Added", 1, Area);

        Assert.Throws<InvalidOperationException>(() => editor.AddSignatureField(name, 1, Area));
        Assert.Throws<InvalidOperationException>(() => editor.Sign(new PdfSignature(TestCertificates.Signer) { FieldName = name }));

        using var result = PdfDocument.Open(editor.Build());
        Assert.Equal([.. FieldNames(document), "Added"], FieldNames(result));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void AddSignatureField_RejectsPagesTheDocumentDoesNotHave(int pageNumber)
    {
        using var document = PdfDocument.Open(TestDocuments.WithPages(2));
        var editor = new PdfEditor(document);

        Assert.Throws<ArgumentOutOfRangeException>(() => editor.AddSignatureField("Buyer", pageNumber, Area));
    }

    [Fact]
    public async Task SignField_SignsAFieldAndChangesNothingElse()
    {
        var input = Edit(TestForms.Create(), x => x.AddSignatureField("Buyer", 1, Area));

        var signed = await SignFieldAsync(input, "Buyer", new PdfSignature(TestCertificates.Signer) { Reason = "Approved" });

        Assert.Equal(input, signed.Take(input.Length).ToArray());
        var signature = Assert.Single(ReadSignatures(signed));
        signature.Cms.CheckSignature(verifySignatureOnly: true);
        Assert.Equal(signed.Length, signature.ByteRange[2] + signature.ByteRange[3]);

        using var before = PdfDocument.Open(input);
        using var after = PdfDocument.Open(signed);
        Assert.Equal(FieldNames(before), FieldNames(after));
        Assert.DoesNotContain("/Annots", Update(input, signed));
        var (empty, filled) = (SignatureField(before).Dictionary, SignatureField(after).Dictionary);
        Assert.Equal(empty.Data.Keys.Concat(["V"]).OrderBy(x => x), filled.Data.Keys.OrderBy(x => x));
        Assert.All(empty.Data.Where(x => x.Key != "AP"), x => Assert.Equal(x.Value.ToString(), filled.Data[x.Key].ToString()));

        Assert.True(after.TryGetForm(out var form));
        Assert.Equal(SignatureFlags.SignaturesExist | SignatureFlags.AppendOnly, form.SignatureFlags);
        Assert.Contains(Hex("Reason: Approved") + " Tj", Appearance(after, SignatureField(after)));
    }

    [Fact]
    public async Task SignField_SignsOneFieldPerSignerAndRevision()
    {
        var prepared = Edit(TestDocuments.WithPages(1), x =>
        {
            x.AddSignatureField("Seller", 1, Area);
            x.AddSignatureField("Buyer", 1, new PdfRectangle(300, 40, 500, 100));
        });

        var first = await SignFieldAsync(prepared, "Buyer", new PdfSignature(TestCertificates.Signer));
        var second = await SignFieldAsync(first, "Seller", new PdfSignature(TestCertificates.Chain.Signer));

        var signatures = ReadSignatures(second);
        Assert.Equal(new long[] { first.Length, second.Length }, signatures.Select(x => x.ByteRange[2] + x.ByteRange[3]).ToArray());
        Assert.All(signatures, x => x.Cms.CheckSignature(verifySignatureOnly: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignField_FindsAFieldAddedInTheSameEdit(bool afterOtherFields)
    {
        var signed = await EditAsync(TestForms.Create(), x =>
        {
            if (afterOtherFields)
            {
                x.SetFieldValue("name", "Ada");
            }

            x.AddSignatureField("Buyer", 1, Area);
            x.SignField("Buyer", new PdfSignature(TestCertificates.Signer));
            x.SetFieldValue("notes", "Set after signing");
        });

        Assert.Single(ReadSignatures(signed)).Cms.CheckSignature(verifySignatureOnly: true);
        using var document = PdfDocument.Open(signed);
        Assert.True(SignatureField(document).Dictionary.ContainsKey(NameToken.V));
    }

    [Fact]
    public async Task AddSignatureField_AfterSigning_IsCoveredByTheSignature()
    {
        var signed = await EditAsync(TestDocuments.WithPages(1), x =>
        {
            x.Sign(new PdfSignature(TestCertificates.Signer) { FieldName = "Seller" });
            x.AddSignatureField("Buyer", 1, Area);
        });

        var signature = Assert.Single(ReadSignatures(signed));
        signature.Cms.CheckSignature(verifySignatureOnly: true);
        Assert.Equal(signed.Length, signature.ByteRange[2] + signature.ByteRange[3]);
        using var document = PdfDocument.Open(signed);
        Assert.Equal(["Seller", "Buyer"], FieldNames(document));
        Assert.True(document.TryGetForm(out var form));
        Assert.Equal(SignatureFlags.SignaturesExist | SignatureFlags.AppendOnly, form.SignatureFlags);
    }

    [Fact]
    public async Task SignField_IgnoresKidsThatAreMissing()
    {
        var input = WithFields(TestDocuments.WithPages(1), (page, add) =>
        [
            add(Dictionary(("FT", Name("Sig")), ("T", new StringToken("Buyer")), ("Kids", new ArrayToken(
                [add(Widget(page)), new IndirectReferenceToken(new IndirectReference(9999, 0))])))),
        ]);

        var signed = await SignFieldAsync(input, "Buyer", new PdfSignature(TestCertificates.Signer));

        Assert.Single(ReadSignatures(signed)).Cms.CheckSignature(verifySignatureOnly: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddSignatureField_AndSign_TreatAFormThatIsNoneAsMissing(bool isContent)
    {
        byte[] input;
        using (var original = PdfDocument.Open(TestDocuments.WithPages(1)))
        {
            // Some software lets the catalog refer to the content of a page.
            var form = isContent ? original.GetPage(1, Token).Dictionary.Data["Contents"] : new IndirectReferenceToken(new IndirectReference(9999, 0));
            var builder = new PdfIncrementalUpdateBuilder(original);
            builder.ReplaceObject(original.Structure.Trailer.Root, original.Structure.Catalog.CatalogDictionary.With(NameToken.AcroForm, form));
            input = builder.Build();
        }

        using var prepared = PdfDocument.Open(Edit(input, x => x.AddSignatureField("Buyer", 1, Area)));
        Assert.Equal(["Buyer"], FieldNames(prepared));
        Assert.Equal("Body 1", prepared.GetPage(1, Token).Text);

        var signed = await EditAsync(input, x => x.Sign(new PdfSignature(TestCertificates.Signer)));
        Assert.Single(ReadSignatures(signed)).Cms.CheckSignature(verifySignatureOnly: true);
        using var document = PdfDocument.Open(signed);
        Assert.Equal(["Signature1"], FieldNames(document));
        Assert.Equal("Body 1", document.GetPage(1, Token).Text);
    }

    [Fact]
    public async Task Sign_KeepsAFormThatADamagedFileLacksInItsTable()
    {
        // It becomes a part of the catalog, as its object cannot be replaced.
        var input = TestDocuments.WithUnlistedObject(
            TestForms.Create(),
            x => ((IndirectReferenceToken)x.Structure.Catalog.CatalogDictionary.Data["AcroForm"]).Data);

        var signed = await EditAsync(input, x => x.Sign(new PdfSignature(TestCertificates.Signer)));

        Assert.Single(ReadSignatures(signed)).Cms.CheckSignature(verifySignatureOnly: true);
        using var before = PdfDocument.Open(input);
        using var after = PdfDocument.Open(signed);
        Assert.Equal([.. FieldNames(before), "Signature1"], FieldNames(after));
    }

    [Fact]
    public void SetFieldValue_KnowsTheSignatureFieldsOfTheSameEdit()
    {
        using var document = PdfDocument.Open(TestForms.Create());
        var editor = new PdfEditor(document);
        editor.SetFieldValue("name", "Ada");

        editor.AddSignatureField("Buyer", 1, Area);
        Assert.Throws<NotSupportedException>(() => editor.SetFieldValue("Buyer", "Ada"));

        editor.Sign(new PdfSignature(TestCertificates.Signer) { FieldName = "Seller" });
        Assert.Throws<NotSupportedException>(() => editor.SetFieldValue("Seller", "Ada"));
    }

    [Theory]
    [InlineData("Käufer")]
    [InlineData("Покупатель")]
    [InlineData("買主 😀")]
    [InlineData(@"a (b) \ c")]
    public async Task SignField_FindsTheNamesThatAddSignatureFieldWrites(string name)
    {
        var input = Edit(TestDocuments.WithPages(1), x => x.AddSignatureField(name, 1, Area));

        var signed = await SignFieldAsync(input, name, new PdfSignature(TestCertificates.Signer));

        using var document = PdfDocument.Open(signed);
        Assert.Equal([name], FieldNames(document));
        Assert.Single(ReadSignatures(signed)).Cms.CheckSignature(verifySignatureOnly: true);
    }

    [Theory]
    [InlineData("form.First", 0)]
    [InlineData("form.Second", 1)]
    [InlineData("form.Third", 2)]
    public async Task SignField_FindsNestedFieldsByTheirFullName(string name, int index)
    {
        // The field type comes from the parent. The names are written in the three ways PDF has for text.
        var input = WithFields(TestDocuments.WithPages(1), (page, add) =>
        {
            var kids = new[] { new StringToken("First"), new HexToken("FEFF005300650063006F006E0064".AsSpan()), (IToken)new HexToken("5468697264".AsSpan()) }
                .Select(x => add(Dictionary(("Subtype", Name("Widget")), ("T", x), ("Rect", Numbers(0, 0, 0, 0)), ("P", page))))
                .ToList();
            return [add(Dictionary(("FT", Name("Sig")), ("T", new StringToken("form")), ("Kids", new ArrayToken(kids))))];
        });

        var signed = await SignFieldAsync(input, name, new PdfSignature(TestCertificates.Signer));

        using var document = PdfDocument.Open(signed);
        Assert.Equal([index], Enumerable.Range(0, 3).Where(x => Annotation(document, x).ContainsKey(NameToken.V)));
    }

    [Fact]
    public async Task SignField_WithSeparateWidgets_SignsTheFieldAndShowsTheSignatureInEach()
    {
        var input = WithFields(TestDocuments.WithPages(1), (page, add) =>
        [
            add(Dictionary(("FT", Name("Sig")), ("T", new StringToken("Buyer")), ("Kids", new ArrayToken(
            [
                add(Widget(page, ("Rect", Numbers(50, 40, 250, 100)))),
                add(Widget(page, ("Rect", Numbers(300, 40, 400, 200)))),
            ])))),
        ]);

        var signed = await SignFieldAsync(input, "Buyer", new PdfSignature(TestCertificates.Signer));

        using var document = PdfDocument.Open(signed);
        var field = SignatureField(document).Dictionary;
        Assert.True(field.ContainsKey(NameToken.V));
        Assert.False(field.ContainsKey(NameToken.Ap));
        foreach (var (index, size) in new[] { (0, new[] { 0.0, 0, 200, 60 }), (1, new[] { 0.0, 0, 100, 160 }) })
        {
            var widget = Annotation(document, index);
            Assert.False(widget.ContainsKey(NameToken.V));
            var appearance = AppearanceStream(document, widget);
            Assert.Equal(size, Numbers(appearance.StreamDictionary.Data["BBox"]));
            Assert.Contains(" Tj", Encoding.ASCII.GetString(appearance.Decode(document.Structure.FilterProvider).ToArray()));
        }
    }

    [Theory]
    [InlineData(0, null, 0)]
    [InlineData(90, null, 90)]
    [InlineData(180, null, 180)]
    [InlineData(270, null, 270)]
    [InlineData(90, 0, 0)]
    [InlineData(0, 90, 90)]
    [InlineData(0, -90, 270)]
    public async Task SignField_FillsTheFieldUprightUnlessItSaysOtherwise(int pageRotation, int? fieldRotation, int expected)
    {
        // The corners of the rectangle are given in an unusual order.
        var input = WithFields(TestDocuments.WithPages(2), (page, add) =>
        [
            add(SignatureWidget(
                page,
                ("Rect", Numbers(250, 100, 50, 40)),
                ("MK", fieldRotation is { } degrees ? Dictionary(("R", new NumericToken(degrees))) : Dictionary()))),
        ]);

        using var document = PdfDocument.Open(await EditAsync(input, x =>
        {
            x.SetPageRotation(2, pageRotation);
            x.SignField("Buyer", new PdfSignature(TestCertificates.Signer));
        }));

        var field = SignatureField(document);
        Assert.Equal(new[] { 250.0, 100, 50, 40 }, Rectangle(field));
        var appearance = AppearanceStream(document, field).StreamDictionary;
        Assert.Equal(expected is 90 or 270 ? new[] { 0.0, 0, 60, 200 } : [0.0, 0, 200, 60], Numbers(appearance.Data["BBox"]));
        var matrix = expected switch
        {
            90 => new[] { 0.0, 1, -1, 0, 0, 0 },
            180 => [-1.0, 0, 0, -1, 0, 0],
            270 => [0.0, -1, 1, 0, 0, 0],
            _ => [1.0, 0, 0, 1, 0, 0],
        };
        Assert.Equal(matrix, Numbers(appearance.Data["Matrix"]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public async Task SignField_LooksLikeSign(int rotation)
    {
        var input = Edit(TestDocuments.WithPages(1), x => x.SetPageRotation(1, rotation));
        var time = new DateTimeOffset(2026, 12, 24, 18, 0, 0, TimeSpan.FromHours(1));

        using var inNewField = PdfDocument.Open(await EditAsync(input, x => x.Sign(new PdfSignature(TestCertificates.Signer) { Area = Area, SigningTime = time })));
        var signed = await SignFieldAsync(
            Edit(input, x => x.AddSignatureField("Signature1", 1, Area)),
            "Signature1",
            new PdfSignature(TestCertificates.Signer) { SigningTime = time });
        using var inEmptyField = PdfDocument.Open(signed);

        var (expected, actual) = (SignatureField(inNewField), SignatureField(inEmptyField));
        Assert.Equal(Rectangle(expected), Rectangle(actual));
        Assert.Equal(Appearance(inNewField, expected), Appearance(inEmptyField, actual));
        foreach (var key in new[] { "BBox", "Matrix" })
        {
            Assert.Equal(Numbers(AppearanceStream(inNewField, expected).StreamDictionary.Data[key]), Numbers(AppearanceStream(inEmptyField, actual).StreamDictionary.Data[key]));
        }

        // Flattening draws what the field shows into the page, where PdfPig reads it.
        using var flattened = PdfDocument.Open(Edit(signed, x => x.FlattenForm()));
        var letters = flattened.GetPage(1, Token).Letters.Skip("Body 1".Length).ToList();
        Assert.Equal(
            ["Digitally signed by PlasticPdf Test Signer", "Date: 2026-12-24 18:00:00 +01:00"],
            letters.GroupBy(x => Math.Round(x.StartBaseLine.Y, 1)).OrderByDescending(x => x.Key).Select(x => string.Concat(x.Select(y => y.Value))));
        Assert.All(letters, x => Assert.True(
            x.StartBaseLine.X > Area.Left && x.EndBaseLine.X < Area.Right && x.StartBaseLine.Y > Area.Bottom && x.StartBaseLine.Y < Area.Top,
            $"{x.Value} at {x.StartBaseLine} is outside of the area."));
    }

    [Fact]
    public async Task SignField_WithoutAreaOrWidget_IsInvisible()
    {
        var withoutWidget = WithFields(
            TestDocuments.WithXmpMetadata(TestDocuments.WithPages(1), TestDocuments.PdfAMetadata(2, "B")),
            (page, add) => [add(Dictionary(("FT", Name("Sig")), ("T", new StringToken("NoWidget"))))]);
        var input = Edit(withoutWidget, x => x.AddSignatureField("NoArea", 1, new PdfRectangle(0, 0, 0, 0)));

        // Text would be refused in a PDF/A document.
        var once = await SignFieldAsync(input, "NoArea", new PdfSignature(TestCertificates.Signer));
        var twice = await SignFieldAsync(once, "NoWidget", new PdfSignature(TestCertificates.Signer));

        Assert.All(ReadSignatures(twice), x => x.Cms.CheckSignature(verifySignatureOnly: true));
        using var document = PdfDocument.Open(twice);
        Assert.True(document.TryGetForm(out var form));
        Assert.True(form.Fields[0].Dictionary.ContainsKey(NameToken.V));
        Assert.False(form.Fields[0].Dictionary.ContainsKey(NameToken.Ap));
        Assert.Equal(new[] { 0.0, 0, 0, 0 }, Rectangle(form.Fields[1]));
        Assert.Empty(Appearance(document, form.Fields[1]));
    }

    [Fact]
    public async Task AppearanceText_Empty_LeavesTheAreaBlankAndKeepsPdfA()
    {
        var pdfA = TestDocuments.WithXmpMetadata(TestDocuments.WithPages(1), TestDocuments.PdfAMetadata(2, "B"));

        // An empty field may already show something, for example "Sign here".
        var prepared = WithFields(pdfA, (page, add) => [add(SignatureWidget(page, ("AP", Dictionary(("N", page), ("D", page)))))]);
        var inEmptyField = await SignFieldAsync(prepared, "Buyer", new PdfSignature(TestCertificates.Signer) { AppearanceText = string.Empty });
        var inNewField = await EditAsync(pdfA, x => x.Sign(new PdfSignature(TestCertificates.Signer) { Area = Area, AppearanceText = string.Empty }));

        foreach (var signed in new[] { inEmptyField, inNewField })
        {
            Assert.Single(ReadSignatures(signed)).Cms.CheckSignature(verifySignatureOnly: true);
            using var document = PdfDocument.Open(signed);
            var field = SignatureField(document);
            Assert.Equal(["N"], ((DictionaryToken)field.Dictionary.Data["AP"]).Data.Keys);
            Assert.Empty(Appearance(document, field));
            Assert.False(AppearanceStream(document, field).StreamDictionary.ContainsKey(NameToken.Resources));
            Assert.Equal(new[] { 0.0, 0, 200, 60 }, Numbers(AppearanceStream(document, field).StreamDictionary.Data["BBox"]));
        }
    }

    [Theory]
    [InlineData("Ägypten", 24, 35.656)] // The largest size. The accents, 0.931 high, stay 2 points below the top.
    [InlineData("Ä\ng\nÄ\ng", 12.206, 46.636)] // As high as the area.
    public async Task AppearanceText_FitsIntoTheAreaWithAccentsAndDescenders(string text, double size, double baseline)
    {
        var signed = await EditAsync(TestDocuments.WithPages(1), x => x.Sign(new PdfSignature(TestCertificates.Signer) { Area = Area, AppearanceText = text }));

        using var document = PdfDocument.Open(signed);
        var operations = Appearance(document, SignatureField(document)).Split('\n').Select(x => x.Split(' ')).ToList();
        Assert.Equal(size, Number(operations.Single(x => x.Last() == "Tf")[1]), 3);
        var lines = operations.Where(x => x.Last() == "Tm").Select(x => Number(x[5])).ToList();
        Assert.Equal(text.Split('\n').Length, lines.Count);
        Assert.Equal(baseline, lines[0], 3);
        Assert.True(lines[lines.Count - 1] - (0.207 * size) >= 2 - 0.001);
    }

    [Fact]
    public async Task SignField_InAPdfADocument_NeedsPermissionToShowText()
    {
        var pdfA = TestDocuments.WithXmpMetadata(TestDocuments.WithPages(1), TestDocuments.PdfAMetadata(3, "B"));
        using var document = PdfDocument.Open(Edit(pdfA, x => x.AddSignatureField("Buyer", 1, Area)));
        var editor = new PdfEditor(document);

        var exception = Assert.Throws<InvalidOperationException>(() => editor.SignField("Buyer", new PdfSignature(TestCertificates.Signer)));
        Assert.Contains("PDF/A-3b", exception.Message);

        editor.AllowPdfAViolations = true;
        editor.SignField("Buyer", new PdfSignature(TestCertificates.Signer));
        Assert.Single(ReadSignatures(await editor.BuildAsync(Token))).Cms.CheckSignature(verifySignatureOnly: true);
    }

    [Fact]
    public async Task SignField_TreatsAMissingValueAsEmpty()
    {
        var input = WithFields(TestDocuments.WithPages(1), (page, add) =>
        [
            add(SignatureWidget(page, ("T", new StringToken("Null")), ("V", NullToken.Instance))),
            add(SignatureWidget(page, ("T", new StringToken("Missing")), ("V", new IndirectReferenceToken(new IndirectReference(9999, 0))))),
        ]);

        var once = await SignFieldAsync(input, "Null", new PdfSignature(TestCertificates.Signer));
        var twice = await SignFieldAsync(once, "Missing", new PdfSignature(TestCertificates.Signer));

        Assert.Equal(2, ReadSignatures(twice).Count);
    }

    [Fact]
    public async Task SignField_RejectsFieldsThatAreSigned()
    {
        // Whoever signed "form" signed its kid, which inherits the value.
        var input = WithFields(TestDocuments.WithPages(1), (page, add) =>
        [
            add(SignatureWidget(page)),
            add(Dictionary(("FT", Name("Sig")), ("T", new StringToken("form")), ("V", Dictionary(("Type", Name("Sig")))), ("Kids", new ArrayToken(
            [
                add(Widget(page, ("T", new StringToken("kid")))),
            ])))),
        ]);
        var signed = await SignFieldAsync(input, "Buyer", new PdfSignature(TestCertificates.Signer));

        using var document = PdfDocument.Open(signed);
        var editor = new PdfEditor(document);

        Assert.Contains("already signed", Assert.Throws<InvalidOperationException>(() => editor.SignField("Buyer", new PdfSignature(TestCertificates.Signer))).Message);
        Assert.Contains("already signed", Assert.Throws<InvalidOperationException>(() => editor.SignField("form.kid", new PdfSignature(TestCertificates.Signer))).Message);
    }

    [Fact]
    public async Task SignField_WithoutSuchASignatureField_NamesTheEmptyOnes()
    {
        var input = Edit(TestForms.Create(), x =>
        {
            x.AddSignatureField("Seller", 1, Area);
            x.AddSignatureField("Buyer", 1, Area);
            x.AddSignatureField("Witness", 1, Area);
        });
        using var document = PdfDocument.Open(await SignFieldAsync(input, "Seller", new PdfSignature(TestCertificates.Signer)));
        var editor = new PdfEditor(document);

        foreach (var name in new[] { "Unknown", "buyer", "name", "address" })
        {
            var exception = Assert.Throws<ArgumentException>(() => editor.SignField(name, new PdfSignature(TestCertificates.Signer)));
            Assert.Contains($"'{name}'", exception.Message);
            Assert.Contains("Empty signature fields: Buyer, Witness.", exception.Message);
        }

        using var withoutForm = PdfDocument.Open(TestDocuments.WithPages(1));
        var message = Assert.Throws<ArgumentException>(() => new PdfEditor(withoutForm).SignField("Buyer", new PdfSignature(TestCertificates.Signer))).Message;
        Assert.Contains("no empty signature fields", message);
    }

    [Fact]
    public void SignField_RejectsANameThatTwoFieldsHave()
    {
        using var document = PdfDocument.Open(WithFields(TestDocuments.WithPages(1), (page, add) => [add(SignatureWidget(page)), add(SignatureWidget(page))]));
        var editor = new PdfEditor(document);

        Assert.Throws<InvalidOperationException>(() => editor.SignField("Buyer", new PdfSignature(TestCertificates.Signer)));
    }

    [Fact]
    public void SignField_RejectsAFieldThatTheFormDoesNotList()
    {
        // Only the page has it, and validators do not look for signatures there.
        using var document = PdfDocument.Open(WithFields(TestDocuments.WithPages(1), (page, add) =>
        {
            add(SignatureWidget(page));
            return [];
        }));

        Assert.Throws<ArgumentException>(() => new PdfEditor(document).SignField("Buyer", new PdfSignature(TestCertificates.Signer)));
    }

    [Fact]
    public void SignField_RejectsASignatureWithItsOwnPlace()
    {
        using var document = PdfDocument.Open(Edit(TestDocuments.WithPages(1), x => x.AddSignatureField("Buyer", 1, Area)));
        var editor = new PdfEditor(document);

        Assert.Throws<ArgumentException>(() => editor.SignField("Buyer", new PdfSignature(TestCertificates.Signer) { FieldName = "Buyer" }));
        Assert.Throws<ArgumentException>(() => editor.SignField("Buyer", new PdfSignature(TestCertificates.Signer) { PageNumber = 1 }));
        Assert.Throws<ArgumentException>(() => editor.SignField("Buyer", new PdfSignature(TestCertificates.Signer) { Area = Area }));
        Assert.Throws<ArgumentNullException>(() => editor.SignField("Buyer", null!));
        Assert.Throws<ArgumentNullException>(() => editor.SignField(null!, new PdfSignature(TestCertificates.Signer)));
    }

    [Fact]
    public async Task Signing_WhenRefused_LeavesNoTraceAndCanBeTriedAgain()
    {
        var input = Edit(TestDocuments.WithPages(1), x => x.AddSignatureField("Buyer", 1, Area));
        using var document = PdfDocument.Open(input);
        var editor = new PdfEditor(document);

        Assert.Throws<ArgumentException>(() => editor.SignField("Seller", new PdfSignature(TestCertificates.Signer)));
        Assert.Throws<InvalidOperationException>(() => editor.Sign(new PdfSignature(TestCertificates.Signer) { FieldName = "Buyer" }));
        Assert.DoesNotContain("/ByteRange", Update(input, editor.Build()));

        editor.SignField("Buyer", new PdfSignature(TestCertificates.Signer));
        Assert.Single(ReadSignatures(await editor.BuildAsync(Token))).Cms.CheckSignature(verifySignatureOnly: true);
    }

    [Fact]
    public void Signing_InADamagedFile_IsRefusedBeforeAnythingIsAdded()
    {
        var original = TestDocuments.WithPages(1);
        var withoutPage = TestDocuments.WithUnlistedObject(original, x => x.Structure.Catalog.GetPageNode(1).Reference);
        var withoutField = TestDocuments.WithUnlistedObject(
            Edit(original, x => x.AddSignatureField("Buyer", 1, Area)),
            x => ((IndirectReferenceToken)((ArrayToken)x.GetPage(1, Token).Dictionary.Data["Annots"]).Data[0]).Data);

        foreach (var (input, action) in new (byte[], Action<PdfEditor>)[]
        {
            (withoutPage, x => x.AddSignatureField("Buyer", 1, Area)),
            (withoutPage, x => x.Sign(new PdfSignature(TestCertificates.Signer))),
            (withoutField, x => x.SignField("Buyer", new PdfSignature(TestCertificates.Signer))),
        })
        {
            using var document = PdfDocument.Open(input);
            var editor = new PdfEditor(document);

            Assert.Contains("damaged", Assert.Throws<NotSupportedException>(() => action(editor)).Message);
            Assert.DoesNotContain(" obj", Update(input, editor.Build()));
        }
    }

    [Fact]
    public async Task AnInvisibleSignature_DoesNotNeedAPageThatPdfPigCanRead()
    {
        var input = WithFields(TestDocuments.WithPages(1), (_, _) => []);
        using (var document = PdfDocument.Open(input))
        {
            // Content that is no stream.
            var builder = new PdfIncrementalUpdateBuilder(document);
            var page = document.Structure.Catalog.GetPageNode(1);
            builder.ReplaceObject(page.Reference, page.NodeDictionary.With(NameToken.Contents, builder.AddObject(DictionaryToken.Empty)));
            input = builder.Build();
        }

        using (var document = PdfDocument.Open(input))
        {
            Assert.ThrowsAny<Exception>(() => document.GetPage(1, Token));
        }

        var prepared = Edit(input, x => x.AddSignatureField("Buyer", 1, new PdfRectangle(0, 0, 0, 0)));
        var signed = await SignFieldAsync(prepared, "Buyer", new PdfSignature(TestCertificates.Signer));

        Assert.Single(ReadSignatures(signed)).Cms.CheckSignature(verifySignatureOnly: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SignField_AndSign_InOneEdit_AreRefused(bool signFirst)
    {
        using var document = PdfDocument.Open(Edit(TestDocuments.WithPages(1), x => x.AddSignatureField("Buyer", 1, Area)));
        var editor = new PdfEditor(document);
        var actions = new List<Action>
        {
            () => editor.SignField("Buyer", new PdfSignature(TestCertificates.Signer)),
            () => editor.Sign(new PdfSignature(TestCertificates.Signer)),
        };
        if (signFirst)
        {
            actions.Reverse();
        }

        actions[0]();

        Assert.Throws<InvalidOperationException>(actions[1]);
    }

    [Fact]
    public async Task FlattenForm_WithSignatureFields_OnlyWorksBeforeTheyAreAdded()
    {
        using var document = PdfDocument.Open(TestForms.Create());
        var editor = new PdfEditor(document);
        editor.FlattenForm();
        Assert.Throws<ArgumentException>(() => editor.SetFieldValue("name", "The form is gone"));

        editor.AddSignatureField("Buyer", 1, Area);
        Assert.Throws<InvalidOperationException>(() => editor.FlattenForm());

        editor.SignField("Buyer", new PdfSignature(TestCertificates.Signer));
        Assert.Throws<InvalidOperationException>(() => editor.FlattenForm());

        var signed = await editor.BuildAsync(Token);
        Assert.Single(ReadSignatures(signed)).Cms.CheckSignature(verifySignatureOnly: true);
        using var result = PdfDocument.Open(signed);
        Assert.Equal(["Buyer"], FieldNames(result));
    }

    [Theory]
    [InlineData("Include", true)]
    [InlineData("Exclude", true)]
    [InlineData("All", false)]
    public async Task SignField_LocksTheFieldsThatItsAuthorChose(string action, bool namesFields)
    {
        // The signature has to name the fields itself: a signature dictionary must not refer to other objects.
        var input = WithFields(TestDocuments.WithPages(1), (page, add) =>
        [
            add(SignatureWidget(page, ("Lock", add(Dictionary(
                ("Type", Name("SigFieldLock")),
                ("Action", Name(action)),
                ("Fields", add(new ArrayToken([new StringToken("price"), add(new HexToken("FEFF004B00E4007500660065".AsSpan()))])))))))),
        ]);

        var signed = await SignFieldAsync(input, "Buyer", new PdfSignature(TestCertificates.Signer));

        var signature = Assert.Single(ReadSignatures(signed));
        signature.Cms.CheckSignature(verifySignatureOnly: true);
        var reference = signature.Dictionary.Substring(signature.Dictionary.IndexOf("/Reference", StringComparison.Ordinal));
        Assert.Contains("/TransformMethod /FieldMDP", reference);
        Assert.Contains("/Action /" + action, reference);
        Assert.Contains("/V /1.2", reference);
        Assert.Equal(namesFields, reference.Contains("/Fields [ (price) <FEFF004B00E4007500660065>"));
        Assert.Equal(namesFields, reference.Contains("/Fields"));
        using var document = PdfDocument.Open(signed);
        Assert.Contains($"/Data {document.Structure.Trailer.Root.ObjectNumber} 0 R", reference);
    }

    [Fact]
    public async Task SignField_WithoutALock_LocksNothing()
    {
        var input = WithFields(TestDocuments.WithPages(1), (page, add) => [add(SignatureWidget(page, ("Lock", Dictionary(("Type", Name("SigFieldLock"))))))]);

        var signature = Assert.Single(ReadSignatures(await SignFieldAsync(input, "Buyer", new PdfSignature(TestCertificates.Signer))));

        Assert.DoesNotContain("/Reference", signature.Dictionary);
    }

    [Fact]
    public void SignField_RefusesRequirementsThatItCannotCheck()
    {
        // A required reason, a required issuer, and a certification.
        foreach (var requirement in new[]
        {
            Dictionary(("Ff", new NumericToken(8)), ("Reasons", new ArrayToken([new StringToken("Approved")]))),
            Dictionary(("Cert", Dictionary(("Ff", new NumericToken(2))))),
            Dictionary(("MDP", Dictionary(("P", new NumericToken(2))))),
        })
        {
            using var document = PdfDocument.Open(WithFields(TestDocuments.WithPages(1), (page, add) => [add(SignatureWidget(page, ("SV", add(requirement))))]));
            var editor = new PdfEditor(document);

            var exception = Assert.Throws<NotSupportedException>(() => editor.SignField("Buyer", new PdfSignature(TestCertificates.Signer) { Reason = "Approved" }));
            Assert.Contains("'Buyer'", exception.Message);
        }
    }

    [Fact]
    public async Task SignField_LeavesRecommendationsToTheSigner()
    {
        var input = WithFields(TestDocuments.WithPages(1), (page, add) =>
        [
            add(SignatureWidget(page, ("SV", Dictionary(
                ("Reasons", new ArrayToken([new StringToken("Approved")])),
                ("SubFilter", new ArrayToken([Name("adbe.pkcs7.detached")])),
                ("MDP", Dictionary(("P", new NumericToken(0)))),
                ("TimeStamp", Dictionary(("URL", new StringToken("http://127.0.0.1/")), ("Ff", new NumericToken(0)))))))),
        ]);

        var signature = Assert.Single(ReadSignatures(await SignFieldAsync(input, "Buyer", new PdfSignature(TestCertificates.Signer) { Reason = "Seen" })));

        Assert.Contains("/Reason (Seen)", signature.Dictionary);
    }

    [Fact]
    public void SignField_AsksForARequiredTimestamp()
    {
        using var document = PdfDocument.Open(WithFields(TestDocuments.WithPages(1), (page, add) =>
        [
            add(SignatureWidget(page, ("SV", Dictionary(("TimeStamp", Dictionary(("Ff", new NumericToken(1)))))))),
        ]));
        var editor = new PdfEditor(document);

        var exception = Assert.Throws<InvalidOperationException>(() => editor.SignField("Buyer", new PdfSignature(TestCertificates.Signer)));
        Assert.Contains(nameof(PdfSignature.TimestampServer), exception.Message);

#if !NETFRAMEWORK
        editor.SignField("Buyer", new PdfSignature(TestCertificates.Signer) { TimestampServer = new Uri("http://127.0.0.1/") });
#endif
    }

    private static byte[] Edit(byte[] input, Action<PdfEditor> edit)
    {
        using var document = PdfDocument.Open(input);
        var editor = new PdfEditor(document);
        edit(editor);
        return editor.Build();
    }

    private static async Task<byte[]> EditAsync(byte[] input, Action<PdfEditor> edit)
    {
        using var document = PdfDocument.Open(input);
        var editor = new PdfEditor(document);
        edit(editor);
        return await editor.BuildAsync(Token);
    }

    private static Task<byte[]> SignFieldAsync(byte[] input, string name, PdfSignature signature) => EditAsync(input, x => x.SignField(name, signature));

    /// <summary>What an edit appended to the document. Dictionaries are readable, streams may be compressed.</summary>
    private static string Update(byte[] input, byte[] output) =>
        Encoding.GetEncoding("ISO-8859-1").GetString(output, input.Length, output.Length - input.Length);

    private static string[] FieldNames(PdfDocument document)
    {
        Assert.True(document.TryGetForm(out var form));
        return form.Fields.Select(x => x.Information.PartialName ?? string.Empty).ToArray();
    }

    private static AcroFieldBase SignatureField(PdfDocument document)
    {
        Assert.True(document.TryGetForm(out var form));
        return Assert.Single(form.Fields, x => x is AcroSignatureField);
    }

    /// <summary>An annotation of the first page.</summary>
    private static DictionaryToken Annotation(PdfDocument document, int index)
    {
        var annotations = (ArrayToken)document.GetPage(1, Token).Dictionary.Data["Annots"];
        return (DictionaryToken)document.Structure.GetObject(((IndirectReferenceToken)annotations.Data[index]).Data).Data;
    }

    private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);

    /// <summary>A widget that is not a field itself.</summary>
    private static DictionaryToken Widget(IToken page, params (string Key, IToken Value)[] entries) =>
        Dictionary([("Type", Name("Annot")), ("Subtype", Name("Widget")), ("Rect", Numbers(50, 40, 250, 100)), ("F", new NumericToken(4)), ("P", page), .. entries]);

    /// <summary>An empty signature field "Buyer" and its widget in one object. Later entries replace earlier ones.</summary>
    private static DictionaryToken SignatureWidget(IToken page, params (string Key, IToken Value)[] entries) =>
        Widget(page, [("FT", Name("Sig")), ("T", new StringToken("Buyer")), .. entries]);
}
