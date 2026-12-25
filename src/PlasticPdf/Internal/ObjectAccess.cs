using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;

namespace PlasticPdf.Internal;

/// <summary>
/// Reads objects as they are after the changes made so far: from the pending update if an object was replaced or
/// added, otherwise from the document.
/// </summary>
/// <remarks>
/// <see cref="PdfIncrementalUpdateBuilder.TryGetObject"/> only has the objects of the update and of the cross-reference
/// table. In a damaged file, PdfPig finds further objects by searching the file; those come from the document.
/// </remarks>
internal sealed class ObjectAccess(PdfDocument document, PdfIncrementalUpdateBuilder builder)
{
    private const int MaxReferenceDepth = 32;

    public PdfDocument Document { get; } = document;

    public IToken Get(IndirectReference reference) =>
        builder.TryGetObject(reference, out var token) ? token : Document.Structure.GetObject(reference).Data;

    /// <summary>
    /// Follows indirect references; returns <c>null</c> for null, missing or damaged objects, and for references that go round in circles.
    /// </summary>
    public IToken? Resolve(IToken? token)
    {
        for (var depth = 0; token is IndirectReferenceToken reference; depth++)
        {
            if (depth > MaxReferenceDepth)
            {
                return null;
            }

            try
            {
                token = Get(reference.Data);
            }
            catch (Exception)
            {
                // PdfPig throws exceptions of many types for objects that are missing or damaged.
                return null;
            }
        }

        return token is NullToken ? null : token;
    }

    public T? Resolve<T>(IToken? token)
        where T : class, IToken => Resolve(token) as T;

    public T? Get<T>(DictionaryToken dictionary, NameToken key)
        where T : class, IToken => dictionary.TryGet(key, out var value) ? Resolve<T>(value) : null;

    public string? GetText(DictionaryToken dictionary, NameToken key) => dictionary.TryGet(key, out var value) ? ReadText(Resolve(value)) : null;

    /// <summary>The text of a literal or hexadecimal string, or <c>null</c> for any other token.</summary>
    public static string? ReadText(IToken? token) => token switch
    {
        StringToken text => text.Data,
        HexToken hex => new StringToken(hex.Bytes.ToArray()).Data, // HexToken.Data does not know the encoding.
        _ => null,
    };

    /// <summary>The content of a stream without its compression.</summary>
    public ReadOnlyMemory<byte> Decode(StreamToken stream) => stream.Decode(Document.Structure.FilterProvider, Document.Structure.TokenScanner);

    /// <summary>A rectangle with its corners in order, or <c>null</c> if the entry is none.</summary>
    public PdfRectangle? GetRectangle(DictionaryToken dictionary, NameToken key) =>
        dictionary.TryGet(key, out var value) ? ResolveRectangle(value) : null;

    public PdfRectangle? ResolveRectangle(IToken? token)
    {
        if (Resolve<ArrayToken>(token) is not { Length: 4 } array)
        {
            return null;
        }

        var values = array.Data.Select(x => Resolve<NumericToken>(x)?.Double ?? 0).ToArray();
        return new PdfRectangle(
            Math.Min(values[0], values[2]),
            Math.Min(values[1], values[3]),
            Math.Max(values[0], values[2]),
            Math.Max(values[1], values[3]));
    }

    /// <summary>
    /// Whether the update can have another version of the object. PdfPig can read more in damaged files than it can replace, and more
    /// than it can write, such as <c>nan</c> for a number.
    /// </summary>
    public bool CanReplace(IndirectReference reference)
    {
        if (!builder.TryGetObject(reference, out var token))
        {
            return false;
        }

        try
        {
            TokenWriter.Instance.WriteToken(token, Stream.Null);
            return true;
        }
        catch (PdfDocumentFormatException)
        {
            return false;
        }
    }

    public void Replace(IndirectReference reference, IToken token) => builder.ReplaceObject(reference, token);

    public IndirectReferenceToken Add(IToken token) => builder.AddObject(token);
}
