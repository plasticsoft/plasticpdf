using System.Net;
using System.Net.Sockets;
using PlasticPdf.Chromium.Internal;
using UglyToad.PdfPig;

namespace PlasticPdf.Chromium.Tests;

/// <summary>Runs on its own: some tests start a second browser, which can time out next to the other renders.</summary>
[CollectionDefinition(nameof(BrowserEndpointTests), DisableParallelization = true)]
public sealed class BrowserEndpointCollection;

[Collection(nameof(BrowserEndpointTests))]
public sealed class BrowserEndpointTests(BrowserFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Endpoint_RendersWithARunningBrowserAndLeavesItRunning(bool useDevToolsAddress)
    {
        fixture.Require();
        await using var running = new BrowserHost(new ChromiumBrowserOptions());
        var browser = await running.GetBrowserAsync(Token);
        var webSocket = new Uri(browser.WebSocketEndpoint);
        var endpoint = useDevToolsAddress ? new Uri("http://" + webSocket.Authority) : webSocket;

        var renderer = new ChromiumPdfRenderer(new ChromiumBrowserOptions { Endpoint = endpoint });
        var pdf = await renderer.RenderHtmlAsync("<p>Rendered by a running browser</p>", cancellationToken: Token);
        await renderer.DisposeAsync();

        Assert.Contains("Rendered by a running browser", Text(pdf));
        Assert.True(browser.IsConnected);
        Assert.Single(browser.BrowserContexts());
        var page = await browser.NewPageAsync();
        await page.CloseAsync();
    }

    [Fact]
    public async Task Endpoint_RendersLocalFilesThatPlasticPdfServes()
    {
        fixture.Require();
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "plasticpdf-tests-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "style.css"), ".x::after{content:'Served locally'}");
            await using var running = new BrowserHost(new ChromiumBrowserOptions());
            var browser = await running.GetBrowserAsync(Token);
            await using var renderer = new ChromiumPdfRenderer(new ChromiumBrowserOptions { Endpoint = new Uri(browser.WebSocketEndpoint) });

            var pdf = await renderer.RenderHtmlAsync("<link rel='stylesheet' href='style.css'><p class='x'></p>", folder, cancellationToken: Token);

            Assert.Contains("Served locally", Text(pdf));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Endpoint_ThatDoesNotAnswerTimesOutWithoutShowingTheQuery()
    {
        using var silent = new SilentServer();
        var endpoint = new Uri($"ws://127.0.0.1:{silent.Port}/devtools/browser/x?token=secret");
        await using var renderer = new ChromiumPdfRenderer(new ChromiumBrowserOptions
        {
            Endpoint = endpoint,
            LaunchTimeout = TimeSpan.FromSeconds(1),
        });

        var exception = await Assert.ThrowsAsync<TimeoutException>(() => renderer.RenderHtmlAsync("<p>x</p>", cancellationToken: Token));

        Assert.Contains($"127.0.0.1:{silent.Port}/devtools/browser/x", exception.Message);
        Assert.DoesNotContain("secret", exception.Message);
    }

    [Theory]
    [InlineData("ftp://127.0.0.1:9222/")]
    [InlineData("file:///tmp/browser")]
    public void Endpoint_RejectsOtherSchemes(string url)
    {
        var options = new ChromiumBrowserOptions();

        Assert.Throws<ArgumentException>(() => options.Endpoint = new Uri(url));
    }

    [Fact]
    public void Endpoint_RejectsRelativeUrls()
    {
        var options = new ChromiumBrowserOptions();

        Assert.Throws<ArgumentException>(() => options.Endpoint = new Uri("devtools/browser", UriKind.Relative));
    }

    [Fact]
    public void ResolveEndpoint_PrefersTheOptionOverTheEnvironment()
    {
        var options = new ChromiumBrowserOptions { Endpoint = new Uri("http://127.0.0.1:9222") };

        Assert.Equal(options.Endpoint, BrowserHost.ResolveEndpoint(options, "http://127.0.0.1:9333"));
    }

    [Fact]
    public void ResolveEndpoint_UsesTheEnvironment()
    {
        Assert.Equal(
            new Uri("ws://127.0.0.1:9222/devtools/browser/x"),
            BrowserHost.ResolveEndpoint(new ChromiumBrowserOptions(), " ws://127.0.0.1:9222/devtools/browser/x "));
    }

    [Fact]
    public void ResolveEndpoint_IgnoresTheEnvironmentWhenAnExecutableIsGiven()
    {
        var options = new ChromiumBrowserOptions { ExecutablePath = "/usr/bin/chromium" };

        Assert.Null(BrowserHost.ResolveEndpoint(options, "http://127.0.0.1:9222"));
    }

    [Fact]
    public void ResolveEndpoint_StartsABrowserWithoutEndpoint()
    {
        Assert.Null(BrowserHost.ResolveEndpoint(new ChromiumBrowserOptions(), null));
        Assert.Null(BrowserHost.ResolveEndpoint(new ChromiumBrowserOptions(), " "));
    }

    [Theory]
    [InlineData("127.0.0.1:9222")]
    [InlineData("ftp://127.0.0.1:9222")]
    public void ResolveEndpoint_RejectsInvalidEnvironmentValues(string value)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => BrowserHost.ResolveEndpoint(new ChromiumBrowserOptions(), value));

        Assert.Contains(ChromiumBrowserOptions.EndpointVariable, exception.Message);
    }

    private static string Text(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return string.Join("\n", document.GetPages().Select(x => x.Text));
    }

    /// <summary>Accepts connections and never answers.</summary>
    private sealed class SilentServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly List<TcpClient> clients = [];

        public SilentServer()
        {
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptAsync);
        }

        public int Port { get; }

        public void Dispose()
        {
            listener.Stop();
            lock (clients)
            {
                foreach (var client in clients)
                {
                    client.Dispose();
                }
            }
        }

        private async Task AcceptAsync()
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync();
                }
                catch (Exception)
                {
                    return;
                }

                lock (clients)
                {
                    clients.Add(client);
                }
            }
        }
    }
}
