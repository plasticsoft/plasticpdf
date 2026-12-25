# Contributing to PlasticPdf

## Ground rules

### 1. PlasticPdf complements PdfPig, it does not rebuild it

- Use PdfPig's types and infrastructure: tokens (`DictionaryToken.With/Without`), `PdfIncrementalUpdateBuilder`,
  `PdfDocumentBuilder`, the content stream operations in `UglyToad.PdfPig.Graphics.Operations`, font metrics,
  encodings, `TransformationMatrix`.
- Do not wrap features PdfPig already has (text and image extraction, merging, creating documents, reading forms,
  bookmarks, metadata or attachments). Users use PdfPig for those; the README points them there.
- The same goes for projects of the PdfPig ecosystem, such as
  [PdfPig.Rendering.Skia](https://github.com/BobLd/PdfPig.Rendering.Skia) for rendering pages to images and
  [RapidOcrNet](https://github.com/BobLd/RapidOcrNet) for text recognition: point users to them, or build on them,
  instead of wrapping or competing with them.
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

- Libraries target netstandard2.0 (.NET Framework 4.6.2+, .NET Core 3.1+), net8.0 and net10.0; nullable enabled,
  warnings are errors, XML documentation for public members. Any .NET SDK from 10.0.400 on builds the repository.
  PlasticPdf.Ocr targets net8.0 and net10.0 only, like RapidOcrNet.
- Tests run on net8.0 and net10.0. The netstandard2.0 build is only exercised by the net48 tests, which are added
  when building on Windows: run the tests on Windows before relying on .NET Framework behavior. Test code must
  compile for net48 too (no range syntax, no APIs newer than .NET Framework).
- netstandard2.0 has APIs that .NET Framework 4.6.2 lacks, for example `Enumerable.Append`. No build and no test
  notices this, as the tests run on 4.8.1, so look up in the documentation of an API which versions have it.
- Tests create their input with PdfPig's `PdfDocumentBuilder` and check results by opening them with PdfPig.
- Commits follow [Conventional Commits](https://www.conventionalcommits.org/en/v1.0.0/).
