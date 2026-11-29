using System.Xml.Linq;
using PsCore.Engine;
using PsCore.Graphics;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>メッシュシェーディング（ShadingType 4〜7）。ページは 100×100 pt、背景は白。</summary>
public class MeshShadingTests
{
    private static readonly SKColor White = new(255, 255, 255);

    private static SkiaRenderer Render(string source) => SkiaRenderer.Render(source, 100, 100);

    private static SKColor At(SkiaRenderer r, double x, double y) => r.Bitmap.GetPixel((int)x, (int)(100 - y));

    private static void AssertColor(SKColor expected, SKColor actual, int tolerance = 10)
    {
        Assert.True(
            Math.Abs(expected.Red - actual.Red) <= tolerance && Math.Abs(expected.Green - actual.Green) <= tolerance && Math.Abs(expected.Blue - actual.Blue) <= tolerance,
            $"expected {expected}, actual {actual}");
    }

    // 平らな正方形パッチ（0..100）の境界 12 点（PDF の順: p00 p01 p02 p03 p13 p23 p33 p32 p31 p30 p20 p10）
    private const string SquareBoundary =
        "0 0  0 33.333 0 66.667 0 100  33.333 100 66.667 100 100 100  100 66.667 100 33.333 100 0  66.667 0 33.333 0";

    // 隅の色 c00 赤、c03 緑、c33 青、c30 白
    private const string CornerColors = "1 0 0  0 1 0  0 0 1  1 1 1";

    // ---- ShadingType 4: 自由形式の三角形 ----

    [Fact]
    public void FreeFormTriangleInterpolatesVertexColors()
    {
        // 頂点ごとに: フラグ x y r g b
        using var r = Render("""
            << /ShadingType 4 /ColorSpace /DeviceRGB
               /DataSource [ 0  0 0    1 0 0
                             0  100 0  0 1 0
                             0  0 100  0 0 1 ] >> shfill
            """);
        AssertColor(new SKColor(250, 3, 3), At(r, 1, 1), 12);
        AssertColor(new SKColor(85, 85, 85), At(r, 33.3, 33.3), 12);   // 重心は 3 色の平均
        Assert.Equal(White, At(r, 90, 90));                             // 三角形の外
    }

    [Fact]
    public void FreeFormFlagsReusePreviousVertices()
    {
        // 0 で始めた三角形 (v0, v1, v2) に、フラグ 1 の v3 で (v1, v2, v3) を加えて正方形にする
        using var r = Render("""
            << /ShadingType 4 /ColorSpace /DeviceGray
               /DataSource [ 0 0 0 0   0 100 0 1   0 0 100 1   1 100 100 0 ] >> shfill
            """);
        Assert.NotEqual(White, At(r, 90, 90));
        Assert.True(At(r, 95, 95).Red < 40);           // v3 は黒

        // フラグ 2 は (v0, v2, v3)
        using var flag2 = Render("""
            << /ShadingType 4 /ColorSpace /DeviceGray
               /DataSource [ 0 0 0 0   0 100 0 1   0 50 100 1   2 0 100 0 ] >> shfill
            """);
        Assert.NotEqual(White, At(flag2, 5, 90));      // (v0, v2, v3) の三角形
    }

    [Fact]
    public void FreeFormWithBitPackedData()
    {
        // 8 ビットのフラグ・座標・成分。座標は Decode で 0..255 → 0..100
        using var r = Render("""
            << /ShadingType 4 /ColorSpace /DeviceGray
               /BitsPerFlag 8 /BitsPerCoordinate 8 /BitsPerComponent 8 /Decode [0 100 0 100 0 1]
               /DataSource <00 00 00 00  00 FF 00 FF  00 00 FF FF> >> shfill
            """);
        Assert.True(At(r, 1, 1).Red < 20);
        Assert.True(At(r, 95, 2).Red > 220);
        Assert.Equal(White, At(r, 90, 90));
    }

    [Fact]
    public void FunctionValuesAreInterpolatedBeforeFunction()
    {
        // 頂点は t を持ち、色は関数 t^2 で決まる。辺の中点は t = 0.5 → 0.25（色を線形に補間した 0.5 ではない）
        using var r = Render("""
            << /ShadingType 4 /ColorSpace /DeviceGray
               /Function << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 2 >>
               /DataSource [ 0 0 0 0   0 100 0 1   0 0 100 0 ] >> shfill
            """);
        AssertColor(new SKColor(64, 64, 64), At(r, 50, 1), 10);
    }

    // ---- ShadingType 5: 格子 ----

    [Fact]
    public void LatticeFormsQuadsFromRows()
    {
        using var r = Render("""
            << /ShadingType 5 /ColorSpace /DeviceRGB /VerticesPerRow 2
               /DataSource [ 0 0  1 0 0    100 0  0 1 0
                             0 100  0 0 1  100 100  1 1 1 ] >> shfill
            """);
        AssertColor(new SKColor(250, 3, 3), At(r, 1, 1), 12);
        AssertColor(new SKColor(3, 250, 3), At(r, 99, 1), 12);
        AssertColor(new SKColor(3, 3, 250), At(r, 1, 99), 12);
        AssertColor(new SKColor(250, 250, 250), At(r, 99, 99), 12);
        AssertColor(new SKColor(0, 128, 128), At(r, 50, 50), 12);   // 対角線上: 緑と青の平均
    }

    // ---- ShadingType 6 / 7: パッチ ----

    [Fact]
    public void CoonsPatchBilinearColors()
    {
        using var r = Render($"<< /ShadingType 6 /ColorSpace /DeviceRGB /DataSource [ 0 {SquareBoundary} {CornerColors} ] >> shfill");
        AssertColor(new SKColor(250, 3, 3), At(r, 1, 1), 15);       // c00 (u=0, v=0) は p00 = (0, 0)
        AssertColor(new SKColor(3, 250, 3), At(r, 1, 99), 15);      // c03 は p03 = (0, 100)
        AssertColor(new SKColor(3, 3, 250), At(r, 99, 99), 15);     // c33
        AssertColor(new SKColor(250, 250, 250), At(r, 99, 1), 15);  // c30
        AssertColor(new SKColor(128, 128, 128), At(r, 50, 50), 12); // 中央は 4 隅の平均
    }

    [Fact]
    public void CoonsPatchHasCurvedBoundary()
    {
        // 左の辺を右へ膨らませる（制御点 x = 40）: v = 0.5 での境界は x = 30
        using var r = Render("""
            << /ShadingType 6 /ColorSpace /DeviceGray
               /DataSource [ 0  0 0  40 33.333 40 66.667 0 100  33.333 100 66.667 100 100 100
                             100 66.667 100 33.333 100 0  66.667 0 33.333 0
                             0.5 0.5 0.5 0.5 ] >> shfill
            """);
        Assert.Equal(White, At(r, 20, 50));
        AssertColor(new SKColor(128, 128, 128), At(r, 40, 50), 4);
    }

    [Fact]
    public void PatchFlagSharesEdgeWithPreviousPatch()
    {
        // 1 つ目は下半分（y = 0..50）。フラグ 1 の 2 つ目は 1 つ目の上辺（p03 → p33）を共有して上半分を覆う
        using var r = Render("""
            << /ShadingType 6 /ColorSpace /DeviceGray
               /DataSource [ 0  0 0  0 16.667 0 33.333 0 50  33.333 50 66.667 50 100 50
                             100 33.333 100 16.667 100 0  66.667 0 33.333 0
                             0 0 0 0
                             1  100 66.667 100 83.333 100 100  66.667 100 33.333 100 0 100  0 83.333 0 66.667
                             1 1 ] >> shfill
            """);
        Assert.True(At(r, 50, 25).Red < 10);       // 1 つ目（黒）
        Assert.NotEqual(White, At(r, 50, 75));      // 2 つ目が上半分を覆う
        Assert.True(At(r, 50, 97).Red > 200);       // 2 つ目の上の辺の色（1 = 白に近い）
    }

    [Fact]
    public void TensorPatchMatchesCoonsForFlatSquare()
    {
        // 内部 4 点（p11 p12 p22 p21）を等間隔の格子にした平らなテンソル積パッチは、同じ境界の Coons パッチと同じ
        using var tensor = Render($"<< /ShadingType 7 /ColorSpace /DeviceRGB /DataSource [ 0 {SquareBoundary} 33.333 33.333 33.333 66.667 66.667 66.667 66.667 33.333 {CornerColors} ] >> shfill");
        using var coons = Render($"<< /ShadingType 6 /ColorSpace /DeviceRGB /DataSource [ 0 {SquareBoundary} {CornerColors} ] >> shfill");
        foreach (var (x, y) in new[] { (50.0, 50.0), (20.0, 70.0), (80.0, 30.0) })
        {
            AssertColor(At(coons, x, y), At(tensor, x, y), 3);
        }
    }

    [Fact]
    public void MeshFollowsCtmAndClip()
    {
        using var r = Render("""
            0 0 50 100 rectclip
            50 50 translate 0.5 0.5 scale
            << /ShadingType 4 /ColorSpace /DeviceGray /DataSource [ 0 -100 -100 0  0 100 -100 0  0 -100 100 0 ] >> shfill
            """);
        Assert.True(At(r, 5, 5).Red < 30);        // 縮小・平行移動した三角形（0..100 → 0..100 の左下半分）
        Assert.Equal(White, At(r, 60, 10));        // クリップの外
    }

    [Fact]
    public void MeshIsEmbeddedInSvgAsImage()
    {
        using var renderer = SkiaRenderer.CreateVector(100, 100);
        using (var interp = new PsInterpreter(renderer))
        {
            interp.Execute($"<< /ShadingType 6 /ColorSpace /DeviceRGB /DataSource [ 0 {SquareBoundary} {CornerColors} ] >> shfill");
        }

        var svg = XDocument.Load(new MemoryStream(renderer.EncodeSvg()));
        Assert.Single(svg.Descendants(XNamespace.Get("http://www.w3.org/2000/svg") + "image"));

        using var raster = SKBitmap.Decode(renderer.EncodePng());
        AssertColor(new SKColor(128, 128, 128), raster.GetPixel(50, 50), 12);
    }

    [Theory]
    [InlineData("<< /ShadingType 4 /ColorSpace /DeviceGray >> shfill", "undefined")]
    [InlineData("<< /ShadingType 4 /ColorSpace /DeviceGray /DataSource 5 >> shfill", "typecheck")]
    [InlineData("<< /ShadingType 4 /ColorSpace /DeviceGray /DataSource <00> /BitsPerFlag 3 /BitsPerCoordinate 8 /BitsPerComponent 8 /Decode [0 1 0 1 0 1] >> shfill", "rangecheck")]
    [InlineData("<< /ShadingType 4 /ColorSpace /DeviceGray /DataSource <00> /BitsPerFlag 8 /BitsPerCoordinate 8 /BitsPerComponent 8 /Decode [0 1 0 1] >> shfill", "rangecheck")]
    [InlineData("<< /ShadingType 5 /ColorSpace /DeviceGray /VerticesPerRow 1 /DataSource [0 0 0] >> shfill", "rangecheck")]
    [InlineData("<< /ShadingType 4 /ColorSpace /DeviceGray /DataSource [ 0 0 0 0  0 1 0 0  0 0 1 0  7 1 1 0 ] >> shfill", "rangecheck")]
    public void Errors(string source, string error)
    {
        Ps.Error(source, error, "shfill");
    }
}
