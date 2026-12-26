# Feature matrix

Which library covers which feature that commercial HTML-to-PDF/PDF-editing libraries advertise.
The feature list was compiled from the **public documentation** of commercial PDF libraries (features pages, how-to index, API reference)
on 2026-12-09 and updated on 2026-12-24; see [CONTRIBUTING.md](../CONTRIBUTING.md) for the clean-room rules.

PdfPig was checked at the stable release **0.1.16** (2026-08-22) and at **master** (`292ccd9`, 2026-12-23,
published as nightly `0.1.17-alpha-202612240023-292cc`).

## Legend

| Mark | Meaning |
|---|---|
| **PdfPig** | PdfPig already does it: use PdfPig. PlasticPdf does not wrap it. |
| **PdfPig master** | In PdfPig master, not yet in a stable release. |
| **PdfPig ecosystem** | A separate project of the PdfPig maintainers, e.g. [PdfPig.Rendering.Skia](https://github.com/BobLd/PdfPig.Rendering.Skia): use it. PlasticPdf does not wrap or compete with it. |
| ✅ **PlasticPdf** | Implemented in PlasticPdf. |
| 🛠 **PlasticPdf** | Planned for PlasticPdf. |
| ⬆ **Upstream** | A low-level capability PdfPig is missing; it belongs in PdfPig and is listed in [pdfpig-upstream.md](pdfpig-upstream.md). PlasticPdf does not re-implement it. |
| — **Out of scope** | Needs an engine neither project should contain (Office layout, printer drivers). |

## Creating and converting

| Feature | Where | Notes |
|---|---|---|
| HTML string, HTML file, URL → PDF (Chromium) | ✅ PlasticPdf.Chromium | `ChromiumPdfRenderer.RenderHtmlAsync`, `RenderHtmlFileAsync`, `RenderUrlAsync` (and blocking versions); the PDF as bytes or written into a stream. Chromium via PuppeteerSharp; installed Chrome/Edge or downloaded `chrome-headless-shell`. Every render has its own browser context. Local pages may load the files of their folder, or of `ChromiumRenderOptions.LocalRoot`. |
| Use a browser that is already running (e.g. in a container) | ✅ PlasticPdf.Chromium | `ChromiumBrowserOptions.Endpoint` or `PLASTICPDF_CHROMIUM_ENDPOINT`: DevTools address or WebSocket URL; the browser is left running. Local files are served by PlasticPdf, so they work with a browser that cannot see them. |
| Zipped HTML site → PDF | ✅ PlasticPdf.Chromium | `RenderZipAsync`, served straight from the archive. |
| Markdown → PDF | ✅ PlasticPdf.Chromium | `RenderMarkdownAsync`, `RenderMarkdownFileAsync`: Markdig with common extensions, default style sheet. |
| XML + XSLT → PDF | ✅ PlasticPdf.Chromium | `RenderXmlAsync`; XSLT scripts and `document()` are disabled. |
| Rendering options: paper size, orientation, margins, CSS media type, backgrounds, scale, viewport, JavaScript, custom CSS/JS, wait conditions (selector, JS condition, network idle, delay), timeout, grayscale, title, cookies, HTTP headers, credentials, page ranges | ✅ PlasticPdf.Chromium | `ChromiumRenderOptions`. Grayscale recolors CSS and keeps text and vectors (a CSS filter would rasterize the page). |
| HTML headers/footers with page number, total pages, date, title, URL | ✅ PlasticPdf.Chromium | `HtmlHeader`/`HtmlFooter` (Chromium's templates). |
| Text headers/footers (left/center/right) with first page number | ✅ PlasticPdf.Chromium | `TextHeader`/`TextFooter`, `FirstPageNumber`; drawn with PlasticPdf's stamps. |
| Restrict what a page may load (protection against server-side request forgery) | ✅ PlasticPdf.Chromium | `RequestFilter` with `RequestFilters.NoNetwork`, `PublicInternetOnly` (IPv4 and IPv6) or `Hosts(...)`. |
| Bookmarks from headings, tagged PDF (accessibility) | ✅ PlasticPdf.Chromium | `GenerateBookmarks`, `GenerateTaggedPdf`. |
| Table of contents with page numbers, PDF forms from HTML inputs | 🛠 PlasticPdf.Chromium (later) | Needs element positions after layout. |
| Razor / CSHTML / ASPX / Blazor → PDF | — | Render the view to an HTML string with ASP.NET, then HTML → PDF. |
| DOCX / RTF → PDF, Word mail merge | — Out of scope | Needs an Office layout engine (e.g. LibreOffice). |
| New PDF with text, images, shapes, links | **PdfPig** | `PdfDocumentBuilder`. |
| JPEG / PNG → PDF | **PdfPig** | `PdfPageBuilder.AddJpeg` / `AddPng`. Other image formats: convert to PNG first. |

## Organizing pages

| Feature | Where | Notes |
|---|---|---|
| Merge documents, append/prepend/insert | **PdfPig** | `PdfMerger` (with page selection). Forms and bookmarks of the inputs are not carried over → ⬆ full rewrite. |
| Split, copy, extract, remove, reorder pages | **PdfPig** | `PdfMerger` with page selection, `PdfDocumentBuilder.AddPage(document, pageNumber)`. Same caveat. |
| Page size and rotation (read) | **PdfPig** | `Page.Width/Height/MediaBox/CropBox/Rotation`. |
| Rotate pages | ✅ PlasticPdf | `PdfEditor.SetPageRotation`, `RotatePages`. |
| Resize pages, extend margins, scale content | 🛠 PlasticPdf | Media/crop box plus a content transformation, as an incremental update. |
| Several pages on one sheet (N-up) | ⬆ Upstream, then 🛠 PlasticPdf | Needs a page imported as form XObject. |

## Editing content

| Feature | Where | Notes |
|---|---|---|
| Text stamps, text watermark, text headers/footers with `{page}`, `{total-pages}`, `{date}`, `{time}`, `{title}` | ✅ PlasticPdf | `PdfEditor.ApplyStamp(TextStamp)`, `AddWatermark`, `AddTextHeader`, `AddTextFooter`; alignment, offsets, rotation, opacity, behind/over content; correct on rotated pages. Standard fonts only for now. |
| Stamps at positions PdfPig found (onto or next to a word, image or point) | ✅ PlasticPdf | `Stamp.Area` takes PdfPig's coordinates (`word.BoundingBox`, `image.Bounds`); rotated areas rotate the stamp. |
| Stamps with embedded TrueType fonts (any Unicode text) | ⬆ Upstream, then 🛠 PlasticPdf | PdfPig's font writers are internal and only usable through `PdfDocumentBuilder`. |
| Image stamps | ⬆ Upstream, then 🛠 PlasticPdf | PdfPig's JPEG/PNG image writing is internal. |
| HTML stamps/watermarks, HTML headers/footers on existing PDFs | 🛠 PlasticPdf.Chromium + ⬆ page import | Render the HTML with Chromium, place the page as form XObject. |
| PDF page as background or foreground of other pages | ⬆ Upstream, then 🛠 PlasticPdf | Page import as form XObject. |
| Draw text, lines, rectangles, images on existing pages | **PdfPig** / ⬆ Upstream | Today via `PdfDocumentBuilder.AddPage(document, n)` (rebuilds the document); in place as an incremental update → upstream. |
| Find and replace text | 🛠 PlasticPdf | Text located with PdfPig's letters; content stream rewrite. |
| Move, scale or remove single objects of a page (text, images, paths) | 🛠 PlasticPdf (later) + ⬆ Upstream | Content stream rewrite; removal shares the region-based content removal with redaction. |
| Redact text and regions | 🛠 PlasticPdf + ⬆ Upstream | True removal needs region-based content removal and a full rewrite so the old revision is gone. |
| List fonts of a document | **PdfPig** | Via pages' letters and resources. Adding/embedding fonts → ⬆. |

## Extracting

| Feature | Where | Notes |
|---|---|---|
| Text of the document, a page, page ranges; reading order | **PdfPig** | `Page.Text`, `GetWords`, DocumentLayoutAnalysis (`ContentOrderTextExtractor`, reading-order detectors). |
| Text of optional content layers | **PdfPig** | `Page.GetOptionalContents()`. |
| Images | **PdfPig** | `Page.GetImages()`, `IPdfImage.TryGetPng`. |
| Text of scans and images (OCR) | **PdfPig ecosystem** | Render pages with PdfPig.Rendering.Skia, recognize the text with [RapidOcrNet](https://github.com/BobLd/RapidOcrNet) (.NET 8 and later). |
| Searchable PDFs from scans | ✅ PlasticPdf.Ocr | `PdfEditor.AddOcrTextLayer` adds what RapidOcrNet recognizes as invisible text: on pages without text, or on given pages where they have none. Scans that are turned or tilted; RapidOcrNet's models for Latin script or others. |
| Invisible text layer from the results of any OCR engine | ✅ PlasticPdf | `PdfEditor.AddTextLayer` takes words with their areas, in any script; no font is embedded. PDFium and MuPDF do not find emoji (⬆ item 3a). |
| Invisible text layer from hOCR files (written by Tesseract, for example) | 🛠 PlasticPdf | Reads the words and their areas for `PdfEditor.AddTextLayer`. PdfPig writes hOCR, but only reads ALTO 4 and PAGE 2019-07-15 (`AltoXmlTextExporter.Deserialize`, `PageXmlTextExporter.Deserialize`). |

## Rasterizing and other output formats

| Feature | Where | Notes |
|---|---|---|
| PDF pages → PNG/JPEG/bitmaps, thumbnails | **PdfPig ecosystem** | PdfPig.Rendering.Skia; see the example in the [README](../README.md#pages-as-images). |
| Sanitize by rasterizing (flatten everything to images) | **PdfPig ecosystem** + **PdfPig** | Render with PdfPig.Rendering.Skia, rebuild with `PdfDocumentBuilder.AddPng`. |
| PDF → HTML / SVG | — for now | Could build on PdfPig's letters plus a renderer. |
| Printing | — Out of scope | Rasterize, then print with the platform's API. |

## Forms

| Feature | Where | Notes |
|---|---|---|
| Read fields and values | **PdfPig** | `PdfDocument.TryGetForm`. |
| Fill text fields, check boxes, radio buttons, choices (with appearance streams) | ✅ PlasticPdf | `PdfEditor.SetFieldValue`, `SetCheckBox`: fully qualified names; text (multiline, comb, password, alignment, font size and color from `/DA`), list and combo boxes (export value or text, or none), radio buttons, check boxes (also several to choose from; appearance created when missing); background and border from `/MK`. Standard fonts for appearances; format scripts (`/AA /F`) do not run; the XFA part of hybrid forms is removed. Could move upstream later. |
| Export and import form data as XFDF (ISO 19444-1) | ✅ PlasticPdf | `PdfEditor.ExportXfdf`, `ImportXfdf`: the values of text fields, choices, check boxes and radio buttons, as other PDF software writes and reads them. The import returns the fields that do not take their value. Without passwords and paths of files, and without the formatting of rich text. |
| Export and import comments and other annotations as XFDF | 🛠 PlasticPdf | PdfPig reads the annotations. Importing them depends on adding annotations to existing documents, which is planned as well. |
| Flatten forms | ✅ PlasticPdf | `PdfEditor.FlattenForm`: visible widget appearances into the page content, widgets and form removed; missing appearances, and outdated ones with `NeedAppearances`, are created from the values first. |
| Flatten other annotations (comments, stamps, ink) | 🛠 PlasticPdf | Same mechanism as for widgets. |
| Create new fields | 🛠 PlasticPdf (later) | |

## Security and signatures

| Feature | Where | Notes |
|---|---|---|
| Open password-protected documents | **PdfPig** | `ParsingOptions.Password`. |
| Encrypt (user/owner password, permissions, AES-256) | ⬆ Upstream | Encryption has to happen in PdfPig's writers. |
| Remove a password | **PdfPig** (partly) / ⬆ Upstream | `PdfDocumentBuilder` writes unencrypted copies of pages; a faithful copy needs the full rewrite. |
| Edit encrypted documents incrementally | ⬆ Upstream | `PdfIncrementalUpdateBuilder` rejects encrypted documents. |
| Sign (PKCS#12/X509, PAdES, RFC 3161 timestamp, visible signature) | ✅ PlasticPdf | `PdfEditor.Sign(PdfSignature)`: PAdES B-B (`ETSI.CAdES.detached`, signing-certificate-v2) or `adbe.pkcs7.detached`; SHA-256/384/512; intermediate certificates; B-T with an RFC 3161 time stamp server (.NET 8+); invisible or visible with text. Incremental update + `System.Security.Cryptography.Pkcs`; the placeholders are filled after PdfPig wrote the update. Forms that leave it to viewers to draw their fields (`/NeedAppearances`) are drawn first if PlasticPdf can do it as viewers do, because these may not show signatures otherwise. |
| Sign with a key kept elsewhere (HSM, smart card, cloud key service) | ✅ PlasticPdf | `new PdfSignature(certificate, privateKey)` takes an `RSA` or `ECDsa` object, either from the .NET library for the device or service or a small class of your own that calls the service. Only a hash goes to the key; RSA keys have to allow PKCS #1 v1.5 signatures (.NET 8+). |
| Sign in two steps (prepare the document, add a signature created elsewhere later) | 🛠 PlasticPdf | Builds on the placeholders `PdfEditor.Sign` already writes. |
| Add an empty signature field for someone else to sign | ✅ PlasticPdf | `PdfEditor.AddSignatureField`, visible or invisible, one for each signer. |
| Sign an existing, empty signature field | ✅ PlasticPdf | `PdfEditor.SignField` finds the field by its full name and leaves its other entries as they are. Fields that lock others are supported (FieldMDP); fields with required seed values are refused, except for a required time stamp. |
| Time stamp servers that require a login | 🛠 PlasticPdf | |
| Certification signatures (DocMDP), long-term validation (PAdES B-LT/B-LTA: DSS, document time stamps) | 🛠 PlasticPdf | |
| Verify signatures, detect changes after signing | 🛠 PlasticPdf | Uses `Structure.LocateDictionaryValue` and `Structure.Revisions` (PdfPig master). |
| Remove signatures | 🛠 PlasticPdf | |
| Revision history: list revisions, open an earlier revision | **PdfPig master** | `Structure.Revisions`. |
| Save changes as a new revision | **PdfPig master** | `PdfIncrementalUpdateBuilder`; every `PdfEditor` edit is one. |
| Remove JavaScript, actions, embedded files | 🛠 PlasticPdf / **PdfPig master** | Embedded files: `PdfIncrementalUpdateBuilder.RemoveEmbeddedFile`. |

## Metadata, bookmarks, annotations, attachments

| Feature | Where | Notes |
|---|---|---|
| Read document information and XMP | **PdfPig** | `PdfDocument.Information`, `TryGetXmpMetadata`. |
| Set metadata of new documents | **PdfPig** | `PdfDocumentBuilder.DocumentInformation`, `XmpMetadata`. |
| Change metadata of existing documents | 🛠 PlasticPdf + ⬆ Upstream | Replacing `/Info` works today; adding `/Info` to a trailer without one needs the builder. |
| Read bookmarks | **PdfPig** | `TryGetBookmarks`. |
| Bookmarks of new documents | **PdfPig** | `PdfDocumentBuilder.Bookmarks`. |
| Add/remove bookmarks of existing documents | 🛠 PlasticPdf | |
| Read annotations | **PdfPig** | `Page.GetAnnotations()`. |
| Links in new documents | **PdfPig** | `PdfPageBuilder` link annotations. |
| Add/remove annotations of existing documents (note, ink, highlight, link) | 🛠 PlasticPdf | |
| Read attachments | **PdfPig** | `Advanced.TryGetEmbeddedFiles`. |
| Add/remove attachments | **PdfPig master** | `PdfDocumentBuilder.AddEmbeddedFile`, `PdfIncrementalUpdateBuilder.AddEmbeddedFile/RemoveEmbeddedFile`. |
| Optional content layers: toggle visibility | 🛠 PlasticPdf | |

## Standards, size and output

| Feature | Where | Notes |
|---|---|---|
| PDF/A-1a/1b/2a/2b/3a/3b for new documents | **PdfPig** | `PdfDocumentBuilder.ArchiveStandard`. |
| Convert existing documents to PDF/A | 🛠 PlasticPdf (later) | Best effort; fonts that are not embedded need ⬆ font embedding. |
| Keep PDF/A when editing | ✅ PlasticPdf (guard) / ⬆ Upstream | Changes that write text with standard fonts are refused for documents that claim PDF/A (`pdfaid:part` in XMP), unless `PdfEditor.AllowPdfAViolations` is set. Writing text into PDF/A documents needs ⬆ font embedding (item 4). Invisible text layers are allowed; levels a and u only accept characters of the Adobe Glyph List in them, so not Chinese or Japanese ones (⬆ item 3a). |
| Set the alternative text of images in existing documents | 🛠 PlasticPdf (later) | Only for tagged documents: `/Alt` of the figure in the structure tree. |
| PDF/UA | 🛠 PlasticPdf.Chromium | Tagged output exists (`GenerateTaggedPdf`); PDF/UA identification and checks are open. |
| ZUGFeRD / Factur-X (PDF/A-3 + invoice XML) | 🛠 PlasticPdf | Builds on PdfPig master's `AddEmbeddedFile` with relationship. |
| Compress streams, object streams, drop unused objects | ⬆ Upstream | Belongs in PdfPig's writer. |
| Recompress/downsample images | — for now | Needs an image codec. |
| Linearize (fast web view) | ⬆ Upstream (low priority) | |
| Choose the PDF version | **PdfPig** | `PdfDocumentBuilder(version)`. |
