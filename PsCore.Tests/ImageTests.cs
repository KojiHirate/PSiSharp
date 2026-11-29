using System.Xml.Linq;
using PsCore.Engine;
using PsCore.Graphics;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>
/// image / colorimage / imagemask と、データの読み取り（currentfile / readhexstring / readstring）。
/// 画像はすべて <c>100 100 scale</c> で 100×100 pt のページ全体に広げ、各サンプルの中央の色を確かめる。
/// </summary>
public class ImageTests
{
    private static readonly SKColor Black = new(0, 0, 0);
    private static readonly SKColor White = new(255, 255, 255);
    private static readonly SKColor Red = new(255, 0, 0);
    private static readonly SKColor Green = new(0, 255, 0);
    private static readonly SKColor Blue = new(0, 0, 255);

    private static SkiaRenderer Render(string source) => SkiaRenderer.Render(source, 100, 100);

    /// <summary>PostScript 座標 (x, y) のピクセルの色。</summary>
    private static SKColor At(SkiaRenderer r, double x, double y) => r.Bitmap.GetPixel((int)x, (int)(100 - y));

    // ---- image（5 オペランドの形式、グレー） ----

    [Fact]
    public void GrayImageWithStringSource()
    {
        // 2×2、8 ビット。行列 [2 0 0 -2 0 2] で 1 行目がページの上になる
        using var r = Render("100 100 scale 2 2 8 [2 0 0 -2 0 2] <00FF FF00> image");
        Assert.Equal(Black, At(r, 25, 75));
        Assert.Equal(White, At(r, 75, 75));
        Assert.Equal(White, At(r, 25, 25));
        Assert.Equal(Black, At(r, 75, 25));
    }

    [Theory]
    [InlineData(1, "<AA>", new[] { 255, 0, 255, 0, 255, 0, 255, 0 })]                   // 1 ビット: 1 = 白
    [InlineData(2, "<1B 1B>", new[] { 0, 85, 170, 255, 0, 85, 170, 255 })]                // 2 ビット: 0..3
    [InlineData(4, "<0F 0F 0F 0F>", new[] { 0, 255, 0, 255, 0, 255, 0, 255 })]           // 4 ビット
    [InlineData(8, "<00 24 49 6D 92 B6 DB FF>", new[] { 0, 36, 73, 109, 146, 182, 219, 255 })]
    public void BitsPerComponent(int bits, string data, int[] expectedGray)
    {
        using var r = Render($"100 100 scale 8 1 {bits} [8 0 0 -1 0 1] {data} image");
        for (var x = 0; x < 8; x++)
        {
            Assert.Equal(expectedGray[x], At(r, x * 12.5 + 6, 50).Red);
        }
    }

    [Fact]
    public void TwelveBitSamples()
    {
        // 12 ビット: FFF（白）と 000（黒）。2 サンプルで 3 バイト
        using var r = Render("100 100 scale 2 1 12 [2 0 0 -1 0 1] <FFF000> image");
        Assert.Equal(White, At(r, 25, 50));
        Assert.Equal(Black, At(r, 75, 50));
    }

    [Fact]
    public void RowsStartOnByteBoundaries()
    {
        // 3×2、1 ビット: 各行は 1 バイト（下位 5 ビットは捨てる）
        using var r = Render("100 100 scale 3 2 1 [3 0 0 -2 0 2] <A0 40> image");
        Assert.Equal(White, At(r, 16, 75));    // 1 行目: 1 0 1
        Assert.Equal(Black, At(r, 50, 75));
        Assert.Equal(White, At(r, 83, 75));
        Assert.Equal(Black, At(r, 16, 25));    // 2 行目: 0 1 0
        Assert.Equal(White, At(r, 50, 25));
    }

    [Fact]
    public void ShortStringSourceIsReused()
    {
        using var r = Render("100 100 scale 2 2 8 [2 0 0 -2 0 2] <00FF> image");
        Assert.Equal(Black, At(r, 25, 25));    // 2 行目も同じ文字列から読む
        Assert.Equal(White, At(r, 75, 25));
    }

    [Fact]
    public void ImagePlacementFollowsCtmAndClip()
    {
        // 平行移動・縮小した位置に描かれ、クリップの外には描かれない
        using var r = Render("""
            1 0 0 setrgbcolor 0 0 100 100 rectfill
            0 0 60 100 rectclip
            20 20 translate 60 60 scale
            1 1 8 [1 0 0 -1 0 1] <00> image
            """);
        Assert.Equal(Black, At(r, 40, 40));
        Assert.Equal(Red, At(r, 10, 10));      // 画像の外
        Assert.Equal(Red, At(r, 70, 40));      // クリップの外
    }

    // ---- データソース: プロシージャ ----

    [Fact]
    public void ProcedureSourceIsCalledUntilEnoughData()
    {
        // 1 行ずつ返すプロシージャを 2 回呼ぶ。呼び出し回数を文字列に数える（文字列は数を数えるのに使える）
        using var renderer = new SkiaRenderer(100, 100);
        using var interp = new PsInterpreter(renderer);
        interp.Execute("/n 0 def 100 100 scale 2 2 8 [2 0 0 -2 0 2] { /n n 1 add def <00FF> } image n");
        Assert.Equal("2", Ps.Format(interp));
        Assert.Equal(Black, At(renderer, 25, 25));
    }

    [Fact]
    public void EmptyStringFromProcedureEndsData()
    {
        // データの終わり: 残りのサンプルは 0（黒）。無限に呼び続けない
        using var r = Render("100 100 scale 2 2 8 [2 0 0 -2 0 2] { () } image");
        Assert.Equal(Black, At(r, 75, 75));
    }

    [Theory]
    [InlineData("2 2 8 [2 0 0 -2 0 2] { 5 } image", "typecheck")]
    [InlineData("2 2 8 [2 0 0 -2 0 2] { } image", "stackunderflow")]
    public void ProcedureMustReturnString(string source, string error)
    {
        var ex = Ps.Error(source, error);
        Assert.Equal("image", ex.OperatorName);
    }

    // ---- データソース: currentfile（実際の PostScript ファイルでの典型的な書き方） ----

    [Fact]
    public void CurrentfileReadhexstringIdiom()
    {
        using var r = Render("""
            /picstr 2 string def
            100 100 scale
            2 2 8 [2 0 0 -2 0 2] { currentfile picstr readhexstring pop } image
            00FF
            FF00
            0.01 0.01 scale 0 0 1 setrgbcolor 45 45 10 10 rectfill
            """);
        Assert.Equal(Black, At(r, 25, 75));
        Assert.Equal(White, At(r, 75, 75));
        Assert.Equal(White, At(r, 25, 25));
        Assert.Equal(Blue, At(r, 50, 50));     // データの後のプログラムも続けて実行される
    }

    [Fact]
    public void CurrentfileReadstringIdiomWithBinaryData()
    {
        // バイナリデータ（image の直後の改行 1 文字はトークンの区切りとして読み飛ばす）
        using var r = Render("/picstr 2 string def 100 100 scale\n2 2 8 [2 0 0 -2 0 2] { currentfile picstr readstring pop } image\n\u0000ÿÿ\u0000 0 0 1 setrgbcolor");
        Assert.Equal(Black, At(r, 25, 75));
        Assert.Equal(White, At(r, 75, 75));
        Assert.Equal(Black, At(r, 75, 25));
    }

    [Fact]
    public void CurrentfileAsDataSourceInDictionary()
    {
        using var r = Render("""
            100 100 scale
            << /ImageType 1 /Width 2 /Height 1 /BitsPerComponent 8 /Decode [0 1]
               /ImageMatrix [2 0 0 -1 0 1] /DataSource currentfile >> image
            """ + "\n\u0000ÿ");
        Assert.Equal(Black, At(r, 25, 50));
        Assert.Equal(White, At(r, 75, 50));
    }

    [Theory]
    [InlineData("currentfile 2 string readhexstring\n41 42 43", "(AB) true 43")]       // 満たしたら true、残りはプログラムとして続く
    [InlineData("currentfile 4 string readhexstring\n4142", "(AB) false")]            // ファイルの終わり: 読めた部分と false
    [InlineData("currentfile 3 string readstring\nabc 5", "(abc) true 5")]
    [InlineData("currentfile 9 string readstring\nabc", "(abc) false")]
    [InlineData("currentfile type", "filetype")]
    public void ReadingFromCurrentfile(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Theory]
    [InlineData("1 (x) readstring", "typecheck", "readstring")]
    [InlineData("currentfile 1 readhexstring", "typecheck", "readhexstring")]
    public void FileErrors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }

    [Fact]
    public void CurrentfileWithoutSourceIsIoError()
    {
        // ソースを実行していない（Execute(PsObject) から呼んだ）ときの currentfile は読めない
        var interp = new PsInterpreter();
        interp.Operands.Push(new PsCore.Types.PsFile(null));
        interp.Operands.Push(PsCore.Types.PsString.FromText("ab"));
        var ex = Assert.Throws<PsException>(() => interp.Execute(PsCore.Types.PsName.Executable("readstring")));
        Assert.Equal("ioerror", ex.ErrorName);
    }

    // ---- colorimage ----

    [Fact]
    public void ColorimageRgbSingleSource()
    {
        using var r = Render("100 100 scale 2 1 8 [2 0 0 -1 0 1] <FF0000 0000FF> false 3 colorimage");
        Assert.Equal(Red, At(r, 25, 50));
        Assert.Equal(Blue, At(r, 75, 50));
    }

    [Fact]
    public void ColorimageMultipleSources()
    {
        // R・G・B を別々のデータソースから
        using var r = Render("100 100 scale 2 1 8 [2 0 0 -1 0 1] <FF00> <00FF> <0000> true 3 colorimage");
        Assert.Equal(Red, At(r, 25, 50));
        Assert.Equal(Green, At(r, 75, 50));
    }

    [Fact]
    public void ColorimageMultipleProcedureSources()
    {
        using var r = Render("100 100 scale 2 1 8 [2 0 0 -1 0 1] { <FF00> } { <00FF> } { <0000> } true 3 colorimage");
        Assert.Equal(Red, At(r, 25, 50));
        Assert.Equal(Green, At(r, 75, 50));
    }

    [Fact]
    public void ColorimageCmykAndGray()
    {
        using var cmyk = Render("100 100 scale 2 1 8 [2 0 0 -1 0 1] <00FF0000 000000FF> false 4 colorimage");
        Assert.Equal(new SKColor(255, 0, 255), At(cmyk, 25, 50));     // マゼンタ
        Assert.Equal(Black, At(cmyk, 75, 50));                        // K = 1

        using var gray = Render("100 100 scale 1 1 8 [1 0 0 -1 0 1] <80> false 1 colorimage");
        Assert.Equal(128, At(gray, 50, 50).Red);
    }

    // ---- 画像辞書（Level 2） ----

    [Fact]
    public void ImageDictionaryRgb()
    {
        using var r = Render("""
            100 100 scale
            << /ImageType 1 /Width 2 /Height 1 /BitsPerComponent 8
               /Decode [0 1 0 1 0 1] /ImageMatrix [2 0 0 -1 0 1] /DataSource <FF000000FF00> >> image
            """);
        Assert.Equal(Red, At(r, 25, 50));
        Assert.Equal(Green, At(r, 75, 50));
    }

    [Fact]
    public void ImageDictionaryDecodeInvertsAndMultipleSources()
    {
        using var inverted = Render("100 100 scale << /ImageType 1 /Width 1 /Height 1 /BitsPerComponent 8 /Decode [1 0] /ImageMatrix [1 0 0 -1 0 1] /DataSource <00> >> image");
        Assert.Equal(White, At(inverted, 50, 50));

        using var multi = Render("""
            100 100 scale
            << /ImageType 1 /Width 1 /Height 1 /BitsPerComponent 8 /Decode [0 1 0 1 0 1]
               /ImageMatrix [1 0 0 -1 0 1] /MultipleDataSources true /DataSource [<00> <00> <FF>] >> image
            """);
        Assert.Equal(Blue, At(multi, 50, 50));
    }

    [Theory]
    [InlineData("<< /ImageType 2 /Width 1 /Height 1 /BitsPerComponent 8 /Decode [0 1] /ImageMatrix [1 0 0 1 0 0] /DataSource <00> >> image", "rangecheck")]
    [InlineData("<< /ImageType 1 /Height 1 /BitsPerComponent 8 /Decode [0 1] /ImageMatrix [1 0 0 1 0 0] /DataSource <00> >> image", "undefined")]
    [InlineData("<< /ImageType 1 /Width 1 /Height 1 /BitsPerComponent 8 /Decode [0 1 0] /ImageMatrix [1 0 0 1 0 0] /DataSource <00> >> image", "rangecheck")]
    [InlineData("<< /ImageType 1 /Width 1 /Height 1 /BitsPerComponent 8 /Decode [0 1 0 1 0 1] /ImageMatrix [1 0 0 1 0 0] /MultipleDataSources true /DataSource [<00>] >> image", "rangecheck")]
    [InlineData("<< /ImageType 1 /Width 1 /Height 1 /BitsPerComponent 8 /Decode [0 1] /ImageMatrix [1 0 0 1 0 0] /DataSource 5 >> image", "typecheck")]
    public void ImageDictionaryErrors(string source, string error)
    {
        Ps.Error(source, error, "image");
    }

    // ---- imagemask ----

    [Fact]
    public void ImagemaskPaintsCurrentColor()
    {
        // polarity true: 1 のビットを現在の色で塗り、0 のビットは塗らない（下地が見える）
        using var r = Render("""
            0 0 1 setrgbcolor 0 0 100 100 rectfill
            1 0 0 setrgbcolor
            100 100 scale 8 1 true [8 0 0 -1 0 1] <F0> imagemask
            """);
        Assert.Equal(Red, At(r, 25, 50));
        Assert.Equal(Blue, At(r, 75, 50));
    }

    [Fact]
    public void ImagemaskFalsePolarityAndDictionary()
    {
        using var negative = Render("1 0 0 setrgbcolor 100 100 scale 8 1 false [8 0 0 -1 0 1] <F0> imagemask");
        Assert.Equal(White, At(negative, 25, 50));
        Assert.Equal(Red, At(negative, 75, 50));

        // 辞書の形式: Decode [1 0] で 1 のビットを塗る
        using var dict = Render("0 1 0 setrgbcolor 100 100 scale << /ImageType 1 /Width 8 /Height 1 /Decode [1 0] /ImageMatrix [8 0 0 -1 0 1] /DataSource <F0> >> imagemask");
        Assert.Equal(Green, At(dict, 25, 50));
        Assert.Equal(White, At(dict, 75, 50));
    }

    // ---- エラーと出力 ----

    [Theory]
    [InlineData("0 1 8 [1 0 0 1 0 0] <00> image", "rangecheck", "image")]
    [InlineData("1 1 3 [1 0 0 1 0 0] <00> image", "rangecheck", "image")]
    [InlineData("1 1 8 [0 0 0 0 0 0] <00> image", "undefinedresult", "image")]
    [InlineData("1 1 8 [1 0 0 1 0 0] 5 image", "typecheck", "image")]
    [InlineData("1 8 [1 0 0 1 0 0] <00> image", "stackunderflow", "image")]
    [InlineData("1 1 8 [1 0 0 1 0 0] <00> false 2 colorimage", "rangecheck", "colorimage")]
    [InlineData("1 1 8 [1 0 0 1 0 0] <00> <00> true 3 colorimage", "stackunderflow", "colorimage")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }

    [Fact]
    public void ImageIsEmbeddedInSvg()
    {
        using var renderer = SkiaRenderer.CreateVector(100, 100);
        using (var interp = new PsInterpreter(renderer))
        {
            interp.Execute("100 100 scale 2 2 8 [2 0 0 -2 0 2] <00FF FF00> image");
        }

        var svg = XDocument.Load(new MemoryStream(renderer.EncodeSvg()));
        var image = Assert.Single(svg.Descendants(XNamespace.Get("http://www.w3.org/2000/svg") + "image"));
        Assert.StartsWith("data:image/png;base64,", (string?)image.Attribute(XNamespace.Get("http://www.w3.org/1999/xlink") + "href") ?? (string?)image.Attribute("href"));
    }
}
