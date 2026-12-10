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
    public void FolderContent_ServesTheFilesOfTheFolderAndNoOthers()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "plasticpdf-tests-" + Guid.NewGuid().ToString("N")));
        try
        {
            var site = root.CreateSubdirectory("site");
            site.CreateSubdirectory("css");
            File.WriteAllText(Path.Combine(site.FullName, "css", "my style.css"), "inside");
            File.WriteAllText(Path.Combine(root.FullName, "secret.txt"), "outside");
            using var content = new FolderContent(site.FullName);

            Assert.True(content.TryRead(LocalContent.UrlOf("css/my style.css"), out var data));
            Assert.Equal("inside", System.Text.Encoding.UTF8.GetString(data));
            Assert.False(content.TryRead(new Uri(LocalContent.Origin, "..%2fsecret.txt"), out _));
            Assert.False(content.TryRead(new Uri(LocalContent.Origin, "css/..%2f..%2fsecret.txt"), out _));
            Assert.False(content.TryRead(new Uri("https://example.com/css/my%20style.css"), out _));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void ZipContent_ServesEntriesWithoutExtractingThem()
    {
        using var buffer = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("./site/index.html").Open()))
            {
                writer.Write("<p>zipped</p>");
            }

            zip.CreateEntry("../evil.html");
        }

        buffer.Position = 0;
        using var content = new ZipContent(buffer);

        Assert.True(content.Contains("site/index.html"));
        Assert.True(content.TryRead(LocalContent.UrlOf("site/index.html"), out var data));
        Assert.Equal("<p>zipped</p>", System.Text.Encoding.UTF8.GetString(data));
        Assert.False(content.TryRead(LocalContent.UrlOf("evil.html"), out _));
    }

    [Theory]
    [InlineData("style.css", "text/css")]
    [InlineData("font.WOFF2", "font/woff2")]
    [InlineData("data.bin", "application/octet-stream")]
    public void ContentTypeOf_KnowsTheTypesBrowsersCheck(string path, string expected) =>
        Assert.Equal(expected, LocalContent.ContentTypeOf(path));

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
