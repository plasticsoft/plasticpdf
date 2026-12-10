using PlasticPdf.Internal;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Tokens;
using UglyToad.PdfPig.Writer;

namespace PlasticPdf.Tests.Forms;

/// <summary>A form with one field of every kind, added to a test document with PdfPig's update builder.</summary>
internal static class TestForms
{
    public static byte[] Create(bool withXfa = false, bool needAppearances = false)
    {
        using var document = PdfDocument.Open(TestDocuments.WithPages(1));
        var builder = new PdfIncrementalUpdateBuilder(document);
        var objects = new ObjectAccess(document, builder);
        var page = new PageEditor(objects).GetPage(1);
        var pageReference = new IndirectReferenceToken(page.Reference);

        var helvetica = objects.Add(Dictionary(("Type", Name("Font")), ("Subtype", Name("Type1")), ("BaseFont", Name("Helvetica")), ("Encoding", Name("WinAnsiEncoding"))));
        var widgets = new List<IToken>();

        IndirectReferenceToken Widget(string? name, string? type, double[] rect, params (string Key, IToken Value)[] entries)
        {
            var all = new List<(string, IToken)>
            {
                ("Type", Name("Annot")),
                ("Subtype", Name("Widget")),
                ("Rect", Numbers(rect)),
                ("P", pageReference),
                ("F", new NumericToken(4)),
            };
            if (name is not null)
            {
                all.Add(("T", new StringToken(name)));
            }

            if (type is not null)
            {
                all.Add(("FT", Name(type)));
            }

            all.AddRange(entries);
            var reference = objects.Add(Dictionary([.. all]));
            widgets.Add(reference);
            return reference;
        }

        IndirectReferenceToken Box() => objects.Add(new StreamToken(
            Dictionary(("Type", Name("XObject")), ("Subtype", Name("Form")), ("BBox", Numbers([0, 0, 15, 15]))),
            System.Text.Encoding.ASCII.GetBytes("0 g 3 3 9 9 re f")));

        IndirectReferenceToken Empty() => objects.Add(new StreamToken(
            Dictionary(("Type", Name("XObject")), ("Subtype", Name("Form")), ("BBox", Numbers([0, 0, 15, 15]))),
            []));

        var name = Widget("name", "Tx", [100, 700, 300, 720], ("DA", new StringToken("/Helv 0 Tf 0 g")));

        var street = Widget("street", null, [100, 670, 300, 690], ("DA", new StringToken("/Helv 10 Tf 0 0 1 rg")), ("Q", new NumericToken(1)));
        var address = objects.Add(Dictionary(("T", new StringToken("address")), ("FT", Name("Tx")), ("Kids", new ArrayToken([street]))));
        objects.Replace(street.Data, ((DictionaryToken)objects.Get(street.Data)).With(NameToken.Parent, address));

        var notes = Widget("notes", "Tx", [100, 550, 300, 650], ("Ff", new NumericToken(1 << 12)));
        var agree = Widget("agree", "Btn", [100, 520, 115, 535], ("MK", Dictionary(("BC", Numbers([0])))));
        var newsletter = Widget("newsletter", "Btn", [130, 520, 145, 535], ("AS", Name("Off")), ("AP", Dictionary(("N", Dictionary(("On", Box()), ("Off", Empty()))))));

        var red = Widget(null, null, [100, 490, 115, 505], ("AS", Name("Off")), ("AP", Dictionary(("N", Dictionary(("Red", Box()), ("Off", Empty()))))));
        var blue = Widget(null, null, [130, 490, 145, 505], ("AS", Name("Off")), ("AP", Dictionary(("N", Dictionary(("Blue", Box()), ("Off", Empty()))))));
        var color = objects.Add(Dictionary(("T", new StringToken("color")), ("FT", Name("Btn")), ("Ff", new NumericToken(1 << 15)), ("Kids", new ArrayToken([red, blue]))));
        foreach (var kid in new[] { red, blue })
        {
            objects.Replace(kid.Data, ((DictionaryToken)objects.Get(kid.Data)).With(NameToken.Parent, color));
        }

        var country = Widget("country", "Ch", [100, 450, 300, 470], ("Ff", new NumericToken(1 << 17)), ("Opt", new ArrayToken(
        [
            new ArrayToken([new StringToken("DE"), new StringToken("Germany")]),
            new ArrayToken([new StringToken("FR"), new StringToken("France")]),
        ])));
        var languages = Widget("languages", "Ch", [100, 380, 300, 440], ("Opt", new ArrayToken([new StringToken("English"), new StringToken("German"), new StringToken("French")])));
        var pin = Widget("pin", "Tx", [100, 340, 180, 360], ("Ff", new NumericToken(1 << 24)), ("MaxLen", new NumericToken(4)));
        var secret = Widget("secret", "Tx", [100, 300, 300, 320], ("F", new NumericToken(4 | 2)), ("V", new StringToken("Hidden value")));
        var prefilled = Widget("prefilled", "Tx", [100, 260, 300, 280], ("V", new StringToken("Prefilled value")));

        page.Update(page.Dictionary.With(NameToken.Annots, new ArrayToken(widgets)));

        var form = Dictionary(
            ("Fields", new ArrayToken([name, address, notes, agree, newsletter, color, country, languages, pin, secret, prefilled])),
            ("DA", new StringToken("/Helv 0 Tf 0 g")),
            ("DR", Dictionary(("Font", Dictionary(("Helv", helvetica))))));
        if (withXfa)
        {
            form = form.With(NameToken.Create("XFA"), new StringToken("<xdp:xdp/>"));
        }

        if (needAppearances)
        {
            form = form.With(NameToken.Create("NeedAppearances"), BooleanToken.True);
        }

        var root = document.Structure.Trailer.Root;
        objects.Replace(root, ((DictionaryToken)objects.Get(root)).With(NameToken.AcroForm, objects.Add(form)));
        return builder.Build();
    }

    private static NameToken Name(string value) => NameToken.Create(value);

    private static ArrayToken Numbers(double[] values) => new(values.Select(x => (IToken)new NumericToken(x)).ToArray());

    /// <summary>A dictionary; a key given twice takes the later value.</summary>
    private static DictionaryToken Dictionary(params (string Key, IToken Value)[] entries)
    {
        var result = new Dictionary<NameToken, IToken>();
        foreach (var (key, value) in entries)
        {
            result[NameToken.Create(key)] = value;
        }

        return new DictionaryToken(result);
    }
}
