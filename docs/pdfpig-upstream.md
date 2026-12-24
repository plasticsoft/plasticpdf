# Candidates for PdfPig

PlasticPdf builds on PdfPig and does not re-implement it. Where a feature needs a low-level capability that PdfPig
does not offer (or only internally), the capability belongs in PdfPig. This list collects those capabilities, in the
order in which they unblock the most PlasticPdf features. Each would be a separate pull request to
[UglyToad/PdfPig](https://github.com/UglyToad/PdfPig), best discussed with the maintainers first.

State checked: PdfPig master `292ccd9` (2026-12-23). The numbers stay the same when an item is done, as other places refer to them.

## Small: API access to what PdfPig already has

| # | Capability | Why | Today in PdfPig |
|---|---|---|---|
| 3 | **Document information in incremental updates**: `PdfIncrementalUpdateBuilder.SetDocumentInformation(DictionaryToken)`, without XMP synchronization (in preparation) | Changing metadata of a document that has no `/Info` yet. | `/Root` and `/Info` are copied from the previous trailer. |
| 3a | **Unicode values for fonts written with tokens**: make `ToUnicodeCMapBuilder` public, with characters above U+FFFF | The fonts of invisible text layers identify characters by their glyph names. With a `/ToUnicode` CMap in addition, PDFium and MuPDF find emoji, and PDF/A levels a and u accept Chinese and Japanese text (checked with veraPDF). | `ToUnicodeCMapBuilder` is internal and takes `char` keys. |
| 3b | **Fully qualified names of form fields**, and access to the parent of a `PdfTreeNode` | Filling and flattening forms finds fields by their full name (`address.city`) and replaces field and widget objects. PlasticPdf walks `/Fields` itself. | `Structure.EnumerateTree` with `PdfTreeRules.AcroForm` ([#1543](https://github.com/UglyToad/PdfPig/pull/1543)) gives the object references and inherited entries, but not the parent node or the full name; it reads the document without the pending changes of an update. |
| 3c | **`PdfRectangle.Rotation` of a point**: 0 instead of -90 | A rectangle without width and height has no direction; `GetT()` falls back to the left side, which has no length either. PlasticPdf works around it for stamp areas. | Returns -90 for `new PdfRectangle(p, p)`. |
| 3d | **Inherit the crop box from the page tree**: a `/CropBox` of a `/Pages` node applies to its pages, like `/MediaBox` and `/Rotate` | Viewers show the inherited crop box, while PdfPig gives letters, words and `Page.CropBox` of such pages relative to the media box. PlasticPdf maps stamp and signature areas back with PdfPig's crop box, so they land on the text PdfPig found before and after a fix. | Only the page's own `/CropBox` is read; an inherited one is ignored. |

Done, in PdfPig master and used by PlasticPdf:

| # | Capability | In PdfPig |
|---|---|---|
| 1 | Object reference of a page | `Catalog.GetPageNode(int)` ([#1571](https://github.com/UglyToad/PdfPig/pull/1571)) |
| 2 | Read back pending objects of an incremental update | `PdfIncrementalUpdateBuilder.TryGetObject` ([#1572](https://github.com/UglyToad/PdfPig/pull/1572)) |

## Medium: writing onto existing pages

| # | Capability | Why | Today in PdfPig |
|---|---|---|---|
| 4 | **Page content and resources in incremental updates**: a `PdfPageBuilder`-like API for an existing page of a `PdfIncrementalUpdateBuilder` (text with standard and TrueType fonts, images, shapes) | Stamps and watermarks with any Unicode text and with images, drawing on pages without rebuilding the document. | Fonts (`IWritingFont`, `TrueTypeWritingFont`, `CompositeTrueTypeWritingFont`), JPEG (`JpegHandler`) and PNG handling are internal and only reachable through `PdfDocumentBuilder`. |
| 5 | **Import a page of another document as form XObject** (copy the object graph between documents) | PDF backgrounds and overlays, HTML stamps (render with Chromium, then place), several pages per sheet. | `WriterUtil.CopyToken` is internal; `PdfDocumentBuilder.AddPage(document, n)` copies whole pages only. |
| 6 | **Signature placeholders in incremental updates**: reserve `/Contents`, fill `/ByteRange`, hand the signed ranges to a callback that returns the CMS container | PlasticPdf creates the CMS signature (it needs `System.Security.Cryptography.Pkcs`, which PdfPig should not depend on); the byte-level mechanics fit the writer. | Not available. PlasticPdf searches the written update for its placeholders and patches the bytes after `Build()`; when the signature is larger than reserved, it writes the update again. |

## Large: writer capabilities

| # | Capability | Why | Today in PdfPig |
|---|---|---|---|
| 7 | **Encryption when writing** (standard security handler: AES-256, AES-128, RC4; user/owner password; permissions) for `PdfDocumentBuilder` and incremental updates of encrypted documents | Password protection is one of the most requested features. Reading already supports all of these. | Writers do not encrypt; `PdfIncrementalUpdateBuilder` rejects encrypted documents. |
| 8 | **Full rewrite of an existing document** that keeps document-level structures (AcroForm, outlines, named destinations, structure tree, optional content, page labels) and drops unreferenced objects | Removing pages without losing forms and bookmarks, removing passwords faithfully, compacting files, and real redaction (the old revision must be gone). | `PdfMerger` and `PdfDocumentBuilder.AddPage(document, n)` copy pages but not document-level structures. |
| 9 | **Object streams and cross-reference streams when writing** | Smaller files ("compress PDF"). | `PdfIncrementalUpdateBuilder` writes a cross-reference stream only when the previous section is one; no object streams. |
| 10 | **Region-based content removal**: remove text, images and paths inside rectangles from content streams (a generalized `PdfTextRemover`) | Basis for redaction and for text replacement. | `PdfTextRemover` removes all text of pages. |
| 11 | **Linearization** (fast web view) | Low priority. | Not available. |

## PdfPig ecosystem

What PlasticPdf.Ocr has to work around in the projects it builds on:

| Project | Capability | Today |
|---|---|---|
| [RapidOcrNet](https://github.com/BobLd/RapidOcrNet) | Find the models that come with the package in the folder of the application | `InitModels()` looks for them in the current directory. PlasticPdf.Ocr has the full paths in `OcrTextLayer.BundledModels`. |
| [PdfPig.Rendering.Skia](https://github.com/BobLd/PdfPig.Rendering.Skia) | Bring HarfBuzz's native library for Linux, as for Windows and macOS | Pages with text whose font is not embedded fail with a `DllNotFoundException`. PlasticPdf.Ocr references `HarfBuzzSharp.NativeAssets.Linux`. |
| PdfPig.Rendering.Skia | Render such pages without any font installed, for example in a container | They fail with an `ArgumentNullException`, unless `SkiaPageFactory.ReplaceDefaultFont` is called. |

## What stays in PlasticPdf

- HTML/URL/Markdown/XSLT → PDF with Chromium (heavy dependency, browser process).
- Searchable PDFs from scans with RapidOcrNet and PdfPig.Rendering.Skia (heavy dependencies: native libraries, models).
- Digital signatures: CMS/PAdES creation, timestamps, verification (dependency on `System.Security.Cryptography.Pkcs`).
- Convenience on top of PdfPig: stamps, watermarks, headers/footers with placeholders, ZUGFeRD/Factur-X, PDF/A conversion workflows, form filling and flattening (the latter may move upstream once it is mature).
