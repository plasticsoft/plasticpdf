# Contributing to PlasticPdf

## Ground rules

### 1. PlasticPdf complements PdfPig, it does not rebuild it

- Use PdfPig's types and infrastructure: tokens (`DictionaryToken.With/Without`), `PdfIncrementalUpdateBuilder`,
  `PdfDocumentBuilder`, the content stream operations in `UglyToad.PdfPig.Graphics.Operations`, font metrics,
  encodings, `TransformationMatrix`.
- Do not wrap features PdfPig already has (text and image extraction, merging, creating documents, reading forms,
  bookmarks, metadata or attachments). Users use PdfPig for those; the README points them there.
- No second object model, parser or writer. If a feature needs a low-level capability PdfPig lacks or keeps
  internal, add it to [docs/pdfpig-upstream.md](docs/pdfpig-upstream.md) and propose it to PdfPig instead of
  re-implementing it here.
- Page numbers are 1-based, as in PdfPig.

### 2. Clean room: no reverse engineering

PlasticPdf offers features that commercial PDF libraries advertise. Features and the shape of simple APIs
may be taken from their **public documentation**. Not allowed:

- downloading, decompiling, disassembling or inspecting their binaries or NuGet packages,
- analysing their output files or network traffic to learn how they work,
- copying their code, documentation text or samples.

Implementations follow the PDF specification (ISO 32000), open-source code with compatible licenses, and our own
design.

## Development

```sh
dotnet build PlasticPdf.slnx
dotnet test --solution PlasticPdf.slnx
```

- .NET 10, nullable enabled, warnings are errors, XML documentation for public members.
- Tests create their input with PdfPig's `PdfDocumentBuilder` and check results by opening them with PdfPig.
- Commits follow [Conventional Commits](https://www.conventionalcommits.org/en/v1.0.0/).
