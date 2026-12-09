using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Graphics.Colors;

namespace PlasticPdf.Chromium;

/// <summary>
/// A header or footer written in HTML and laid out by Chromium in the page margin.
/// </summary>
/// <remarks>
/// Placeholders: <c>{page}</c>, <c>{total-pages}</c>, <c>{date}</c>, <c>{title}</c> and <c>{url}</c>. Chromium lays the
/// template out without the page's stylesheets, so styles must be inline or in a <c>&lt;style&gt;</c> element of
/// the template, and images must be data URIs. The margin on that side must be large enough for the content.
/// <see cref="ChromiumRenderOptions.FirstPageNumber"/> does not apply to HTML headers and footers.
/// </remarks>
public sealed class HtmlHeaderFooter
{
    /// <summary>Creates an HTML header or footer.</summary>
    /// <param name="html">The HTML.</param>
    public HtmlHeaderFooter(string html) => Html = html ?? throw new ArgumentNullException(nameof(html));

    /// <summary>The HTML. See the remarks of the class for placeholders.</summary>
    public string Html { get; set; }

    /// <summary>Base font size in points. Default: 9.</summary>
    public double FontSize { get; set; } = 9;
}

/// <summary>
/// A header or footer of plain text, drawn with PlasticPdf's stamps after rendering: left, centered and right text
/// in the page margin.
/// </summary>
/// <remarks>
/// Placeholders: <c>{page}</c> (counted from <see cref="ChromiumRenderOptions.FirstPageNumber"/>),
/// <c>{total-pages}</c>, <c>{date}</c>, <c>{time}</c> and <c>{title}</c>.
/// </remarks>
public sealed class TextHeaderFooter
{
    /// <summary>Text at the left margin.</summary>
    public string? LeftText { get; set; }

    /// <summary>Text centered on the page.</summary>
    public string? CenterText { get; set; }

    /// <summary>Text at the right margin.</summary>
    public string? RightText { get; set; }

    /// <summary>One of the twelve Latin standard fonts. Default: Helvetica.</summary>
    public Standard14Font Font { get; set; } = Standard14Font.Helvetica;

    /// <summary>Font size in points. Default: 9.</summary>
    public double FontSize { get; set; } = 9;

    /// <summary>Text color. Default: black.</summary>
    public RGBColor Color { get; set; } = RGBColor.Black;
}
