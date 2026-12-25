namespace PlasticPdf.Forms;

/// <summary>A field of an XFDF file whose value <see cref="PdfEditor.ImportXfdf"/> has not set.</summary>
/// <param name="Name">The full name of the field in the file.</param>
/// <param name="Reason">Why its value was not set, as a sentence for a log or a message. It may quote the value.</param>
/// <param name="IsUnknown">Whether the form has no field with this name. If it has one, the field does not take the value.</param>
public sealed record SkippedField(string Name, string Reason, bool IsUnknown);
