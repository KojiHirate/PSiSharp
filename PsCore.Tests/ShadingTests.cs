using System.Xml.Linq;
using PsCore.Engine;
using PsCore.Graphics;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>shfill（シェーディング）と関数（FunctionType 0 / 2 / 3）。ページは 100×100 pt、背景は白。</summary>
public class ShadingTests
{
    private static readonly SKColor White = new(255, 255, 255);

    // よく使う関数辞書
    private const string GrayRamp = "<< /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 1 >>";
    private const string RedToBlue = "<< /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1 >>";

    private static SkiaRenderer Render(string source) => SkiaRenderer.Render(source, 100, 100);

    private static SKColor At(SkiaRenderer r, double x, double y) => r.Bitmap.GetPixel((int)x, (int)(100 - y));

    private static void AssertColor(SKColor expected, SKColor actual, int tolerance = 4)
    {
        Assert.True(
            Math.Abs(expected.Red - actual.Red) <= tolerance && Math.Abs(expected.Green - actual.Green) <= tolerance && Math.Abs(expected.Blue - actual.Blue) <= tolerance,
            $"expected {expected}, actual {actual}");
    }

    private static string Axial(string coords, string function, string extra = "", string colorSpace = "/DeviceGray") =>
        $"<< /ShadingType 2 /ColorSpace {colorSpace} /Coords [{coords}] /Function {function} {extra} >> shfill";

    private static string Radial(string coords, string function, string extra = "") =>
        $"<< /ShadingType 3 /ColorSpace /DeviceRGB /Coords [{coords}] /Function {function} {extra} >> shfill";

    // ---- 軸方向（ShadingType 2） ----

    [Fact]
    public void AxialGradientInterpolatesAlongAxis()
    {
        using var r = Render(Axial("0 0 100 0", GrayRamp));
        AssertColor(new SKColor(27, 27, 27), At(r, 10, 50));
        AssertColor(new SKColor(129, 129, 129), At(r, 50, 50));
        AssertColor(new SKColor(230, 230, 230), At(r, 90, 50));
        Assert.Equal(At(r, 50, 10), At(r, 50, 90));   // 軸に垂直な方向には変化しない
    }

    [Fact]
    public void AxialExtendControlsOutsideOfAxis()
    {
        // 軸 x = 25..75。延長しなければ外側は塗らない（下地の白）、延長すれば端の色
        using var none = Render(Axial("25 0 75 0", RedToBlue, colorSpace: "/DeviceRGB"));
        Assert.Equal(White, At(none, 10, 50));
        Assert.Equal(White, At(none, 90, 50));
        AssertColor(new SKColor(128, 0, 127), At(none, 50, 50));

        using var both = Render(Axial("25 0 75 0", RedToBlue, "/Extend [true true]", "/DeviceRGB"));
        AssertColor(new SKColor(255, 0, 0), At(both, 10, 50));
        AssertColor(new SKColor(0, 0, 255), At(both, 90, 50));

        using var startOnly = Render(Axial("25 0 75 0", RedToBlue, "/Extend [true false]", "/DeviceRGB"));
        AssertColor(new SKColor(255, 0, 0), At(startOnly, 10, 50));
        Assert.Equal(White, At(startOnly, 90, 50));

        using var endOnly = Render(Axial("25 0 75 0", RedToBlue, "/Extend [false true]", "/DeviceRGB"));
        Assert.Equal(White, At(endOnly, 10, 50));
        AssertColor(new SKColor(0, 0, 255), At(endOnly, 90, 50));
    }

    [Fact]
    public void AxialUsesUserSpaceAndDomain()
    {
        // 平行移動したユーザー空間で、斜めの軸（座標は shfill を実行した時点のユーザー空間で解釈される）
        using var r = Render("50 50 translate " + Axial("-50 -50 50 50", GrayRamp, "/Domain [0 1]"));
        AssertColor(new SKColor(129, 129, 129), At(r, 50, 50));   // 対角線の中央
        Assert.True(At(r, 10, 10).Red < 40);
        Assert.True(At(r, 90, 90).Red > 215);
    }

    [Fact]
    public void ShadingIsClippedAndBBoxLimitsIt()
    {
        using var clipped = Render("0 0 50 100 rectclip " + Axial("0 0 100 0", GrayRamp, "/Extend [true true]"));
        Assert.Equal(White, At(clipped, 75, 50));
        Assert.True(At(clipped, 25, 50).Red < 100);

        using var bbox = Render(Axial("0 0 100 0", GrayRamp, "/Extend [true true] /BBox [0 0 100 50]"));
        Assert.Equal(White, At(bbox, 50, 75));
        Assert.True(At(bbox, 50, 25).Red < 200);
    }

    [Fact]
    public void ShfillDoesNotTouchCurrentPath()
    {
        var interp = Ps.Run("10 20 moveto " + Axial("0 0 100 0", GrayRamp) + " currentpoint");
        Assert.Equal("10.0 20.0", Ps.Format(interp));
    }

    // ---- 放射状（ShadingType 3） ----

    [Fact]
    public void RadialGradientFromCenter()
    {
        using var r = Render(Radial("50 50 0 50 50 50", RedToBlue));
        AssertColor(new SKColor(255, 0, 0), At(r, 50, 50), 8);
        AssertColor(new SKColor(128, 0, 127), At(r, 75, 50), 8);      // 半径の中央
        AssertColor(new SKColor(128, 0, 127), At(r, 50, 25), 8);      // どの方向でも同じ
        Assert.Equal(White, At(r, 95, 95));                            // 円の外は塗らない
    }

    [Theory]
    [InlineData("[true true]", true)]
    [InlineData("[false true]", true)]      // 片側だけ（外側）延長: ピクセルごとの計算
    [InlineData("[true false]", false)]
    public void RadialExtendOutside(string extend, bool outsidePainted)
    {
        using var r = Render(Radial("50 50 0 50 50 40", RedToBlue, $"/Extend {extend}"));
        var outside = At(r, 97, 97);
        if (outsidePainted)
        {
            AssertColor(new SKColor(0, 0, 255), outside);
        }
        else
        {
            Assert.Equal(White, outside);
        }

        AssertColor(new SKColor(255, 0, 0), At(r, 50, 50), 10);
    }

    [Fact]
    public void RadialStartExtendFillsInnerCircle()
    {
        // 内側の円（半径 20）の中は s < 0。/Extend [true false] なら最初の色で塗る
        using var r = Render(Radial("50 50 20 50 50 45", RedToBlue, "/Extend [true false]"));
        AssertColor(new SKColor(255, 0, 0), At(r, 50, 50));
        Assert.Equal(White, At(r, 98, 98));

        using var noExtend = Render(Radial("50 50 20 50 50 45", RedToBlue));
        Assert.Equal(White, At(noExtend, 50, 50));
    }

    // ---- 関数ベース（ShadingType 1） ----

    [Fact]
    public void FunctionBasedShadingWithSampledFunction()
    {
        // 2 入力のサンプル関数（2×2、グレー）: 左下 0、右下 1、左上 1、右上 0。/Matrix で 100×100 に広げる
        using var r = Render("""
            << /ShadingType 1 /ColorSpace /DeviceGray /Domain [0 1 0 1] /Matrix [100 0 0 100 0 0]
               /Function << /FunctionType 0 /Domain [0 1 0 1] /Range [0 1] /Size [2 2] /BitsPerSample 8
                            /DataSource <00 FF FF 00> >> >> shfill
            """);
        Assert.True(At(r, 3, 3).Red < 20);
        Assert.True(At(r, 97, 3).Red > 235);
        Assert.True(At(r, 3, 97).Red > 235);
        AssertColor(new SKColor(128, 128, 128), At(r, 50, 50), 6);   // 中央は 4 隅の平均
    }

    // ---- 関数 ----

    [Fact]
    public void ExponentialFunctionUsesExponent()
    {
        // N = 2: 中央は 0.5^2 = 0.25
        using var r = Render(Axial("0 0 100 0", "<< /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 2 >>"));
        AssertColor(new SKColor(64, 64, 64), At(r, 50, 50), 5);
    }

    [Fact]
    public void StitchingFunctionJoinsSegments()
    {
        // 0〜0.5 は赤 → 緑、0.5〜1 は緑 → 青
        using var r = Render(Axial("0 0 100 0", """
            << /FunctionType 3 /Domain [0 1] /Bounds [0.5] /Encode [0 1 0 1]
               /Functions [ << /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 1 0] /N 1 >>
                            << /FunctionType 2 /Domain [0 1] /C0 [0 1 0] /C1 [0 0 1] /N 1 >> ] >>
            """, colorSpace: "/DeviceRGB"));
        AssertColor(new SKColor(0, 255, 0), At(r, 50, 50), 6);
        AssertColor(new SKColor(128, 127, 0), At(r, 25, 50), 6);
        AssertColor(new SKColor(0, 127, 128), At(r, 75, 50), 6);
    }

    [Fact]
    public void SampledFunctionWithOneInput()
    {
        // 3 サンプル（赤・緑・青）を線形補間
        using var r = Render(Axial("0 0 100 0", """
            << /FunctionType 0 /Domain [0 1] /Range [0 1 0 1 0 1] /Size [3] /BitsPerSample 8
               /DataSource <FF0000 00FF00 0000FF> >>
            """, colorSpace: "/DeviceRGB"));
        AssertColor(new SKColor(0, 255, 0), At(r, 50, 50), 6);
        AssertColor(new SKColor(128, 127, 0), At(r, 25, 50), 6);
    }

    [Fact]
    public void FunctionArrayPerComponentAndCmyk()
    {
        // 成分ごとの関数の配列（R は 1→0、G は 0、B は 0→1）
        using var r = Render(Axial("0 0 100 0", """
            [ << /FunctionType 2 /Domain [0 1] /C0 [1] /C1 [0] /N 1 >>
              << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [0] /N 1 >>
              << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 1 >> ]
            """, colorSpace: "/DeviceRGB"));
        AssertColor(new SKColor(128, 0, 127), At(r, 50, 50), 6);

        // CMYK: K が 0 → 1 で白 → 黒
        using var cmyk = Render(Axial("0 0 100 0", "<< /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [0 0 0 1] /N 1 >>", colorSpace: "[/DeviceCMYK]"));
        AssertColor(new SKColor(127, 127, 127), At(cmyk, 50, 50), 6);
    }

    [Fact]
    public void FunctionsEvaluateDirectly()
    {
        var interp = Ps.Run("<< /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [10] /N 3 >>");
        var function = PsFunction.FromDictionary(interp.Operands.Pop<PsCore.Types.PsDict>());
        Assert.Equal(1.25, function.Evaluate(0.5)[0], precision: 6);
        Assert.Equal(10, function.Evaluate(5)[0], precision: 6);     // 入力は Domain に切り詰める
    }

    // ---- エラーと出力 ----

    [Theory]
    [InlineData("<< /ShadingType 8 /ColorSpace /DeviceGray >> shfill", "rangecheck")]
    [InlineData("<< /ShadingType 2 /ColorSpace /Pattern /Coords [0 0 1 0] /Function " + GrayRamp + " >> shfill", "rangecheck")]
    [InlineData("<< /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 1 0] /Function " + GrayRamp + " >> shfill", "rangecheck")]   // 成分数が合わない
    [InlineData("<< /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 1] /Function " + GrayRamp + " >> shfill", "rangecheck")]
    [InlineData("<< /ShadingType 2 /ColorSpace /DeviceGray /Function " + GrayRamp + " >> shfill", "undefined")]
    [InlineData("<< /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 1 0] /Function << /FunctionType 4 /Domain [0 1] >> >> shfill", "undefined")]   // /Range が必須
    [InlineData("<< /ShadingType 3 /ColorSpace /DeviceGray /Coords [0 0 -1 0 0 1] /Function " + GrayRamp + " >> shfill", "rangecheck")]
    [InlineData("5 shfill", "typecheck")]
    public void Errors(string source, string error)
    {
        var interp = new PsInterpreter();
        var ex = Assert.Throws<PsException>(() => interp.Execute(source));
        Assert.Equal(error, ex.ErrorName);
        Assert.Equal("shfill", ex.OperatorName);
        Assert.Equal(1, interp.Operands.Count);   // エラー時はオペランドを変更しない
    }

    private static (XDocument Svg, SKBitmap Raster) RenderVector(string source)
    {
        using var renderer = SkiaRenderer.CreateVector(100, 100);
        using (var interp = new PsInterpreter(renderer))
        {
            interp.Execute(source);
        }

        return (XDocument.Load(new MemoryStream(renderer.EncodeSvg())), SKBitmap.Decode(renderer.EncodePng()));
    }

    [Fact]
    public void RadialShadingInSvgIsComputedImage()
    {
        // Skia の SVG 出力は放射状グラデーションの 2 つの円を取り違え、/Extend false も表せないので、
        // SVG では計算した画像として出力する（中心が始点の色になっていること）
        var (svg, raster) = RenderVector(Radial("40 60 5 50 50 45", RedToBlue));
        using (raster)
        {
            var ns = XNamespace.Get("http://www.w3.org/2000/svg");
            Assert.Empty(svg.Descendants(ns + "radialGradient"));
            Assert.Single(svg.Descendants(ns + "image"));
            // 始点の円（中心 40,60、半径 5）のすぐ外は s ≈ 0.07 でほぼ始点の色
            AssertColor(new SKColor(238, 0, 17), raster.GetPixel(40, 33), 12);
            // 始点の円の内側は、0 ≤ s ≤ 1 のどの円周も通らないので（延長しなければ）塗らない（PLRM / PDF の定義）
            Assert.Equal(White, raster.GetPixel(40, 40));
            Assert.Equal(White, raster.GetPixel(97, 97));                         // 終点の円の外も塗らない
        }
    }

    [Fact]
    public void AxialWithoutExtendUsesClipInSvg()
    {
        // 「延長しない」は SVG のグラデーションで表せないので、クリップで表す
        var (svg, raster) = RenderVector(Axial("25 0 75 0", RedToBlue, colorSpace: "/DeviceRGB"));
        using (raster)
        {
            var ns = XNamespace.Get("http://www.w3.org/2000/svg");
            Assert.NotEmpty(svg.Descendants(ns + "linearGradient"));
            Assert.NotEmpty(svg.Descendants(ns + "clipPath"));
            Assert.Equal(White, raster.GetPixel(10, 50));
        }
    }

    [Fact]
    public void AxialShadingIsWrittenToSvg()
    {
        using var renderer = SkiaRenderer.CreateVector(100, 100);
        using (var interp = new PsInterpreter(renderer))
        {
            interp.Execute(Axial("0 0 100 0", RedToBlue, colorSpace: "/DeviceRGB"));
        }

        var svg = XDocument.Load(new MemoryStream(renderer.EncodeSvg()));
        var ns = XNamespace.Get("http://www.w3.org/2000/svg");
        Assert.True(
            svg.Descendants(ns + "linearGradient").Any() || svg.Descendants(ns + "image").Any(),
            "the shading should appear in the SVG as a gradient or an image");
    }
}
