using System.Net;

namespace PlasticPdf.Chromium;

/// <summary>Page orientation.</summary>
public enum PaperOrientation
{
    /// <summary>Taller than wide.</summary>
    Portrait,

    /// <summary>Wider than tall.</summary>
    Landscape,
}

/// <summary>The CSS media type the page is laid out for.</summary>
public enum CssMediaType
{
    /// <summary><c>@media print</c> rules apply, as when printing from a browser.</summary>
    Print,

    /// <summary><c>@media screen</c> rules apply: the PDF looks like the page on screen.</summary>
    Screen,
}

/// <summary>How a page is laid out and printed to PDF.</summary>
public sealed class ChromiumRenderOptions
{
    private double scale = 1;
    private Dictionary<string, string> httpHeaders = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> cookies = new(StringComparer.Ordinal);

    /// <summary>Paper size. Default: A4.</summary>
    public PaperSize PaperSize { get; set; } = PaperSize.A4;

    /// <summary>Orientation of the paper. Default: portrait.</summary>
    public PaperOrientation Orientation { get; set; } = PaperOrientation.Portrait;

    /// <summary>Top margin in millimeters. Default: 10.</summary>
    public double MarginTop { get; set; } = 10;

    /// <summary>Bottom margin in millimeters. Default: 10.</summary>
    public double MarginBottom { get; set; } = 10;

    /// <summary>Left margin in millimeters. Default: 10.</summary>
    public double MarginLeft { get; set; } = 10;

    /// <summary>Right margin in millimeters. Default: 10.</summary>
    public double MarginRight { get; set; } = 10;

    /// <summary>Uses the size and margins of the page's CSS <c>@page</c> rule where it has one. Default: <c>false</c>.</summary>
    public bool PreferCssPageSize { get; set; }

    /// <summary>The CSS media type. Default: <see cref="Chromium.CssMediaType.Print"/>.</summary>
    public CssMediaType CssMediaType { get; set; } = CssMediaType.Print;

    /// <summary>Prints background colors and images. Default: <c>true</c>.</summary>
    public bool PrintBackground { get; set; } = true;

    /// <summary>
    /// Renders in shades of gray. Default: <c>false</c>. CSS colors (text, backgrounds, borders, shadows, gradients,
    /// SVG) are replaced by their luminance, so text and vector graphics stay text and vectors; images, canvases and
    /// videos are filtered. CSS background images (<c>url(...)</c>) keep their colors.
    /// </summary>
    public bool Grayscale { get; set; }

    /// <summary>Zoom factor of the page content, from 0.1 to 2. Default: 1.</summary>
    public double Scale
    {
        get => scale;
        set => scale = value is >= 0.1 and <= 2 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The scale must be between 0.1 and 2.");
    }

    /// <summary>Width of the browser window in CSS pixels, which responsive layouts and screen media queries use. Default: 1280.</summary>
    public int ViewportWidth { get; set; } = 1280;

    /// <summary>Height of the browser window in CSS pixels. Default: 1024.</summary>
    public int ViewportHeight { get; set; } = 1024;

    /// <summary>Pages to print, for example <c>1-5, 8, 11-13</c>. Default: all.</summary>
    public string? PageRanges { get; set; }

    /// <summary>
    /// Decides which URLs the page may load while it is rendered: images, style sheets, fonts, frames, requests of
    /// scripts and redirects. The document given to the render method is always loaded. Default: <c>null</c>,
    /// everything may be loaded.
    /// </summary>
    /// <remarks>
    /// Set a filter whenever the HTML is not fully trusted, because the browser loads what the HTML references even
    /// with JavaScript turned off, including internal addresses; see <see cref="RequestFilters"/>. WebSocket
    /// connections of scripts are not filtered, so also turn off <see cref="EnableJavaScript"/> for untrusted HTML.
    /// Local files that PlasticPdf serves the page (from the folder of an HTML file, a local base folder,
    /// <see cref="LocalRoot"/> or a zip file) are not filtered; they are limited to that folder or zip file.
    /// </remarks>
    public Func<Uri, bool>? RequestFilter { get; set; }

    /// <summary>
    /// A folder whose files a local page may load, including those in its subfolders, for pages that link outside
    /// their own folder, for example to <c>../css/style.css</c>. It must contain the HTML or Markdown file, or the
    /// local base folder. Default: <c>null</c>, a page may load the files of its own folder and its subfolders.
    /// </summary>
    /// <remarks>
    /// Applies to HTML and Markdown files, <c>file:</c> URLs and to HTML, Markdown and XML with a local base folder.
    /// A zip file always serves its own entries. A file outside the folder is not loaded, without an error: the PDF is
    /// created without it. Choose the smallest folder that holds what the page needs, as the page can load any file
    /// in it.
    /// </remarks>
    public string? LocalRoot { get; set; }

    /// <summary>Runs the page's JavaScript. Default: <c>true</c>. Turn it off for untrusted HTML.</summary>
    public bool EnableJavaScript { get; set; } = true;

    /// <summary>JavaScript evaluated in the page after it has loaded and before it is printed.</summary>
    public string? JavaScript { get; set; }

    /// <summary>CSS added to the page before it is printed.</summary>
    public string? CustomCss { get; set; }

    /// <summary>Waits until there were no network connections for 500 ms before printing. Default: <c>false</c>.</summary>
    public bool WaitForNetworkIdle { get; set; }

    /// <summary>Waits until an element matching this CSS selector exists before printing.</summary>
    public string? WaitForSelector { get; set; }

    /// <summary>Waits until this JavaScript expression is truthy before printing, for example <c>window.chartsReady === true</c>.</summary>
    public string? WaitForJavaScript { get; set; }

    /// <summary>Additional time to wait before printing, after all other wait conditions. Default: none.</summary>
    public TimeSpan RenderDelay { get; set; }

    /// <summary>Time limit for loading, waiting and printing. Default: 60 seconds.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Document title; by default the title of the HTML page.</summary>
    public string? Title { get; set; }

    /// <summary>HTML header, laid out by Chromium in the top margin.</summary>
    public HtmlHeaderFooter? HtmlHeader { get; set; }

    /// <summary>HTML footer, laid out by Chromium in the bottom margin.</summary>
    public HtmlHeaderFooter? HtmlFooter { get; set; }

    /// <summary>Text header, drawn in the top margin after rendering.</summary>
    public TextHeaderFooter? TextHeader { get; set; }

    /// <summary>Text footer, drawn in the bottom margin after rendering.</summary>
    public TextHeaderFooter? TextFooter { get; set; }

    /// <summary>The number of the first page for <c>{page}</c> in text headers and footers. Default: 1.</summary>
    public int FirstPageNumber { get; set; } = 1;

    /// <summary>Creates bookmarks from the headings of the page. Default: <c>false</c>.</summary>
    public bool GenerateBookmarks { get; set; }

    /// <summary>Writes a tagged (structured) PDF for accessibility. Default: <c>false</c>.</summary>
    public bool GenerateTaggedPdf { get; set; }

    /// <summary>HTTP headers sent with every request of the page.</summary>
    public IDictionary<string, string> HttpHeaders => httpHeaders;

    /// <summary>Cookies set for the URL being rendered (only used by URL and file rendering).</summary>
    public IDictionary<string, string> Cookies => cookies;

    /// <summary>Credentials for HTTP authentication (basic, digest, NTLM) of the page and its resources.</summary>
    public NetworkCredential? HttpCredentials { get; set; }

    /// <summary>Sets all four margins.</summary>
    /// <param name="millimeters">The margin in millimeters.</param>
    public void SetMargins(double millimeters)
    {
        MarginTop = MarginBottom = MarginLeft = MarginRight = millimeters;
    }

    /// <summary>Creates an independent copy of the options.</summary>
    public ChromiumRenderOptions Clone()
    {
        var copy = (ChromiumRenderOptions)MemberwiseClone();
        copy.httpHeaders = new Dictionary<string, string>(httpHeaders, StringComparer.OrdinalIgnoreCase);
        copy.cookies = new Dictionary<string, string>(cookies, StringComparer.Ordinal);
        return copy;
    }
}
