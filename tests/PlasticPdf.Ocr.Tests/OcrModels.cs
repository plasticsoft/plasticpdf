using RapidOcrNet;

namespace PlasticPdf.Ocr.Tests;

/// <summary>The text recognition, shared by the tests of a class.</summary>
public sealed class OcrModels : IDisposable
{
    // The test classes run at the same time. With all cores for each of them, they would slow each other down.
    public OcrModels() => Ocr.InitModels(OcrTextLayer.BundledModels, numThread: 2);

    public RapidOcr Ocr { get; } = new();

    public void Dispose() => Ocr.Dispose();
}
