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

    /// <summary>Follows indirect references; returns <c>null</c> for null or missing objects, and for references that go round in circles.</summary>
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
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        return token is NullToken ? null : token;
    }

    public T? Resolve<T>(IToken? token)
        where T : class, IToken => Resolve(token) as T;

    public T? Get<T>(DictionaryToken dictionary, NameToken key)
        where T : class, IToken => dictionary.TryGet(key, out var value) ? Resolve<T>(value) : null;

    /// <summary>The text of an entry, whether it is written as a literal or a hexadecimal string.</summary>
    public string? GetText(DictionaryToken dictionary, NameToken key) =>
        dictionary.TryGet(key, out var value)
            ? Resolve(value) switch
            {
                StringToken text => text.Data,
                HexToken hex => hex.Data,
                _ => null,
            }
            : null;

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

    /// <summary>Whether <see cref="Replace"/> accepts the object. In a damaged file, it does not accept all that can be read.</summary>
    public bool CanReplace(IndirectReference reference) => builder.TryGetObject(reference, out _);

    public void Replace(IndirectReference reference, IToken token) => builder.ReplaceObject(reference, token);

    public IndirectReferenceToken Add(IToken token) => builder.AddObject(token);
}
