namespace PlasticPdf.Chromium;

/// <summary>Which Chromium-based browser renders the PDFs and how it is started.</summary>
/// <remarks>
/// The browser is chosen in this order: <see cref="ExecutablePath"/>; the environment variable
/// <c>PLASTICPDF_CHROMIUM_PATH</c>; a browser downloaded earlier to <see cref="DownloadPath"/>; an installed Google
/// Chrome, Chromium or Microsoft Edge (if <see cref="UseInstalledBrowser"/>); a new download of Google's
/// <c>chrome-headless-shell</c> (if <see cref="AllowDownload"/>).
/// </remarks>
public sealed class ChromiumBrowserOptions
{
    /// <summary>Name of the environment variable that can point to a browser executable.</summary>
    public const string ExecutablePathVariable = "PLASTICPDF_CHROMIUM_PATH";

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

    /// <summary>How long starting the browser may take. Default: 60 seconds.</summary>
    public TimeSpan LaunchTimeout { get; set; } = TimeSpan.FromSeconds(60);
}
