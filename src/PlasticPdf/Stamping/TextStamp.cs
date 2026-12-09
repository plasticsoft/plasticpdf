using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Graphics.Colors;

namespace PlasticPdf.Stamping;

/// <summary>A text stamp, for watermarks, headers, footers and page numbers.</summary>
public sealed class TextStamp : Stamp
{
    private double fontSize = 12;

    /// <summary>Creates a text stamp.</summary>
    /// <param name="text">The text; see <see cref="Text"/> for line breaks and placeholders.</param>
    public TextStamp(string text) => Text = text ?? throw new ArgumentNullException(nameof(text));

    /// <summary>
    /// The text. <c>\n</c> starts a new line. These placeholders are replaced on each page:
    /// <c>{page}</c> (page number), <c>{total-pages}</c>, <c>{date}</c> (<see cref="DateFormat"/>),
    /// <c>{time}</c> (<see cref="TimeFormat"/>) and <c>{title}</c> (the document title).
    /// </summary>
    public string Text { get; set; }

    /// <summary>
    /// One of the twelve Latin standard fonts, which every viewer has, so nothing needs to be embedded.
    /// Characters outside Windows-1252 are written as <c>?</c>. Default: Helvetica.
    /// </summary>
    public Standard14Font Font { get; set; } = Standard14Font.Helvetica;

    /// <summary>Font size in points. Default: 12.</summary>
    public double FontSize
    {
        get => fontSize;
        set => fontSize = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The font size must be positive.");
    }

    /// <summary>Text color. Default: black.</summary>
    public RGBColor Color { get; set; } = RGBColor.Black;

    /// <summary>Distance between baselines as a multiple of the font size. Default: 1.2.</summary>
    public double LineSpacing { get; set; } = 1.2;

    /// <summary>The number <c>{page}</c> shows on the first page of the document; following pages count up from it. Default: 1.</summary>
    public int FirstPageNumber { get; set; } = 1;

    /// <summary>Format of <c>{date}</c>. Default: <c>yyyy-MM-dd</c>.</summary>
    public string DateFormat { get; set; } = "yyyy-MM-dd";

    /// <summary>Format of <c>{time}</c>. Default: <c>HH:mm</c>.</summary>
    public string TimeFormat { get; set; } = "HH:mm";
}
