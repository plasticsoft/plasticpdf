using System.Globalization;
using PlasticPdf.Internal;
using UglyToad.PdfPig.Fonts;
using UglyToad.PdfPig.Fonts.AdobeFontMetrics;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Tokens;

namespace PlasticPdf.TextLayers;

/// <summary>
/// A font for text that is not drawn. It has an encoding of its own: every character gets the next free code and is
/// identified by its glyph name, from which readers get the Unicode value (Adobe Glyph List Specification). So the font
/// can have characters of all scripts, and nothing has to be embedded.
/// </summary>
internal sealed class TextLayerFont
{
    /// <summary>The code of the space, the same in every font.</summary>
    public const byte Space = 32;

    /// <summary>How many different characters a font can have, not counting the space.</summary>
    public const int Capacity = 255 - Space;

    // Arial has the widths of Helvetica but is not one of the 14 standard fonts. For those, some readers (pdfminer) use
    // their own widths, which they only have for some characters, instead of the ones in the document.
    private const string FontName = "ArialMT";

    private static readonly AdobeFontMetrics Metrics = Standard14.GetAdobeFontMetrics(Standard14Font.Helvetica);

    private readonly Dictionary<int, byte> codes = [];
    private readonly List<(string Name, double Width)> glyphs = [];
    private IndirectReferenceToken? reference;

    public TextLayerFont() => GetCode(Space);

    /// <summary>The height of the letters from the bottom of a g to the top of an h, for a font size of 1.</summary>
    public static double Height => (Metrics.Ascender - Metrics.Descender) / 1000;

    /// <summary>How far letters reach below the baseline, for a font size of 1.</summary>
    public static double Descent => -Metrics.Descender / 1000;

    /// <summary>How many of the characters the font does not have yet; <c>null</c> if it has no room for them.</summary>
    public int? CountMissing(IEnumerable<int> codePoints)
    {
        var missing = codePoints.Count(x => !codes.ContainsKey(x));
        return glyphs.Count + missing <= Capacity + 1 ? missing : null;
    }

    /// <summary>The code of a character. A character the font does not have yet gets the next free one.</summary>
    public byte GetCode(int codePoint)
    {
        if (!codes.TryGetValue(codePoint, out var code))
        {
            var name = GetAdobeName(codePoint)
                ?? (codePoint <= 0xFFFF ? "uni" : "u") + codePoint.ToString("X4", CultureInfo.InvariantCulture);

            // Characters Helvetica does not have get about their usual width: East Asian ones fill a square.
            var width = Metrics.CharacterMetrics.TryGetValue(name, out var glyph) ? glyph.Width.X
                : codePoint >= 0x2E80 ? 1000
                : 600;

            code = (byte)(Space + glyphs.Count);
            glyphs.Add((name, width));
            codes.Add(codePoint, code);
        }

        return code;
    }

    /// <summary>The width of a character for a font size of 1.</summary>
    public double GetWidth(byte code) => glyphs[code - Space].Width / 1000;

    /// <summary>
    /// Whether the character has a name in the Adobe Glyph List. PDF/A levels A and U accept such names as Unicode
    /// mapping, but not the names made of the character's number, which readers understand as well.
    /// </summary>
    public static bool HasAdobeName(int codePoint) => GetAdobeName(codePoint) is not null;

    /// <summary>Writes the font with the characters it has so far.</summary>
    public IndirectReferenceToken Write(ObjectAccess objects, IndirectReferenceToken descriptor)
    {
        var font = new DictionaryToken(new Dictionary<NameToken, IToken>
        {
            [NameToken.Type] = NameToken.Font,
            [NameToken.Subtype] = NameToken.Type1,
            [NameToken.BaseFont] = NameToken.Create(FontName),
            [NameToken.FirstChar] = new NumericToken(Space),
            [NameToken.LastChar] = new NumericToken(Space + glyphs.Count - 1),
            [NameToken.Widths] = new ArrayToken(glyphs.Select(x => (IToken)new NumericToken(x.Width)).ToList()),
            [NameToken.FontDescriptor] = descriptor,
            [NameToken.Encoding] = new DictionaryToken(new Dictionary<NameToken, IToken>
            {
                [NameToken.Type] = NameToken.Encoding,
                [NameToken.Differences] = new ArrayToken([new NumericToken(Space), .. glyphs.Select(x => NameToken.Create(x.Name))]),
            }),
        });

        if (reference is null)
        {
            reference = objects.Add(font);
        }
        else
        {
            objects.Replace(reference.Data, font);
        }

        return reference;
    }

    /// <summary>
    /// The font descriptor, the same for all fonts. PDF only leaves it out for the 14 standard fonts, and readers take
    /// the height of the letters from it.
    /// </summary>
    public static DictionaryToken CreateDescriptor() => new(new Dictionary<NameToken, IToken>
    {
        [NameToken.Type] = NameToken.FontDescriptor,
        [NameToken.FontName] = NameToken.Create(FontName),
        [NameToken.Flags] = new NumericToken(32), // nonsymbolic
        [NameToken.FontBbox] = new ArrayToken(
        [
            new NumericToken(Metrics.BoundingBox.Left),
            new NumericToken(Metrics.BoundingBox.Bottom),
            new NumericToken(Metrics.BoundingBox.Right),
            new NumericToken(Metrics.BoundingBox.Top),
        ]),
        [NameToken.ItalicAngle] = new NumericToken(Metrics.ItalicAngle),
        [NameToken.Ascent] = new NumericToken(Metrics.Ascender),
        [NameToken.Descent] = new NumericToken(Metrics.Descender),
        [NameToken.CapHeight] = new NumericToken(Metrics.CapHeight),
        [NameToken.StemV] = new NumericToken(Metrics.VerticalStemWidth),
    });

    private static string? GetAdobeName(int codePoint)
    {
        // For these characters, PdfPig's glyph list has names of TeX fonts, for example ceilingleftbig. They are not in
        // the Adobe Glyph List, so other readers do not know them.
        if (codePoint is 0x1D40 or 0x21A9 or 0x21AA or 0x21BD or 0x21C1 or 0x2210 or 0x2216 or 0x228E or 0x2294
            or 0x22C2 or 0x22C3 or (>= 0x2308 and <= 0x230B))
        {
            return null;
        }

        var name = GlyphList.AdobeGlyphList.UnicodeCodePointToName(codePoint);
        return name == GlyphList.NotDefined ? null : name;
    }
}
