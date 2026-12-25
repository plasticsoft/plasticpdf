using System.Collections.Concurrent;
using UglyToad.PdfPig.Fonts;
using UglyToad.PdfPig.Fonts.AdobeFontMetrics;
using UglyToad.PdfPig.Fonts.Encodings;
using UglyToad.PdfPig.Fonts.Standard14Fonts;

namespace PlasticPdf.Stamping;

/// <summary>
/// Encodes and measures text for a standard font with WinAnsiEncoding, using PdfPig's font metrics, encoding and
/// glyph list.
/// </summary>
internal sealed class StandardFontText
{
    private static readonly ConcurrentDictionary<Standard14Font, StandardFontText> Cache = new();
    private static readonly Lazy<Dictionary<char, byte>> UnicodeToWinAnsi = new(BuildWinAnsiMap);

    private readonly AdobeFontMetrics metrics;

    private StandardFontText(Standard14Font font)
    {
        if (font is Standard14Font.Symbol or Standard14Font.ZapfDingbats)
        {
            throw new NotSupportedException($"{font} has no Latin characters; use one of the other standard fonts.");
        }

        metrics = Standard14.GetAdobeFontMetrics(font);
    }

    public string PostScriptName => metrics.FontName;

    public static StandardFontText Get(Standard14Font font) => Cache.GetOrAdd(font, x => new StandardFontText(x));

    /// <summary>Whether <see cref="Encode"/> keeps all characters of a text.</summary>
    public static bool CanEncode(string text) => text.All(UnicodeToWinAnsi.Value.ContainsKey);

    /// <summary>Encodes text as WinAnsi codes; characters the encoding does not have become <c>?</c>.</summary>
    public byte[] Encode(string text)
    {
        var map = UnicodeToWinAnsi.Value;
        var codes = new byte[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            codes[i] = map.TryGetValue(text[i], out var code) ? code : (byte)'?';
        }

        return codes;
    }

    public double Width(byte[] codes, double fontSize)
    {
        double width = 0;
        foreach (var code in codes)
        {
            var name = WinAnsiEncoding.Instance.GetName(code);
            if (metrics.CharacterMetrics.TryGetValue(name, out var glyph))
            {
                width += glyph.Width.X;
            }
        }

        return width * fontSize / 1000;
    }

    public double Ascent(double fontSize) => metrics.Ascender * fontSize / 1000;

    public double Descent(double fontSize) => -metrics.Descender * fontSize / 1000;

    public double CapHeight(double fontSize) => metrics.CapHeight * fontSize / 1000;

    /// <summary>The distance of lines in form fields: the height of the font's bounding box.</summary>
    public double LineHeight(double fontSize) => metrics.BoundingBox.Height * fontSize / 1000;

    /// <summary>The height of the tallest characters, capital letters with accents. <see cref="Ascent"/> is only that of letters without.</summary>
    public double Top(double fontSize) => metrics.BoundingBox.Top * fontSize / 1000;

    private static Dictionary<char, byte> BuildWinAnsiMap()
    {
        var map = new Dictionary<char, byte>();
        foreach (var (code, name) in WinAnsiEncoding.Instance.CodeToNameMap.OrderBy(x => x.Key))
        {
            var unicode = GlyphList.AdobeGlyphList.NameToUnicode(name);
            if (unicode is { Length: 1 } && code is > 0 and < 256)
            {
                map.TryAdd(unicode[0], (byte)code);
            }
        }

        // The no-break space and the soft hyphen have the glyph names of the space and the hyphen. All unused codes have the
        // bullet, but only one of them is meant for it (ISO 32000-2, D.2).
        map['\u00A0'] = 0xA0;
        map['\u00AD'] = 0xAD;
        map['\u2022'] = 0x95;
        return map;
    }
}
