using PsCore.Graphics;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>文字描画の補助: ashow widthshow awidthshow kshow cshow xshow yshow xyshow charpath。</summary>
public class TextShowTests
{
    private const string Helvetica = "/Helvetica findfont 10 scalefont setfont 0 0 moveto ";

    private static double Number(string source) => Ps.EvalNumber(source);

    private static double Width(string text, string font = Helvetica) => Number($"{font} ({text}) stringwidth pop");

    [Fact]
    public void AShowAddsToEveryCharacter()
    {
        Assert.Equal(Width("AB") + 4, Number(Helvetica + "2 1 (AB) ashow currentpoint pop"), 4);
        Assert.Equal(2, Number(Helvetica + "2 1 (AB) ashow currentpoint exch pop"), 4);
    }

    [Fact]
    public void WidthShowAddsToMatchingCharacter()
    {
        // 空白（32）の後だけ 5 足す: 2 つ
        Assert.Equal(Width("a b c") + 10, Number(Helvetica + "5 0 32 (a b c) widthshow currentpoint pop"), 4);
        // awidthshow: すべての文字に 1、空白にはさらに 5
        Assert.Equal(Width("a b c") + 5 + 10, Number(Helvetica + "5 0 32 1 0 (a b c) awidthshow currentpoint pop"), 4);
    }

    [Fact]
    public void KShowCallsProcedureBetweenCharacters()
    {
        Assert.Equal("[65 66 66 67]", Ps.Eval(Helvetica + "[ { } (ABC) kshow ]"));
        Assert.Equal(Width("ABC") + 6, Number(Helvetica + "{ pop pop 3 0 rmoveto } (ABC) kshow currentpoint pop"), 4);
        // 1 文字なら呼ばない、空文字列なら何もしない
        Assert.Equal("[]", Ps.Eval(Helvetica + "[ { } (A) kshow ]"));
        Assert.Equal("[]", Ps.Eval(Helvetica + "[ { } () kshow ]"));
    }

    [Fact]
    public void CShowGivesCodeAndWidth()
    {
        Assert.Equal("[65 66]", Ps.Eval(Helvetica + "[ { pop pop } (AB) cshow ]"));
        Assert.Equal(Width("A"), Number(Helvetica + "{ pop exch pop } (A) cshow"), 4);
        // cshow 自身は描かず進まない。proc の中で show すれば普通に描ける
        Assert.Equal(0, Number(Helvetica + "{ pop pop pop } (AB) cshow currentpoint pop"), 4);
        Assert.Equal(Width("AB"), Number(Helvetica + "{ pop pop ( ) dup 0 4 -1 roll put show } (AB) cshow currentpoint pop"), 4);
    }

    [Theory]
    [InlineData("(AB) [10 20] xshow", 30, 0)]
    [InlineData("(AB) [10 20] yshow", 0, 30)]
    [InlineData("(AB) [1 2 3 4] xyshow", 4, 6)]
    [InlineData("(AB) <95 20 0002 000A 0014> xshow", 30, 0)]   // 符号化数値文字列
    [InlineData("(AB) [10 20 30] xshow", 30, 0)]                // 余った値は使わない
    public void DisplacementShows(string program, double x, double y)
    {
        Assert.Equal($"{x} {y}", Ps.Eval(Helvetica + program + " currentpoint round cvi exch round cvi exch"));
    }

    [Fact]
    public void XShowPlacesEachCharacter()
    {
        // 「I」を 50 pt ずつ離して描く: 間は描かれない
        using var r = SkiaRenderer.Render("/Helvetica findfont 60 scalefont setfont 5 20 moveto (II) [50 0] xshow", 100, 100);
        bool Ink(int x0, int x1) => Enumerable.Range(x0, x1 - x0).Any(x => r.Bitmap.GetPixel(x, 60).Red < 128);
        Assert.True(Ink(5, 25));
        Assert.False(Ink(30, 50));
        Assert.True(Ink(55, 75));
    }

    [Fact]
    public void MultiByteFontsAreSplitIntoCharacters()
    {
        // UTF-8 の「あい」は 6 バイトだが 2 文字: ashow の追加は 2 回
        const string utf8 = "/Ryumin-Light-UniJIS-UTF8-H findfont 10 scalefont setfont 0 0 moveto ";
        var utf8Width = Number(utf8 + "<E38182E38184> stringwidth pop");
        Assert.Equal(utf8Width + 2, Number(utf8 + "1 0 <E38182E38184> ashow currentpoint pop"), 3);
        // Shift_JIS の文字コードは 2 バイトの値（「あ」= 0x82A0 = 33440）
        const string sjis = "/Ryumin-Light-RKSJ-H findfont 10 scalefont setfont 0 0 moveto ";
        Assert.Equal(Number(sjis + "<82A082A2> stringwidth pop") + 5, Number(sjis + "5 0 33440 <82A082A2> widthshow currentpoint pop"), 3);
        Assert.Equal("[33440 33442]", Ps.Eval(sjis + "[ { pop pop } <82A082A2> cshow ]"));
        Ps.Error(sjis + "{ } <82A082A2> kshow", "invalidfont", "kshow");
    }

    [Fact]
    public void CharPathAppendsOutline()
    {
        // 輪郭がパスに入り、カレントポイントは字送りだけ進む
        Assert.Equal("true", Ps.Eval(Helvetica + "(H) false charpath pathbbox 3 -1 roll sub 5 gt 3 1 roll exch sub 5 gt and"));
        Assert.Equal(Width("H"), Number(Helvetica + "(H) false charpath currentpoint pop"), 4);

        // charpath fill は show と同じ形
        static int Ink(SkiaRenderer r) => Enumerable.Range(0, 100).Sum(y => Enumerable.Range(0, 100).Count(x => r.Bitmap.GetPixel(x, y).Red < 128));
        using var shown = SkiaRenderer.Render("/Helvetica findfont 80 scalefont setfont 10 20 moveto (H) show", 100, 100);
        using var filled = SkiaRenderer.Render("/Helvetica findfont 80 scalefont setfont 10 20 moveto (H) true charpath fill", 100, 100);
        // 文字のラスタライズとパスの塗りでは縁のアンチエイリアスが少し違うので、数え方に幅を持たせる
        Assert.InRange(Ink(filled), Ink(shown) * 0.85, Ink(shown) * 1.15);

        // 文字の形で切り抜く
        using var clipped = SkiaRenderer.Render("/Helvetica-Bold findfont 90 scalefont setfont 5 15 moveto (H) true charpath clip 0 0 1 setrgbcolor 0 0 100 100 rectfill", 100, 100);
        Assert.Equal(SKColors.White, clipped.Bitmap.GetPixel(1, 1));
        Assert.Contains(Enumerable.Range(0, 100), x => clipped.Bitmap.GetPixel(x, 50) == new SKColor(0, 0, 255));
    }

    [Fact]
    public void CharPathOfVerticalText()
    {
        // 縦書き: 字送りは下向き
        const string vertical = "/Ryumin-Light-UniJIS-UTF8-V findfont 10 scalefont setfont 50 90 moveto ";
        Assert.True(Number(vertical + "(あい) false charpath currentpoint exch pop") < 90);
    }

    [Theory]
    [InlineData("0 0 moveto 1 1 (A) ashow", "invalidfont", "ashow")]
    [InlineData("/Helvetica findfont 10 scalefont setfont 1 1 (A) ashow", "nocurrentpoint", "ashow")]
    [InlineData(Helvetica + "(AB) [10] xshow", "rangecheck", "xshow")]
    [InlineData(Helvetica + "(AB) 5 xshow", "typecheck", "xshow")]
    [InlineData(Helvetica + "(AB) [1 (x)] xshow", "typecheck", "xshow")]
    [InlineData(Helvetica + "1 2 3.5 (A) widthshow", "typecheck", "widthshow")]
    [InlineData(Helvetica + "(A) 1 charpath", "typecheck", "charpath")]
    [InlineData("/Helvetica findfont 10 scalefont setfont (A) false charpath", "nocurrentpoint", "charpath")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }
}
