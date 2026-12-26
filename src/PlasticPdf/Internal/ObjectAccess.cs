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
/// <param name="document">The document.</param>
/// <param name="builder">The update.</param>
/// <param name="ignoresDamage">
/// Whether objects that PdfPig cannot read count as missing. This is only for exchanging the values of fields. Other changes would write
/// objects that lack this content, although other software may be able to read it.
/// </param>
/// <param name="known">The objects that another access to the same document and update knows.</param>
internal sealed class ObjectAccess(
    PdfDocument document, PdfIncrementalUpdateBuilder builder, bool ignoresDamage = false, Dictionary<IndirectReference, IToken>? known = null)
{
    private const int MaxReferenceDepth = 32;

    /// <summary>
    /// The objects as they were first read, or replaced since. PdfPig may have an older version of them later: if it does not find an object
    /// where a damaged file should have it, it searches the file and goes on with the versions that it comes across (docs/pdfpig-upstream.md, 3o).
    /// </summary>
    private readonly Dictionary<IndirectReference, IToken> known = known ?? [];

    public PdfDocument Document { get; } = document;

    /// <summary>Another access to the same objects, for which those that PdfPig cannot read count as missing.</summary>
    public ObjectAccess IgnoringDamage() => new(Document, builder, ignoresDamage: true, known);

    public IToken Get(IndirectReference reference)
    {
        if (known.TryGetValue(reference, out var token))
        {
            return token;
        }

        if (!builder.TryGetObject(reference, out token))
        {
            token = Document.Structure.GetObject(reference).Data;
        }

        if (token is not StreamToken) // They can be large, so PdfPig does not keep them either.
        {
            known[reference] = token;
        }

        return token;
    }

    /// <summary>
    /// Follows indirect references; returns <c>null</c> for null or missing objects, and for references that go round in circles. An object
    /// that PdfPig does not find counts as missing, even if the cross-reference table has it, see <see cref="IsDamaged"/>.
    /// </summary>
    /// <exception cref="NotSupportedException">PdfPig cannot read an object, and this does not ignore damage.</exception>
    public IToken? Resolve(IToken? token)
    {
        var resolved = Resolve(token, out var damage);
        return damage is null || ignoresDamage || damage.InnerException is InvalidOperationException ? resolved : throw damage;
    }

    /// <summary>Follows indirect references. If PdfPig cannot read an object, the result is <c>null</c>, as for a missing one, and the damage says so.</summary>
    private IToken? Resolve(IToken? token, out NotSupportedException? damage)
    {
        damage = null;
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
            catch (ObjectDisposedException)
            {
                // The document was closed too early. This is an InvalidOperationException too.
                throw;
            }
            catch (InvalidOperationException) when (!Document.Structure.CrossReferenceTable.ObjectOffsets.ContainsKey(reference.Data))
            {
                return null;
            }
            catch (Exception e)
            {
                // PdfPig throws exceptions of many types for damaged objects.
                damage = new NotSupportedException($"The document is damaged, so that PdfPig cannot read the object {reference.Data}.", e);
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

    /// <summary>Whether a token refers to an object that PdfPig cannot read, or does not find although the cross-reference table has it.</summary>
    public bool IsDamaged(IToken? token)
    {
        Resolve(token, out var damage);
        return damage is not null;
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

    /// <exception cref="NotSupportedException">The cross-reference table of a damaged document does not have the object.</exception>
    public void Replace(IndirectReference reference, IToken token)
    {
        try
        {
            builder.ReplaceObject(reference, token);
        }
        catch (ArgumentException e)
        {
            throw new NotSupportedException($"The document is damaged, so that PdfPig cannot replace the object {reference}.", e);
        }

        known.Remove(reference);
    }

    public IndirectReferenceToken Add(IToken token)
    {
        var reference = builder.AddObject(token);
        known.Remove(reference.Data); // In a damaged file, an object that PdfPig only finds by searching may have had this number.
        return reference;
    }
}
