namespace PsCore.Tests;

/// <summary>
/// CIDFont の寸法: /Metrics（横書きの字送りと左の余白）、/Metrics2（縦書きの字送り w1 と原点 v）、/CDevProc。
/// 値は字形の座標系（Type 1 形式・CFF は 1000 単位、TrueType 形式は 1 em）。期待値は Ghostscript 10.07 で描いた位置と同じ
/// （Type 1 形式の /Metrics2 の原点だけは、Ghostscript が無視するところを PLRM どおり使う）。
/// 字形 CID 1 は 0.5 em の正方形（Type 1 形式は字送り 1 em、TrueType 形式は 0.5 em）。50 pt で描く。
/// </summary>
public class CidMetricsTests
{
    /// <summary>CID 1 を 1 文字、(x, y) から描いたときの字形の外接矩形と、その後のカレントポイント（整数に丸める）。</summary>
    private static string Place(string font, string cidFont, string cmap, int x, int y) =>
        Ps.Eval(font + $"/F /{cmap} [/{cidFont}] composefont 50 scalefont setfont " +
                $"newpath {x} {y} moveto <0001> true charpath pathbbox 4 array astore {{ round cvi }} forall " +
                $"newpath {x} {y} moveto <0001> show currentpoint exch round cvi exch round cvi");

    [Theory]
    [InlineData("/Metrics2 << 1 [0 -1.5 0.25 0.7] >>", "Identity-V", "38 145 63 170 50 105")]          // 原点 v = (0.25, 0.7) em、字送り 1.5 em 下
    [InlineData("/CDevProc { 5 { pop } repeat 0 -1.2 0.5 0.88 }", "Identity-V", "25 136 50 161 50 120")]
    [InlineData("/Metrics << 1 [0.2 1.0] >>", "Identity-H", "10 100 35 125 60 100")]                    // TrueType では sbx は使わない
    [InlineData("/Metrics << 1 0.8 >>", "Identity-H", "10 100 35 125 50 100")]
    public void TrueTypeCidFont(string extra, string cmap, string expected)
    {
        var start = cmap == "Identity-V" ? (50, 180) : (10, 100);
        Assert.Equal(expected, Place(CidFontTests.Type11Font("<000000010002>", extra), "T11", cmap, start.Item1, start.Item2));
    }

    [Theory]
    [InlineData("/Metrics2 << 1 [0 -1500 250 700] >> def", "Identity-V", "38 145 63 170 50 105")]
    [InlineData("/CDevProc { 5 { pop } repeat 0 -1200 500 880 } def", "Identity-V", "25 136 50 161 50 120")]
    [InlineData("/Metrics << 1 [200 1000] >> def", "Identity-H", "20 100 45 125 60 100")]       // 左の余白を 200 に
    [InlineData("/Metrics << 1 [1000 0] >> def", "Identity-H", "60 100 85 125 10 100")]
    [InlineData("/Metrics << 1 700 >> def", "Identity-H", "10 100 35 125 45 100")]
    [InlineData("/Metrics << 1 [200 100 1000 0] >> def", "Identity-H", "20 105 45 130 60 100")]  // sby で上へ
    public void Type1FormatCidFont(string extra, string cmap, string expected)
    {
        var start = cmap == "Identity-V" ? (50, 180) : (10, 100);
        Assert.Equal(expected, Place(CidFontTests.Type9Font(false, extra), "T9", cmap, start.Item1, start.Item2));
    }

    [Fact]
    public void CffCidFontWithMetricsAddedLater()
    {
        // StartData で定義した CIDFont の辞書に、後から /Metrics2 を加えても使う
        var font = CffBuilder.FontSet("CidTest", CffBuilder.CidKeyed("CidTest", [(1, "1000 0 0 rmoveto 500 500 -500 hlineto endchar")]))
                   + "/CidTest /CIDFont findresource /Metrics2 << 1 [0 -1500 250 700] >> put\n";
        Assert.Equal("38 145 63 170 50 105", Place(font, "CidTest", "Identity-V", 50, 180));
    }

    [Fact]
    public void DefaultVerticalMetricsAreUnchanged()
    {
        // 寸法の指定が無ければ PLRM 既定（v = (字幅 / 2, 880)、w1 = (0, −1000)）
        Assert.Equal("25 136 50 161 50 130", Place(CidFontTests.Type9Font(false), "T9", "Identity-V", 50, 180));
    }

    [Fact]
    public void CDevProcReceivesGlyphSpaceValues()
    {
        // w0x w0y llx lly urx ury w1x w1y vx vy cid（字形の座標系）。そのまま返すと既定と同じ
        const string record = "/CDevProc { 11 array astore dup userdict /args 3 -1 roll put aload pop pop } def";
        Assert.Equal("1000 0 0 0 500 500 0 -1000 500 880 1",
            Ps.Eval(CidFontTests.Type9Font(false, record) + "/T9-Identity-V findfont 50 scalefont setfont 0 0 moveto <0001> show args { round cvi } forall"));
        // TrueType 形式は 1 em の単位（すべて 1000 倍して比べる）
        Assert.Equal("500 0 0 0 500 500 0 -1000 250 880 1000",   // 最後の CID も 1000 倍している
            Ps.Eval(CidFontTests.Type11Font("<000000010002>", record.Replace(" def", "")) + "/T11-Identity-V findfont 50 scalefont setfont 0 0 moveto <0001> show args { 1000 mul round cvi } forall"));
    }

    [Theory]
    [InlineData("/Metrics2 << 1 [0 -1000] >> def", "invalidfont")]
    [InlineData("/Metrics << 1 [1 2 3] >> def", "invalidfont")]
    [InlineData("/Metrics << 1 (x) >> def", "invalidfont")]
    [InlineData("/CDevProc { pop pop } def", "stackunderflow")]
    public void Errors(string extra, string error)
    {
        Ps.Error(CidFontTests.Type9Font(false, extra) + "/T9-Identity-V findfont 50 scalefont setfont 0 0 moveto <0001> show", error);
    }
}
