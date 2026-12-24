using UglyToad.PdfPig.Core;

namespace PlasticPdf.Stamping;

/// <summary>Horizontal position of a stamp on the page.</summary>
public enum HorizontalAlignment
{
    /// <summary>At the left edge.</summary>
    Left,

    /// <summary>Centered.</summary>
    Center,

    /// <summary>At the right edge.</summary>
    Right,
}

/// <summary>Vertical position of a stamp on the page.</summary>
public enum VerticalAlignment
{
    /// <summary>At the top edge.</summary>
    Top,

    /// <summary>Centered.</summary>
    Middle,

    /// <summary>At the bottom edge.</summary>
    Bottom,
}

/// <summary>
/// Something drawn onto existing pages, positioned relative to the page as the viewer shows it (alignment and
/// offsets take the page's rotation and crop box into account), or relative to an <see cref="Area"/> of the page,
/// such as a word PdfPig found.
/// </summary>
public abstract class Stamp
{
    private double opacity = 1;

    private protected Stamp()
    {
    }

    /// <summary>
    /// Horizontal alignment on the page or in the <see cref="Area"/>. Default: <see cref="Stamping.HorizontalAlignment.Center"/>.
    /// </summary>
    public HorizontalAlignment HorizontalAlignment { get; set; } = HorizontalAlignment.Center;

    /// <summary>
    /// Vertical alignment on the page or in the <see cref="Area"/>. Default: <see cref="Stamping.VerticalAlignment.Middle"/>.
    /// </summary>
    public VerticalAlignment VerticalAlignment { get; set; } = VerticalAlignment.Middle;

    /// <summary>Moves the stamp to the right (positive) or left (negative), in points.</summary>
    public double HorizontalOffset { get; set; }

    /// <summary>Moves the stamp up (positive) or down (negative), in points.</summary>
    public double VerticalOffset { get; set; }

    /// <summary>
    /// The part of the page the stamp is aligned in, instead of the whole page; <c>null</c> for the whole page.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The coordinates are those PdfPig gives letters, words and images: points, with the origin at the bottom left
    /// of the page as the viewer shows it. They are those of the page as it was opened, also if it was turned in the
    /// same edit. So a stamp can be put onto or next to text PdfPig found, for example
    /// <c>Area = word.BoundingBox</c> with <see cref="HorizontalAlignment"/> <see cref="Stamping.HorizontalAlignment.Center"/>.
    /// A rectangle without width and height is a point: the alignment says which side or corner of the stamp is put
    /// there.
    /// </para>
    /// <para>
    /// A rotated rectangle, such as a word in rotated text, rotates the stamp with it; alignment and offsets then
    /// follow its sides. The stamp's own <see cref="Rotation"/> is added.
    /// </para>
    /// </remarks>
    public PdfRectangle? Area { get; set; }

    /// <summary>Rotation around the stamp's center in degrees, counter-clockwise.</summary>
    public double Rotation { get; set; }

    /// <summary>Opacity from 0 (invisible) to 1 (opaque). Default: 1.</summary>
    public double Opacity
    {
        get => opacity;
        set => opacity = value is >= 0 and <= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The opacity must be between 0 and 1.");
    }

    /// <summary>Draws the stamp behind the existing page content instead of on top of it.</summary>
    public bool IsBehindContent { get; set; }
}
