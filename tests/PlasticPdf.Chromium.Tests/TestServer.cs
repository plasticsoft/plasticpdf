using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PlasticPdf.Chromium.Tests;

/// <summary>A local HTTP server that answers with a page showing the request's headers and cookies.</summary>
internal sealed class TestServer : IDisposable
{
    private readonly HttpListener listener = new();
    private readonly Func<HttpListenerRequest, (int Status, string Body, string? Authenticate)> respond;
    private int requestCount;

    public TestServer(Func<HttpListenerRequest, (int Status, string Body, string? Authenticate)> respond)
    {
        this.respond = respond;
        var port = FreePort();
        BaseUrl = $"http://127.0.0.1:{port}/";
        listener.Prefixes.Add(BaseUrl);
        listener.Start();
        _ = Task.Run(ServeAsync);
    }

    public string BaseUrl { get; }

    /// <summary>How many requests the server has received.</summary>
    public int RequestCount => requestCount;

    public void Dispose() => listener.Close();

    private async Task ServeAsync()
    {
        while (listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync();
            }
            catch (Exception) when (!listener.IsListening)
            {
                return;
            }

            Interlocked.Increment(ref requestCount);
            var (status, body, authenticate) = respond(context.Request);
            var bytes = Encoding.UTF8.GetBytes(body);
            context.Response.StatusCode = status;
            context.Response.ContentType = context.Request.Url!.AbsolutePath.EndsWith(".css", StringComparison.Ordinal)
                ? "text/css; charset=utf-8"
                : "text/html; charset=utf-8";
            if (authenticate is not null)
            {
                context.Response.AddHeader("WWW-Authenticate", authenticate);
            }

            await context.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length);
            context.Response.Close();
        }
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }
}
