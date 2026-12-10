using System.Net;
using UglyToad.PdfPig;

namespace PlasticPdf.Chromium.Tests;

public sealed class RequestFilterTests(BrowserFixture fixture) : IDisposable
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // An "internal" service: a style sheet and a page with a secret.
    private readonly TestServer server = new(request => request.Url!.AbsolutePath switch
    {
        "/style.css" => (200, ".x::after{content:'FromStyleSheet'}", null),
        "/secret" => (200, "<p>InternalSecret</p>", null),
        _ => (200, "<link rel='stylesheet' href='/style.css'><p>MainPage</p><p class='x'></p>", null),
    });

    public void Dispose() => server.Dispose();

    private string Html => $"<link rel='stylesheet' href='{server.BaseUrl}style.css'><p class='x'></p><iframe src='{server.BaseUrl}secret'></iframe>";

    [Fact]
    public async Task WithoutFilter_LoadsReferencedResources()
    {
        var text = Text(await fixture.Require().RenderHtmlAsync(Html, cancellationToken: Token));

        Assert.Contains("FromStyleSheet", text);
        Assert.Contains("InternalSecret", text);
        Assert.True(server.RequestCount >= 2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NoNetwork_SendsNoRequest(bool enableJavaScript)
    {
        var html = Html + $"<script>fetch('{server.BaseUrl}secret').catch(() => {{}});</script>";
        var options = new ChromiumRenderOptions { RequestFilter = RequestFilters.NoNetwork, EnableJavaScript = enableJavaScript, RenderDelay = TimeSpan.FromMilliseconds(300) };

        var text = Text(await fixture.Require().RenderHtmlAsync(html, options: options, cancellationToken: Token));

        Assert.DoesNotContain("FromStyleSheet", text);
        Assert.DoesNotContain("InternalSecret", text);
        Assert.Equal(0, server.RequestCount);
    }

    [Fact]
    public async Task NoNetwork_AllowsDataUris()
    {
        const string css = ".x::after{content:'Inline'}";
        var html = $"<link rel='stylesheet' href='data:text/css;base64,{Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(css))}'><p class='x'></p>";

        var text = Text(await fixture.Require().RenderHtmlAsync(html, options: new ChromiumRenderOptions { RequestFilter = RequestFilters.NoNetwork }, cancellationToken: Token));

        Assert.Contains("Inline", text);
    }

    [Fact]
    public async Task PublicInternetOnly_BlocksLoopback()
    {
        var text = Text(await fixture.Require().RenderHtmlAsync(Html, options: new ChromiumRenderOptions { RequestFilter = RequestFilters.PublicInternetOnly }, cancellationToken: Token));

        Assert.DoesNotContain("InternalSecret", text);
        Assert.Equal(0, server.RequestCount);
    }

    [Fact]
    public async Task Hosts_AllowsOnlyListedHosts()
    {
        var text = Text(await fixture.Require().RenderHtmlAsync(Html, options: new ChromiumRenderOptions { RequestFilter = RequestFilters.Hosts("127.0.0.1") }, cancellationToken: Token));

        Assert.Contains("FromStyleSheet", text);
        Assert.Contains("InternalSecret", text);
    }

    [Fact]
    public async Task RenderedUrl_IsLoadedButItsResourcesAreFiltered()
    {
        var text = Text(await fixture.Require().RenderUrlAsync(server.BaseUrl, new ChromiumRenderOptions { RequestFilter = RequestFilters.NoNetwork }, Token));

        Assert.Contains("MainPage", text);
        Assert.DoesNotContain("FromStyleSheet", text);
        Assert.Equal(1, server.RequestCount);
    }

    [Fact]
    public async Task FailingFilter_BlocksTheRequest()
    {
        var options = new ChromiumRenderOptions { RequestFilter = _ => throw new InvalidOperationException("filter failed") };

        var text = Text(await fixture.Require().RenderHtmlAsync(Html, options: options, cancellationToken: Token));

        Assert.DoesNotContain("InternalSecret", text);
        Assert.Equal(0, server.RequestCount);
    }

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("172.31.255.255", false)]
    [InlineData("172.32.0.1", true)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("8.8.8.8", true)]
    [InlineData("::1", false)]
    [InlineData("::", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("ff02::1", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("::ffff:8.8.8.8", true)]
    [InlineData("64:ff9b::a00:1", false)]
    [InlineData("2002:c0a8:0101::1", false)]
    [InlineData("2001:db8::1", false)]
    [InlineData("2606:4700:4700::1111", true)]
    public void IsPublicAddress_ClassifiesIPv4AndIPv6(string address, bool expected) =>
        Assert.Equal(expected, RequestFilters.IsPublicAddress(IPAddress.Parse(address)));

    [Theory]
    [InlineData("http://localhost/", false)]
    [InlineData("http://169.254.169.254/latest/meta-data/", false)]
    [InlineData("http://[::1]:8080/", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("ftp://8.8.8.8/", false)]
    [InlineData("data:text/plain,x", true)]
    [InlineData("https://8.8.8.8/", true)]
    public void PublicInternetOnly_DecidesByAddress(string url, bool expected) =>
        Assert.Equal(expected, RequestFilters.PublicInternetOnly(new Uri(url)));

    [Fact]
    public void Hosts_MatchesHostNamesExactly()
    {
        var filter = RequestFilters.Hosts("cdn.example.com");

        Assert.True(filter(new Uri("https://CDN.example.com/a.css")));
        Assert.False(filter(new Uri("https://evil.cdn.example.com/a.css")));
        Assert.False(filter(new Uri("https://cdn.example.com.evil.net/a.css")));
        Assert.False(filter(new Uri("file:///cdn.example.com")));
    }

    private static string Text(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return string.Join("\n", document.GetPages().Select(x => x.Text));
    }
}
