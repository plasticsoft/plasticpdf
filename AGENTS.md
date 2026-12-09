# Agent instructions for PlasticPdf

PlasticPdf adds PDF features to .NET that PdfPig lacks (the ones commercial PDF libraries sell). It is
an open-source project for the PdfPig community: code, comments, docs and commit messages are in English.

Read [CONTRIBUTING.md](CONTRIBUTING.md) before changing anything. The two ground rules are non-negotiable:

1. **Do not rebuild PdfPig.** Use PdfPig's tokens, builders, content stream operations, metrics and encodings. Do
   not wrap features PdfPig already has. No own object model, parser or writer. Missing or internal low-level
   capabilities go to [docs/pdfpig-upstream.md](docs/pdfpig-upstream.md), not into this repository.
2. **Clean room.** No reverse engineering of commercial PDF libraries: no downloading, decompiling or
   inspecting their packages, no analysing their output. Their public documentation may be used for feature lists.

Keep [docs/feature-matrix.md](docs/feature-matrix.md) up to date when a feature is added.

## Commands

```sh
dotnet build PlasticPdf.slnx
dotnet test --solution PlasticPdf.slnx
```

Tests run on Microsoft.Testing.Platform (`global.json`); pass `TestContext.Current.CancellationToken` to PdfPig
methods that take a cancellation token.
