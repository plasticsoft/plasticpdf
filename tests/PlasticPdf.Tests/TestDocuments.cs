using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace PlasticPdf.Tests;

/// <summary>Builds test documents with PdfPig's <see cref="PdfDocumentBuilder"/>.</summary>
internal static class TestDocuments
{
    /// <summary>A4 pages, each with the text "Body N" near the top left.</summary>
    public static byte[] WithPages(int count, string? title = null)
    {
        var builder = new PdfDocumentBuilder();
        if (title is not null)
        {
            builder.DocumentInformation.Title = title;
        }

        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        for (var i = 1; i <= count; i++)
        {
            var page = builder.AddPage(PageSize.A4);
            page.AddText($"Body {i}", 12, new PdfPoint(72, 750), font);
        }

        return builder.Build();
    }
}
