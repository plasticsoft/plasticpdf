using System.Collections.Concurrent;
using PuppeteerSharp;

namespace PlasticPdf.Chromium.Internal;

/// <summary>
/// Intercepts the requests of a page and lets only those through that the filter allows. The navigation to the
/// document being rendered is always allowed; redirects from it are filtered like any other request.
/// </summary>
internal sealed class RequestGate
{
    private readonly IPage page;
    private readonly Func<Uri, bool> filter;
    private readonly ConcurrentDictionary<string, byte> trusted = new(StringComparer.Ordinal);

    private RequestGate(IPage page, Func<Uri, bool> filter)
    {
        this.page = page;
        this.filter = filter;
    }

    public static async Task<RequestGate> InstallAsync(IPage page, Func<Uri, bool> filter)
    {
        var gate = new RequestGate(page, filter);
        page.Request += gate.OnRequest;
        await page.SetRequestInterceptionAsync(true).ConfigureAwait(false);
        return gate;
    }

    /// <summary>Allows the main frame to navigate to the URL, whatever the filter says.</summary>
    public void Trust(Uri url) => trusted[Normalize(url)] = 0;

    private void OnRequest(object? sender, RequestEventArgs e) => _ = DecideAsync(e.Request);

    private async Task DecideAsync(IRequest request)
    {
        bool allowed;
        try
        {
            allowed = IsTrustedNavigation(request)
                || (Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) && await Task.Run(() => filter(uri)).ConfigureAwait(false));
        }
        catch (Exception)
        {
            // A filter that fails blocks the request.
            allowed = false;
        }

        try
        {
            if (allowed)
            {
                await request.ContinueAsync().ConfigureAwait(false);
            }
            else
            {
                await request.AbortAsync(RequestAbortErrorCode.BlockedByClient).ConfigureAwait(false);
            }
        }
        catch (Exception) when (page.IsClosed)
        {
            // The render ended or was cancelled while the request was pending.
        }
        catch (PuppeteerException)
        {
            // The request was already handled or its frame went away.
        }
    }

    private bool IsTrustedNavigation(IRequest request) =>
        request.IsNavigationRequest
        && ReferenceEquals(request.Frame, page.MainFrame)
        && Uri.TryCreate(request.Url, UriKind.Absolute, out var uri)
        && trusted.ContainsKey(Normalize(uri));

    private static string Normalize(Uri url) => url.GetComponents(UriComponents.AbsoluteUri & ~UriComponents.Fragment, UriFormat.UriEscaped);
}
