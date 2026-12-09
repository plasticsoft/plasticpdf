using System.Globalization;

namespace PlasticPdf.Chromium;

/// <summary>A paper size in portrait orientation; see <see cref="ChromiumRenderOptions.Orientation"/> for landscape.</summary>
public sealed class PaperSize : IEquatable<PaperSize>
{
    private const double MillimetersPerInch = 25.4;
    private const double PointsPerInch = 72;

    private PaperSize(double widthMillimeters, double heightMillimeters, string name)
    {
        if (widthMillimeters <= 0 || heightMillimeters <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(widthMillimeters), "Width and height must be positive.");
        }

        WidthMillimeters = widthMillimeters;
        HeightMillimeters = heightMillimeters;
        Name = name;
    }

    /// <summary>ISO A0, 841 × 1189 mm.</summary>
    public static PaperSize A0 { get; } = new(841, 1189, "A0");

    /// <summary>ISO A1, 594 × 841 mm.</summary>
    public static PaperSize A1 { get; } = new(594, 841, "A1");

    /// <summary>ISO A2, 420 × 594 mm.</summary>
    public static PaperSize A2 { get; } = new(420, 594, "A2");

    /// <summary>ISO A3, 297 × 420 mm.</summary>
    public static PaperSize A3 { get; } = new(297, 420, "A3");

    /// <summary>ISO A4, 210 × 297 mm.</summary>
    public static PaperSize A4 { get; } = new(210, 297, "A4");

    /// <summary>ISO A5, 148 × 210 mm.</summary>
    public static PaperSize A5 { get; } = new(148, 210, "A5");

    /// <summary>ISO A6, 105 × 148 mm.</summary>
    public static PaperSize A6 { get; } = new(105, 148, "A6");

    /// <summary>ISO B4, 250 × 353 mm.</summary>
    public static PaperSize B4 { get; } = new(250, 353, "B4");

    /// <summary>ISO B5, 176 × 250 mm.</summary>
    public static PaperSize B5 { get; } = new(176, 250, "B5");

    /// <summary>US Letter, 8.5 × 11 in.</summary>
    public static PaperSize Letter { get; } = new(8.5 * MillimetersPerInch, 11 * MillimetersPerInch, "Letter");

    /// <summary>US Legal, 8.5 × 14 in.</summary>
    public static PaperSize Legal { get; } = new(8.5 * MillimetersPerInch, 14 * MillimetersPerInch, "Legal");

    /// <summary>Tabloid, 11 × 17 in.</summary>
    public static PaperSize Tabloid { get; } = new(11 * MillimetersPerInch, 17 * MillimetersPerInch, "Tabloid");

    /// <summary>Ledger, 17 × 11 in.</summary>
    public static PaperSize Ledger { get; } = new(17 * MillimetersPerInch, 11 * MillimetersPerInch, "Ledger");

    /// <summary>Width in millimeters.</summary>
    public double WidthMillimeters { get; }

    /// <summary>Height in millimeters.</summary>
    public double HeightMillimeters { get; }

    /// <summary>Width in PDF points (1/72 inch).</summary>
    public double WidthPoints => WidthMillimeters / MillimetersPerInch * PointsPerInch;

    /// <summary>Height in PDF points (1/72 inch).</summary>
    public double HeightPoints => HeightMillimeters / MillimetersPerInch * PointsPerInch;

    /// <summary>The name of a predefined size, or "Custom".</summary>
    public string Name { get; }

    /// <summary>A custom size in millimeters.</summary>
    public static PaperSize FromMillimeters(double width, double height) => new(width, height, "Custom");

    /// <summary>A custom size in centimeters.</summary>
    public static PaperSize FromCentimeters(double width, double height) => new(width * 10, height * 10, "Custom");

    /// <summary>A custom size in inches.</summary>
    public static PaperSize FromInches(double width, double height) => new(width * MillimetersPerInch, height * MillimetersPerInch, "Custom");

    /// <summary>A custom size in PDF points (1/72 inch).</summary>
    public static PaperSize FromPoints(double width, double height) =>
        new(width / PointsPerInch * MillimetersPerInch, height / PointsPerInch * MillimetersPerInch, "Custom");

    /// <summary>A custom size in CSS pixels (1/96 inch).</summary>
    public static PaperSize FromPixels(double width, double height) =>
        new(width / 96 * MillimetersPerInch, height / 96 * MillimetersPerInch, "Custom");

    /// <inheritdoc />
    public bool Equals(PaperSize? other) =>
        other is not null && Math.Abs(other.WidthMillimeters - WidthMillimeters) < 0.01 && Math.Abs(other.HeightMillimeters - HeightMillimeters) < 0.01;

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as PaperSize);

    /// <inheritdoc />
    public override int GetHashCode() => (Math.Round(WidthMillimeters, 2), Math.Round(HeightMillimeters, 2)).GetHashCode();

    /// <inheritdoc />
    public override string ToString() =>
        string.Format(CultureInfo.InvariantCulture, "{0} ({1:0.#} × {2:0.#} mm)", Name, WidthMillimeters, HeightMillimeters);
}
