using PsCore.Graphics;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>Indexed / Separation / DeviceN 色空間（setcolorspace・setcolor・画像・シェーディング・パターン）。ページは 100×100。</summary>
public class ColorSpaceTests
{
    private static SKColor Paint(string setup)
    {
        using var r = SkiaRenderer.Render(setup + " 0 0 100 100 rectfill", 100, 100);
        return r.Bitmap.GetPixel(50, 50);
    }

    private static void AssertColor(SKColor expected, SKColor actual, int tolerance = 2)
    {
        Assert.True(
            Math.Abs(expected.Red - actual.Red) <= tolerance && Math.Abs(expected.Green - actual.Green) <= tolerance && Math.Abs(expected.Blue - actual.Blue) <= tolerance,
            $"expected {expected}, actual {actual}");
    }

    private const string Palette = "[/Indexed /DeviceRGB 2 <FF0000 00FF00 0000FF>]";

    [Fact]
    public void IndexedWithLookupString()
    {
        AssertColor(new SKColor(255, 0, 0), Paint($"{Palette} setcolorspace"));            // 初期値は 0 番
        AssertColor(new SKColor(0, 255, 0), Paint($"{Palette} setcolorspace 1 setcolor"));
        AssertColor(new SKColor(0, 0, 255), Paint($"{Palette} setcolorspace 1.6 setcolor"));   // 丸める
        AssertColor(new SKColor(0, 0, 255), Paint($"{Palette} setcolorspace 9 setcolor"));     // hival に切り詰める
        Assert.Equal("2.0", Ps.Eval($"{Palette} setcolorspace 2 setcolor currentcolor"));
    }

    [Fact]
    public void IndexedWithLookupProcedureAndCmykBase()
    {
        AssertColor(new SKColor(170, 170, 170), Paint("[/Indexed /DeviceGray 3 { 3 div }] setcolorspace 2 setcolor"));
        // 表の 0〜255 は下地の成分 0〜1: CMYK の (0, 255, 255, 0) は赤
        AssertColor(new SKColor(255, 0, 0), Paint("[/Indexed /DeviceCMYK 0 <00FFFF00>] setcolorspace 0 setcolor"));
    }

    [Fact]
    public void SeparationWithProcedureAndFunction()
    {
        const string spot = "[/Separation /Spot /DeviceRGB { 1 exch sub dup 1 }]";   // 濃度 t → (1−t, 1−t, 1)
        AssertColor(new SKColor(0, 0, 255), Paint($"{spot} setcolorspace"));                 // 初期値は濃度 1
        AssertColor(new SKColor(128, 128, 255), Paint($"{spot} setcolorspace 0.5 setcolor"));
        AssertColor(new SKColor(255, 255, 255), Paint($"{spot} setcolorspace 0 setcolor"));
        AssertColor(new SKColor(255, 0, 0), Paint("[/Separation /Red /DeviceRGB << /FunctionType 2 /Domain [0 1] /C0 [1 1 1] /C1 [1 0 0] /N 1 >>] setcolorspace"));
    }

    [Fact]
    public void SeparationAllAndNone()
    {
        AssertColor(new SKColor(191, 191, 191), Paint("[/Separation /All /DeviceGray { pop 0 }] setcolorspace 0.25 setcolor"));
        AssertColor(new SKColor(255, 255, 255), Paint("[/Separation /None /DeviceGray { pop 0 }] setcolorspace 1 setcolor"));   // 何も塗らない
    }

    [Fact]
    public void DeviceN()
    {
        const string space = "[/DeviceN [/Cyan /Spot] /DeviceCMYK { 0 0 }]";   // (c, s) → CMYK (c, s, 0, 0)
        AssertColor(new SKColor(0, 255, 255), Paint($"{space} setcolorspace 1 0 setcolor"));
        AssertColor(new SKColor(255, 0, 255), Paint($"{space} setcolorspace 0 1 setcolor"));
        AssertColor(new SKColor(0, 0, 255), Paint($"{space} setcolorspace"));               // 初期値はすべて 1
        Assert.Equal("1.0 0.5", Ps.Eval($"{space} setcolorspace 1 0.5 setcolor currentcolor"));
    }

    [Fact]
    public void ImageDictionaryUsesCurrentColorSpace()
    {
        using var indexed = SkiaRenderer.Render($"""
            {Palette} setcolorspace 100 100 scale
            << /ImageType 1 /Width 3 /Height 1 /BitsPerComponent 8 /Decode [0 255] /ImageMatrix [3 0 0 1 0 0] /DataSource <000102> >> image
            """, 100, 100);
        AssertColor(new SKColor(255, 0, 0), indexed.Bitmap.GetPixel(10, 50));
        AssertColor(new SKColor(0, 255, 0), indexed.Bitmap.GetPixel(50, 50));
        AssertColor(new SKColor(0, 0, 255), indexed.Bitmap.GetPixel(90, 50));

        // Separation（tintTransform のプロシージャは値ごとに 1 回だけ呼ぶ）
        using var separation = SkiaRenderer.Render("""
            /calls 0 def
            [/Separation /Spot /DeviceGray { /calls calls 1 add def 1 exch sub }] setcolorspace 100 100 scale
            << /ImageType 1 /Width 4 /Height 1 /BitsPerComponent 8 /Decode [0 1] /ImageMatrix [4 0 0 1 0 0] /DataSource <00FF00FF> >> image
            """, 100, 100);
        AssertColor(new SKColor(255, 255, 255), separation.Bitmap.GetPixel(10, 50));
        AssertColor(new SKColor(0, 0, 0), separation.Bitmap.GetPixel(35, 50));
        Assert.Equal("true", Ps.Eval("""
            /calls 0 def
            [/Separation /Spot /DeviceGray { /calls calls 1 add def 1 exch sub }] setcolorspace
            << /ImageType 1 /Width 4 /Height 1 /BitsPerComponent 8 /Decode [0 1] /ImageMatrix [4 0 0 1 0 0] /DataSource <00FF00FF> >> image
            calls 3 le
            """));
    }

    [Fact]
    public void ShadingInSeparationSpace()
    {
        using var r = SkiaRenderer.Render("""
            << /ShadingType 2 /ColorSpace [/Separation /Spot /DeviceRGB { 1 exch sub dup 1 }] /Coords [0 0 100 0]
               /Function << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 1 >> >> shfill
            """, 100, 100);
        AssertColor(new SKColor(255, 255, 255), r.Bitmap.GetPixel(0, 50), 4);
        AssertColor(new SKColor(128, 128, 255), r.Bitmap.GetPixel(50, 50), 4);
    }

    [Fact]
    public void UncoloredPatternWithIndexedBase()
    {
        AssertColor(new SKColor(0, 0, 255), Paint("""
            /pat << /PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10
                    /PaintProc { pop 0 0 10 10 rectfill } >> matrix makepattern def
            [/Pattern [/Indexed /DeviceRGB 1 <FF0000 0000FF>]] setcolorspace 1 pat setcolor
            """));
    }

    [Theory]
    [InlineData("[/Indexed /DeviceRGB 2 <FF>] setcolorspace", "rangecheck")]         // 表が短い
    [InlineData("[/Indexed /DeviceRGB 5000 <>] setcolorspace", "rangecheck")]
    [InlineData("[/Indexed [/Indexed /DeviceGray 0 <00>] 0 <00>] setcolorspace", "rangecheck")]
    [InlineData("[/Indexed /DeviceRGB 1] setcolorspace", "rangecheck")]
    [InlineData("[/Separation /X /DeviceRGB 5] setcolorspace", "typecheck")]
    [InlineData("[/Separation /X /DeviceRGB { pop }] setcolorspace", "stackunderflow")]   // tintTransform が成分を返さない
    [InlineData("[/Separation /X /DeviceRGB << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 1 >>] setcolorspace", "rangecheck")]
    [InlineData("[/DeviceN [] /DeviceGray { }] setcolorspace", "rangecheck")]
    [InlineData("/Indexed setcolorspace", "rangecheck")]
    public void Errors(string source, string error)
    {
        Ps.Error(source, error, "setcolorspace");
    }
}
