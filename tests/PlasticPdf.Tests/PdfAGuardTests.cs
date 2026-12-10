using PlasticPdf.Internal;
using PlasticPdf.Stamping;
using UglyToad.PdfPig;

namespace PlasticPdf.Tests;

public sealed class PdfAGuardTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void ApplyStamp_OnAPdfADocument_IsRefused()
    {
        using var document = PdfDocument.Open(TestDocuments.WithXmpMetadata(TestDocuments.WithPages(1), TestDocuments.PdfAMetadata(3, "B")));
        var editor = new PdfEditor(document);

        var exception = Assert.Throws<InvalidOperationException>(() => editor.ApplyStamp(new TextStamp("Paid")));

        Assert.Contains("PDF/A-3b", exception.Message);
        Assert.Contains(nameof(PdfEditor.AllowPdfAViolations), exception.Message);
        Assert.Throws<InvalidOperationException>(() => editor.AddWatermark("DRAFT"));
        Assert.Throws<InvalidOperationException>(() => editor.AddTextFooter("Page {page}"));
    }

    [Fact]
    public void ApplyStamp_OnAPdfADocument_IsDoneWhenAllowed()
    {
        using var document = PdfDocument.Open(TestDocuments.WithXmpMetadata(TestDocuments.WithPages(1), TestDocuments.PdfAMetadata(2, "B")));
        var editor = new PdfEditor(document) { AllowPdfAViolations = true };

        editor.ApplyStamp(new TextStamp("Paid"));

        using var result = PdfDocument.Open(editor.Build());
        Assert.Contains("Paid", result.GetPage(1, Token).Text);
    }

    [Fact]
    public void SetPageRotation_OnAPdfADocument_IsAllowed()
    {
        using var document = PdfDocument.Open(TestDocuments.WithXmpMetadata(TestDocuments.WithPages(1), TestDocuments.PdfAMetadata(1, "B")));
        var editor = new PdfEditor(document);

        editor.SetPageRotation(1, 90);

        using var result = PdfDocument.Open(editor.Build());
        Assert.Equal(90, result.GetPage(1, Token).Rotation.Value);
    }

    [Fact]
    public void ApplyStamp_OnADocumentWithOtherMetadata_IsDone()
    {
        const string xmp = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:format>application/pdf</dc:format></rdf:Description></rdf:RDF></x:xmpmeta>";
        using var document = PdfDocument.Open(TestDocuments.WithXmpMetadata(TestDocuments.WithPages(1), xmp));
        var editor = new PdfEditor(document);

        editor.ApplyStamp(new TextStamp("Paid"));
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(false, "<!DOCTYPE x:xmpmeta [<!ENTITY e SYSTEM \"file:///etc/passwd\">]>")]
    public void Read_FindsTheIdentificationAsAttributesOrElements(bool asElements, string? doctype)
    {
        using var document = PdfDocument.Open(TestDocuments.WithXmpMetadata(TestDocuments.WithPages(1), TestDocuments.PdfAMetadata(2, "U", asElements, doctype)));

        Assert.Equal(new PdfAIdentification(2, "U"), PdfAIdentification.Read(document));
    }

    [Fact]
    public void Read_WithoutMetadata_FindsNothing()
    {
        using var document = PdfDocument.Open(TestDocuments.WithPages(1));

        Assert.Null(PdfAIdentification.Read(document));
    }
}
