using System.Globalization;
using System.Text;
using PlasticPdf.Chromium.Internal;
using PlasticPdf.Stamping;
using PuppeteerSharp;
using PuppeteerSharp.Media;
using UglyToad.PdfPig;

namespace PlasticPdf.Chromium;

/// <summary>
/// Converts HTML, web pages, Markdown and XML to PDF with a Chromium-based browser (Chrome, Chromium, Edge or the
/// downloadable <c>chrome-headless-shell</c>).
/// </summary>
/// <remarks>
/// The browser is started (or connected to, see <see cref="ChromiumBrowserOptions.Endpoint"/>) on the first render
/// and shared by all renders of this instance; renders may run concurrently. Every render gets its own browser
/// context, so renders do not share cookies, storage or cache. Dispose the renderer to close the browser. The result
/// is the bytes of the PDF, or the PDF written to a stream: open it with PdfPig to read it, or with PlasticPdf's
/// <see cref="PdfEditor"/> to change it.
/// </remarks>
/// <example>
/// <code>
/// await using var renderer = new ChromiumPdfRenderer();
/// renderer.RenderOptions.PaperSize = PaperSize.Letter;
/// renderer.RenderOptions.TextFooter = new TextHeaderFooter { CenterText = "Page {page} of {total-pages}" };
/// var pdf = await renderer.RenderHtmlAsync("&lt;h1&gt;Hello&lt;/h1&gt;");
/// File.WriteAllBytes("hello.pdf", pdf);
/// </code>
/// </example>
public sealed class ChromiumPdfRenderer : IDisposable, IAsyncDisposable
{
    private const double PointsPerMillimeter = 72 / 25.4;

    private readonly BrowserHost host;
    private ChromiumRenderOptions renderOptions = new();

    /// <summary>Creates a renderer.</summary>
    /// <param name="browserOptions">Which browser to use and how to start it; the defaults find or download one.</param>
    public ChromiumPdfRenderer(ChromiumBrowserOptions? browserOptions = null) =>
        host = new BrowserHost(browserOptions ?? new ChromiumBrowserOptions());

    /// <summary>The options used by renders that are not given their own options.</summary>
    public ChromiumRenderOptions RenderOptions
    {
        get => renderOptions;
        set => renderOptions = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Renders an HTML string.</summary>
    /// <param name="html">The HTML.</param>
    /// <param name="baseUrl">
    /// URL or local folder that relative links, images and style sheets are resolved against. Without one the page
    /// cannot load local files. From a local folder, PlasticPdf serves the page the files in it and its subfolders,
    /// and no others, or those of <see cref="ChromiumRenderOptions.LocalRoot"/>.
    /// </param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels the render.</param>
    /// <returns>The PDF.</returns>
    public Task<byte[]> RenderHtmlAsync(string html, string? baseUrl = null, ChromiumRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (html is null)
        {
            throw new ArgumentNullException(nameof(html));
        }

        if (baseUrl is not null && HtmlSources.ToBaseUri(baseUrl) is { IsFile: true } folder)
        {
            // Served as a file of the folder, with a byte order mark, so that the browser reads it as UTF-8.
            var (content, prefix) = ServeFolder(folder.LocalPath, options);
            content.AddDocument(prefix + StringDocumentName, [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(html)]);
            return RenderLocalAsync(content, prefix + StringDocumentName, options, cancellationToken);
        }

        return RenderAsync((page, o, router) => LoadHtmlAsync(page, html, baseUrl), null, options, cancellationToken);
    }

    /// <summary>
    /// Renders an HTML file; relative links resolve against its folder. PlasticPdf serves the page the files in that
    /// folder and its subfolders, and no others, or those of <see cref="ChromiumRenderOptions.LocalRoot"/>.
    /// </summary>
    /// <param name="path">Path of the HTML file.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels the render.</param>
    /// <returns>The PDF.</returns>
    public Task<byte[]> RenderHtmlFileAsync(string path, ChromiumRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        var uri = new Uri(Path.GetFullPath(path ?? throw new ArgumentNullException(nameof(path))));
        if (!File.Exists(uri.LocalPath))
        {
            throw new FileNotFoundException("The HTML file does not exist.", uri.LocalPath);
        }

        return RenderUrlAsync(uri, options, cancellationToken);
    }

    /// <summary>Renders a web page.</summary>
    /// <param name="url">An http, https or file URL.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels the render.</param>
    /// <returns>The PDF.</returns>
    public Task<byte[]> RenderUrlAsync(Uri url, ChromiumRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (url is null)
        {
            throw new ArgumentNullException(nameof(url));
        }

        if (!url.IsAbsoluteUri)
        {
            throw new ArgumentException("The URL must be absolute.", nameof(url));
        }

        if (url.IsFile)
        {
            var path = url.LocalPath;
            if (!File.Exists(path))
            {
                throw new FileNotFoundException("The HTML file does not exist.", path);
            }

            var (content, prefix) = ServeFolder(Path.GetDirectoryName(path)!, options);
            return RenderLocalAsync(content, prefix + Path.GetFileName(path), options, cancellationToken);
        }

        return RenderAsync((page, o, router) => NavigateAsync(page, url, o, router), null, options, cancellationToken);
    }

    /// <summary>Renders a web page.</summary>
    /// <param name="url">An http, https or file URL.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels the render.</param>
    /// <returns>The PDF.</returns>
    public Task<byte[]> RenderUrlAsync(string url, ChromiumRenderOptions? options = null, CancellationToken cancellationToken = default) =>
        RenderUrlAsync(new Uri(url ?? throw new ArgumentNullException(nameof(url)), UriKind.Absolute), options, cancellationToken);

    /// <summary>Renders Markdown (CommonMark with tables, task lists and other common extensions) with a default style sheet.</summary>
    /// <param name="markdown">The Markdown.</param>
    /// <param name="baseUrl">URL or local folder that relative links and images are resolved against.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>. Use <see cref="ChromiumRenderOptions.CustomCss"/> to change the style.</param>
    /// <param name="cancellationToken">Cancels the render.</param>
    /// <returns>The PDF.</returns>
    public Task<byte[]> RenderMarkdownAsync(string markdown, string? baseUrl = null, ChromiumRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        var html = HtmlSources.MarkdownToHtml(markdown ?? throw new ArgumentNullException(nameof(markdown)), (options ?? renderOptions).Title);
        return RenderHtmlAsync(html, baseUrl, options, cancellationToken);
    }

    /// <summary>Renders a Markdown file; relative links resolve against its folder.</summary>
    /// <param name="path">Path of the Markdown file.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels the render.</param>
    /// <returns>The PDF.</returns>
    public Task<byte[]> RenderMarkdownFileAsync(string path, ChromiumRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(path ?? throw new ArgumentNullException(nameof(path)));
        var markdown = File.ReadAllText(fullPath, Encoding.UTF8);
        return RenderMarkdownAsync(markdown, Path.GetDirectoryName(fullPath), options, cancellationToken);
    }

    /// <summary>Renders XML transformed to HTML by an XSLT style sheet (scripts and <c>document()</c> are disabled).</summary>
    /// <param name="xml">The XML document.</param>
    /// <param name="xslt">The XSLT style sheet producing HTML.</param>
    /// <param name="baseUrl">URL or local folder that relative links in the result are resolved against.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels the render.</param>
    /// <returns>The PDF.</returns>
    public Task<byte[]> RenderXmlAsync(string xml, string xslt, string? baseUrl = null, ChromiumRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        var html = HtmlSources.TransformXml(
            xml ?? throw new ArgumentNullException(nameof(xml)),
            xslt ?? throw new ArgumentNullException(nameof(xslt)));
        return RenderHtmlAsync(html, baseUrl, options, cancellationToken);
    }

    /// <summary>Renders a web site packed into a zip file.</summary>
    /// <param name="zip">The zip file.</param>
    /// <param name="mainFile">Path of the HTML file to render inside the zip, for example <c>index.html</c>.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels the render.</param>
    /// <returns>The PDF.</returns>
    public async Task<byte[]> RenderZipAsync(Stream zip, string mainFile = "index.html", ChromiumRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (zip is null)
        {
            throw new ArgumentNullException(nameof(zip));
        }

        if (mainFile is null)
        {
            throw new ArgumentNullException(nameof(mainFile));
        }

        // The entries are served from the archive; nothing is extracted.
        var content = new ZipContent(zip);
        var main = ZipContent.Normalize(mainFile);
        if (!content.Contains(main))
        {
            content.Dispose();
            throw new FileNotFoundException($"The zip file has no '{mainFile}'.", mainFile);
        }

        return await RenderLocalAsync(content, main, options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Renders a web site packed into a zip file.</summary>
    /// <param name="zipPath">Path of the zip file.</param>
    /// <param name="mainFile">Path of the HTML file to render inside the zip, for example <c>index.html</c>.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels the render.</param>
    /// <returns>The PDF.</returns>
    public async Task<byte[]> RenderZipAsync(string zipPath, string mainFile = "index.html", ChromiumRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        using var zip = File.OpenRead(zipPath ?? throw new ArgumentNullException(nameof(zipPath)));
        return await RenderZipAsync(zip, mainFile, options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Renders an HTML string into a stream.</summary>
    /// <param name="html">The HTML.</param>
    /// <param name="output">The stream the PDF is written to; it is left open.</param>
    /// <param name="baseUrl">URL or local folder that relative links, images and style sheets are resolved against.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels the render.</param>
    /// <returns>A task that completes when the PDF is written.</returns>
    public Task RenderHtmlAsync(string html, Stream output, string? baseUrl = null, ChromiumRenderOptions? options = null, CancellationToken cancellationToken = default) =>
        RenderToAsync(output, () => RenderHtmlAsync(html, baseUrl, options, cancellationToken), cancellationToken);

    /// <summary>Renders an HTML file into a stream; relative links resolve against its folder.</summary>
    /// <param name="path">Path of the HTML file.</param>
    /// <param name="output">The stream the PDF is written to; it is left open.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels the render.</param>
    /// <returns>A task that completes when the PDF is written.</returns>
    public Task RenderHtmlFileAsync(string path, Stream output, ChromiumRenderOptions? options = null, CancellationToken cancellationToken = default) =>
        RenderToAsync(output, () => RenderHtmlFileAsync(path, options, cancellationToken), cancellationToken);

    /// <summary>Renders a web page into a stream.</summary>
    /// <param name="url">An http, https or file URL.</param>
    /// <param name="output">The stream the PDF is written to; it is left open.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels the render.</param>
    /// <returns>A task that completes when the PDF is written.</returns>
    public Task RenderUrlAsync(Uri url, Stream output, ChromiumRenderOptions? options = null, CancellationToken cancellationToken = default) =>
        RenderToAsync(output, () => RenderUrlAsync(url, options, cancellationToken), cancellationToken);

    /// <summary>Renders a web page into a stream.</summary>
    /// <param name="url">An http, https or file URL.</param>
    /// <param name="output">The stream the PDF is written to; it is left open.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels the render.</param>
    /// <returns>A task that completes when the PDF is written.</returns>
    public Task RenderUrlAsync(string url, Stream output, ChromiumRenderOptions? options = null, CancellationToken cancellationToken = default) =>
        RenderToAsync(output, () => RenderUrlAsync(url, options, cancellationToken), cancellationToken);

    /// <summary>Renders Markdown into a stream, like <see cref="RenderMarkdownAsync(string, string?, ChromiumRenderOptions?, CancellationToken)"/>.</summary>
    /// <param name="markdown">The Markdown.</param>
    /// <param name="output">The stream the PDF is written to; it is left open.</param>
    /// <param name="baseUrl">URL or local folder that relative links and images are resolved against.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels the render.</param>
    /// <returns>A task that completes when the PDF is written.</returns>
    public Task RenderMarkdownAsync(string markdown, Stream output, string? baseUrl = null, ChromiumRenderOptions? options = null, CancellationToken cancellationToken = default) =>
        RenderToAsync(output, () => RenderMarkdownAsync(markdown, baseUrl, options, cancellationToken), cancellationToken);

    /// <summary>Renders a Markdown file into a stream; relative links resolve against its folder.</summary>
    /// <param name="path">Path of the Markdown file.</param>
    /// <param name="output">The stream the PDF is written to; it is left open.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels the render.</param>
    /// <returns>A task that completes when the PDF is written.</returns>
    public Task RenderMarkdownFileAsync(string path, Stream output, ChromiumRenderOptions? options = null, CancellationToken cancellationToken = default) =>
        RenderToAsync(output, () => RenderMarkdownFileAsync(path, options, cancellationToken), cancellationToken);

    /// <summary>Renders XML transformed to HTML by an XSLT style sheet into a stream.</summary>
    /// <param name="xml">The XML document.</param>
    /// <param name="xslt">The XSLT style sheet producing HTML.</param>
    /// <param name="output">The stream the PDF is written to; it is left open.</param>
    /// <param name="baseUrl">URL or local folder that relative links in the result are resolved against.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels the render.</param>
    /// <returns>A task that completes when the PDF is written.</returns>
    public Task RenderXmlAsync(string xml, string xslt, Stream output, string? baseUrl = null, ChromiumRenderOptions? options = null, CancellationToken cancellationToken = default) =>
        RenderToAsync(output, () => RenderXmlAsync(xml, xslt, baseUrl, options, cancellationToken), cancellationToken);

    /// <summary>Renders a web site packed into a zip file into a stream.</summary>
    /// <param name="zip">The zip file.</param>
    /// <param name="output">The stream the PDF is written to; it is left open.</param>
    /// <param name="mainFile">Path of the HTML file to render inside the zip, for example <c>index.html</c>.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels the render.</param>
    /// <returns>A task that completes when the PDF is written.</returns>
    public Task RenderZipAsync(Stream zip, Stream output, string mainFile = "index.html", ChromiumRenderOptions? options = null, CancellationToken cancellationToken = default) =>
        RenderToAsync(output, () => RenderZipAsync(zip, mainFile, options, cancellationToken), cancellationToken);

    /// <summary>Renders a web site packed into a zip file into a stream.</summary>
    /// <param name="zipPath">Path of the zip file.</param>
    /// <param name="output">The stream the PDF is written to; it is left open.</param>
    /// <param name="mainFile">Path of the HTML file to render inside the zip, for example <c>index.html</c>.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <param name="cancellationToken">Cancels the render.</param>
    /// <returns>A task that completes when the PDF is written.</returns>
    public Task RenderZipAsync(string zipPath, Stream output, string mainFile = "index.html", ChromiumRenderOptions? options = null, CancellationToken cancellationToken = default) =>
        RenderToAsync(output, () => RenderZipAsync(zipPath, mainFile, options, cancellationToken), cancellationToken);

    /// <summary>Renders an HTML string; blocking version of <see cref="RenderHtmlAsync(string, string?, ChromiumRenderOptions?, CancellationToken)"/>.</summary>
    /// <param name="html">The HTML.</param>
    /// <param name="baseUrl">URL or local folder that relative links are resolved against.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <returns>The PDF.</returns>
    public byte[] RenderHtml(string html, string? baseUrl = null, ChromiumRenderOptions? options = null) =>
        Wait(() => RenderHtmlAsync(html, baseUrl, options));

    /// <summary>Renders an HTML file; blocking version of <see cref="RenderHtmlFileAsync(string, ChromiumRenderOptions?, CancellationToken)"/>.</summary>
    /// <param name="path">Path of the HTML file.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <returns>The PDF.</returns>
    public byte[] RenderHtmlFile(string path, ChromiumRenderOptions? options = null) => Wait(() => RenderHtmlFileAsync(path, options));

    /// <summary>Renders a web page; blocking version of <see cref="RenderUrlAsync(string, ChromiumRenderOptions?, CancellationToken)"/>.</summary>
    /// <param name="url">An http, https or file URL.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <returns>The PDF.</returns>
    public byte[] RenderUrl(string url, ChromiumRenderOptions? options = null) => Wait(() => RenderUrlAsync(url, options));

    /// <summary>Renders Markdown; blocking version of <see cref="RenderMarkdownAsync(string, string?, ChromiumRenderOptions?, CancellationToken)"/>.</summary>
    /// <param name="markdown">The Markdown.</param>
    /// <param name="baseUrl">URL or local folder that relative links are resolved against.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <returns>The PDF.</returns>
    public byte[] RenderMarkdown(string markdown, string? baseUrl = null, ChromiumRenderOptions? options = null) =>
        Wait(() => RenderMarkdownAsync(markdown, baseUrl, options));

    /// <summary>Renders a Markdown file; blocking version of <see cref="RenderMarkdownFileAsync(string, ChromiumRenderOptions?, CancellationToken)"/>.</summary>
    /// <param name="path">Path of the Markdown file.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <returns>The PDF.</returns>
    public byte[] RenderMarkdownFile(string path, ChromiumRenderOptions? options = null) => Wait(() => RenderMarkdownFileAsync(path, options));

    /// <summary>Renders XML with XSLT; blocking version of <see cref="RenderXmlAsync(string, string, string?, ChromiumRenderOptions?, CancellationToken)"/>.</summary>
    /// <param name="xml">The XML document.</param>
    /// <param name="xslt">The XSLT style sheet producing HTML.</param>
    /// <param name="baseUrl">URL or local folder that relative links are resolved against.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <returns>The PDF.</returns>
    public byte[] RenderXml(string xml, string xslt, string? baseUrl = null, ChromiumRenderOptions? options = null) =>
        Wait(() => RenderXmlAsync(xml, xslt, baseUrl, options));

    /// <summary>Renders a zipped web site; blocking version of <see cref="RenderZipAsync(string, string, ChromiumRenderOptions?, CancellationToken)"/>.</summary>
    /// <param name="zipPath">Path of the zip file.</param>
    /// <param name="mainFile">Path of the HTML file to render inside the zip.</param>
    /// <param name="options">Options for this render; <see cref="RenderOptions"/> when <c>null</c>.</param>
    /// <returns>The PDF.</returns>
    public byte[] RenderZip(string zipPath, string mainFile = "index.html", ChromiumRenderOptions? options = null) =>
        Wait(() => RenderZipAsync(zipPath, mainFile, options));

    /// <summary>Closes the browser.</summary>
    public ValueTask DisposeAsync() => host.DisposeAsync();

    /// <summary>Closes the browser.</summary>
    public void Dispose() => Task.Run(() => host.DisposeAsync().AsTask()).GetAwaiter().GetResult();

    // Checks the stream before the render starts; the render's own argument checks still throw right away.
    private static Task RenderToAsync(Stream output, Func<Task<byte[]>> render, CancellationToken cancellationToken)
    {
        if (output is null)
        {
            throw new ArgumentNullException(nameof(output));
        }

        if (!output.CanWrite)
        {
            throw new ArgumentException("The stream must be writable.", nameof(output));
        }

        return WriteAsync(render(), output, cancellationToken);

        static async Task WriteAsync(Task<byte[]> rendering, Stream output, CancellationToken cancellationToken)
        {
            var pdf = await rendering.ConfigureAwait(false);
            await output.WriteAsync(pdf, 0, pdf.Length, cancellationToken).ConfigureAwait(false);
        }
    }

    // Runs the asynchronous render on the thread pool, so that blocking does not deadlock a synchronization context.
    private static byte[] Wait(Func<Task<byte[]>> render) => Task.Run(render).GetAwaiter().GetResult();

    /// <summary>The name under which an HTML string with a local base folder is served.</summary>
    private const string StringDocumentName = "plasticpdf-document.html";

    /// <summary>
    /// The files a local page is served from: its own folder, or <see cref="ChromiumRenderOptions.LocalRoot"/>; and
    /// the path of the page's folder in them, empty or ending with <c>/</c>.
    /// </summary>
    private (FolderContent Content, string Prefix) ServeFolder(string folder, ChromiumRenderOptions? options)
    {
        if ((options ?? renderOptions).LocalRoot is not { } localRoot)
        {
            return (new FolderContent(folder), string.Empty);
        }

        var root = FolderContent.FullFolderPath(localRoot);
        var own = FolderContent.FullFolderPath(folder);
        if (!own.StartsWith(root, StringComparison.Ordinal))
        {
            throw new ArgumentException($"The local root '{localRoot}' does not contain the folder of the page, '{folder}'.", nameof(options));
        }

        return (new FolderContent(root), own.Substring(root.Length).Replace(Path.DirectorySeparatorChar, '/'));
    }

    private async Task<byte[]> RenderLocalAsync(LocalContent content, string mainFile, ChromiumRenderOptions? options, CancellationToken cancellationToken)
    {
        using (content)
        {
            var url = LocalContent.UrlOf(mainFile);
            return await RenderAsync((page, o, router) => NavigateAsync(page, url, o, router), content, options, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<byte[]> RenderAsync(Func<IPage, ChromiumRenderOptions, RequestRouter?, Task> load, LocalContent? content, ChromiumRenderOptions? options, CancellationToken cancellationToken)
    {
        // The options are copied, so that changes during a render do not affect it.
        var o = (options ?? renderOptions).Clone();
        var browser = await host.GetBrowserAsync(cancellationToken).ConfigureAwait(false);
        var context = await browser.CreateBrowserContextAsync().ConfigureAwait(false);
        try
        {
            var page = await context.NewPageAsync().ConfigureAwait(false);
            return await RenderPageAsync(page, load, content, o, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await CloseQuietlyAsync(context).ConfigureAwait(false);
        }
    }

    private static async Task<byte[]> RenderPageAsync(IPage page, Func<IPage, ChromiumRenderOptions, RequestRouter?, Task> load, LocalContent? content, ChromiumRenderOptions o, CancellationToken cancellationToken)
    {
        try
        {
            // Cancelling closes the page, which ends whatever the page is waiting for.
            using var registration = cancellationToken.Register(() => _ = page.CloseAsync());

            var timeout = (int)o.Timeout.TotalMilliseconds;
            page.DefaultTimeout = timeout;
            page.DefaultNavigationTimeout = timeout;

            await page.SetViewportAsync(new ViewPortOptions { Width = o.ViewportWidth, Height = o.ViewportHeight }).ConfigureAwait(false);
            await page.SetJavaScriptEnabledAsync(o.EnableJavaScript).ConfigureAwait(false);
            await page.EmulateMediaTypeAsync(o.CssMediaType == CssMediaType.Screen ? MediaType.Screen : MediaType.Print).ConfigureAwait(false);

            if (o.HttpHeaders.Count > 0)
            {
                await page.SetExtraHttpHeadersAsync(new Dictionary<string, string>(o.HttpHeaders)).ConfigureAwait(false);
            }

            if (o.HttpCredentials is { } credentials)
            {
                await page.AuthenticateAsync(new Credentials { Username = credentials.UserName, Password = credentials.Password }).ConfigureAwait(false);
            }

            var router = await RequestRouter.InstallAsync(page, o.RequestFilter, content).ConfigureAwait(false);
            await load(page, o, router).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            await WaitUntilReadyAsync(page, o).ConfigureAwait(false);
            await PreparePageAsync(page, o).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            var pdf = await page.PdfDataAsync(CreatePdfOptions(o, timeout)).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            return AddTextHeadersAndFooters(pdf, o);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        finally
        {
            if (!page.IsClosed)
            {
                await page.CloseAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task CloseQuietlyAsync(IBrowserContext context)
    {
        try
        {
            await context.CloseAsync().ConfigureAwait(false);
        }
        catch (PuppeteerException)
        {
            // The browser is gone or closing: there is nothing left to clean up.
        }
    }

    private static async Task LoadHtmlAsync(IPage page, string html, string? baseUrl)
    {
        // Local base folders are served by RenderLocalAsync; a web address becomes the page's base element.
        var content = baseUrl is null ? html : HtmlSources.InjectBase(html, HtmlSources.ToBaseUri(baseUrl));
        await page.SetContentAsync(content, new SetContentOptions { WaitUntil = [WaitUntilNavigation.Load] }).ConfigureAwait(false);
    }

    private static async Task NavigateAsync(IPage page, Uri url, ChromiumRenderOptions options, RequestRouter? router)
    {
        router?.Trust(url);
        var isLocal = LocalContent.IsLocal(url);

        if (options.Cookies.Count > 0 && !isLocal)
        {
            var cookies = options.Cookies.Select(x => new CookieParam { Name = x.Key, Value = x.Value, Url = url.AbsoluteUri }).ToArray();
            await page.SetCookieAsync(cookies).ConfigureAwait(false);
        }

        var response = await page.GoToAsync(url.AbsoluteUri, new NavigationOptions { WaitUntil = [WaitUntilNavigation.Load] }).ConfigureAwait(false);
        if (response is { Ok: false } && !isLocal)
        {
            throw new HttpRequestException($"Loading {url} failed with status {(int)response.Status} ({response.StatusText}).");
        }
    }

    private static async Task WaitUntilReadyAsync(IPage page, ChromiumRenderOptions options)
    {
        if (options.WaitForNetworkIdle)
        {
            await page.WaitForNetworkIdleAsync().ConfigureAwait(false);
        }

        if (!string.IsNullOrEmpty(options.WaitForSelector))
        {
            await page.WaitForSelectorAsync(options.WaitForSelector).ConfigureAwait(false);
        }

        if (!string.IsNullOrEmpty(options.WaitForJavaScript))
        {
            await page.WaitForExpressionAsync(options.WaitForJavaScript, new WaitForFunctionOptions()).ConfigureAwait(false);
        }

        if (options.RenderDelay > TimeSpan.Zero)
        {
            await Task.Delay(options.RenderDelay).ConfigureAwait(false);
        }
    }

    private static async Task PreparePageAsync(IPage page, ChromiumRenderOptions options)
    {
        if (!string.IsNullOrEmpty(options.CustomCss))
        {
            await page.AddStyleTagAsync(new AddTagOptions { Content = options.CustomCss }).ConfigureAwait(false);
        }

        if (!string.IsNullOrEmpty(options.JavaScript))
        {
            await page.EvaluateExpressionAsync(options.JavaScript).ConfigureAwait(false);
        }

        if (options.Title is not null)
        {
            await page.EvaluateFunctionAsync("title => { document.title = title; }", options.Title).ConfigureAwait(false);
        }

        // Last, so that the colors of the custom CSS and script are converted too.
        if (options.Grayscale)
        {
            await page.EvaluateExpressionAsync(HtmlSources.GrayscaleScript).ConfigureAwait(false);
        }
    }

    private static PdfOptions CreatePdfOptions(ChromiumRenderOptions options, int timeout)
    {
        var hasHtmlHeaderOrFooter = options.HtmlHeader is not null || options.HtmlFooter is not null;
        return new PdfOptions
        {
            Width = Millimeters(options.PaperSize.WidthMillimeters),
            Height = Millimeters(options.PaperSize.HeightMillimeters),
            Landscape = options.Orientation == PaperOrientation.Landscape,
            MarginOptions = new MarginOptions
            {
                Top = Millimeters(options.MarginTop),
                Bottom = Millimeters(options.MarginBottom),
                Left = Millimeters(options.MarginLeft),
                Right = Millimeters(options.MarginRight),
            },
            PreferCSSPageSize = options.PreferCssPageSize,
            PrintBackground = options.PrintBackground,
            Scale = (decimal)options.Scale,
            PageRanges = options.PageRanges ?? string.Empty,
            DisplayHeaderFooter = hasHtmlHeaderOrFooter,
            HeaderTemplate = HeaderFooterTemplates.ToTemplate(options.HtmlHeader, options.MarginLeft, options.MarginRight),
            FooterTemplate = HeaderFooterTemplates.ToTemplate(options.HtmlFooter, options.MarginLeft, options.MarginRight),
            Outline = options.GenerateBookmarks,
            Tagged = options.GenerateTaggedPdf,
            Timeout = timeout,
        };
    }

    private static string Millimeters(double value) => value.ToString("0.###", CultureInfo.InvariantCulture) + "mm";

    /// <summary>Draws the text headers and footers with PlasticPdf's stamps.</summary>
    private static byte[] AddTextHeadersAndFooters(byte[] pdf, ChromiumRenderOptions options)
    {
        if (options.TextHeader is null && options.TextFooter is null)
        {
            return pdf;
        }

        using var document = PdfDocument.Open(pdf);
        var editor = new PdfEditor(document);
        if (options.TextHeader is { } header)
        {
            ApplyTextHeaderFooter(editor, header, VerticalAlignment.Top, options.MarginTop, options);
        }

        if (options.TextFooter is { } footer)
        {
            ApplyTextHeaderFooter(editor, footer, VerticalAlignment.Bottom, options.MarginBottom, options);
        }

        return editor.Build();
    }

    private static void ApplyTextHeaderFooter(PdfEditor editor, TextHeaderFooter text, VerticalAlignment vertical, double marginMillimeters, ChromiumRenderOptions options)
    {
        // The line is centered in the margin.
        var distance = Math.Max(0, ((marginMillimeters * PointsPerMillimeter) - text.FontSize) / 2);
        var verticalOffset = vertical == VerticalAlignment.Top ? -distance : distance;

        void Apply(string? value, HorizontalAlignment horizontal, double horizontalOffset)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            editor.ApplyStamp(new TextStamp(value!)
            {
                Font = text.Font,
                FontSize = text.FontSize,
                Color = text.Color,
                HorizontalAlignment = horizontal,
                VerticalAlignment = vertical,
                HorizontalOffset = horizontalOffset,
                VerticalOffset = verticalOffset,
                FirstPageNumber = options.FirstPageNumber,
            });
        }

        Apply(text.LeftText, HorizontalAlignment.Left, options.MarginLeft * PointsPerMillimeter);
        Apply(text.CenterText, HorizontalAlignment.Center, 0);
        Apply(text.RightText, HorizontalAlignment.Right, -options.MarginRight * PointsPerMillimeter);
    }
}
