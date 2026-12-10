using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using PuppeteerSharp;

namespace PlasticPdf.Chromium.Internal;

/// <summary>
/// Intercepts the requests of a page: answers those for local files itself, and lets only those through that the
/// filter allows. The navigation to the document being rendered is always allowed; redirects from it are filtered
/// like any other request.
/// </summary>
internal sealed class RequestRouter
{
    private readonly IPage page;
    private readonly Func<Uri, bool>? filter;
    private readonly LocalContent? content;
    private readonly ConcurrentDictionary<string, byte> trusted = new(StringComparer.Ordinal);

    private RequestRouter(IPage page, Func<Uri, bool>? filter, LocalContent? content)
    {
        this.page = page;
        this.filter = filter;
        this.content = content;
    }

    /// <summary>Starts intercepting, if there is a filter or local content; otherwise returns <c>null</c>.</summary>
    public static async Task<RequestRouter?> InstallAsync(IPage page, Func<Uri, bool>? filter, LocalContent? content)
    {
        if (filter is null && content is null)
        {
            return null;
        }

        var router = new RequestRouter(page, filter, content);
        page.Request += router.OnRequest;
        await page.SetRequestInterceptionAsync(true).ConfigureAwait(false);
        return router;
    }

    /// <summary>Allows the main frame to navigate to the URL, whatever the filter says.</summary>
    public void Trust(Uri url) => trusted[Normalize(url)] = 0;

    private void OnRequest(object? sender, RequestEventArgs e) => _ = HandleAsync(e.Request);

    private async Task HandleAsync(IRequest request)
    {
        try
        {
            if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var uri))
            {
                await request.AbortAsync(RequestAbortErrorCode.BlockedByClient).ConfigureAwait(false);
                return;
            }

            // Local files are answered here; they are limited to the folder or zip file of the render.
            if (content is not null && LocalContent.IsLocal(uri))
            {
                await RespondLocalAsync(request, uri).ConfigureAwait(false);
                return;
            }

            if (await IsAllowedAsync(request, uri).ConfigureAwait(false))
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

    private async Task<bool> IsAllowedAsync(IRequest request, Uri uri)
    {
        if (filter is null || IsTrustedNavigation(request, uri))
        {
            return true;
        }

        try
        {
            return await Task.Run(() => filter(uri)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A filter that fails blocks the request.
            return false;
        }
    }

    private async Task RespondLocalAsync(IRequest request, Uri uri)
    {
        var isRead = request.Method == HttpMethod.Get || request.Method == HttpMethod.Head;
        var (found, data) = isRead
            ? await Task.Run(() => (content!.TryRead(uri, out var bytes), bytes)).ConfigureAwait(false)
            : (false, Array.Empty<byte>());

        await request.RespondAsync(new ResponseData
        {
            Status = !isRead ? HttpStatusCode.MethodNotAllowed : found ? HttpStatusCode.OK : HttpStatusCode.NotFound,
            ContentType = found ? LocalContent.ContentTypeOf(uri.AbsolutePath) : "text/plain",
            BodyData = found ? data : [],
        }).ConfigureAwait(false);
    }

    private bool IsTrustedNavigation(IRequest request, Uri uri) =>
        request.IsNavigationRequest
        && ReferenceEquals(request.Frame, page.MainFrame)
        && trusted.ContainsKey(Normalize(uri));

    private static string Normalize(Uri url) => url.GetComponents(UriComponents.AbsoluteUri & ~UriComponents.Fragment, UriFormat.UriEscaped);
}
