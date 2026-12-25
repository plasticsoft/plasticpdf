using PlasticPdf.Stamping;
using UglyToad.PdfPig.Fonts.Standard14Fonts;

namespace PlasticPdf.Tests;

public sealed class StandardFontTextTests
{
    [Fact]
    public void Encode_KeepsAllCharactersOfWindows1252()
    {
        // 0x80 to 0x9F, where the encoding differs from Latin-1; a zero is a code without character.
        const string High = "€\0‚ƒ„…†‡ˆ‰Š‹Œ\0Ž\0\0‘’“”•–—˜™š›œ\0žŸ";
        var characters = Enumerable.Range(0x20, 0xE0).Select(x => x is >= 0x80 and < 0xA0 ? High[x - 0x80] : (char)x).ToList();
        var font = StandardFontText.Get(Standard14Font.Helvetica);

        Assert.Equal(0xE0, characters.Count);
        for (var code = 0x20; code <= 0xFF; code++)
        {
            var character = characters[code - 0x20];
            if (character is not '\0' and not '\x7F')
            {
                Assert.True(StandardFontText.CanEncode(character.ToString()), $"U+{(int)character:X4}");
                Assert.Equal(code, Assert.Single(font.Encode(character.ToString())));
            }
        }
    }

    [Theory]
    [InlineData("ąż", "??")]
    [InlineData("π 5", "? 5")]
    [InlineData("a\tb\n", "a?b?")]
    public void Encode_ReplacesOtherCharacters(string text, string shown)
    {
        Assert.False(StandardFontText.CanEncode(text));
        Assert.Equal(shown, System.Text.Encoding.ASCII.GetString(StandardFontText.Get(Standard14Font.Helvetica).Encode(text)));
    }
}
