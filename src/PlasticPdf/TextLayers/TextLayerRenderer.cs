using PlasticPdf.Internal;
using PlasticPdf.Stamping;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics.Operations;
using UglyToad.PdfPig.Graphics.Operations.SpecialGraphicsState;
using UglyToad.PdfPig.Graphics.Operations.TextObjects;
using UglyToad.PdfPig.Graphics.Operations.TextPositioning;
using UglyToad.PdfPig.Graphics.Operations.TextShowing;
using UglyToad.PdfPig.Graphics.Operations.TextState;
using UglyToad.PdfPig.Tokens;

namespace PlasticPdf.TextLayers;

/// <summary>
/// Writes text layers with PdfPig's content stream operations. Every word is scaled to its area and written in text
/// rendering mode 3, neither filled nor stroked. The fonts are shared by all pages of an edit.
/// </summary>
internal sealed class TextLayerRenderer(ObjectAccess objects)
{
    private readonly List<TextLayerFont> fonts = [];
    private IndirectReferenceToken? fontDescriptor;

    /// <summary>Adds the words to the page.</summary>
    /// <param name="page">The page.</param>
    /// <param name="words">The words in reading order.</param>
    /// <param name="toUserSpace">Maps the coordinates of the words' areas to the page's user space.</param>
    public void Apply(EditablePage page, IEnumerable<TextLayerWord> words, TransformationMatrix toUserSpace)
    {
        var encodedWords = words.Where(x => x.Area.Width > 0 && GetFontSize(x.Area) > 0).Select(Encode).Where(x => x.Runs.Count > 0).ToList();
        if (encodedWords.Count == 0)
        {
            return;
        }

        fontDescriptor ??= objects.Add(TextLayerFont.CreateDescriptor());
        var fontNames = encodedWords.SelectMany(x => x.Runs).Select(x => x.Font).Distinct()
            .ToDictionary(x => x, x => page.AddResource("Font", "PlasticF", x.Write(objects, fontDescriptor)));

        var operations = new List<IGraphicsStateOperation>
        {
            Push.Value,
            BeginText.Value,
            new SetTextRenderingMode(TextRenderingMode.Neither),
        };

        foreach (var word in encodedWords)
        {
            var size = GetFontSize(word.Area);
            var matrix = TransformationMatrix.GetTranslationMatrix(0, TextLayerFont.Descent * size)
                .Multiply(TransformationMatrix.GetRotationMatrix(StampRenderer.GetRotation(word.Area)))
                .Multiply(TransformationMatrix.GetTranslationMatrix(word.Area.BottomLeft.X, word.Area.BottomLeft.Y))
                .Multiply(toUserSpace);

            operations.Add(new SetHorizontalScaling(Math.Round(100 * word.Area.Width / (word.Width * size), 3)));
            operations.Add(new SetTextMatrix(
            [
                Math.Round(matrix.A, 5), Math.Round(matrix.B, 5), Math.Round(matrix.C, 5), Math.Round(matrix.D, 5),
                Math.Round(matrix.E, 2), Math.Round(matrix.F, 2),
            ]));

            foreach (var (font, codes) in word.Runs)
            {
                operations.Add(new SetFontAndSize(fontNames[font], size));
                operations.Add(new ShowText(codes.ToArray()));
            }
        }

        operations.Add(EndText.Value);
        operations.Add(Pop.Value);

        // In front of the existing content, the layer does not depend on the graphics state that content leaves behind.
        page.AddContent(StampRenderer.Write(operations), behindExistingContent: true);
    }

    /// <summary>The font size with which the letters are as high as the area.</summary>
    private static double GetFontSize(PdfRectangle area) => Math.Round(area.Height / TextLayerFont.Height, 2);

    /// <summary>
    /// Encodes the word followed by a space, so that the words can be told apart in the extracted text. The width is that
    /// of the word without this space, for a font size of 1.
    /// </summary>
    private EncodedWord Encode(TextLayerWord word)
    {
        var runs = new List<(TextLayerFont Font, List<byte> Codes)>();
        var width = 0.0;
        foreach (var part in Split(GetCodePoints(word.Text)))
        {
            var font = GetFont(part.Distinct().ToList());
            var codes = part.Select(font.GetCode).ToList();
            width += codes.Sum(font.GetWidth);
            runs.Add((font, codes));
        }

        if (runs.Count > 0)
        {
            runs[runs.Count - 1].Codes.Add(TextLayerFont.Space);
        }

        return new EncodedWord(word.Area, runs, width);
    }

    /// <summary>Splits text that has more different characters than a font can have. Other text is a single part.</summary>
    private static IEnumerable<List<int>> Split(IEnumerable<int> codePoints)
    {
        var part = new List<int>();
        var characters = new HashSet<int>();
        foreach (var codePoint in codePoints)
        {
            if (characters.Add(codePoint) && characters.Count > TextLayerFont.Capacity)
            {
                yield return part;
                part = [];
                characters = [codePoint];
            }

            part.Add(codePoint);
        }

        if (part.Count > 0)
        {
            yield return part;
        }
    }

    /// <summary>
    /// A font for all the characters, with as few new ones as possible. A word is not written with several fonts, because
    /// PDFium, and so Chrome, ignores a piece of text that is a single character its substitute for the font lacks.
    /// </summary>
    private TextLayerFont GetFont(IReadOnlyCollection<int> codePoints)
    {
        TextLayerFont? best = null;
        var fewest = int.MaxValue;
        foreach (var font in fonts)
        {
            if (font.CountMissing(codePoints) is { } missing && missing < fewest)
            {
                (best, fewest) = (font, missing);
            }
        }

        if (best is null)
        {
            best = new TextLayerFont();
            fonts.Add(best);
        }

        return best;
    }

    /// <summary>
    /// The characters of a text with single spaces between its parts. White space, control characters and halves of
    /// surrogate pairs separate the parts.
    /// </summary>
    internal static IEnumerable<int> GetCodePoints(string text)
    {
        var (hasCharacters, isSeparated) = (false, false);
        for (var i = 0; i < text.Length; i++)
        {
            var isPair = char.IsSurrogatePair(text, i);
            if (!isPair && (char.IsWhiteSpace(text[i]) || char.IsControl(text[i]) || char.IsSurrogate(text[i])))
            {
                isSeparated = hasCharacters;
                continue;
            }

            if (isSeparated)
            {
                yield return TextLayerFont.Space;
            }

            yield return isPair ? char.ConvertToUtf32(text, i++) : text[i];
            (hasCharacters, isSeparated) = (true, false);
        }
    }

    private sealed record EncodedWord(PdfRectangle Area, List<(TextLayerFont Font, List<byte> Codes)> Runs, double Width);
}
