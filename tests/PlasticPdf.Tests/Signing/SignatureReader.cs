using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography.Pkcs;
using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.AcroForms.Fields;
using UglyToad.PdfPig.Tokens;

namespace PlasticPdf.Tests.Signing;

/// <summary>Reads signatures and what their fields show from a document.</summary>
internal static class SignatureReader
{
    public sealed record SignatureInDocument(long[] ByteRange, SignedCms Cms, string Dictionary);

    /// <summary>Reads every signature from the raw bytes: byte range, CMS over it, and the dictionary's text.</summary>
    public static IReadOnlyList<SignatureInDocument> ReadSignatures(byte[] pdf)
    {
        var text = Encoding.GetEncoding("ISO-8859-1").GetString(pdf);
        var result = new List<SignatureInDocument>();
        foreach (Match match in Regex.Matches(text, @"/ByteRange\s*\[\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s*\]"))
        {
            var range = Enumerable.Range(1, 4).Select(i => long.Parse(match.Groups[i].Value, CultureInfo.InvariantCulture)).ToArray();
            var hex = text.Substring((int)range[1] + 1, (int)(range[2] - range[1] - 2));
            var contents = Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();
            AsnDecoder.ReadEncodedValue(contents, AsnEncodingRules.BER, out _, out _, out var consumed);

            var signedBytes = new byte[range[1] + range[3]];
            Buffer.BlockCopy(pdf, 0, signedBytes, 0, (int)range[1]);
            Buffer.BlockCopy(pdf, (int)range[2], signedBytes, (int)range[1], (int)range[3]);

            var cms = new SignedCms(new ContentInfo(signedBytes), detached: true);
            cms.Decode(contents.AsSpan(0, consumed).ToArray());

            var start = text.LastIndexOf("obj", match.Index, StringComparison.Ordinal);
            var end = text.IndexOf("endobj", match.Index, StringComparison.Ordinal);
            result.Add(new SignatureInDocument(range, cms, text.Substring(start, end - start)));
        }

        return result;
    }

    public static string Hex(string text) => "<" + string.Concat(Encoding.ASCII.GetBytes(text).Select(x => x.ToString("X2", CultureInfo.InvariantCulture))) + ">";

    public static double[] Rectangle(AcroFieldBase field) => Numbers(field.Dictionary.Data["Rect"]);

    public static double[] Numbers(IToken token) => ((ArrayToken)token).Data.Select(x => Math.Round(((NumericToken)x).Double, 3)).ToArray();

    public static StreamToken AppearanceStream(PdfDocument document, AcroFieldBase field) => AppearanceStream(document, field.Dictionary);

    public static StreamToken AppearanceStream(PdfDocument document, DictionaryToken widget)
    {
        var appearances = (DictionaryToken)widget.Data["AP"];
        var reference = (IndirectReferenceToken)appearances.Data["N"];
        return (StreamToken)document.Structure.GetObject(reference.Data).Data;
    }

    public static string Appearance(PdfDocument document, AcroFieldBase field) => Appearance(document, field.Dictionary);

    public static string Appearance(PdfDocument document, DictionaryToken widget)
    {
        var stream = AppearanceStream(document, widget);
        return Encoding.ASCII.GetString(stream.Decode(document.Structure.FilterProvider).ToArray());
    }
}
