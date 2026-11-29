using System.Xml.Linq;
using PsCore.Engine;
using PsCore.Graphics;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>パターン（makepattern / setpattern）と色空間（setcolorspace / setcolor）。ページは 100×100 pt、背景は白。</summary>
public class PatternTests
{
    private static readonly SKColor White = new(255, 255, 255);
    private static readonly SKColor Red = new(255, 0, 0);
    private static readonly SKColor Blue = new(0, 0, 255);

    private static SkiaRenderer Render(string source) => SkiaRenderer.Render(source, 100, 100);

    private static SKColor At(SkiaRenderer r, double x, double y) => r.Bitmap.GetPixel((int)x, (int)(100 - y));

    private static void AssertColor(SKColor expected, SKColor actual, int tolerance = 4)
    {
        Assert.True(
            Math.Abs(expected.Red - actual.Red) <= tolerance && Math.Abs(expected.Green - actual.Green) <= tolerance && Math.Abs(expected.Blue - actual.Blue) <= tolerance,
            $"expected {expected}, actual {actual}");
    }

    // 10 × 10 のセルの左下 5 × 5 に赤い正方形を描く色付きパターン
    private const string RedSquares = """
        /pat << /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10
                /PaintProc { pop 1 0 0 setrgbcolor 0 0 5 5 rectfill } >> matrix makepattern def
        """;

    // 同じ形の色なしパターン（色は setpattern / setcolor で指定する）
    private const string Squares = """
        /pat << /PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10
                /PaintProc { pop 0 0 5 5 rectfill } >> matrix makepattern def
        """;

    // ---- タイリング ----

    [Fact]
    public void ColoredTilingPatternRepeatsCell()
    {
        using var r = Render(RedSquares + " pat setpattern 0 0 100 100 rectfill");
        AssertColor(Red, At(r, 2, 2));
        AssertColor(White, At(r, 7, 7));
        AssertColor(Red, At(r, 52, 32));
        AssertColor(White, At(r, 57, 32));
        AssertColor(Red, At(r, 92, 92));
    }

    [Fact]
    public void PatternFillsOnlyThePath()
    {
        using var r = Render(RedSquares + " pat setpattern 20 20 30 30 rectfill");
        AssertColor(Red, At(r, 22, 22));
        AssertColor(White, At(r, 2, 2));    // パスの外のタイルは塗らない
        AssertColor(White, At(r, 62, 62));
    }

    [Fact]
    public void PatternSpaceIsFixedAtMakepattern()
    {
        // makepattern の後に CTM を変えても、タイルの位置と大きさは変わらない
        using var r = Render(RedSquares + " 3 3 translate 2 2 scale pat setpattern 0 0 40 40 rectfill");
        AssertColor(Red, At(r, 12, 12));
        AssertColor(White, At(r, 17, 17));

        // パターンの行列で拡大する（セルは 20 × 20、正方形は 10 × 10）
        using var scaled = Render(RedSquares.Replace("matrix makepattern", "[2 0 0 2 0 0] makepattern") + " pat setpattern 0 0 100 100 rectfill");
        AssertColor(Red, At(scaled, 25, 5));
        AssertColor(White, At(scaled, 15, 5));
    }

    [Fact]
    public void StepLargerThanBBoxLeavesGaps()
    {
        using var r = Render("""
            << /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 5 5] /XStep 20 /YStep 20
               /PaintProc { pop 0 0 1 setrgbcolor 0 0 100 100 rectfill } >> matrix makepattern setpattern
            0 0 100 100 rectfill
            """);
        AssertColor(Blue, At(r, 2, 2));       // セルは /BBox でクリップされる
        AssertColor(White, At(r, 12, 2));
        AssertColor(Blue, At(r, 22, 2));
    }

    [Fact]
    public void UncoloredPatternUsesGivenColor()
    {
        using var r = Render(Squares + " [/Pattern /DeviceRGB] setcolorspace 0 0 1 pat setcolor 0 0 100 100 rectfill");
        AssertColor(Blue, At(r, 2, 2));
        AssertColor(White, At(r, 7, 7));

        // setpattern は現在の色空間を下地にする
        using var gray = Render(Squares + " 0.5 setgray 0.25 pat setpattern 0 0 100 100 rectfill");
        AssertColor(new SKColor(64, 64, 64), At(gray, 2, 2));
    }

    [Fact]
    public void PaintProcReceivesPatternDictionary()
    {
        using var r = Render("""
            << /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Size 5
               /PaintProc { begin 0 setgray 0 0 Size Size rectfill end } >> matrix makepattern setpattern
            0 0 100 100 rectfill
            """);
        AssertColor(new SKColor(0, 0, 0), At(r, 2, 2));
        AssertColor(White, At(r, 7, 7));
    }

    [Fact]
    public void StrokeWithPattern()
    {
        using var r = Render(RedSquares + " pat setpattern 20 setlinewidth 0 50 moveto 100 50 lineto stroke");
        AssertColor(Red, At(r, 2, 52));
        AssertColor(White, At(r, 2, 82));      // 線の外
    }

    [Fact]
    public void ImagemaskWithPattern()
    {
        // 全面が「塗る」の 1 × 1 マスクを 0..50 に拡大
        using var r = Render(RedSquares + " pat setpattern gsave 50 50 scale 1 1 false [1 0 0 1 0 0] <00> imagemask grestore");
        AssertColor(Red, At(r, 2, 2));
        AssertColor(White, At(r, 7, 7));
        AssertColor(White, At(r, 62, 62));
    }

    [Fact]
    public void ShowWithPattern()
    {
        using var r = Render(RedSquares + " pat setpattern /Helvetica findfont 80 scalefont setfont 5 20 moveto (W) show");
        var red = 0;
        for (var y = 0; y < 100; y++)
        {
            for (var x = 0; x < 100; x++)
            {
                var c = r.Bitmap.GetPixel(x, y);
                Assert.True(c.Green > 200 || c.Red > 200, $"unexpected color {c} at ({x}, {y})");   // 赤か白（黒で描かれていない）
                if (c is { Red: > 200, Green: < 50 })
                {
                    red++;
                }
            }
        }

        Assert.True(red > 100, $"red pixels: {red}");
    }

    [Fact]
    public void PatternUsedInsideAnotherPatternCell()
    {
        using var r = Render(RedSquares + """
             /outer << /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 50 50] /XStep 50 /YStep 50
                       /PaintProc { pop pat setpattern 0 0 50 50 rectfill } >> matrix makepattern def
             outer setpattern 0 0 100 100 rectfill
            """);
        AssertColor(Red, At(r, 2, 2));
        AssertColor(White, At(r, 7, 7));
        AssertColor(Red, At(r, 62, 62));
    }

    // ---- シェーディングパターン ----

    [Fact]
    public void ShadingPattern()
    {
        using var r = Render("""
            << /PatternType 2
               /Shading << /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 100 0]
                           /Function << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 1 >> >> >>
            matrix makepattern setpattern
            0 40 100 20 rectfill
            """);
        AssertColor(new SKColor(128, 128, 128), At(r, 50, 50), 6);
        AssertColor(new SKColor(25, 25, 25), At(r, 10, 50), 6);
        AssertColor(White, At(r, 50, 80));
    }

    // ---- 状態 ----

    [Fact]
    public void MakepatternReturnsCopyWithImplementation()
    {
        Assert.Equal("true false", Ps.Eval("""
            /d << /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 1 1] /XStep 1 /YStep 1 /PaintProc { pop } >> def
            d matrix makepattern /Implementation known  d /Implementation known
            """));
    }

    [Fact]
    public void ErrorInPaintProcRestoresState()
    {
        // PaintProc のエラーを stopped で捕捉した後も、グラフィックス状態と描画先は元に戻っている
        using var renderer = new SkiaRenderer(100, 100);
        using var interp = new PsInterpreter(renderer);
        interp.Execute("""
            { << /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10
                 /PaintProc { pop 5 5 scale gsave undefinedname } >> matrix makepattern } stopped
            0 0 1 setrgbcolor 0 0 10 10 rectfill
            """);
        Assert.Equal("true", Ps.Format(interp));
        Assert.Equal(0, interp.GraphicsSaveDepth);
        Assert.Equal(renderer.DefaultMatrix, interp.Graphics.Ctm);
        AssertColor(Blue, renderer.Bitmap.GetPixel(5, 95));
    }

    [Fact]
    public void ColorSpaceOperators()
    {
        Assert.Equal("/DeviceGray", Ps.Eval("currentcolorspace 0 get"));
        Assert.Equal("/DeviceRGB", Ps.Eval("1 0 0 setrgbcolor currentcolorspace 0 get"));
        Assert.Equal("3", Ps.Eval("[ 1 0 0 setrgbcolor currentcolor ] length"));
        Assert.Equal(1.0, Ps.EvalNumber("/DeviceCMYK setcolorspace currentcolor 4 1 roll pop pop pop"));      // 初期値は K = 1
        Assert.Equal(0.5, Ps.EvalNumber("/DeviceRGB setcolorspace 0.2 0.5 0.7 setcolor currentcolor pop exch pop"));
        Assert.Equal("/Pattern null", Ps.Eval("/Pattern setcolorspace currentcolorspace 0 get currentcolor"));
    }

    [Fact]
    public void SetcolorInDeviceSpaceSetsColor()
    {
        using var r = Render("/DeviceRGB setcolorspace 0 0 1 setcolor 0 0 10 10 rectfill [/DeviceCMYK] setcolorspace 0 1 1 0 setcolor 20 0 10 10 rectfill");
        AssertColor(Blue, At(r, 5, 5));
        AssertColor(Red, At(r, 25, 5));
    }

    [Fact]
    public void InitialPatternPaintsNothing()
    {
        using var r = Render("/Pattern setcolorspace 0 0 100 100 rectfill");
        AssertColor(White, At(r, 50, 50));
    }

    [Fact]
    public void SetgrayReplacesPatternAndGrestoreRestoresIt()
    {
        using var r = Render(RedSquares + " pat setpattern gsave 0 setgray 0 0 50 100 rectfill grestore 50 0 50 100 rectfill");
        AssertColor(new SKColor(0, 0, 0), At(r, 7, 7));
        AssertColor(Red, At(r, 52, 2));
        AssertColor(White, At(r, 57, 7));
    }

    // ---- SVG ----

    [Fact]
    public void TilingPatternStaysVectorInSvg()
    {
        using var renderer = SkiaRenderer.CreateVector(100, 100);
        using (var interp = new PsInterpreter(renderer))
        {
            interp.Execute(RedSquares + " pat setpattern 0 0 100 100 rectfill " + Squares + " /DeviceRGB setcolorspace 0 0 1 pat setpattern 0 0 100 30 rectfill");
        }

        var svg = XDocument.Load(new MemoryStream(renderer.EncodeSvg()));
        var ns = XNamespace.Get("http://www.w3.org/2000/svg");
        Assert.Empty(svg.Descendants(ns + "image"));
        // 色なしパターンの形は指定の色のパスとして出力される（カラーフィルタは SVG で失われるため使わない）
        Assert.Contains(svg.Descendants(ns + "path"), p => (string?)p.Attribute("fill") is "#00F" or "#0000FF" or "blue");

        using var raster = SKBitmap.Decode(renderer.EncodePng());
        AssertColor(Red, raster.GetPixel(52, 47));   // PostScript (52, 52)
        AssertColor(White, raster.GetPixel(57, 42));
        AssertColor(Blue, raster.GetPixel(2, 97));    // 色なしパターン (2, 2)
        AssertColor(White, raster.GetPixel(7, 92));
    }

    [Theory]
    [InlineData("<< /PatternType 3 >> matrix makepattern", "rangecheck", "makepattern")]
    [InlineData("<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 1 1] /XStep 0 /YStep 1 /PaintProc {} >> matrix makepattern", "rangecheck", "makepattern")]
    [InlineData("<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 1 1] /XStep 1 /YStep 1 /PaintProc [] >> matrix makepattern", "typecheck", "makepattern")]
    [InlineData("<< /PatternType 1 /PaintType 1 /TilingType 1 /XStep 1 /YStep 1 /PaintProc {} >> matrix makepattern", "undefined", "makepattern")]
    [InlineData("<< /PatternType 1 >> setpattern", "typecheck", "setpattern")]
    [InlineData("[/CIEBasedABC << >>] setcolorspace", "rangecheck", "setcolorspace")]
    [InlineData("5 setcolorspace", "typecheck", "setcolorspace")]
    [InlineData("/DeviceRGB setcolorspace 1 0 setcolor", "stackunderflow", "setcolor")]
    [InlineData("<< /PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 1 1] /XStep 1 /YStep 1 /PaintProc { pop } >> matrix makepattern [/Pattern] setcolorspace setcolor", "rangecheck", "setcolor")]
    [InlineData("<< /PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 1 1] /XStep 1 /YStep 1 /PaintProc { pop } >> matrix makepattern /DeviceRGB setcolorspace 1 0 3 -1 roll setpattern", "stackunderflow", "setpattern")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }
}
