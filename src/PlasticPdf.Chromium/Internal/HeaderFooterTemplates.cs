using System.Globalization;

namespace PlasticPdf.Chromium.Internal;

/// <summary>Turns <see cref="HtmlHeaderFooter"/> into Chromium's header and footer templates.</summary>
internal static class HeaderFooterTemplates
{
    /// <summary>An empty template; without it Chromium prints its default date and title header.</summary>
    public const string Empty = "<span></span>";

    public static string ToTemplate(HtmlHeaderFooter? headerFooter, double marginLeftMillimeters, double marginRightMillimeters)
    {
        if (headerFooter is null)
        {
            return Empty;
        }

        var html = headerFooter.Html
            .Replace("{page}", "<span class=\"pageNumber\"></span>")
            .Replace("{total-pages}", "<span class=\"totalPages\"></span>")
            .Replace("{date}", "<span class=\"date\"></span>")
            .Replace("{title}", "<span class=\"title\"></span>")
            .Replace("{url}", "<span class=\"url\"></span>");

        // The template spans the whole paper width; the padding (top right bottom left) aligns it with the page content.
        return string.Format(
            CultureInfo.InvariantCulture,
            "<div style=\"width:100%;box-sizing:border-box;padding:0 {0}mm 0 {1}mm;font-size:{2}pt;" +
            "-webkit-print-color-adjust:exact;print-color-adjust:exact;\">{3}</div>",
            marginRightMillimeters,
            marginLeftMillimeters,
            headerFooter.FontSize,
            html);
    }
}
