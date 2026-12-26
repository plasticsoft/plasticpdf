# PlasticPdf

[![CI](https://github.com/plasticsoft/plasticpdf/actions/workflows/ci.yml/badge.svg)](https://github.com/plasticsoft/plasticpdf/actions/workflows/ci.yml)

Free, open-source (Apache-2.0) PDF features for .NET that [PdfPig](https://github.com/UglyToad/PdfPig) does not
have – the ones commercial libraries sell. PlasticPdf builds on PdfPig and complements it:

- **Read, extract, create or merge documents?** Use PdfPig.
- **Render pages to images** (PNG, JPEG, thumbnails)? Use
  [PdfPig.Rendering.Skia](https://github.com/BobLd/PdfPig.Rendering.Skia).
- **Change existing documents** (stamps, watermarks, headers/footers, rotation, signatures, forms, …), **make scans
  searchable** or **convert HTML to PDF**? Use PlasticPdf.

Website: https://plasticsoft.github.io/plasticpdf/

The name came up in [PdfPig discussion #1451](https://github.com/UglyToad/PdfPig/discussions/1451).

> Status: early alpha. See the [feature matrix](docs/feature-matrix.md) for what exists, what is planned and what
> PdfPig already covers.

## Examples

### Editing an existing PDF

```csharp
using PlasticPdf;
using PlasticPdf.Stamping;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Graphics.Colors;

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

// Stamps can also be placed where PdfPig found something, in PdfPig's coordinates.
var total = document.GetPage(1).GetWords().First(w => w.Text == "Total:");
editor.ApplyStamp(new TextStamp("PAID")
{
    Area = total.BoundingBox,
    HorizontalAlignment = HorizontalAlignment.Left,
    HorizontalOffset = -60,
    Color = new RGBColor(0.8, 0, 0),
}, 1);

File.WriteAllBytes("report-stamped.pdf", editor.Build());
```

### Filling forms

```csharp
using var document = PdfDocument.Open("application.pdf");   // PdfPig lists the fields: document.TryGetForm(out var form)
var editor = new PdfEditor(document);

editor.SetFieldValue("name", "Jane Doe");
editor.SetFieldValue("address.city", "Berlin");       // fully qualified names
editor.SetFieldValue("country", "Germany");           // list and combo boxes: export value or displayed text
editor.SetFieldValue("payment", "Invoice");           // radio buttons, or check boxes to choose from: the button's name
editor.SetCheckBox("terms", true);
editor.FlattenForm();                                  // optional: draw the fields into the pages and remove the form

File.WriteAllBytes("application-filled.pdf", editor.Build());
```

Every set value gets an appearance, so all viewers show it, written with the standard font closest to the field's
font. Characters outside Windows-1252 show as `?`, and scripts that format a value, for example as an amount, do not run.

The values can also come from an XFDF file, the XML format in which PDF software exchanges form data, or be saved as one:

```csharp
using var document = PdfDocument.Open("application.pdf");
var editor = new PdfEditor(document);

foreach (var field in editor.ImportXfdf(File.ReadAllBytes("application.xfdf")))
{
    Console.WriteLine(field.Reason);                   // 'Spain' is not an option of the field 'country'. Options: DE, FR.
}

File.WriteAllBytes("application-filled.xfdf", editor.ExportXfdf());   // before FlattenForm, which removes the fields
File.WriteAllBytes("application-filled.pdf", editor.Build());
```

The import sets all fields that it can and returns the others. A field without a value in the file keeps its own, and an
empty value clears it. Such a file can also set hidden and read-only fields. Comments in it are ignored.

### Signing

```csharp
using System.Security.Cryptography.X509Certificates;
using PlasticPdf;
using PlasticPdf.Signing;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;

using var certificate = X509CertificateLoader.LoadPkcs12FromFile("signer.p12", password);
using var document = PdfDocument.Open("contract.pdf");
var editor = new PdfEditor(document);

editor.Sign(new PdfSignature(certificate)
{
    Reason = "Approved",
    Location = "Berlin",
    TimestampServer = new Uri("http://timestamp.example.com/"),   // optional, RFC 3161
    Area = new PdfRectangle(350, 40, 550, 100),                     // optional; without it the signature is invisible
});

File.WriteAllBytes("contract-signed.pdf", await editor.BuildAsync());
```

The signature is a PAdES signature (`ETSI.CAdES.detached`) by default, or `adbe.pkcs7.detached` with
`Format = SignatureFormat.Pkcs7`. It is added as an incremental update, so earlier signatures stay valid, and it
covers the other changes of the same edit. Time stamps need .NET 8 or later.

**If several people sign**, add an empty signature field for each of them before the first one signs:

```csharp
editor.AddSignatureField("Seller", pageNumber: 1, new PdfRectangle(50, 40, 250, 100));
editor.AddSignatureField("Buyer", pageNumber: 1, new PdfRectangle(350, 40, 550, 100));
```

Each of them signs their field in a PDF viewer or with PlasticPdf, one after the other. Every signature is an edit of its
own, which starts with the document that the signer before returned:

```csharp
using var document = PdfDocument.Open("contract-signed-by-seller.pdf");
var editor = new PdfEditor(document);
editor.SignField("Buyer", new PdfSignature(certificate) { Reason = "Approved" });

File.WriteAllBytes("contract-signed-by-both.pdf", await editor.BuildAsync());
```

`SignField` also signs the empty fields of documents that other software made. PdfPig finds them:

```csharp
using UglyToad.PdfPig.AcroForms;
using UglyToad.PdfPig.AcroForms.Fields;
using UglyToad.PdfPig.Tokens;

var emptyFields = document.TryGetForm(out var form)
    ? form.GetFields().OfType<AcroSignatureField>().Where(x => !x.Dictionary.ContainsKey(NameToken.V)).ToList()
    : [];
```

- `SignField` needs the full name of a field, like `SetFieldValue`. PdfPig's `Information.PartialName` is only its last part,
  for example `buyer` of `form.buyer`. If there is no field with a name, the exception lists the empty ones.
- A field may lock other fields once it is signed. PlasticPdf writes this into the signature, and validators then report
  later changes to those fields.
- Fields with requirements for their signature that PlasticPdf cannot check, such as a list of allowed reasons, are refused.
- PlasticPdf does not check whether earlier signatures allow further changes. The author of a document can certify it so
  that even another signature breaks the certification.
- Some forms leave it to the viewer to draw their fields, for example those made with LibreOffice. Acrobat and other viewers
  then may not show signatures. The first signature therefore ends this and draws the fields whose appearance is missing or
  outdated. If PlasticPdf cannot draw the form as viewers do, for example an amount that a script formats or characters outside
  Windows-1252, the form stays as it is, and these viewers still may not show the signature. PdfPig's `form.NeedAppearances`
  of the signed document is then still `true`.
- If nobody has to fill in such a form any more, you can also call `FlattenForm` before the first signature. Amounts then show
  without their format, and such characters as `?`. This removes all fields, also those for signatures, so add these afterwards.

**If the private key is kept elsewhere**, in a hardware security module (HSM), on a smart card or in a cloud key service,
pass it apart from the certificate, as an `RSA` or `ECDsa` object that signs there. The key stays where it is and only
signs a hash. With an RSA key in Azure Key Vault, for example:

```csharp
using var key = cryptographyClient.CreateRSA();   // a CryptographyClient of Azure.Security.KeyVault.Keys

editor.Sign(new PdfSignature(certificate, key) { Reason = "Approved" });
File.WriteAllBytes("contract-signed.pdf", await editor.BuildAsync());
```

- For a smart card whose certificate is in the Windows certificate store, pass `certificate.GetRSAPrivateKey()` or
  `certificate.GetECDsaPrivateKey()`. With the certificate alone, .NET does not ask for the PIN and signing fails.
- Some .NET libraries for such devices and services have no `RSA` or `ECDsa` object, among them those of AWS KMS and Google
  Cloud KMS. Then derive a class from `RSA` or `ECDsa` that overrides `KeySize` and `SignHash` and calls the service. For
  ECDSA, it has to return r and s one after the other, not the DER structure these two services answer with. Set
  `HashAlgorithm` to the hash the key is made for, for example SHA-384 for a P-384 key; the default is SHA-256.
- RSA keys have to allow PKCS #1 v1.5 signatures.

Separate keys need .NET 8 or later.

### Making scans searchable

```csharp
using PlasticPdf;
using PlasticPdf.Ocr;
using UglyToad.PdfPig;

using var document = PdfDocument.Open("scan.pdf");
var editor = new PdfEditor(document);

editor.AddOcrTextLayer();   // all pages that have no text yet

File.WriteAllBytes("searchable.pdf", editor.Build());
```

The pages look the same, but their text can be searched, selected and copied, and PdfPig reads it like any other text:
every word is there as invisible text, at the place where the scan shows it. Pages that were scanned sideways, upside
down or a little tilted work too.

The recognition is the work of two other projects of the PdfPig ecosystem:
[PdfPig.Rendering.Skia](https://github.com/BobLd/PdfPig.Rendering.Skia) renders the pages, and
[RapidOcrNet](https://github.com/BobLd/RapidOcrNet) reads them with PaddleOCR's models. It runs on your machine;
nothing is sent to a service. The models that come with RapidOcrNet are for languages with Latin script. Pass a
`RapidOcr` of your own to use others, for example for Chinese and Japanese, and to load the models only once for
several documents:

```csharp
using RapidOcrNet;

using var ocr = new RapidOcr();
ocr.InitModels(OcrTextLayer.BundledModels);   // or another RapidOcrModelSet

editor.AddOcrTextLayer(ocr, pageNumbers: [1, 2]);
```

**Another OCR engine**, or .NET Framework, which RapidOcrNet does not support: `PdfEditor.AddTextLayer` in the package
`PlasticPdf` takes the words of any engine, in any script, with their areas on the page.

### HTML to PDF

```csharp
using PlasticPdf.Chromium;

await using var renderer = new ChromiumPdfRenderer();   // finds Chrome/Edge or downloads chrome-headless-shell
renderer.RenderOptions.PaperSize = PaperSize.A4;
renderer.RenderOptions.HtmlHeader = new HtmlHeaderFooter("<div style='text-align:right'>{title}</div>");
renderer.RenderOptions.TextFooter = new TextHeaderFooter { CenterText = "Page {page} of {total-pages}" };

File.WriteAllBytes("invoice.pdf", await renderer.RenderHtmlAsync(html, baseUrl: "assets/"));
File.WriteAllBytes("site.pdf", await renderer.RenderUrlAsync("https://example.com"));
File.WriteAllBytes("readme.pdf", await renderer.RenderMarkdownFileAsync("README.md"));
```

The renderer returns the PDF's bytes: open them with PdfPig to read them, or with `PdfEditor` to change them.

**Untrusted HTML.** The browser loads everything the HTML references (images, style sheets, fonts, frames), even
with JavaScript turned off, and what it loads ends up in the PDF. HTML that users can influence, for example a name
in an invoice template, can therefore pull internal pages or cloud metadata into the PDF (server-side request
forgery). For such HTML:

```csharp
renderer.RenderOptions.RequestFilter = RequestFilters.NoNetwork;   // or PublicInternetOnly, or Hosts("cdn.example.com")
renderer.RenderOptions.EnableJavaScript = false;
```

and give it a local base folder only if its files may end up in the PDF. `NoNetwork` allows only inline resources such
as data URIs and local files; `PublicInternetOnly` blocks loopback, private, link-local and other non-public IPv4 and
IPv6 addresses.

**Local files** (HTML and Markdown files, zip files, a local base folder) are served to the browser by PlasticPdf
itself, from the folder or straight from the zip file: a page can load the files in its folder and subfolders and no
others, and nothing is extracted to temporary folders. A page that links outside its folder, for example
`docs/page.html` to `../css/style.css`, needs a folder that holds both; files outside are left out without an error:

```csharp
var options = new ChromiumRenderOptions { LocalRoot = "site" };   // site/docs/page.html may load site/css/style.css
await renderer.RenderHtmlFileAsync("site/docs/page.html", options);
```

**A browser that is already running.** Instead of starting a browser, the renderer can connect to one, for example
a browser in a container that several services share. Every render gets its own browser context, so renders do not
see each other's cookies:

```csharp
await using var renderer = new ChromiumPdfRenderer(new ChromiumBrowserOptions
{
    Endpoint = new Uri("http://127.0.0.1:9222"),   // or ws://…/devtools/browser/…, or PLASTICPDF_CHROMIUM_ENDPOINT
});

await renderer.RenderUrlAsync("https://example.com", output);   // writes the PDF into a stream
```

Local files work with it too, as PlasticPdf serves them itself.

### Pages as images

PlasticPdf does not render pages. Use [PdfPig.Rendering.Skia](https://github.com/BobLd/PdfPig.Rendering.Skia)
from the PdfPig maintainers:

```csharp
using UglyToad.PdfPig;
using UglyToad.PdfPig.Rendering.Skia;

using var document = PdfDocument.Open("report.pdf", SkiaRenderingParsingOptions.Instance);
document.AddSkiaPageFactory();

for (var page = 1; page <= document.NumberOfPages; page++)
{
    using var png = document.GetPageAsPng(page, scale: 2);   // 2 pixels per point = 144 dpi
    File.WriteAllBytes($"report-{page}.png", png.ToArray());
}
```

### How editing works

`PdfEditor` writes all changes as one incremental update with PdfPig's `PdfIncrementalUpdateBuilder`: the original
bytes stay untouched, so existing signatures remain valid and the edit can be undone by truncating the file.

**PDF/A documents** (and so ZUGFeRD and Factur-X invoices) require every font to be embedded. PlasticPdf writes text
with standard fonts that it cannot embed yet, so for a document whose metadata claims PDF/A it refuses changes that
write text, with an `InvalidOperationException`. Rotating pages works, and so does making scans searchable: the font of
invisible text need not be embedded. Signing works too; if the signature is visible, set its `AppearanceText` to `""` to leave
the area blank. Set `editor.AllowPdfAViolations = true` to write text anyway; the document then no longer conforms to the
PDF/A it claims.

## Packages

| Package | Content | State |
|---|---|---|
| `PlasticPdf` | Editing existing documents on top of PdfPig | alpha |
| `PlasticPdf.Chromium` | HTML, URL, Markdown, XML/XSLT, zipped sites → PDF with Chromium | alpha |
| `PlasticPdf.Ocr` | Scans → searchable PDFs with RapidOcrNet | alpha |

Targets: .NET Standard 2.0 (.NET Framework 4.6.2+, .NET Core 3.1+), .NET 8 and .NET 10, on Windows, Linux and
macOS. `PlasticPdf.Ocr` needs .NET 8 or later, like RapidOcrNet.

PlasticPdf currently builds on a PdfPig nightly (`0.1.17-alpha`), because it uses features of PdfPig master
(`PdfIncrementalUpdateBuilder`, document revisions). It moves to PdfPig 0.1.17 once that is released.

## Relationship to PdfPig

Low-level capabilities that are missing in PdfPig are not re-implemented here; they are collected in
[docs/pdfpig-upstream.md](docs/pdfpig-upstream.md) to be contributed to PdfPig.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md), in particular the clean-room rules: features may be taken from the public
documentation of commercial products, their implementation may not.
