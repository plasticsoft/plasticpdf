#if !NETFRAMEWORK
using System.Formats.Asn1;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using PlasticPdf.Signing;

namespace PlasticPdf.Tests.Signing;

/// <summary>A local RFC 3161 time stamp authority, built with .NET's time stamp and CMS classes.</summary>
internal sealed class TestTimestampServer : IDisposable
{
    private const string TstInfoContentType = "1.2.840.113549.1.9.16.1.4";
    private const string SigningCertificateV2Oid = "1.2.840.113549.1.9.16.2.47";

    private readonly HttpListener listener = new();
    private readonly X509Certificate2 authority = TestCertificates.CreateSelfSigned("CN=PlasticPdf Test TSA", timeStamping: true);
    private readonly X509Certificate2[] extraCertificates;
    private int requestCount;

    /// <param name="extraCertificates">Certificates the token carries in addition, to make it large.</param>
    public TestTimestampServer(int extraCertificates = 0)
    {
        this.extraCertificates = Enumerable.Range(0, extraCertificates)
            .Select(i => TestCertificates.CreateSelfSigned($"CN=PlasticPdf Filler {i}"))
            .ToArray();

        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        Url = new Uri($"http://127.0.0.1:{port}/tsa/");
        listener.Prefixes.Add(Url.AbsoluteUri);
        listener.Start();
        _ = Task.Run(ServeAsync);
    }

    public Uri Url { get; }

    public X509Certificate2 Authority => authority;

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
            using var body = new MemoryStream();
            await context.Request.InputStream.CopyToAsync(body);

            var response = context.Request.ContentType == "application/timestamp-query"
                ? Respond(body.ToArray())
                : null;
            context.Response.StatusCode = response is null ? 400 : 200;
            context.Response.ContentType = "application/timestamp-reply";
            if (response is not null)
            {
                await context.Response.OutputStream.WriteAsync(response, 0, response.Length);
            }

            context.Response.Close();
        }
    }

    private byte[] Respond(byte[] requestBytes)
    {
        if (!Rfc3161TimestampRequest.TryDecode(requestBytes, out var request, out _))
        {
            throw new InvalidOperationException("The time stamp request could not be read.");
        }

        var info = new Rfc3161TimestampTokenInfo(
            policyId: new Oid("1.2.3.4.5"),
            hashAlgorithmId: request.HashAlgorithmId,
            messageHash: request.GetMessageHash(),
            serialNumber: new byte[] { 0x01, (byte)(Environment.TickCount & 0x7F) },
            timestamp: DateTimeOffset.UtcNow,
            nonce: request.GetNonce());

        var cms = new SignedCms(new ContentInfo(new Oid(TstInfoContentType), info.Encode()), detached: false);
        var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, authority)
        {
            IncludeOption = X509IncludeOption.EndCertOnly,
        };

        signer.SignedAttributes.Add(new AsnEncodedData(new Oid(SigningCertificateV2Oid), CmsSignature.EncodeSigningCertificateV2(authority)));
        signer.Certificates.AddRange(extraCertificates);
        cms.ComputeSignature(signer);

        // TimeStampResp: status "granted" and the token.
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                writer.WriteInteger(0);
            }

            writer.WriteEncodedValue(cms.Encode());
        }

        return writer.Encode();
    }
}
#endif
