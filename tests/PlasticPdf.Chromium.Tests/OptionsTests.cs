using PlasticPdf.Chromium.Internal;

namespace PlasticPdf.Chromium.Tests;

public class OptionsTests
{
    [Fact]
    public void PaperSize_ConvertsUnits()
    {
        Assert.Equal(612, PaperSize.Letter.WidthPoints, 3);
        Assert.Equal(792, PaperSize.Letter.HeightPoints, 3);
        Assert.Equal(PaperSize.A4, PaperSize.FromCentimeters(21, 29.7));
        Assert.Equal(PaperSize.Letter, PaperSize.FromInches(8.5, 11));
        Assert.Equal(PaperSize.Letter, PaperSize.FromPoints(612, 792));
        Assert.Equal(PaperSize.Letter, PaperSize.FromPixels(816, 1056));
    }

    [Fact]
    public void Clone_CopiesCollections()
    {
        var options = new ChromiumRenderOptions();
        options.HttpHeaders["A"] = "1";

        var copy = options.Clone();
        copy.HttpHeaders["B"] = "2";
        copy.MarginTop = 99;

        Assert.False(options.HttpHeaders.ContainsKey("B"));
        Assert.Equal(10, options.MarginTop);
    }

    [Fact]
    public void Scale_MustBeInRange() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChromiumRenderOptions { Scale = 3 });

    [Theory]
    [InlineData("<html><head><title>t</title></head><body></body></html>", "<html><head><base href=\"https://example.com/a/\"><title>")]
    [InlineData("<HTML lang='de'><body></body></HTML>", "<HTML lang='de'><head><base href=\"https://example.com/a/\"></head><body>")]
    [InlineData("<!DOCTYPE html><p>x</p>", "<!DOCTYPE html><base href=\"https://example.com/a/\"><p>")]
    [InlineData("<p>x</p>", "<base href=\"https://example.com/a/\"><p>")]
    public void InjectBase_InsertsTheBaseElementAtTheRightPlace(string html, string expectedStart) =>
        Assert.StartsWith(expectedStart, HtmlSources.InjectBase(html, new Uri("https://example.com/a/")));

    [Fact]
    public void ExtractZip_RejectsEntriesOutsideTheFolder()
    {
        using var buffer = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.CreateEntry("../evil.html");
        }

        buffer.Position = 0;
        Assert.Throws<InvalidDataException>(() => HtmlSources.ExtractZip(buffer));
    }

    [Fact]
    public void HeaderTemplate_ReplacesPlaceholders()
    {
        var template = HeaderFooterTemplates.ToTemplate(new HtmlHeaderFooter("{page}/{total-pages} {title} {date} {url}"), 10, 20);

        Assert.Contains("<span class=\"pageNumber\"></span>/<span class=\"totalPages\"></span>", template);
        Assert.Contains("<span class=\"title\"></span>", template);
        Assert.Contains("padding:0 20mm 0 10mm", template);
        Assert.Equal(HeaderFooterTemplates.Empty, HeaderFooterTemplates.ToTemplate(null, 10, 10));
    }
}
