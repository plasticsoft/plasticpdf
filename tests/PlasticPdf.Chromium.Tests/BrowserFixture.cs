using PlasticPdf.Chromium.Tests;

[assembly: AssemblyFixture(typeof(BrowserFixture))]

namespace PlasticPdf.Chromium.Tests;

/// <summary>
/// One renderer, and so one browser, for all tests. The browser is found or downloaded like in production; set
/// <c>PLASTICPDF_SKIP_CHROMIUM_TESTS=1</c> to skip the tests that need it.
/// </summary>
public sealed class BrowserFixture : IAsyncLifetime
{
    public static bool IsSkipped => Environment.GetEnvironmentVariable("PLASTICPDF_SKIP_CHROMIUM_TESTS") == "1";

    public ChromiumPdfRenderer Renderer { get; } = new();

    public async ValueTask InitializeAsync()
    {
        if (!IsSkipped)
        {
            // Starts (and if needed downloads) the browser once, outside the time limits of the tests.
            await Renderer.RenderHtmlAsync("<p>warm-up</p>");
        }
    }

    public ValueTask DisposeAsync() => Renderer.DisposeAsync();

    public ChromiumPdfRenderer Require()
    {
        Assert.SkipWhen(IsSkipped, "Chromium tests are disabled by PLASTICPDF_SKIP_CHROMIUM_TESTS.");
        return Renderer;
    }
}
