using UglyToad.PdfPig.Core;

namespace PlasticPdf.TextLayers;

/// <summary>A word of a text layer, for example one an OCR engine recognized, see <see cref="PdfEditor.AddTextLayer"/>.</summary>
/// <param name="Text">The text. It may also be a whole line, if the OCR engine does not give single words.</param>
/// <param name="Area">
/// Where the word is on the page. It should be as high as the line, from the bottom of a g to the top of an h, even if
/// the word has no such letters, as the height gives the size of the text. The coordinates are those PdfPig gives
/// letters, words and images: points, with the origin at the bottom left of the page as the viewer shows it. The text
/// runs along the bottom side, so a rotated rectangle is a word in rotated text.
/// </param>
public sealed record TextLayerWord(string Text, PdfRectangle Area);
