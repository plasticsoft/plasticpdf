using System.IO.Compression;

namespace PlasticPdf.Chromium.Internal;

/// <summary>
/// Local files that PlasticPdf serves to the browser itself, under a reserved origin. The browser does not read them
/// from its file system, so they reach a browser in another container or on another machine, no temporary files
/// are written, and a page can only load files inside its folder or zip file.
/// </summary>
internal abstract class LocalContent : IDisposable
{
    /// <summary>The origin the files are served under; <c>.invalid</c> is reserved and never resolves (RFC 6761).</summary>
    public static readonly Uri Origin = new("https://plasticpdf.invalid/");

    private readonly Dictionary<string, byte[]> documents = new(StringComparer.Ordinal);

    /// <summary>The URL of a file, from its path relative to the root (with <c>/</c> or the platform's separator).</summary>
    public static Uri UrlOf(string relativePath) =>
        new(Origin, string.Join("/", relativePath.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString)));

    /// <summary>Whether the URL is one of the files served by PlasticPdf.</summary>
    public static bool IsLocal(Uri url) =>
        url.IsAbsoluteUri && url.Scheme == Origin.Scheme && string.Equals(url.Host, Origin.Host, StringComparison.OrdinalIgnoreCase);

    /// <summary>Serves a document that exists only in memory, for example HTML given as string.</summary>
    public void AddDocument(string relativePath, byte[] data) => documents[relativePath] = data;

    /// <summary>Reads the file a URL of <see cref="Origin"/> points to.</summary>
    public bool TryRead(Uri url, out byte[] data)
    {
        data = [];
        if (!IsLocal(url))
        {
            return false;
        }

        var path = Uri.UnescapeDataString(url.AbsolutePath).TrimStart('/');
        if (path.Length == 0 || path.IndexOf('\0') >= 0)
        {
            return false;
        }

        if (documents.TryGetValue(path, out var document))
        {
            data = document;
            return true;
        }

        return TryReadFile(path, out data);
    }

    public virtual void Dispose()
    {
    }

    protected abstract bool TryReadFile(string path, out byte[] data);

    /// <summary>The media type for a file name, so that the browser applies style sheets, scripts and fonts.</summary>
    public static string ContentTypeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html",
        ".xhtml" => "application/xhtml+xml",
        ".css" => "text/css",
        ".js" or ".mjs" => "text/javascript",
        ".json" => "application/json",
        ".xml" or ".xsl" => "application/xml",
        ".txt" or ".md" => "text/plain",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".avif" => "image/avif",
        ".bmp" => "image/bmp",
        ".ico" => "image/x-icon",
        ".woff" => "font/woff",
        ".woff2" => "font/woff2",
        ".ttf" => "font/ttf",
        ".otf" => "font/otf",
        ".pdf" => "application/pdf",
        _ => "application/octet-stream",
    };
}

/// <summary>The files of a folder and its subfolders.</summary>
internal sealed class FolderContent : LocalContent
{
    private readonly string root;

    public FolderContent(string folder) => root = FullFolderPath(folder);

    /// <summary>The full path of a folder, ending with the directory separator, so that it is a prefix only of its own files.</summary>
    public static string FullFolderPath(string folder) =>
        Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

    protected override bool TryReadFile(string path, out byte[] data)
    {
        data = [];
        string full;
        try
        {
            full = Path.GetFullPath(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        // A path that leaves the folder, for example with an encoded "..", is not served.
        if (!full.StartsWith(root, StringComparison.Ordinal) || !File.Exists(full))
        {
            return false;
        }

        try
        {
            data = File.ReadAllBytes(full);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>The entries of a zip file, read from the archive without extracting them.</summary>
internal sealed class ZipContent : LocalContent
{
    private readonly ZipArchive archive;
    private readonly Dictionary<string, ZipArchiveEntry> entries = new(StringComparer.Ordinal);

    public ZipContent(Stream zip)
    {
        archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        foreach (var entry in archive.Entries)
        {
            var name = Normalize(entry.FullName);
            if (name.Length > 0 && !name.EndsWith("/", StringComparison.Ordinal))
            {
                entries[name] = entry;
            }
        }
    }

    public bool Contains(string path) => entries.ContainsKey(Normalize(path));

    public override void Dispose() => archive.Dispose();

    protected override bool TryReadFile(string path, out byte[] data)
    {
        data = [];
        if (!entries.TryGetValue(path, out var entry))
        {
            return false;
        }

        // Entries of one archive cannot be read at the same time.
        lock (archive)
        {
            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            data = buffer.ToArray();
        }

        return true;
    }

    /// <summary>An entry name with <c>/</c> as separator and without leading <c>./</c> or <c>/</c>.</summary>
    public static string Normalize(string name)
    {
        name = name.Replace('\\', '/');
        while (name.StartsWith("./", StringComparison.Ordinal))
        {
            name = name.Substring(2);
        }

        return name.TrimStart('/');
    }
}
