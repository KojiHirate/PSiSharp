using PsCore.Engine;
using PsCore.Graphics;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>欧文フォントの Encoding 配列・フォント辞書・definefont / selectfont / findencoding / glyphshow。</summary>
public class EncodingTests
{
    [Theory]
    [InlineData("StandardEncoding 65 get", "/A")]
    [InlineData("StandardEncoding 39 get", "/quoteright")]
    [InlineData("StandardEncoding 96 get", "/quoteleft")]
    [InlineData("StandardEncoding 8#341 get", "/AE")]
    [InlineData("StandardEncoding 8#351 get", "/Oslash")]
    [InlineData("StandardEncoding 8#256 get", "/fi")]
    [InlineData("StandardEncoding 128 get", "/.notdef")]
    [InlineData("StandardEncoding 200 get", "/dieresis")]
    [InlineData("StandardEncoding length", "256")]
    [InlineData("ISOLatin1Encoding 8#351 get", "/eacute")]
    [InlineData("ISOLatin1Encoding 8#055 get", "/minus")]
    [InlineData("ISOLatin1Encoding 8#255 get", "/hyphen")]
    [InlineData("ISOLatin1Encoding 8#220 get", "/dotlessi")]
    [InlineData("ISOLatin1Encoding 8#377 get", "/ydieresis")]
    [InlineData("/ISOLatin1Encoding findencoding ISOLatin1Encoding eq", "true")]
    [InlineData("/Helvetica findfont /Encoding get StandardEncoding eq", "true")]
    public void EncodingArrays(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Theory]
    [InlineData("A", "A")]
    [InlineData("quoteright", "’")]
    [InlineData("eacute", "é")]
    [InlineData("fi", "ﬁ")]
    [InlineData("Euro", "€")]
    [InlineData("uni3042", "あ")]
    [InlineData("uni00410042", "AB")]
    [InlineData("u1F600", "\U0001F600")]
    [InlineData("a.sc", "a")]
    [InlineData(".notdef", null)]
    [InlineData("nosuchglyph", null)]
    [InlineData("uniD800", null)]
    public void GlyphNamesToUnicode(string name, string? expected)
    {
        Assert.Equal(expected, GlyphNames.ToUnicode(name));
    }

    [Fact]
    public void FontReadsAsDictionary()
    {
        Assert.Equal("/Helvetica", Ps.Eval("/Helvetica findfont /FontName get"));
        Assert.Equal("1", Ps.Eval("/Helvetica findfont /FontType get"));
        Assert.Equal("true true false", Ps.Eval("/Helvetica findfont dup /Encoding known exch dup /FID known exch /Nope known"));
        Assert.Equal(0.012, Ps.EvalNumber("/Helvetica findfont 12 scalefont /FontMatrix get 0 get"), precision: 6);
        Assert.Equal("true", Ps.Eval("/Helvetica findfont length 5 gt"));
        Assert.Equal("true", Ps.Eval("0 /Helvetica findfont { pop pop 1 add } forall 5 gt"));
    }

    [Fact]
    public void ReencodeIdiomWithDefinefont()
    {
        // 定番の再エンコード: 複製して /Encoding を差し替え、別名で definefont
        Assert.Equal("/eacute /Helvetica-ISO true", Ps.Eval("""
            /Helvetica findfont dup length dict begin
              { 1 index /FID ne { def } { pop pop } ifelse } forall
              /Encoding ISOLatin1Encoding def
              currentdict
            end
            /Helvetica-ISO exch definefont pop
            /Helvetica-ISO findfont /Encoding get 8#351 get
            /Helvetica-ISO findfont /FontName get
            FontDirectory /Helvetica-ISO known
            """));
    }

    private static double Width(string program) => Ps.EvalNumber(program + " stringwidth pop");

    [Fact]
    public void EncodingDecidesWhichGlyphIsShown()
    {
        // StandardEncoding では \351 は Oslash、ISOLatin1Encoding では eacute
        var standardOslash = Width("/Helvetica findfont 100 scalefont setfont (\\351)");
        var isoEacute = Width("""
            /Helvetica findfont dup length dict copy dup /Encoding ISOLatin1Encoding put /H-ISO exch definefont 100 scalefont setfont (\351)
            """);
        var oslash = Ps.EvalNumber("/Helvetica findfont 100 scalefont setfont 0 0 moveto /Oslash glyphshow currentpoint pop");
        var eacute = Ps.EvalNumber("/Helvetica findfont 100 scalefont setfont 0 0 moveto /eacute glyphshow currentpoint pop");
        Assert.Equal(oslash, standardOslash, 3);
        Assert.Equal(eacute, isoEacute, 3);
        Assert.NotEqual(standardOslash, isoEacute, 3);

        // 未定義（.notdef）のバイトは描かず、幅も 0
        Assert.Equal(0, Width("/Helvetica findfont 100 scalefont setfont (\\200\\201)"), 6);
        Assert.Equal(Width("/Helvetica findfont 100 scalefont setfont (AB)"), Width("/Helvetica findfont 100 scalefont setfont (A\\200B)"), 6);
    }

    [Fact]
    public void CustomEncodingArray()
    {
        // 自前の配列: 0 番に /A、1 番に /B
        var custom = Width("""
            /Helvetica findfont dup length dict copy
            dup /Encoding 256 array dup 0 /A put dup 1 /B put
              dup 2 1 255 { /.notdef put dup } for pop put
            /Custom exch definefont 100 scalefont setfont <000102>
            """);
        Assert.Equal(Width("/Helvetica findfont 100 scalefont setfont (AB)"), custom, 6);
    }

    [Fact]
    public void ShowDrawsMappedGlyphs()
    {
        // quoteright（’）を描く: StandardEncoding の (') は右シングル引用符
        using var standard = SkiaRenderer.Render("/Helvetica findfont 80 scalefont setfont 10 10 moveto (') show", 100, 100);
        using var glyph = SkiaRenderer.Render("/Helvetica findfont 80 scalefont setfont 10 10 moveto /quoteright glyphshow", 100, 100);
        Assert.Equal(Ink(standard), Ink(glyph));
        Assert.True(Ink(standard) > 0);

        static int Ink(SkiaRenderer r)
        {
            var count = 0;
            for (var y = 0; y < 100; y++)
            {
                for (var x = 0; x < 100; x++)
                {
                    count += r.Bitmap.GetPixel(x, y).Red < 128 ? 1 : 0;
                }
            }

            return count;
        }
    }

    [Fact]
    public void SelectfontAndUndefinefont()
    {
        Assert.Equal(24.0 / 1000, Ps.EvalNumber("/Helvetica 24 selectfont currentfont /FontMatrix get 0 get"), precision: 6);
        Assert.Equal(-0.01, Ps.EvalNumber("/Helvetica [10 0 0 -10 0 0] selectfont currentfont /FontMatrix get 3 get"), precision: 6);
        Assert.Equal("true false", Ps.Eval("/Foo /Helvetica findfont definefont pop FontDirectory /Foo known /Foo undefinefont FontDirectory /Foo known"));
    }

    [Fact]
    public void DictionaryCanBeUsedAsFont()
    {
        // definefont していない辞書も setfont / scalefont に使える（/FontName から探す）
        Assert.Equal("true", Ps.Eval("<< /FontName /Helvetica /FontMatrix [0.012 0 0 0.012 0 0] >> setfont (A) stringwidth pop 0 gt"));
        Assert.Equal("/Times-Roman", Ps.Eval("<< /FontName /Times-Roman >> 10 scalefont /FontName get"));
    }

    [Fact]
    public void JapaneseFontsKeepCMapDecoding()
    {
        Assert.Equal("false", Ps.Eval("/Ryumin-Light-RKSJ-H findfont /Encoding known"));
        Assert.Equal("0", Ps.Eval("/Ryumin-Light-RKSJ-H findfont /FontType get"));
    }

    [Theory]
    [InlineData("/Foo 5 definefont", "typecheck", "definefont")]
    [InlineData("/Foo << /FontName 5 >> definefont", "invalidfont", "definefont")]
    [InlineData("/Foo << /FontName /Helvetica /Encoding 5 >> definefont", "invalidfont", "definefont")]
    [InlineData("/NoSuch findencoding", "undefinedresource", "findencoding")]
    [InlineData("5 findencoding", "typecheck", "findencoding")]
    [InlineData("5 glyphshow", "typecheck", "glyphshow")]
    [InlineData("/Helvetica (x) selectfont", "typecheck", "selectfont")]
    [InlineData("5 setfont", "typecheck", "setfont")]
    [InlineData("5 undefinefont", "typecheck", "undefinefont")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }
}
