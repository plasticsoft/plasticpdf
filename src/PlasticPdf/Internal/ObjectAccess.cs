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

    /// <summary>Follows indirect references; returns <c>null</c> for null or missing objects.</summary>
    public IToken? Resolve(IToken? token)
    {
        for (var depth = 0; token is IndirectReferenceToken reference; depth++)
        {
            if (depth > MaxReferenceDepth)
            {
                throw new InvalidOperationException("The document contains a cycle of indirect references.");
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

    public void Replace(IndirectReference reference, IToken token) => builder.ReplaceObject(reference, token);

    public IndirectReferenceToken Add(IToken token) => builder.AddObject(token);
}
