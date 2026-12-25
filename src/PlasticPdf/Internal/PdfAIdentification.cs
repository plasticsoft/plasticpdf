using System.Globalization;
using System.Xml;
using UglyToad.PdfPig;

namespace PlasticPdf.Internal;

/// <summary>The PDF/A part and conformance level a document claims in its XMP metadata (<c>pdfaid:part</c>).</summary>
internal sealed record PdfAIdentification(int Part, string? Conformance)
{
    private const string Namespace = "http://www.aiim.org/pdfa/ns/id/";

    /// <summary>Whether every character needs a Unicode value, as at the levels A and U.</summary>
    public bool RequiresUnicode => Conformance?.ToUpperInvariant() is "A" or "U";

    public override string ToString() => $"PDF/A-{Part.ToString(CultureInfo.InvariantCulture)}{Conformance?.ToLowerInvariant()}";

    /// <summary>Reads the identification, as attributes or as elements; <c>null</c> if the document claims none.</summary>
    /// <exception cref="NotSupportedException">PdfPig cannot read the metadata.</exception>
    public static PdfAIdentification? Read(PdfDocument document)
    {
        if (ReadMetadata(document) is not { } xml)
        {
            return null;
        }

        string? part = null;
        string? conformance = null;
        try
        {
            // Document type declarations are skipped and nothing external is resolved.
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
            using var stream = new MemoryStream(xml);
            using var reader = XmlReader.Create(stream, settings);
            var hasNode = reader.Read();
            while (hasNode)
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    hasNode = reader.Read();
                    continue;
                }

                if (reader.NamespaceURI == Namespace)
                {
                    // Reading the content moves to the node after the element, which is looked at next.
                    var name = reader.LocalName;
                    var value = reader.ReadElementContentAsString();
                    Assign(name, value, ref part, ref conformance);
                    hasNode = !reader.EOF;
                    continue;
                }

                if (reader.MoveToFirstAttribute())
                {
                    do
                    {
                        if (reader.NamespaceURI == Namespace)
                        {
                            Assign(reader.LocalName, reader.Value, ref part, ref conformance);
                        }
                    }
                    while (reader.MoveToNextAttribute());

                    reader.MoveToElement();
                }

                hasNode = reader.Read();
            }
        }
        catch (XmlException)
        {
            // Metadata that cannot be read claims nothing PlasticPdf could check.
            return null;
        }

        return int.TryParse(part?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            ? new PdfAIdentification(number, string.IsNullOrWhiteSpace(conformance) ? null : conformance!.Trim())
            : null;
    }

    private static byte[]? ReadMetadata(PdfDocument document)
    {
        try
        {
            return document.TryGetXmpMetadata(out var metadata) ? metadata.GetXmlMemory().ToArray() : null;
        }
        catch (Exception e) when (e is not ObjectDisposedException)
        {
            // PdfPig throws exceptions of many types for damaged objects.
            throw new NotSupportedException(
                "PdfPig cannot read the metadata of the document, which may claim PDF/A. " +
                $"Set {nameof(PdfEditor)}.{nameof(PdfEditor.AllowPdfAViolations)} to make the change anyway.",
                e);
        }
    }

    private static void Assign(string name, string value, ref string? part, ref string? conformance)
    {
        if (name == "part")
        {
            part ??= value;
        }
        else if (name == "conformance")
        {
            conformance ??= value;
        }
    }
}
