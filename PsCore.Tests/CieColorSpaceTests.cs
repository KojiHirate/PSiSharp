using PsCore.Graphics;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>
/// CIE 系の色空間（CIEBasedA / ABC / DEF / DEFG）と Lab。期待する色は Ghostscript 10.07 が同じ指定で塗った色（XYZ を白色点を合わせて sRGB にする）。
/// </summary>
public class CieColorSpaceTests
{
    // sRGB を CIEBasedABC で表したもの（Adobe の書き方: DecodeLMN でガンマを外し、MatrixLMN で XYZ）
    private const string SrgbGamma =
        "[/CIEBasedABC << /WhitePoint [0.9505 1 1.089] /DecodeLMN [{2.2 exp} bind dup dup] " +
        "/MatrixLMN [0.4124 0.2126 0.0193 0.3576 0.7152 0.1192 0.1805 0.0722 0.9505] >>]";

    private const string SrgbLinear =
        "[/CIEBasedABC << /WhitePoint [0.9505 1 1.089] /MatrixLMN [0.4124 0.2126 0.0193 0.3576 0.7152 0.1192 0.1805 0.0722 0.9505] >>]";

    private const string GrayD65 = "[/CIEBasedA << /WhitePoint [0.9505 1 1.089] /MatrixA [0.9505 1 1.089] >>]";
    private const string GrayD50 = "[/CIEBasedA << /WhitePoint [0.9642 1 0.8249] /MatrixA [0.9642 1 0.8249] >>]";

    // D50 に合わせた sRGB の行列（白色点の補正が要る）
    private const string SrgbD50 =
        "[/CIEBasedABC << /WhitePoint [0.9642 1 0.8249] /MatrixLMN [0.4361 0.2225 0.0139 0.3851 0.7169 0.0971 0.1431 0.0606 0.7141] " +
        "/DecodeLMN [{2.2 exp} bind dup dup] >>]";

    private static SKColor Paint(string space, string color)
    {
        using var r = SkiaRenderer.Render($"{space} setcolorspace {color} setcolor 0 0 10 10 rectfill", 10, 10);
        return r.Bitmap.GetPixel(5, 5);
    }

    private static void AssertNear((int R, int G, int B) expected, SKColor actual)
    {
        Assert.InRange(actual.Red, expected.R - 2, expected.R + 2);
        Assert.InRange(actual.Green, expected.G - 2, expected.G + 2);
        Assert.InRange(actual.Blue, expected.B - 2, expected.B + 2);
    }

    [Theory]
    [InlineData(SrgbGamma, "1 0 0", 255, 0, 0)]
    [InlineData(SrgbGamma, "0.5 0.5 0.5", 128, 128, 128)]
    [InlineData(SrgbLinear, "0.5 0.5 0.5", 187, 188, 187)]
    [InlineData(GrayD65, "0.5", 187, 188, 187)]
    [InlineData(GrayD65, "0.2", 123, 124, 123)]
    [InlineData(GrayD50, "1", 255, 255, 255)]
    [InlineData(GrayD50, "0.5", 187, 188, 187)]
    [InlineData(SrgbD50, "1 0 0", 255, 0, 0)]
    [InlineData(SrgbD50, "0 1 0", 0, 255, 0)]
    [InlineData(SrgbD50, "1 1 1", 255, 255, 255)]
    public void MatchesGhostscript(string space, string color, int r, int g, int b)
    {
        AssertNear((r, g, b), Paint(space, color));
    }

    [Fact]
    public void RangesDecodeAndMatrices()
    {
        // RangeA を 0〜100 にして DecodeA で 0〜1 に直す（L* 風）。範囲外は丸める
        const string space = "[/CIEBasedA << /WhitePoint [0.9505 1 1.089] /RangeA [0 100] /DecodeA {100 div} /MatrixA [0.9505 1 1.089] >>]";
        AssertNear((187, 188, 187), Paint(space, "50"));
        AssertNear((255, 255, 255), Paint(space, "250"));
        Assert.Equal("100.0", Ps.Eval($"{space} setcolorspace 250 setcolor currentcolor"));
        // 初めの色は 0（範囲に入らなければ範囲の端）
        Assert.Equal("0.0 0.0 0.0", Ps.Eval($"{SrgbGamma} setcolorspace currentcolor"));
        Assert.Equal("10.0", Ps.Eval("[/CIEBasedA << /WhitePoint [0.9505 1 1.089] /RangeA [10 20] >>] setcolorspace currentcolor"));
        // RangeLMN で丸めるのは DecodeLMN の手続きがあるときだけ（Ghostscript と同じ）。D65 の白（Z = 1.089）は既定の RangeLMN でも白
        AssertNear((255, 255, 255), Paint(GrayD65, "1"));
        AssertNear((255, 255, 255), Paint("[/CIEBasedA << /WhitePoint [0.9505 1 1.089] /MatrixA [0.9505 1 1.089] /RangeLMN [0 0.5 0 0.5 0 0.5] >>]", "1"));
        // 手続きがあれば範囲で丸める（XYZ が 0.5 に丸まって暗くなる。丸めた後の色合いは Ghostscript と少し違う）
        var clamped = Paint("[/CIEBasedA << /WhitePoint [0.9505 1 1.089] /MatrixA [0.9505 1 1.089] /RangeLMN [0 0.5 0 0.5 0 0.5] /DecodeLMN [{} {} {}] >>]", "1");
        Assert.InRange(clamped.Green, 180, 200);
    }

    // CIEBasedDEF: 2 × 2 × 2 の表で D E F の各軸の端を sRGB の ABC にする（表の値 = 255 × (D, E, F)）
    private const string DefCube =
        "[/CIEBasedDEF << /WhitePoint [0.9505 1 1.089] /DecodeLMN [{2.2 exp} bind dup dup] " +
        "/MatrixLMN [0.4124 0.2126 0.0193 0.3576 0.7152 0.1192 0.1805 0.0722 0.9505] " +
        "/Table [2 2 2 [<000000 0000FF 00FF00 00FFFF> <FF0000 FF00FF FFFF00 FFFFFF>]] >>]";

    [Theory]
    [InlineData("1 0 0", 255, 0, 0)]
    [InlineData("0 1 0", 0, 255, 0)]
    [InlineData("0 0 1", 0, 0, 255)]
    [InlineData("0.5 0.5 0.5", 128, 128, 128)]   // 表の補間
    public void DefTable(string color, int r, int g, int b)
    {
        AssertNear((r, g, b), Paint(DefCube, color));
    }

    [Fact]
    public void DefgTable()
    {
        // CIEBasedDEFG: 2 × 2 × 2 × 2 の表。/Table の形は [NH NI NJ NK [NH 個の配列（それぞれ NI 個の文字列、各 NJ × NK × 3 バイト）]]。
        // 文字列の中は K（G の軸）が最も速く変わる。G = 0 の点を白、G = 1 の点を黒にする
        const string row = "<FFFFFF000000FFFFFF000000>";
        var space = "[/CIEBasedDEFG << /WhitePoint [0.9505 1 1.089] /DecodeLMN [{2.2 exp} bind dup dup] " +
                    "/MatrixLMN [0.4124 0.2126 0.0193 0.3576 0.7152 0.1192 0.1805 0.0722 0.9505] " +
                    $"/Table [2 2 2 2 [[{row} {row}] [{row} {row}]]] >>]";
        AssertNear((255, 255, 255), Paint(space, "0 0 0 0"));
        AssertNear((255, 255, 255), Paint(space, "1 1 1 0"));
        AssertNear((0, 0, 0), Paint(space, "0 1 0 1"));
        AssertNear((128, 128, 128), Paint(space, "0 0 0 0.5"));   // G の軸の補間（白と黒の中間を 2.2 乗して sRGB に戻す）
    }

    [Fact]
    public void UsedByOtherColorSpacesAndImages()
    {
        // Indexed の下地（表の 0〜255 は下地の範囲に対応付ける）
        AssertNear((255, 0, 0), Paint($"[/Indexed {SrgbGamma} 1 <000000 FF0000>]", "1"));
        // Separation の代替色空間
        AssertNear((255, 0, 0), Paint($"[/Separation /Spot {SrgbGamma} {{ 0 0 }}]", "1"));

        // 画像: 既定の Decode は成分の範囲
        using var r = SkiaRenderer.Render($"{SrgbGamma} setcolorspace 10 10 scale << /ImageType 1 /Width 2 /Height 1 /BitsPerComponent 8 " +
                                          "/Decode [0 1 0 1 0 1] /ImageMatrix [2 0 0 1 0 0] /DataSource <FF000000FF00> >> image", 10, 10);
        AssertNear((255, 0, 0), r.Bitmap.GetPixel(2, 5));
        AssertNear((0, 255, 0), r.Bitmap.GetPixel(7, 5));

        // シェーディングの /ColorSpace（赤から緑への軸方向）
        using var s = SkiaRenderer.Render($"<< /ShadingType 2 /ColorSpace {SrgbGamma} /Coords [0 0 100 0] " +
                                          "/Function << /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 1 0] /N 1 >> >> shfill", 100, 10);
        AssertNear((255, 0, 0), s.Bitmap.GetPixel(0, 5));
        AssertNear((0, 255, 0), s.Bitmap.GetPixel(99, 5));
    }

    [Fact]
    public void CurrentColorConversions()
    {
        // currentrgbcolor は描く色（sRGB）から求める
        Assert.Equal("1.0 0.0 0.0", Ps.Eval($"{SrgbGamma} setcolorspace 1 0 0 setcolor currentrgbcolor 3 {{ 100 mul round 100 div 3 1 roll }} repeat"));
        // currentgray は描く色（明るさ 0.5 → sRGB で約 0.735）から求める。currentcolorspace は渡した配列のまま
        Assert.InRange(Ps.EvalNumber($"{GrayD65} setcolorspace 0.5 setcolor currentgray"), 0.72, 0.75);
        Assert.Equal("/CIEBasedA", Ps.Eval($"{GrayD65} setcolorspace currentcolorspace 0 get"));
    }

    // ---- Lab ----

    private const string LabD65 = "[/Lab << /WhitePoint [0.9505 1 1.089] >>]";
    private const string LabD50 = "[/Lab << /WhitePoint [0.9642 1 0.8249] >>]";

    [Theory]
    // Ghostscript 10.07 が塗った色（sRGB で表せる範囲の色。±3 で比べる）
    [InlineData(LabD65, "50 0 0", 119, 119, 119)]
    [InlineData(LabD65, "100 0 0", 254, 255, 254)]
    [InlineData(LabD65, "0 0 0", 1, 0, 1)]
    [InlineData(LabD65, "50 80 0", 231, 0, 123)]
    [InlineData(LabD65, "50 0 -80", 0, 125, 255)]
    [InlineData(LabD50, "50 0 0", 119, 119, 119)]
    [InlineData(LabD50, "100 0 0", 254, 255, 254)]
    [InlineData(LabD50, "50 80 0", 231, 0, 123)]
    public void LabMatchesGhostscript(string space, string color, int r, int g, int b)
    {
        var actual = Paint(space, color);
        Assert.InRange(actual.Red, r - 3, r + 3);
        Assert.InRange(actual.Green, g - 3, g + 3);
        Assert.InRange(actual.Blue, b - 3, b + 3);
    }

    [Fact]
    public void LabRangeAndInitialColor()
    {
        // setcolor で範囲に丸める（L* は 0〜100、a* b* は /Range）。初めの色は 0（Ghostscript は前の色のままだが PLRM どおり）
        Assert.Equal("100.0 50.0 -50.0", Ps.Eval("[/Lab << /WhitePoint [0.9505 1 1.089] /Range [-50 50 -50 50] >>] setcolorspace 150 120 -80 setcolor currentcolor"));
        Assert.Equal("0.0 0.0 0.0", Ps.Eval($"{LabD65} setcolorspace currentcolor"));
        Assert.Equal("0.0 10.0 0.0", Ps.Eval("[/Lab << /WhitePoint [0.9505 1 1.089] /Range [10 20 -5 5] >>] setcolorspace currentcolor"));
        // 画像（/Decode で 0〜255 を L* a* b* の範囲に対応付ける）
        using var r = SkiaRenderer.Render($"{LabD65} setcolorspace 10 10 scale << /ImageType 1 /Width 1 /Height 1 /BitsPerComponent 8 " +
                                          "/Decode [0 100 -100 100 -100 100] /ImageMatrix [1 0 0 1 0 0] /DataSource <808080> >> image", 10, 10);
        Assert.InRange(r.Bitmap.GetPixel(5, 5).Green, 115, 125);   // L* ≈ 50 の灰色
    }

    [Theory]
    [InlineData("/Lab setcolorspace", "rangecheck")]
    [InlineData("[/Lab << >>] setcolorspace", "rangecheck")]
    [InlineData("[/Lab << /WhitePoint [0.95 1 1.09] /Range [1 2 3] >>] setcolorspace", "rangecheck")]
    [InlineData("[/Lab << /WhitePoint [0.95 1 (x)] >>] setcolorspace", "typecheck")]
    public void LabErrors(string source, string error)
    {
        Ps.Error(source, error, "setcolorspace");
    }

    [Theory]
    [InlineData("/CIEBasedABC setcolorspace", "rangecheck")]
    [InlineData("[/CIEBasedABC] setcolorspace", "rangecheck")]
    [InlineData("[/CIEBasedABC << >>] setcolorspace", "rangecheck")]
    [InlineData("[/CIEBasedABC << /WhitePoint [1 2 1] >>] setcolorspace", "rangecheck")]
    [InlineData("[/CIEBasedABC << /WhitePoint [0.95 1 1.09] /MatrixABC [1 2 3] >>] setcolorspace", "rangecheck")]
    [InlineData("[/CIEBasedABC << /WhitePoint [0.95 1 1.09] /MatrixABC [1 0 0 0 1 0 0 0 (x)] >>] setcolorspace", "typecheck")]
    [InlineData("[/CIEBasedABC << /WhitePoint [0.95 1 1.09] /RangeABC [1 0 0 1 0 1] >>] setcolorspace", "rangecheck")]
    [InlineData("[/CIEBasedABC << /WhitePoint [0.95 1 1.09] /DecodeABC [{} {}] >>] setcolorspace", "rangecheck")]
    [InlineData("[/CIEBasedABC << /WhitePoint [0.95 1 1.09] /DecodeABC [{} {} 5] >>] setcolorspace", "typecheck")]
    [InlineData("[/CIEBasedDEF << /WhitePoint [0.95 1 1.09] >>] setcolorspace", "rangecheck")]
    [InlineData("[/CIEBasedDEF << /WhitePoint [0.95 1 1.09] /Table [2 2 2 [<00>]] >>] setcolorspace", "rangecheck")]
    public void Errors(string source, string error)
    {
        Ps.Error(source, error, "setcolorspace");
    }
}
