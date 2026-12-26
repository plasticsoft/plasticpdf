using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace PlasticPdf.Forms;

/// <summary>Writes and reads the form values of XFDF files (ISO 19444-1).</summary>
internal static class Xfdf
{
    /// <summary>How deep fields may be nested, as in <see cref="FormFields"/>.</summary>
    private const int MaxDepth = 64;

    /// <summary>The full name of a field repeats those of its parents, so a small file could otherwise use up the memory.</summary>
    private const int MaxNameCharacters = 10_000_000;

    private static readonly XNamespace Namespace = "http://ns.adobe.com/xfdf/";

    private static readonly Regex Unwanted = new(
        "\u001B[A-Za-z]{2}([A-Za-z]{2})?\u001B" // the language of the text behind it (ISO 32000-2, 7.9.2.2.2)
        + "|[\u0000-\u0008\u000B\u000C\u000E-\u001F\uFFFE\uFFFF]" // characters that XML does not allow
        + "|[\uD800-\uDBFF](?![\uDC00-\uDFFF])|(?<![\uD800-\uDBFF])[\uDC00-\uDFFF]"); // halves of characters

    /// <summary>A name or value as files have it: only with characters that XML allows, and with <c>\n</c> for every line break.</summary>
    public static string Clean(string text) => Unwanted.Replace(text, string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>Writes fields as the tree that their partial names form.</summary>
    /// <param name="fields">The names, and the values after <see cref="Clean"/>.</param>
    public static byte[] Write(IEnumerable<(IReadOnlyList<string> PartialNames, IReadOnlyList<string> Values)> fields)
    {
        var xfdf = new XElement(
            Namespace + "xfdf",
            new XAttribute(XNamespace.Xml + "space", "preserve"),
            new XElement(Namespace + "fields", CreateElements(fields, 0)));

        // Without indentation, as white space is part of the values, and with the same line breaks on every platform.
        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), NewLineHandling = NewLineHandling.Entitize };
        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, settings))
        {
            xfdf.Save(writer);
        }

        return output.ToArray();
    }

    /// <summary>Reads the fields that have a value, in the order of the file.</summary>
    /// <exception cref="XmlException">The file is no XFDF file, or it is damaged.</exception>
    public static IReadOnlyList<(string Name, IReadOnlyList<string> Values)> Read(byte[] file)
    {
        // Read as a stream, as XElement.Load takes quadratic time for elements that are nested very deep. Nothing external is loaded.
        // Some software refers to characters that XML does not allow, such as the halves of an emoji.
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, CheckCharacters = false };
        using var xml = XmlReader.Create(new MemoryStream(file, writable: false), settings);
        try
        {
            xml.MoveToContent();
        }
        catch (ArgumentException e)
        {
            // XmlReader itself fails on some damaged declarations.
            throw new XmlException("The XML declaration of the file is damaged.", e);
        }

        if (xml.LocalName != "xfdf")
        {
            throw new XmlException($"The file is no XFDF file: its root element is '{xml.Name}', not 'xfdf'.");
        }

        var fields = new List<(string Name, List<string> Values)>();
        var nameCharacters = 0;
        foreach (var _ in Children(xml).Where(x => x == "fields").SelectMany(_ => Children(xml)).Where(x => x == "field"))
        {
            ReadField(string.Empty, 1);
        }

        while (xml.Read())
        {
            // The file may still be damaged behind the root element.
        }

        return fields
            .Where(x => x.Values.Count > 0)
            .GroupBy(x => Clean(x.Name), x => x.Values)
            .Select(x => (x.Key, (IReadOnlyList<string>)x.SelectMany(y => y).Select(Clean).ToList()))
            .ToList();

        void ReadField(string parentName, int depth)
        {
            var name = parentName + xml.GetAttribute("name");
            nameCharacters += name.Length;
            if (depth > MaxDepth || nameCharacters > MaxNameCharacters)
            {
                throw new XmlException("The fields of the XFDF file are nested too deep, or their names are too long.");
            }

            var values = new List<string>();
            fields.Add((name, values));
            string? richText = null;
            foreach (var child in Children(xml))
            {
                switch (child)
                {
                    case "field":
                        ReadField(name + ".", depth + 1);
                        break;
                    case "value":
                        values.Add(ReadText(xml, isRichText: false));
                        break;
                    case "value-richtext":
                        richText = ReadText(xml, isRichText: true);
                        break;
                }
            }

            if (values.Count == 0 && richText is not null)
            {
                values.Add(richText);
            }
        }
    }

    private static IEnumerable<XElement> CreateElements(IEnumerable<(IReadOnlyList<string> PartialNames, IReadOnlyList<string> Values)> fields, int depth) => fields
        .GroupBy(x => (Name: x.PartialNames[depth], IsParent: x.PartialNames.Count > depth + 1)) // An element has either values or fields.
        .Select(x => new XElement(
            Namespace + "field",
            new XAttribute("name", Clean(x.Key.Name)),
            x.Key.IsParent ? CreateElements(x, depth + 1) : x.First().Values.Select(y => new XElement(Namespace + "value", y))));

    /// <summary>Moves the reader from one child of the current element to the next, also if the caller has read what is in the child.</summary>
    private static IEnumerable<string> Children(XmlReader xml)
    {
        var depth = xml.Depth + 1;
        return Content(xml).Where(x => x == XmlNodeType.Element && xml.Depth == depth).Select(_ => xml.LocalName);
    }

    /// <summary>Moves the reader through everything in the current element.</summary>
    private static IEnumerable<XmlNodeType> Content(XmlReader xml)
    {
        if (xml.IsEmptyElement)
        {
            yield break;
        }

        var depth = xml.Depth;
        while (xml.Read() && xml.Depth > depth)
        {
            yield return xml.NodeType;
        }
    }

    /// <summary>The text of an element. Of rich text (XHTML), a line for each paragraph.</summary>
    private static string ReadText(XmlReader xml, bool isRichText)
    {
        const char LineStart = '\u2029';
        var text = new StringBuilder();
        var hasMarkup = false;
        foreach (var node in Content(xml))
        {
            switch (node)
            {
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                    text.Append(xml.Value);
                    break;
                case XmlNodeType.Element when isRichText:
                    hasMarkup = true;
                    text.Append(xml.LocalName is "p" or "br" ? LineStart.ToString() : string.Empty);
                    break;
            }
        }

        if (!hasMarkup)
        {
            return text.ToString();
        }

        // White space only lays out the XHTML. A space that counts is written as U+00A0, and Acrobat refers to a carriage return for a line
        // break, also in front of the next paragraph. All other line breaks of the file are line feeds here.
        var breaks = Regex.Replace(text.ToString(), $"\r[ \t\n]*{LineStart}?", LineStart.ToString());
        var lines = Regex.Replace(breaks, "[ \t\n]+", " ").Split(LineStart).Select(x => x.Trim(' ').Replace('\u00A0', ' ')).ToList();
        return string.Join("\n", lines.Skip(lines[0].Length == 0 ? 1 : 0));
    }
}
