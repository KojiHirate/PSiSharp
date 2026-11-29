using PsCore.Graphics;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>
/// LanguageLevel 3 のマスク付き画像: ImageType 4（/MaskColor の色の画素を塗らない）と ImageType 3（ステンシルマスク付き。
/// /InterleaveType 1・2・3）。期待値は Ghostscript 10.07 で同じプログラムを描いた結果。
/// 背景を赤に塗り、100 × 100 に広げた画像の左右（2 × 1 の画像）や上下を見る。
/// </summary>
public class MaskedImageTests
{
    private static readonly SKColor Red = new(255, 0, 0);
    private static readonly SKColor Black = new(0, 0, 0);

    private static SkiaRenderer Draw(string image, string setup = "") => SkiaRenderer.Render(
        $"gsave 1 0 0 setrgbcolor 0 0 100 100 rectfill grestore {setup} 100 100 scale {image}\n0.01 0.01 scale 0 0 1 setrgbcolor 0 0 5 5 rectfill", 100, 100);

    /// <summary>左下・右下・左上・右上の色。</summary>
    private static SKColor[] Quadrants(SkiaRenderer r) =>
        [r.Bitmap.GetPixel(25, 75), r.Bitmap.GetPixel(75, 75), r.Bitmap.GetPixel(25, 25), r.Bitmap.GetPixel(75, 25)];

    private const string Matrix2x1 = "/ImageMatrix [2 0 0 1 0 0]";

    // ---- ImageType 4 ----

    [Fact]
    public void ColorKeyMaskingHidesMatchingSamples()
    {
        using var r = Draw($"<< /ImageType 4 /Width 2 /Height 1 /BitsPerComponent 8 /Decode [0 1] {Matrix2x1} /DataSource <00FF> /MaskColor [255] >> image");
        Assert.Equal([Black, Red, Black, Red], Quadrants(r));
        Assert.Equal(new SKColor(0, 0, 255), r.Bitmap.GetPixel(2, 97));   // 画像の後のプログラムも続く
    }

    [Fact]
    public void ColorKeyRangesApplyToEveryComponent()
    {
        // (10, 20, 30) はすべての成分が範囲内 → 塗らない、(200, 20, 30) は R が範囲外 → 塗る
        using var r = Draw(
            $"<< /ImageType 4 /Width 2 /Height 1 /BitsPerComponent 8 /Decode [0 1 0 1 0 1] {Matrix2x1} /DataSource <0A141EC8141E> /MaskColor [0 100 0 255 0 255] >> image",
            "/DeviceRGB setcolorspace");
        Assert.Equal(Red, r.Bitmap.GetPixel(25, 50));
        Assert.Equal(new SKColor(200, 20, 30), r.Bitmap.GetPixel(75, 50));
    }

    [Fact]
    public void ColorKeyUsesRawSamplesBeforeDecodeAndIndexes()
    {
        // 生のサンプル値で比べる（Decode [1 0] で反転しても 0 のサンプルが塗らない）
        using var inverted = Draw($"<< /ImageType 4 /Width 2 /Height 1 /BitsPerComponent 8 /Decode [1 0] {Matrix2x1} /DataSource <00FF> /MaskColor [0] >> image");
        Assert.Equal([Red, Black, Red, Black], Quadrants(inverted));

        // Indexed は番号で比べる
        using var indexed = Draw(
            $"<< /ImageType 4 /Width 2 /Height 1 /BitsPerComponent 8 /Decode [0 255] {Matrix2x1} /DataSource <0001> /MaskColor [1] >> image",
            "[/Indexed /DeviceRGB 1 <00FF00 0000FF>] setcolorspace");
        Assert.Equal(new SKColor(0, 255, 0), indexed.Bitmap.GetPixel(25, 50));
        Assert.Equal(Red, indexed.Bitmap.GetPixel(75, 50));
    }

    [Fact]
    public void ColorKeyWithCurrentfileData()
    {
        using var r = SkiaRenderer.Render("""
            1 0 0 setrgbcolor 0 0 100 100 rectfill 100 100 scale
            << /ImageType 4 /Width 2 /Height 1 /BitsPerComponent 8 /Decode [0 1] /ImageMatrix [2 0 0 1 0 0]
               /DataSource currentfile /ASCIIHexDecode filter /MaskColor [255] >> image
            00FF>
            0.01 0.01 scale 0 0 1 setrgbcolor 0 0 5 5 rectfill
            """, 100, 100);
        Assert.Equal(Black, r.Bitmap.GetPixel(25, 50));
        Assert.Equal(Red, r.Bitmap.GetPixel(75, 50));
        Assert.Equal(new SKColor(0, 0, 255), r.Bitmap.GetPixel(2, 97));
    }

    // ---- ImageType 3 ----

    private static string Masked(int interleave, string dataDict, string maskDict) =>
        $"<< /ImageType 3 /InterleaveType {interleave} /DataDict << /ImageType 1 {dataDict} >> /MaskDict << /ImageType 1 {maskDict} >> >> image";

    private const string BlackData2x1 = $"/Width 2 /Height 1 /BitsPerComponent 8 /Decode [0 1] {Matrix2x1} /DataSource <0000>";

    [Theory]
    [InlineData("/Decode [0 1]", new[] { true, false })]   // サンプル 0 が塗る（imagemask と同じ）
    [InlineData("/Decode [1 0]", new[] { false, true })]
    [InlineData("", new[] { false, true })]               // /Decode が無いと [1 0]（Ghostscript と同じ）
    public void SeparateMaskSourcePolarity(string decode, bool[] painted)
    {
        // マスクのサンプルは 0 1（16 進 40）
        using var r = Draw(Masked(3, BlackData2x1, $"/Width 2 /Height 1 /BitsPerComponent 1 {decode} {Matrix2x1} /DataSource <40>"));
        Assert.Equal(painted[0] ? Black : Red, r.Bitmap.GetPixel(25, 50));
        Assert.Equal(painted[1] ? Black : Red, r.Bitmap.GetPixel(75, 50));
    }

    [Fact]
    public void InterleavedBySample()
    {
        // 画素ごとに「マスク 灰色」の順: 1 つ目はマスク 00（塗る）、2 つ目は FF（塗らない）
        using var r = Draw(Masked(1,
            $"/Width 2 /Height 1 /BitsPerComponent 8 /Decode [0 1] {Matrix2x1} /DataSource <0000FF00>",
            $"/Width 2 /Height 1 /BitsPerComponent 8 /Decode [0 1] {Matrix2x1}"));
        Assert.Equal([Black, Red, Black, Red], Quadrants(r));
    }

    [Fact]
    public void InterleavedByRowWithTallerMask()
    {
        // マスクが 2 行・画像が 1 行: マスク 2 行（下の行 01、上の行 10）のあとに画像 1 行
        using var r = Draw(Masked(2,
            $"/Width 2 /Height 1 /BitsPerComponent 8 /Decode [0 1] {Matrix2x1} /DataSource <40800000>",
            "/Width 2 /Height 2 /BitsPerComponent 1 /Decode [0 1] /ImageMatrix [2 0 0 2 0 0]"));
        Assert.Equal([Black, Red, Red, Black], Quadrants(r));
    }

    [Fact]
    public void InterleavedByRowWithShorterMask()
    {
        // マスクが 1 行・画像が 2 行: マスク 1 行のあとに画像 2 行（下の行は黒、上の行は白）
        using var r = Draw(Masked(2,
            "/Width 2 /Height 2 /BitsPerComponent 8 /Decode [0 1] /ImageMatrix [2 0 0 2 0 0] /DataSource <400000FFFF>",
            $"/Width 2 /Height 1 /BitsPerComponent 1 /Decode [0 1] {Matrix2x1}"));
        Assert.Equal([Black, Red, new SKColor(255, 255, 255), Red], Quadrants(r));
    }

    [Theory]
    [InlineData("[2 0 0 2 0 0]")]
    [InlineData("[2 0 0 -2 0 2]")]
    [InlineData("[-2 0 0 2 2 0]")]
    [InlineData("[4 0 0 4 5 5]")]
    public void MaskWithFinerResolutionIgnoresTheMaskMatrix(string maskMatrix)
    {
        // 画像 1 × 1（黒）に 2 × 2 のマスク（1 行目 01、2 行目 10）。マスクの /ImageMatrix は使わず、画像の行列を
        // 大きさの比で縮めた位置に置く（Ghostscript と同じ）: 1 行目が下
        using var r = Draw(Masked(3,
            "/Width 1 /Height 1 /BitsPerComponent 8 /Decode [0 1] /ImageMatrix [1 0 0 1 0 0] /DataSource <00>",
            $"/Width 2 /Height 2 /BitsPerComponent 1 /Decode [0 1] /ImageMatrix {maskMatrix} /DataSource <4080>"));
        Assert.Equal([Black, Red, Red, Black], Quadrants(r));
    }

    [Fact]
    public void MaskFollowsAFlippedImage()
    {
        // 画像を上下反転して置くと、マスクも同じ向きになる（1 行目が上）
        using var r = Draw(Masked(3,
            "/Width 1 /Height 1 /BitsPerComponent 8 /Decode [0 1] /ImageMatrix [1 0 0 -1 0 1] /DataSource <00>",
            "/Width 2 /Height 2 /BitsPerComponent 1 /Decode [0 1] /ImageMatrix [2 0 0 2 0 0] /DataSource <4080>"));
        Assert.Equal([Red, Black, Black, Red], Quadrants(r));
    }

    [Fact]
    public void MaskWithCoarserResolution()
    {
        // 画像 2 × 2（左の列は黒・右の列は白）に 1 × 1 のマスク（塗る）
        using var r = Draw(Masked(3,
            "/Width 2 /Height 2 /BitsPerComponent 8 /Decode [0 1] /ImageMatrix [2 0 0 2 0 0] /DataSource <00FF00FF>",
            "/Width 1 /Height 1 /BitsPerComponent 1 /Decode [0 1] /ImageMatrix [1 0 0 1 0 0] /DataSource <00>"));
        var white = new SKColor(255, 255, 255);
        Assert.Equal([Black, white, Black, white], Quadrants(r));
    }

    [Fact]
    public void InterleavedDataFromCurrentfileLeavesTheRestOfTheProgram()
    {
        // データの量が正しく数えられていれば、続くプログラムがそのまま実行される
        using var r = SkiaRenderer.Render("""
            1 0 0 setrgbcolor 0 0 100 100 rectfill 100 100 scale
            << /ImageType 3 /InterleaveType 1
               /DataDict << /ImageType 1 /Width 2 /Height 1 /BitsPerComponent 8 /Decode [0 1] /ImageMatrix [2 0 0 1 0 0]
                            /DataSource currentfile /ASCIIHexDecode filter >>
               /MaskDict << /ImageType 1 /Width 2 /Height 1 /BitsPerComponent 8 /Decode [0 1] /ImageMatrix [2 0 0 1 0 0] >> >> image
            0000FF00>
            0.01 0.01 scale 0 0 1 setrgbcolor 0 0 5 5 rectfill
            """, 100, 100);
        Assert.Equal(Black, r.Bitmap.GetPixel(25, 50));
        Assert.Equal(Red, r.Bitmap.GetPixel(75, 50));
        Assert.Equal(new SKColor(0, 0, 255), r.Bitmap.GetPixel(2, 97));
    }

    [Fact]
    public void MaskedImagesInVectorOutput()
    {
        // SVG / PDF の記録でも透明な画素は塗らない（記録をラスタライズして確かめる）
        using var renderer = SkiaRenderer.CreateVector(100, 100);
        using (var interp = new Engine.PsInterpreter(renderer))
        {
            interp.Execute("1 0 0 setrgbcolor 0 0 100 100 rectfill 100 100 scale " +
                Masked(3, BlackData2x1, $"/Width 2 /Height 1 /BitsPerComponent 1 /Decode [0 1] {Matrix2x1} /DataSource <40>"));
        }

        using var bitmap = SKBitmap.Decode(renderer.EncodePng());
        Assert.Equal(Black, bitmap.GetPixel(25, 50));
        Assert.Equal(Red, bitmap.GetPixel(75, 50));
        Assert.Contains("<image", System.Text.Encoding.UTF8.GetString(renderer.EncodeSvg()));
    }

    // ---- エラー ----

    [Theory]
    [InlineData("<< /ImageType 5 /Width 1 /Height 1 /BitsPerComponent 8 /Decode [0 1] /ImageMatrix [1 0 0 1 0 0] /DataSource <00> >> image", "rangecheck", "image")]
    [InlineData("<< /ImageType 3 /InterleaveType 1 >> imagemask", "rangecheck", "imagemask")]
    [InlineData("<< /ImageType 4 /Width 1 /Height 1 /BitsPerComponent 8 /Decode [0 1] /ImageMatrix [1 0 0 1 0 0] /DataSource <00> /MaskColor [1 2 3] >> image", "rangecheck", "image")]
    [InlineData("<< /ImageType 4 /Width 1 /Height 1 /BitsPerComponent 8 /Decode [0 1] /ImageMatrix [1 0 0 1 0 0] /DataSource <00> /MaskColor [0.5] >> image", "typecheck", "image")]
    [InlineData("<< /ImageType 4 /Width 1 /Height 1 /BitsPerComponent 8 /Decode [0 1] /ImageMatrix [1 0 0 1 0 0] /DataSource <00> >> image", "undefined", "image")]
    [InlineData("<< /ImageType 3 /InterleaveType 4 >> image", "rangecheck", "image")]
    [InlineData("<< /ImageType 3 /InterleaveType 3 /DataDict << >> >> image", "undefined", "image")]
    public void Errors(string source, string error, string op) => Ps.Error(source, error, op);

    [Theory]
    [InlineData(3, "/Width 2 /Height 1 /BitsPerComponent 8 /ImageMatrix [2 0 0 1 0 0] /DataSource <00>")]        // マスクは 1 ビット
    [InlineData(1, "/Width 1 /Height 1 /BitsPerComponent 8 /ImageMatrix [1 0 0 1 0 0]")]                        // 1: 大きさが違う
    [InlineData(2, "/Width 1 /Height 1 /BitsPerComponent 1 /ImageMatrix [1 0 0 1 0 0]")]                        // 2: 幅が違う
    [InlineData(2, "/Width 2 /Height 3 /BitsPerComponent 1 /ImageMatrix [2 0 0 3 0 0]")]                        // 2: 高さが倍数でない
    public void MaskShapeErrors(int interleave, string maskDict)
    {
        var data = interleave == 3 ? BlackData2x1 : $"/Width 2 /Height 2 /BitsPerComponent 8 /Decode [0 1] /ImageMatrix [2 0 0 2 0 0] /DataSource <00>";
        var interp = new Engine.PsInterpreter();
        var ex = Assert.Throws<Engine.PsException>(() => interp.Execute("1 dict begin " + Masked(interleave, data, maskDict)));
        Assert.Equal("rangecheck", ex.ErrorName);
        Assert.Equal("image", ex.OperatorName);
        Assert.IsType<Types.PsDict>(interp.Operands.Peek());   // エラーのときオペランドは取り除かない
    }
}
