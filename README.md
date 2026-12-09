# PlasticPdf

Free, open-source (Apache-2.0) PDF features for .NET that [PdfPig](https://github.com/UglyToad/PdfPig) does not
have – the ones commercial libraries sell. PlasticPdf builds on PdfPig and complements it:

- **Read, extract, create or merge documents?** Use PdfPig.
- **Change existing documents** (stamps, watermarks, headers/footers, rotation, later signatures, forms, …) or
  **convert HTML to PDF**? Use PlasticPdf.

The name came up in [PdfPig discussion #1451](https://github.com/UglyToad/PdfPig/discussions/1451).

> Status: early alpha. See the [feature matrix](docs/feature-matrix.md) for what exists, what is planned and what
> PdfPig already covers.

## Example

```csharp
using PlasticPdf;
using PlasticPdf.Stamping;
using UglyToad.PdfPig;

using var document = PdfDocument.Open("report.pdf");   // PdfPig
var editor = new PdfEditor(document);                  // PlasticPdf

editor.AddWatermark("DRAFT");
editor.AddTextHeader("{title}");
editor.AddTextFooter("Page {page} of {total-pages}");
editor.ApplyStamp(new TextStamp("Approved {date}")
{
    HorizontalAlignment = HorizontalAlignment.Right,
    VerticalAlignment = VerticalAlignment.Top,
    HorizontalOffset = -36,
    VerticalOffset = -36,
    Rotation = 10,
});
editor.RotatePages(90, 3);

File.WriteAllBytes("report-stamped.pdf", editor.Build());
```

`PdfEditor` writes all changes as one incremental update with PdfPig's `PdfIncrementalUpdateBuilder`: the original
bytes stay untouched, so existing signatures remain valid and the edit can be undone by truncating the file.

## Packages

| Package | Content | State |
|---|---|---|
| `PlasticPdf` | Editing existing documents on top of PdfPig | alpha |
| `PlasticPdf.Chromium` | HTML, URL, Markdown → PDF with Chromium | planned |

PlasticPdf currently builds on a PdfPig nightly (`0.1.17-alpha`), because it uses features of PdfPig master
(`PdfIncrementalUpdateBuilder`, document revisions). It moves to PdfPig 0.1.17 once that is released.

## Relationship to PdfPig

Low-level capabilities that are missing in PdfPig are not re-implemented here; they are collected in
[docs/pdfpig-upstream.md](docs/pdfpig-upstream.md) to be contributed to PdfPig.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md), in particular the clean-room rules: features may be taken from the public
documentation of commercial products, their implementation may not.
