using System.Net;
using System.Net.Sockets;

namespace PlasticPdf.Chromium;

/// <summary>
/// Ready-made filters for <see cref="ChromiumRenderOptions.RequestFilter"/>, which decide what a page may load while
/// it is rendered.
/// </summary>
/// <remarks>
/// HTML from users can reference any address: images, style sheets, fonts and frames are loaded by the browser even
/// with JavaScript turned off, and what they return ends up in the PDF. Without a filter, HTML such as
/// <c>&lt;iframe src="http://169.254.169.254/"&gt;</c> can read internal services and cloud metadata into the PDF
/// (server-side request forgery). Render untrusted HTML with <see cref="NoNetwork"/>, or at least with
/// <see cref="PublicInternetOnly"/>, and turn off JavaScript.
/// </remarks>
public static class RequestFilters
{
    private static readonly string[] InlineSchemes = ["data", "blob", "about"];

    /// <summary>
    /// Allows no network or file access at all, only <c>data:</c>, <c>blob:</c> and <c>about:</c> URLs. The safest
    /// choice for untrusted HTML; resources must then be embedded, for example as data URIs. Local files PlasticPdf
    /// serves the page (from the folder of the render, <see cref="ChromiumRenderOptions.LocalRoot"/> or its zip file)
    /// stay available.
    /// </summary>
    public static Func<Uri, bool> NoNetwork { get; } = IsInline;

    /// <summary>
    /// Allows <c>http</c> and <c>https</c> only to hosts whose addresses are all on the public internet, plus inline
    /// URLs. Blocks loopback, private, link-local (including cloud metadata services at 169.254.169.254), shared,
    /// multicast and reserved addresses of IPv4 and IPv6. Host names are resolved before the decision.
    /// </summary>
    /// <remarks>
    /// The browser resolves the host name again when it connects, so a name whose DNS answer changes in between
    /// (DNS rebinding) is not caught. Use <see cref="NoNetwork"/> or <see cref="Hosts"/> where that matters.
    /// </remarks>
    public static Func<Uri, bool> PublicInternetOnly { get; } = uri =>
    {
        if (IsInline(uri))
        {
            return true;
        }

        if (!IsHttp(uri))
        {
            return false;
        }

        try
        {
            var addresses = uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6
                ? [IPAddress.Parse(uri.DnsSafeHost)]
                : Dns.GetHostAddresses(uri.DnsSafeHost);
            return addresses.Length > 0 && addresses.All(IsPublicAddress);
        }
        catch (Exception ex) when (ex is SocketException or FormatException or ArgumentException)
        {
            return false;
        }
    };

    /// <summary>Allows <c>http</c> and <c>https</c> only to the given host names (exact, case-insensitive), plus inline URLs.</summary>
    /// <param name="hosts">Host names or IP addresses, for example <c>cdn.example.com</c>.</param>
    /// <returns>The filter.</returns>
    public static Func<Uri, bool> Hosts(params string[] hosts)
    {
        if (hosts is null)
        {
            throw new ArgumentNullException(nameof(hosts));
        }

        var allowed = new HashSet<string>(hosts.Select(x => x.Trim().TrimEnd('.')), StringComparer.OrdinalIgnoreCase);
        return uri => IsInline(uri) || (IsHttp(uri) && allowed.Contains(uri.IdnHost.TrimEnd('.')));
    }

    /// <summary>Whether an address belongs to the public internet, as opposed to local, private or reserved ranges.</summary>
    /// <param name="address">An IPv4 or IPv6 address.</param>
    /// <returns><c>true</c> for public addresses.</returns>
    public static bool IsPublicAddress(IPAddress address)
    {
        if (address is null)
        {
            throw new ArgumentNullException(nameof(address));
        }

        if (address.IsIPv4MappedToIPv6)
        {
            return IsPublicAddress(address.MapToIPv4());
        }

        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return !(b[0] == 0                                   // 0.0.0.0/8 "this network"
                || b[0] == 10                                    // 10.0.0.0/8 private
                || (b[0] == 100 && (b[1] & 0xC0) == 64)          // 100.64.0.0/10 shared (carrier-grade NAT)
                || b[0] == 127                                   // 127.0.0.0/8 loopback
                || (b[0] == 169 && b[1] == 254)                  // 169.254.0.0/16 link-local, cloud metadata
                || (b[0] == 172 && (b[1] & 0xF0) == 16)          // 172.16.0.0/12 private
                || (b[0] == 192 && b[1] == 0 && b[2] == 0)       // 192.0.0.0/24 protocol assignments
                || (b[0] == 192 && b[1] == 0 && b[2] == 2)       // 192.0.2.0/24 documentation
                || (b[0] == 192 && b[1] == 168)                  // 192.168.0.0/16 private
                || (b[0] == 198 && (b[1] & 0xFE) == 18)          // 198.18.0.0/15 benchmarking
                || (b[0] == 198 && b[1] == 51 && b[2] == 100)    // 198.51.100.0/24 documentation
                || (b[0] == 203 && b[1] == 0 && b[2] == 113)     // 203.0.113.0/24 documentation
                || b[0] >= 224);                                 // multicast, reserved, broadcast
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return false;
        }

        if (address.Equals(IPAddress.IPv6Loopback) || address.Equals(IPAddress.IPv6Any)
            || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast
            || (b[0] & 0xFE) == 0xFC                                         // fc00::/7 unique local
            || (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8) // 2001:db8::/32 documentation
            || (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00)) // 2001::/32 Teredo
        {
            return false;
        }

        // Addresses that carry an IPv4 address: NAT64 (64:ff9b::/96) and 6to4 (2002::/16).
        if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && b.Skip(4).Take(8).All(x => x == 0))
        {
            return IsPublicAddress(new IPAddress(b.Skip(12).Take(4).ToArray()));
        }

        if (b[0] == 0x20 && b[1] == 0x02)
        {
            return IsPublicAddress(new IPAddress(b.Skip(2).Take(4).ToArray()));
        }

        // ::/96 (IPv4-compatible, deprecated) and the rest of ::/8 are reserved.
        return b[0] != 0;
    }

    private static bool IsInline(Uri uri) => InlineSchemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase);

    private static bool IsHttp(Uri uri) => uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;
}
