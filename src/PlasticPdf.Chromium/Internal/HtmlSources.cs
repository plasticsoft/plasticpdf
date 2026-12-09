using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Xsl;
using Markdig;

namespace PlasticPdf.Chromium.Internal;

/// <summary>Turns the inputs the renderer accepts into HTML or a location Chromium can load.</summary>
internal static class HtmlSources
{
    private static readonly Regex HeadStart = new("<head(\\s[^>]*)?>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex HtmlStart = new("<html(\\s[^>]*)?>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Doctype = new("^\\s*<!doctype[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Lazy<MarkdownPipeline> Pipeline = new(() => new MarkdownPipelineBuilder().UseAdvancedExtensions().Build());
    private static readonly Lazy<string> MarkdownCss = new(() => ReadResource("markdown.css"));
    private static readonly Lazy<string> GrayscaleScriptText = new(() => ReadResource("grayscale.js"));

    /// <summary>Script that replaces all colors of the page with shades of gray.</summary>
    public static string GrayscaleScript => GrayscaleScriptText.Value;

    /// <summary>Inserts a <c>&lt;base href&gt;</c> so that relative URLs resolve against <paramref name="baseUri"/>.</summary>
    public static string InjectBase(string html, Uri baseUri)
    {
        var href = baseUri.AbsoluteUri;
        if (baseUri.IsFile && !href.EndsWith("/", StringComparison.Ordinal) && Directory.Exists(baseUri.LocalPath))
        {
            href += "/";
        }

        var tag = $"<base href=\"{WebUtility.HtmlEncode(href)}\">";

        var head = HeadStart.Match(html);
        if (head.Success)
        {
            return html.Insert(head.Index + head.Length, tag);
        }

        var root = HtmlStart.Match(html);
        if (root.Success)
        {
            return html.Insert(root.Index + root.Length, $"<head>{tag}</head>");
        }

        var doctype = Doctype.Match(html);
        var at = doctype.Success ? doctype.Index + doctype.Length : 0;
        return html.Insert(at, tag);
    }

    /// <summary>Interprets a base given as URL, file URL or local directory.</summary>
    public static Uri ToBaseUri(string baseUrlOrPath)
    {
        if (Uri.TryCreate(baseUrlOrPath, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.IsFile))
        {
            return uri;
        }

        return new Uri(Path.GetFullPath(baseUrlOrPath));
    }

    public static string MarkdownToHtml(string markdown, string? title)
    {
        var body = Markdown.ToHtml(markdown, Pipeline.Value);
        var htmlTitle = WebUtility.HtmlEncode(title ?? FirstHeading(markdown) ?? "Document");
        return $"<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>{htmlTitle}</title><style>{MarkdownCss.Value}</style></head><body>{body}</body></html>";
    }

    /// <summary>Transforms XML with XSLT. Scripts and the <c>document()</c> function are disabled.</summary>
    public static string TransformXml(string xml, string xslt)
    {
        var transform = new XslCompiledTransform();
        var readerSettings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        using (var stylesheet = XmlReader.Create(new StringReader(xslt), readerSettings))
        {
            transform.Load(stylesheet, XsltSettings.Default, null);
        }

        using var input = XmlReader.Create(new StringReader(xml), readerSettings);
        var output = new StringBuilder();
        using (var writer = XmlWriter.Create(output, transform.OutputSettings))
        {
            transform.Transform(input, writer);
        }

        return output.ToString();
    }

    /// <summary>Extracts a zip file into a new temporary folder and returns the folder.</summary>
    public static string ExtractZip(Stream zip)
    {
        var folder = CreateTemporaryFolder();
        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        foreach (var entry in archive.Entries)
        {
            var target = Path.GetFullPath(Path.Combine(folder, entry.FullName));
            if (!target.StartsWith(root, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"The zip entry '{entry.FullName}' points outside the archive.");
            }

            if (entry.FullName.EndsWith("/", StringComparison.Ordinal) || entry.FullName.EndsWith("\\", StringComparison.Ordinal))
            {
                Directory.CreateDirectory(target);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }

        return folder;
    }

    public static string CreateTemporaryFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "plasticpdf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    public static void DeleteQuietly(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (IOException)
        {
            // The browser may still hold a file; the temporary folder is cleaned up by the system later.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string? FirstHeading(string markdown)
    {
        using var reader = new StringReader(markdown);
        for (var line = reader.ReadLine(); line is not null; line = reader.ReadLine())
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("# ", StringComparison.Ordinal))
            {
                return trimmed.Substring(2).Trim();
            }
        }

        return null;
    }

    private static string ReadResource(string name)
    {
        using var stream = typeof(HtmlSources).GetTypeInfo().Assembly.GetManifestResourceStream("PlasticPdf.Chromium.Resources." + name)
            ?? throw new InvalidOperationException($"The resource {name} is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
