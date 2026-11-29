using PsCore.Engine;
using PsCore.Filters;
using PsCore.Graphics;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>埋め込み Type 1 フォント: eexec・字形の命令列（Subrs・Flex・seac・lenIV）・描画と字送り。ページは 100 × 100。</summary>
public class Type1FontTests
{
    // 1000 単位のグリフ空間
    private static readonly Dictionary<string, string> Glyphs = new()
    {
        [".notdef"] = "0 500 hsbw endchar",
        // 正方形（100..900）、字送り 1000
        ["square"] = "0 1000 hsbw 100 100 rmoveto 800 hlineto 800 vlineto -800 hlineto closepath endchar",
        // 左半分だけの長方形（サブルーチン 4 が縦線を引く）。ヒントの置き換え（1 3 callothersubr pop callsubr）も通す
        ["half"] = "0 600 hsbw 100 100 rmoveto 5 1 3 callothersubr pop callsubr 300 hlineto 4 callsubr -300 hlineto closepath endchar",
        // Flex で作る山形（(100,100) → 頂点 (500, 600) → (900,100)）
        ["flex"] = "0 1000 hsbw 100 100 rmoveto 1 callsubr " +
                   "400 500 rmoveto 2 callsubr -400 -500 rmoveto 2 callsubr 100 200 rmoveto 2 callsubr 300 300 rmoveto 2 callsubr " +
                   "100 0 rmoveto 2 callsubr 200 -300 rmoveto 2 callsubr 100 -200 rmoveto 2 callsubr 50 900 100 0 callsubr closepath endchar",
        // seac 用の基の文字（A = 0x41）とアクセント（acute = 0xC2）
        ["A"] = "0 700 hsbw 100 0 rmoveto 500 hlineto 400 vlineto -500 hlineto closepath endchar",
        ["acute"] = "0 300 hsbw 0 0 rmoveto 200 hlineto 100 vlineto -200 hlineto closepath endchar",
        // Aacute = A + acute を (adx − asb, ady) = (300, 600) に
        ["Aacute"] = "0 700 hsbw 0 300 600 65 194 seac",
        // 曲線の命令（vhcurveto / hvcurveto / rrcurveto）と div、sbw
        ["curves"] = "0 0 800 0 sbw 100 500 rmoveto 0 200 100 200 vhcurveto 200 0 100 -200 hvcurveto 0 -100 -100 -200 -200 -200 rrcurveto 3000 10 div 0 rlineto closepath endchar",
        ["broken"] = "0 500 hsbw 100 100 rmoveto bogus endchar",
    };

    // 標準的な Subrs（0〜3 は Flex とヒントの置き換え）+ 4 = 縦線
    private static readonly string[] Subrs =
    [
        "3 0 callothersubr pop pop setcurrentpoint return",
        "0 1 callothersubr return",
        "0 2 callothersubr return",
        "return",
        "0 800 rlineto return",
        "return",
    ];

    // Encoding: a = square, b = half, c = flex, A = Aacute（StandardEncoding とは違う配置）
    private const string CustomEncoding =
        "256 array 0 1 255 { 1 index exch /.notdef put } for dup 97 /square put dup 98 /half put dup 99 /flex put dup 100 /curves put dup 65 /Aacute put dup 101 /broken put";

    private static string Font(bool hex = false, int lenIV = 4) =>
        Type1Builder.Font("TestType1", Glyphs, Subrs, hex, lenIV, CustomEncoding);

    private static SkiaRenderer Render(string program, bool hex = false) =>
        SkiaRenderer.Render(Font(hex) + program, 100, 100);

    private static SKColor At(SkiaRenderer r, int x, int y) => r.Bitmap.GetPixel(x, 100 - y);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EexecDefinesFontAndContinuesAfterTrailer(bool hex)
    {
        // フォントの後のプログラムも続けて実行され、mark … cleartomark でスタックに何も残らない
        Assert.Equal("/TestType1 1 true 42", Ps.Eval(Font(hex) + """
            /TestType1 findfont dup /FontName get exch dup /FontType get exch /CharStrings known 42
            """));
        Assert.Equal("0", Ps.Eval(Font(hex) + "count"));
    }

    [Fact]
    public void ShowDrawsCharStrings()
    {
        using var r = Render("/TestType1 findfont 50 scalefont setfont 0 0 moveto (a) show");
        Assert.Equal(SKColors.Black, At(r, 25, 25));    // 正方形（5..45）
        Assert.Equal(SKColors.White, At(r, 2, 2));
        Assert.Equal(SKColors.White, At(r, 47, 47));
        Assert.Equal("50.0", Ps.Eval(Font() + "/TestType1 findfont 50 scalefont setfont (a) stringwidth pop"));
    }

    [Fact]
    public void SubroutinesAndHintReplacement()
    {
        using var r = Render("/TestType1 findfont 100 scalefont setfont 0 0 moveto (b) show");
        Assert.Equal(SKColors.Black, At(r, 25, 50));    // 10..40 × 10..90
        Assert.Equal(SKColors.White, At(r, 50, 50));
        Assert.Equal("60.0", Ps.Eval(Font() + "/TestType1 findfont 100 scalefont setfont (b) stringwidth pop"));
    }

    [Fact]
    public void FlexMakesCurves()
    {
        // 山形の頂上付近（50, 55）は塗られ、両端の上（12, 50）は塗られない
        using var r = Render("/TestType1 findfont 100 scalefont setfont 0 0 moveto (c) show");
        Assert.Equal(SKColors.Black, At(r, 50, 30));
        Assert.Equal(SKColors.White, At(r, 12, 50));
        Assert.Equal("true", Ps.Eval(Font() + "/TestType1 findfont 100 scalefont setfont 0 0 moveto (c) true charpath pathbbox exch pop exch pop exch pop 55 gt"));
    }

    [Fact]
    public void SeacComposesAccent()
    {
        using var r = Render("/TestType1 findfont 100 scalefont setfont 0 0 moveto (A) show");
        Assert.Equal(SKColors.Black, At(r, 30, 20));    // 基の文字（10..60 × 0..40）
        Assert.Equal(SKColors.Black, At(r, 40, 65));    // アクセント（30..50 × 60..70）
        Assert.Equal(SKColors.White, At(r, 20, 65));
        Assert.Equal("70.0", Ps.Eval(Font() + "/TestType1 findfont 100 scalefont setfont (A) stringwidth pop"));
    }

    [Fact]
    public void CurveCommandsDivAndSbw()
    {
        Assert.Equal("80.0", Ps.Eval(Font() + "/TestType1 findfont 100 scalefont setfont (d) stringwidth pop"));
        using var r = Render("/TestType1 findfont 100 scalefont setfont 0 0 moveto (d) show");
        Assert.Contains(Enumerable.Range(0, 100), x => At(r, x, 55).Red < 128);
    }

    [Fact]
    public void GlyphshowAndUnknownNames()
    {
        // Encoding に無い名前も glyphshow で描ける。無い名前は .notdef（字送り 500）
        Assert.Equal("100.0 50.0", Ps.Eval(Font() + "/TestType1 findfont 100 scalefont setfont 0 0 moveto /square glyphshow currentpoint pop /nosuch glyphshow currentpoint pop 100 sub"));
        Assert.Equal("50.0", Ps.Eval(Font() + "/TestType1 findfont 100 scalefont setfont (z) stringwidth pop"));   // Encoding で .notdef
    }

    [Fact]
    public void ReencodingKeepsCharStrings()
    {
        // 定番の再エンコード: Encoding を差し替えても字形は CharStrings から
        Assert.Equal("100.0", Ps.Eval(Font() + """
            /TestType1 findfont dup length dict begin
              { 1 index /FID ne { def } { pop pop } ifelse } forall
              /Encoding 256 array 0 1 255 { 1 index exch /.notdef put } for dup 120 /square put def
              currentdict
            end /Re exch definefont 100 scalefont setfont (x) stringwidth pop
            """));
    }

    [Fact]
    public void ShowVariantsWorkWithType1()
    {
        Assert.Equal("170.0", Ps.Eval(Font() + "/TestType1 findfont 100 scalefont setfont 0 0 moveto 5 0 (ab) ashow currentpoint pop"));
        Assert.Equal("[97 98]", Ps.Eval(Font() + "/TestType1 findfont 100 scalefont setfont 0 0 moveto [ { } (abc) kshow ] 0 2 getinterval"));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(4)]
    public void LenIV(int lenIV)
    {
        Assert.Equal("50.0", Ps.Eval(Type1Builder.Font("L", Glyphs, Subrs, lenIV: lenIV, encoding: CustomEncoding) + "/L findfont 50 scalefont setfont (a) stringwidth pop"));
    }

    [Fact]
    public void EexecFromString()
    {
        // currentfile 以外（文字列）からも復号して実行できる
        var plain = "/FromString 7 def"u8.ToArray();
        var cipher = Type1Crypt.Encrypt(plain, Type1Crypt.EexecKey, "xyzw"u8);
        Assert.Equal("7", Ps.Eval($"<{Convert.ToHexString(cipher)}> eexec FromString"));
    }

    [Fact]
    public void BrokenCharStringIsInvalidFont()
    {
        Assert.Equal("invalidfont", Assert.Throws<PsException>(() => Ps.Run(Font() + "/TestType1 findfont 10 scalefont setfont 0 0 moveto (e) show")).ErrorName);
    }

    [Fact]
    public void CryptRoundTrip()
    {
        var plain = "hello eexec"u8.ToArray();
        var cipher = Type1Crypt.Encrypt(plain, Type1Crypt.EexecKey, "1234"u8);
        Assert.Equal(plain, Type1Crypt.Decrypt(cipher, Type1Crypt.EexecKey, 4));
        // Adobe Type 1 Font Format の例: 鍵 4330 の最初の暗号化
        Assert.Equal(cipher.Length, plain.Length + 4);
    }

    [Fact]
    public void SvgOutput()
    {
        using var renderer = SkiaRenderer.CreateVector(100, 100);
        using (var interp = new PsInterpreter(renderer))
        {
            interp.Execute(Font() + "/TestType1 findfont 50 scalefont setfont 0 0 moveto (a) show");
        }

        using var raster = SKBitmap.Decode(renderer.EncodePng());
        Assert.Equal(SKColors.Black, raster.GetPixel(25, 75));
    }
}
