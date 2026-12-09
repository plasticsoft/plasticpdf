using System.Runtime.InteropServices;
using PuppeteerSharp;

namespace PlasticPdf.Chromium.Internal;

/// <summary>Finds or downloads a browser, starts it on first use and shares it between renders.</summary>
internal sealed class BrowserHost : IAsyncDisposable
{
    private readonly ChromiumBrowserOptions options;
    private readonly SemaphoreSlim gate = new(1, 1);
    private IBrowser? browser;
    private bool disposed;

    public BrowserHost(ChromiumBrowserOptions options) => this.options = options;

    public async Task<IBrowser> GetBrowserAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (disposed)
            {
                throw new ObjectDisposedException(nameof(ChromiumPdfRenderer));
            }

            if (browser is { IsClosed: false, IsConnected: true })
            {
                return browser;
            }

            if (browser is not null)
            {
                await browser.DisposeAsync().ConfigureAwait(false);
                browser = null;
            }

            var (path, isHeadlessShell) = await ResolveExecutableAsync(cancellationToken).ConfigureAwait(false);
            var arguments = new List<string>(options.Arguments);
            if (options.DisableSandbox)
            {
                arguments.Add("--no-sandbox");
                arguments.Add("--disable-setuid-sandbox");
            }

            browser = await Puppeteer.LaunchAsync(new LaunchOptions
            {
                ExecutablePath = path,
                HeadlessMode = isHeadlessShell ? HeadlessMode.Shell : HeadlessMode.True,
                Args = arguments.ToArray(),
                Timeout = (int)options.LaunchTimeout.TotalMilliseconds,
            }).ConfigureAwait(false);

            return browser;
        }
        finally
        {
            gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            disposed = true;
            if (browser is not null)
            {
                await browser.DisposeAsync().ConfigureAwait(false);
                browser = null;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<(string Path, bool IsHeadlessShell)> ResolveExecutableAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(options.ExecutablePath))
        {
            return (RequireFile(options.ExecutablePath!, nameof(ChromiumBrowserOptions.ExecutablePath)), false);
        }

        var fromEnvironment = Environment.GetEnvironmentVariable(ChromiumBrowserOptions.ExecutablePathVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return (RequireFile(fromEnvironment!, ChromiumBrowserOptions.ExecutablePathVariable), false);
        }

        var fetcher = new BrowserFetcher(new BrowserFetcherOptions
        {
            Browser = SupportedBrowser.ChromeHeadlessShell,
            Path = options.DownloadPath,
        });

        var downloaded = Directory.Exists(options.DownloadPath)
            ? fetcher.GetInstalledBrowsers().OrderByDescending(x => x.BuildId, BuildIdComparer.Instance).FirstOrDefault()
            : null;
        if (downloaded is not null && File.Exists(downloaded.GetExecutablePath()))
        {
            return (downloaded.GetExecutablePath(), true);
        }

        if (options.UseInstalledBrowser && FindInstalledBrowser() is { } installed)
        {
            return (installed, false);
        }

        if (!options.AllowDownload)
        {
            throw new InvalidOperationException(
                $"No Chromium-based browser was found. Install Chrome, set {nameof(ChromiumBrowserOptions)}.{nameof(ChromiumBrowserOptions.ExecutablePath)} " +
                $"or the environment variable {ChromiumBrowserOptions.ExecutablePathVariable}, or allow the download.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var fresh = await fetcher.DownloadAsync().ConfigureAwait(false);
        return (fresh.GetExecutablePath(), true);
    }

    private static string RequireFile(string path, string source) =>
        File.Exists(path) ? path : throw new FileNotFoundException($"The browser given by {source} does not exist.", path);

    internal static string? FindInstalledBrowser()
    {
        foreach (var candidate in GetCandidates())
        {
            if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static IEnumerable<string> GetCandidates()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            };

            foreach (var root in roots.Where(x => !string.IsNullOrEmpty(x)))
            {
                yield return Path.Combine(root, "Google", "Chrome", "Application", "chrome.exe");
                yield return Path.Combine(root, "Chromium", "Application", "chrome.exe");
                yield return Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe");
            }
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            foreach (var root in new[] { "/Applications", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications") })
            {
                yield return Path.Combine(root, "Google Chrome.app", "Contents", "MacOS", "Google Chrome");
                yield return Path.Combine(root, "Chromium.app", "Contents", "MacOS", "Chromium");
                yield return Path.Combine(root, "Microsoft Edge.app", "Contents", "MacOS", "Microsoft Edge");
            }
        }
        else
        {
            foreach (var name in new[] { "google-chrome", "google-chrome-stable", "chromium", "chromium-browser", "microsoft-edge", "microsoft-edge-stable" })
            {
                yield return Path.Combine("/usr/bin", name);
                yield return Path.Combine("/usr/local/bin", name);
                yield return Path.Combine("/snap/bin", name);
            }
        }
    }

    /// <summary>Compares Chrome build ids such as 131.0.6778.85 numerically.</summary>
    private sealed class BuildIdComparer : IComparer<string>
    {
        public static BuildIdComparer Instance { get; } = new();

        public int Compare(string? x, string? y) =>
            Version.TryParse(x, out var a) && Version.TryParse(y, out var b) ? a.CompareTo(b) : string.CompareOrdinal(x, y);
    }
}
