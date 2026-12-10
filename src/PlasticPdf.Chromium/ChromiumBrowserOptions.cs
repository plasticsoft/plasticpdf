namespace PlasticPdf.Chromium;

/// <summary>Which Chromium-based browser renders the PDFs and how it is started.</summary>
/// <remarks>
/// The browser is chosen in this order: a running browser at <see cref="Endpoint"/>; <see cref="ExecutablePath"/>; a
/// running browser at the environment variable <c>PLASTICPDF_CHROMIUM_ENDPOINT</c>; the environment variable
/// <c>PLASTICPDF_CHROMIUM_PATH</c>; a browser downloaded earlier to <see cref="DownloadPath"/>; an installed Google
/// Chrome, Chromium or Microsoft Edge (if <see cref="UseInstalledBrowser"/>); a new download of Google's
/// <c>chrome-headless-shell</c> (if <see cref="AllowDownload"/>).
/// </remarks>
public sealed class ChromiumBrowserOptions
{
    /// <summary>Name of the environment variable that can point to a browser executable.</summary>
    public const string ExecutablePathVariable = "PLASTICPDF_CHROMIUM_PATH";

    /// <summary>Name of the environment variable that can point to a running browser, like <see cref="Endpoint"/>.</summary>
    public const string EndpointVariable = "PLASTICPDF_CHROMIUM_ENDPOINT";

    private Uri? endpoint;

    /// <summary>
    /// A running Chrome, Chromium or Edge to connect to instead of starting one, for example a browser in a container
    /// that several applications share: its DevTools address such as <c>http://127.0.0.1:9222</c>, or its DevTools
    /// WebSocket URL such as <c>ws://127.0.0.1:9222/devtools/browser/…</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The renderer disconnects when it is disposed and leaves the browser running. The options for starting a
    /// browser do not apply, except <see cref="LaunchTimeout"/>, which limits how long connecting may take.
    /// </para>
    /// <para>
    /// Chrome answers requests to its DevTools address only when it is addressed by an IP address or
    /// <c>localhost</c>; for a host name, use the WebSocket URL. The endpoint gives full control over the browser:
    /// do not make it reachable for others.
    /// </para>
    /// <para>
    /// The browser loads local files from its own file system. HTML files, Markdown files, zip files and HTML with a
    /// local base folder can only be rendered when it sees the same files, for example when it runs on the same
    /// machine. HTML and Markdown strings, web pages and data URIs work everywhere.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">The URL is not an absolute http, https, ws or wss URL.</exception>
    public Uri? Endpoint
    {
        get => endpoint;
        set => endpoint = value is null || IsEndpoint(value)
            ? value
            : throw new ArgumentException("The endpoint must be an absolute http, https, ws or wss URL.", nameof(value));
    }

    /// <summary>Path of a Chrome, Chromium or Edge executable to use.</summary>
    public string? ExecutablePath { get; set; }

    /// <summary>Whether an installed Chrome, Chromium or Edge may be used. Default: <c>true</c>.</summary>
    public bool UseInstalledBrowser { get; set; } = true;

    /// <summary>Whether <c>chrome-headless-shell</c> may be downloaded when no browser is found. Default: <c>true</c>.</summary>
    public bool AllowDownload { get; set; } = true;

    /// <summary>
    /// Where downloaded browsers are kept. Default: <c>PlasticPdf/chromium</c> in the local application data folder.
    /// </summary>
    public string DownloadPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PlasticPdf",
        "chromium");

    /// <summary>
    /// Starts the browser without its sandbox. Needed when running as root, e.g. in many Docker images; only use
    /// it for trusted content.
    /// </summary>
    public bool DisableSandbox { get; set; }

    /// <summary>Additional command line arguments for the browser.</summary>
    public IList<string> Arguments { get; } = new List<string>();

    /// <summary>How long starting or connecting to the browser may take. Default: 60 seconds.</summary>
    public TimeSpan LaunchTimeout { get; set; } = TimeSpan.FromSeconds(60);

    internal static bool IsEndpoint(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme is "http" or "https" or "ws" or "wss";
}
