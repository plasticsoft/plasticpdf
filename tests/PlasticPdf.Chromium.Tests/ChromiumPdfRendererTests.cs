using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;

namespace PlasticPdf.Chromium.Tests;

public sealed class ChromiumPdfRendererTests(BrowserFixture fixture) : IDisposable
{
    private const double PointsPerMillimeter = 72 / 25.4;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "plasticpdf-tests-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Fact]
    public async Task RenderHtml_WritesTheText()
    {
        var pdf = await fixture.Require().RenderHtmlAsync("<h1>Hello PlasticPdf</h1>", cancellationToken: Token);

        Assert.Contains("Hello PlasticPdf", Text(pdf));
    }

    [Fact]
    public async Task RenderHtml_UsesPaperSizeAndOrientation()
    {
        var a4 = await fixture.Require().RenderHtmlAsync("<p>x</p>", options: new ChromiumRenderOptions(), cancellationToken: Token);
        var letterLandscape = await fixture.Require().RenderHtmlAsync(
            "<p>x</p>",
            options: new ChromiumRenderOptions { PaperSize = PaperSize.Letter, Orientation = PaperOrientation.Landscape },
            cancellationToken: Token);

        // Chromium rounds the paper size to whole device pixels, so allow one point.
        using (var document = PdfDocument.Open(a4))
        {
            var page = document.GetPage(1, Token);
            Assert.InRange(page.Width, 595.3 - 1, 595.3 + 1);
            Assert.InRange(page.Height, 841.9 - 1, 841.9 + 1);
        }

        using (var document = PdfDocument.Open(letterLandscape))
        {
            var page = document.GetPage(1, Token);
            Assert.InRange(page.Width, 792 - 1, 792 + 1);
            Assert.InRange(page.Height, 612 - 1, 612 + 1);
        }
    }

    [Fact]
    public async Task RenderHtml_UsesMargins()
    {
        var options = new ChromiumRenderOptions();
        options.SetMargins(30);

        var pdf = await fixture.Require().RenderHtmlAsync("<body style='margin:0'><p style='margin:0'>Margin</p></body>", options: options, cancellationToken: Token);

        using var document = PdfDocument.Open(pdf);
        var page = document.GetPage(1, Token);
        var first = page.Letters.First(x => x.Value == "M");
        Assert.InRange(first.BoundingBox.Left, (30 * PointsPerMillimeter) - 2, (30 * PointsPerMillimeter) + 2);
        Assert.InRange(first.BoundingBox.Top, page.Height - (30 * PointsPerMillimeter) - 20, page.Height - (30 * PointsPerMillimeter));
    }

    [Theory]
    [InlineData(CssMediaType.Print, "PrintOnly")]
    [InlineData(CssMediaType.Screen, "ScreenOnly")]
    public async Task RenderHtml_AppliesTheCssMediaType(CssMediaType mediaType, string expected)
    {
        const string html = "<style>@media print{.screen{display:none}} @media screen{.print{display:none}}</style>" +
            "<p class='print'>PrintOnly</p><p class='screen'>ScreenOnly</p>";

        var text = Text(await fixture.Require().RenderHtmlAsync(html, options: new ChromiumRenderOptions { CssMediaType = mediaType }, cancellationToken: Token));

        Assert.Contains(expected, text);
        Assert.DoesNotContain(expected == "PrintOnly" ? "ScreenOnly" : "PrintOnly", text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RenderHtml_RunsJavaScriptOnlyWhenEnabled(bool enabled)
    {
        const string html = "<p id='p'>Static</p><script>document.getElementById('p').textContent = 'Scripted';</script>";

        var text = Text(await fixture.Require().RenderHtmlAsync(html, options: new ChromiumRenderOptions { EnableJavaScript = enabled }, cancellationToken: Token));

        Assert.Contains(enabled ? "Scripted" : "Static", text);
    }

    [Fact]
    public async Task RenderHtml_WaitsForSelector()
    {
        const string html = "<script>setTimeout(() => { const p = document.createElement('p'); p.id = 'late'; p.textContent = 'Arrived'; document.body.appendChild(p); }, 300);</script>";

        var text = Text(await fixture.Require().RenderHtmlAsync(html, options: new ChromiumRenderOptions { WaitForSelector = "#late" }, cancellationToken: Token));

        Assert.Contains("Arrived", text);
    }

    [Fact]
    public async Task RenderHtml_WaitsForJavaScriptCondition()
    {
        const string html = "<p id='p'>Pending</p><script>setTimeout(() => { document.getElementById('p').textContent = 'Done'; window.ready = true; }, 300);</script>";

        var text = Text(await fixture.Require().RenderHtmlAsync(html, options: new ChromiumRenderOptions { WaitForJavaScript = "window.ready === true" }, cancellationToken: Token));

        Assert.Contains("Done", text);
    }

    [Fact]
    public async Task RenderHtml_RunsJavaScriptAndCssBeforePrinting()
    {
        var options = new ChromiumRenderOptions
        {
            JavaScript = "document.getElementById('p').textContent = 'Injected';",
            CustomCss = ".hidden{display:none}",
        };

        var text = Text(await fixture.Require().RenderHtmlAsync("<p id='p'>Original</p><p class='hidden'>Invisible</p>", options: options, cancellationToken: Token));

        Assert.Contains("Injected", text);
        Assert.DoesNotContain("Invisible", text);
    }

    [Fact]
    public async Task RenderHtml_HtmlFooterShowsPageNumbers()
    {
        var options = new ChromiumRenderOptions { HtmlFooter = new HtmlHeaderFooter("<div style='text-align:center'>Page {page} of {total-pages}</div>") };

        var pdf = await fixture.Require().RenderHtmlAsync("<p>One</p><p style='break-before:page'>Two</p>", options: options, cancellationToken: Token);

        using var document = PdfDocument.Open(pdf);
        Assert.Equal(2, document.NumberOfPages);
        Assert.Contains("Page 1 of 2", document.GetPage(1, Token).Text);
        Assert.Contains("Page 2 of 2", document.GetPage(2, Token).Text);
    }

    [Fact]
    public async Task RenderHtml_TextHeaderAndFooterUseFirstPageNumber()
    {
        var options = new ChromiumRenderOptions
        {
            TextHeader = new TextHeaderFooter { LeftText = "Left", RightText = "Right" },
            TextFooter = new TextHeaderFooter { CenterText = "Page {page} of {total-pages}" },
            FirstPageNumber = 3,
        };

        var pdf = await fixture.Require().RenderHtmlAsync("<p>One</p><p style='break-before:page'>Two</p>", options: options, cancellationToken: Token);

        using var document = PdfDocument.Open(pdf);
        var first = document.GetPage(1, Token);
        Assert.Contains("Page 3 of 2", first.Text);
        Assert.Contains("Page 4 of 2", document.GetPage(2, Token).Text);

        var left = first.GetWords().Single(x => x.Text == "Left");
        var right = first.GetWords().Single(x => x.Text == "Right");
        Assert.InRange(left.BoundingBox.Left, (10 * PointsPerMillimeter) - 1, (10 * PointsPerMillimeter) + 1);
        Assert.InRange(right.BoundingBox.Right, first.Width - (10 * PointsPerMillimeter) - 1, first.Width - (10 * PointsPerMillimeter) + 1);
        Assert.True(left.BoundingBox.Bottom > first.Height - (10 * PointsPerMillimeter));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RenderHtml_Grayscale_KeepsTextAndVectors(bool enableJavaScript)
    {
        const string html = "<h2 style='color:#2563eb'>Colored</h2><div style='background:#c0392b;color:#fff;padding:8px'>Box</div>" +
            "<p style='color:hsl(120 80% 40%)'>Green</p><style>.m::before{content:'Before';color:orange}</style><p class='m'></p>";

        var pdf = await fixture.Require().RenderHtmlAsync(html, options: new ChromiumRenderOptions { Grayscale = true, EnableJavaScript = enableJavaScript }, cancellationToken: Token);

        using var document = PdfDocument.Open(pdf);
        var page = document.GetPage(1, Token);
        Assert.Equal(0, page.NumberOfImages);
        Assert.Contains("Colored", page.Text);
        Assert.Contains("Before", page.Text);
        Assert.All(page.Letters, x => AssertGray(x.FillColor));
        Assert.All(page.Paths.Where(x => x.IsFilled), x => AssertGray(x.FillColor));

        // Each color becomes its luminance: #2563eb → 96, #c0392b → 85, white stays white.
        var words = page.GetWords().ToList();
        Assert.Equal(96 / 255.0, Red(words.Single(x => x.Text == "Colored").Letters[0].FillColor), 2);
        Assert.Equal(1, Red(words.Single(x => x.Text == "Box").Letters[0].FillColor), 2);
        Assert.Contains(page.Paths.Where(x => x.IsFilled), x => Math.Abs(Red(x.FillColor) - (85 / 255.0)) < 0.01);

        static double Red(UglyToad.PdfPig.Graphics.Colors.IColor? color) => color?.ToRGBValues().r ?? -1;

        static void AssertGray(UglyToad.PdfPig.Graphics.Colors.IColor? color)
        {
            if (color is null)
            {
                return;
            }

            var (r, g, b) = color.ToRGBValues();
            Assert.Equal(r, g, 2);
            Assert.Equal(g, b, 2);
        }
    }

    [Fact]
    public async Task RenderHtml_SetsTheTitle()
    {
        var pdf = await fixture.Require().RenderHtmlAsync("<title>From HTML</title><p>x</p>", options: new ChromiumRenderOptions { Title = "From Options" }, cancellationToken: Token);

        using var document = PdfDocument.Open(pdf);
        Assert.Equal("From Options", document.Information.Title);
    }

    [Fact]
    public async Task RenderHtml_GeneratesBookmarksFromHeadings()
    {
        var pdf = await fixture.Require().RenderHtmlAsync(
            "<h1>Chapter One</h1><p>a</p><h1 style='break-before:page'>Chapter Two</h1>",
            options: new ChromiumRenderOptions { GenerateBookmarks = true },
            cancellationToken: Token);

        using var document = PdfDocument.Open(pdf);
        Assert.True(document.TryGetBookmarks(out var bookmarks));
        Assert.Equal(["Chapter One", "Chapter Two"], bookmarks.Roots.Select(x => x.Title));
    }

    [Fact]
    public async Task RenderHtml_GeneratesTaggedPdf()
    {
        var pdf = await fixture.Require().RenderHtmlAsync("<h1>Accessible</h1>", options: new ChromiumRenderOptions { GenerateTaggedPdf = true }, cancellationToken: Token);

        using var document = PdfDocument.Open(pdf);
        Assert.True(document.Structure.Catalog.CatalogDictionary.ContainsKey(NameToken.StructTreeRoot));
    }

    [Fact]
    public async Task RenderHtml_ResolvesRelativeUrlsAgainstALocalFolder()
    {
        File.WriteAllText(Path.Combine(folder, "style.css"), ".x::after{content:'FromStyleSheet'}");

        var text = Text(await fixture.Require().RenderHtmlAsync("<link rel='stylesheet' href='style.css'><p class='x'></p>", folder, cancellationToken: Token));

        Assert.Contains("FromStyleSheet", text);
    }

    [Fact]
    public async Task RenderHtml_WithALocalFolder_IsServedByPlasticPdf()
    {
        var text = Text(await fixture.Require().RenderHtmlAsync(
            "<p id='origin'></p><p>Grüße aus Köln</p><script>document.getElementById('origin').textContent = 'Origin ' + location.origin;</script>",
            folder,
            cancellationToken: Token));

        Assert.Contains("Origin https://plasticpdf.invalid", text);
        Assert.Contains("Grüße aus Köln", text);
    }

    [Fact]
    public async Task RenderHtmlFile_DoesNotServeFilesOutsideItsFolder()
    {
        var site = Directory.CreateDirectory(Path.Combine(folder, "site")).FullName;
        File.WriteAllText(Path.Combine(folder, "secret.css"), ".x::after{content:'Secret'}");
        File.WriteAllText(Path.Combine(site, "own.css"), ".y::after{content:'Own'}");
        var page = Path.Combine(site, "page.html");
        File.WriteAllText(page, "<link rel='stylesheet' href='../secret.css'><link rel='stylesheet' href='..%2fsecret.css'><link rel='stylesheet' href='own.css'><p class='x'></p><p class='y'></p>");

        var text = Text(await fixture.Require().RenderHtmlFileAsync(page, cancellationToken: Token));

        Assert.Contains("Own", text);
        Assert.DoesNotContain("Secret", text);
    }

    [Fact]
    public async Task RenderHtmlFile_WithALocalRoot_LoadsFilesOfTheRootAndNoOthers()
    {
        var site = Directory.CreateDirectory(Path.Combine(folder, "site")).FullName;
        var docs = Directory.CreateDirectory(Path.Combine(site, "docs")).FullName;
        Directory.CreateDirectory(Path.Combine(site, "css"));
        File.WriteAllText(Path.Combine(folder, "secret.css"), ".x::after{content:'Secret'}");
        File.WriteAllText(Path.Combine(site, "css", "style.css"), ".y::after{content:'SharedStyle'}");
        var page = Path.Combine(docs, "page.html");
        File.WriteAllText(page, "<link rel='stylesheet' href='../../secret.css'><link rel='stylesheet' href='../css/style.css'><p class='x'></p><p class='y'></p>");

        var withoutRoot = Text(await fixture.Require().RenderHtmlFileAsync(page, cancellationToken: Token));
        var withRoot = Text(await fixture.Require().RenderHtmlFileAsync(page, new ChromiumRenderOptions { LocalRoot = site }, Token));

        Assert.DoesNotContain("SharedStyle", withoutRoot);
        Assert.Contains("SharedStyle", withRoot);
        Assert.DoesNotContain("Secret", withRoot);
    }

    [Fact]
    public async Task RenderHtml_WithALocalRoot_ResolvesAgainstTheBaseFolder()
    {
        var docs = Directory.CreateDirectory(Path.Combine(folder, "docs", "guide")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "images"));
        File.WriteAllText(Path.Combine(folder, "images", "style.css"), ".x::after{content:'Ümlaut'}");
        File.WriteAllText(Path.Combine(docs, "local.css"), ".y::after{content:'Own'}");
        var html = "<link rel='stylesheet' href='../../images/style.css'><link rel='stylesheet' href='local.css'><p class='x'></p><p class='y'></p>";

        var text = Text(await fixture.Require().RenderHtmlAsync(html, docs, new ChromiumRenderOptions { LocalRoot = folder }, Token));

        Assert.Contains("Ümlaut", text);
        Assert.Contains("Own", text);
    }

    [Fact]
    public async Task RenderHtmlFile_WithALocalRootThatDoesNotContainIt_Throws()
    {
        var other = Directory.CreateDirectory(Path.Combine(folder, "other")).FullName;
        var site = Directory.CreateDirectory(Path.Combine(folder, "site")).FullName;
        var page = Path.Combine(site, "page.html");
        File.WriteAllText(page, "<p>x</p>");

        // A sibling whose name starts with the root's name is not inside it.
        var similar = Directory.CreateDirectory(Path.Combine(folder, "sit")).FullName;

        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Require().RenderHtmlFileAsync(page, new ChromiumRenderOptions { LocalRoot = other }, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Require().RenderHtmlFileAsync(page, new ChromiumRenderOptions { LocalRoot = similar }, Token));
    }

    [Fact]
    public async Task RenderHtml_WithNoNetwork_StillLoadsTheLocalFolder()
    {
        using var server = new TestServer(_ => (200, ".z::after{content:'Remote'}", null));
        File.WriteAllText(Path.Combine(folder, "local.css"), ".x::after{content:'Local'}");
        var html = $"<link rel='stylesheet' href='local.css'><link rel='stylesheet' href='{server.BaseUrl}remote.css'><p class='x'></p><p class='z'></p>";

        var text = Text(await fixture.Require().RenderHtmlAsync(html, folder, new ChromiumRenderOptions { RequestFilter = RequestFilters.NoNetwork }, Token));

        Assert.Contains("Local", text);
        Assert.DoesNotContain("Remote", text);
        Assert.Equal(0, server.RequestCount);
    }

    [Fact]
    public async Task RenderHtmlFile_ResolvesRelativeUrlsAgainstItsFolder()
    {
        File.WriteAllText(Path.Combine(folder, "style.css"), ".x::after{content:'FileStyle'}");
        var page = Path.Combine(folder, "page.html");
        File.WriteAllText(page, "<link rel='stylesheet' href='style.css'><p class='x'></p>");

        var text = Text(await fixture.Require().RenderHtmlFileAsync(page, cancellationToken: Token));

        Assert.Contains("FileStyle", text);
    }

    [Fact]
    public async Task RenderMarkdown_RendersHeadingsAndTables()
    {
        const string markdown = "# Report\n\n| Name | Value |\n|---|---|\n| Alpha | 42 |\n";

        var pdf = await fixture.Require().RenderMarkdownAsync(markdown, cancellationToken: Token);

        using var document = PdfDocument.Open(pdf);
        var text = document.GetPage(1, Token).Text;
        Assert.Contains("Report", text);
        Assert.Contains("Alpha", text);
        Assert.Equal("Report", document.Information.Title);
    }

    [Fact]
    public async Task RenderXml_TransformsWithXslt()
    {
        const string xml = "<invoice><number>INV-7</number></invoice>";
        const string xslt = """
            <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:output method="html"/>
              <xsl:template match="/"><html><body><p>Invoice <xsl:value-of select="invoice/number"/></p></body></html></xsl:template>
            </xsl:stylesheet>
            """;

        var text = Text(await fixture.Require().RenderXmlAsync(xml, xslt, cancellationToken: Token));

        Assert.Contains("Invoice INV-7", text);
    }

    [Fact]
    public async Task RenderZip_RendersTheMainFileWithItsResources()
    {
        var zipPath = Path.Combine(folder, "site.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            Write(zip, "site/index.html", "<link rel='stylesheet' href='css/site.css'><p class='x'></p>");
            Write(zip, "site/css/site.css", ".x::after{content:'Zipped'}");
        }

        var text = Text(await fixture.Require().RenderZipAsync(zipPath, "site/index.html", cancellationToken: Token));

        Assert.Contains("Zipped", text);

        static void Write(ZipArchive zip, string name, string content)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open(), Encoding.UTF8);
            writer.Write(content);
        }
    }

    [Fact]
    public async Task RenderUrl_SendsHeadersAndCookies()
    {
        using var server = new TestServer(request =>
            (200, $"<p>Header {request.Headers["X-Test"]}</p><p>Cookie {request.Cookies["session"]?.Value}</p>", null));
        var options = new ChromiumRenderOptions();
        options.HttpHeaders["X-Test"] = "HeaderValue";
        options.Cookies["session"] = "CookieValue";

        var text = Text(await fixture.Require().RenderUrlAsync(server.BaseUrl, options, Token));

        Assert.Contains("Header HeaderValue", text);
        Assert.Contains("Cookie CookieValue", text);
    }

    [Fact]
    public async Task RenderUrl_DoesNotShareCookiesBetweenRenders()
    {
        using var server = new TestServer(request => (200, $"<p>Cookie [{request.Cookies["session"]?.Value}]</p>", null));
        var withCookie = new ChromiumRenderOptions();
        withCookie.Cookies["session"] = "CookieValue";

        var first = Text(await fixture.Require().RenderUrlAsync(server.BaseUrl, withCookie, Token));
        var second = Text(await fixture.Require().RenderUrlAsync(server.BaseUrl, new ChromiumRenderOptions(), Token));

        Assert.Contains("Cookie [CookieValue]", first);
        Assert.Contains("Cookie []", second);
    }

    [Fact]
    public async Task RenderHtml_WritesIntoAStreamAndLeavesItOpen()
    {
        using var output = new MemoryStream();

        await fixture.Require().RenderHtmlAsync("<p>Into a stream</p>", output, cancellationToken: Token);

        Assert.True(output.CanWrite);
        Assert.Contains("Into a stream", Text(output.ToArray()));
    }

    [Fact]
    public async Task RenderUrl_WritesIntoAStream()
    {
        using var server = new TestServer(_ => (200, "<p>Page into a stream</p>", null));
        using var output = new MemoryStream();

        await fixture.Require().RenderUrlAsync(server.BaseUrl, output, cancellationToken: Token);

        Assert.Contains("Page into a stream", Text(output.ToArray()));
    }

    [Fact]
    public void RenderHtml_RejectsAStreamThatIsNotWritableBeforeRendering()
    {
        using var readOnly = new MemoryStream(new byte[1], writable: false);

        Assert.Throws<ArgumentException>(() => { _ = fixture.Renderer.RenderHtmlAsync("<p>x</p>", readOnly, cancellationToken: Token); });
        Assert.Throws<ArgumentNullException>(() => { _ = fixture.Renderer.RenderHtmlAsync("<p>x</p>", (Stream)null!, cancellationToken: Token); });
    }

    [Fact]
    public async Task RenderUrl_AuthenticatesWithCredentials()
    {
        var expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("user:secret"));
        using var server = new TestServer(request => request.Headers["Authorization"] == expected
            ? (200, "<p>Authenticated</p>", null)
            : (401, "<p>Denied</p>", "Basic realm=\"test\""));

        var text = Text(await fixture.Require().RenderUrlAsync(
            server.BaseUrl,
            new ChromiumRenderOptions { HttpCredentials = new NetworkCredential("user", "secret") },
            Token));

        Assert.Contains("Authenticated", text);
    }

    [Fact]
    public async Task RenderUrl_ThrowsForHttpErrors()
    {
        using var server = new TestServer(_ => (404, "<p>Missing</p>", null));

        await Assert.ThrowsAsync<HttpRequestException>(() => fixture.Require().RenderUrlAsync(server.BaseUrl, cancellationToken: Token));
    }

    [Fact]
    public async Task Render_RunsConcurrently()
    {
        var renderer = fixture.Require();

        var results = await Task.WhenAll(Enumerable.Range(1, 4).Select(i => renderer.RenderHtmlAsync($"<p>Document {i}</p>", cancellationToken: Token)));

        for (var i = 0; i < results.Length; i++)
        {
            Assert.Contains($"Document {i + 1}", Text(results[i]));
        }
    }

    [Fact]
    public async Task Render_CanBeCancelled()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var render = fixture.Require().RenderHtmlAsync("<p>x</p>", options: new ChromiumRenderOptions { WaitForSelector = "#never" }, cancellationToken: cancellation.Token);

        cancellation.CancelAfter(TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => render);
    }

    [Fact]
    public void RenderHtml_BlockingVersionWorks()
    {
        var pdf = fixture.Require().RenderHtml("<p>Blocking</p>");

        Assert.Contains("Blocking", Text(pdf));
    }

    private static string Text(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return string.Join("\n", document.GetPages().Select(x => x.Text));
    }
}
