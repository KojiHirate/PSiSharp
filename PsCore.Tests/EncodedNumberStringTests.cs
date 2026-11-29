using PsCore.Engine;
using PsCore.Graphics;
using PsCore.Lexer;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>符号化数値文字列（rectfill / rectstroke / rectclip の 3 番目の形式）。</summary>
public class EncodedNumberStringTests
{
    private static double[] Decode(string hex) => EncodedNumberString.Decode(new PsString(Convert.FromHexString(hex.Replace(" ", ""))));

    [Theory]
    [InlineData("95 20 0004 000A 0014 001E FFD8", new[] { 10.0, 20, 30, -40 })]                   // 16 ビット整数、上位バイトが先
    [InlineData("95 A0 0400 0A00 1400 1E00 D8FF", new[] { 10.0, 20, 30, -40 })]                   // 16 ビット整数、下位バイトが先
    [InlineData("95 00 0002 0000000A FFFFFFF6", new[] { 10.0, -10 })]                             // 32 ビット整数
    [InlineData("95 80 0200 0A000000 F6FFFFFF", new[] { 10.0, -10 })]                             // 32 ビット整数、下位バイトが先
    [InlineData("95 21 0002 0015 FFFD", new[] { 10.5, -1.5 })]                                    // 16 ビット固定小数点（小数部 1 ビット）
    [InlineData("95 10 0001 00028000", new[] { 2.5 })]                                            // 32 ビット固定小数点（小数部 16 ビット）
    [InlineData("95 30 0002 41200000 C0490FDB", new[] { 10.0, -3.1415927 })]                      // IEEE 実数、上位バイトが先
    [InlineData("95 B0 0100 00002041", new[] { 10.0 })]                                           // IEEE 実数、下位バイトが先
    [InlineData("95 31 0001 00002041", new[] { 10.0 })]                                           // 処理系の実数
    [InlineData("95 20 0000", new double[0])]
    public void DecodesRepresentations(string hex, double[] expected)
    {
        var values = Decode(hex);
        Assert.Equal(expected.Length, values.Length);
        for (var k = 0; k < expected.Length; k++)
        {
            Assert.Equal(expected[k], values[k], precision: 5);
        }
    }

    [Theory]
    [InlineData("94 20 0001 0001", "typecheck")]   // 149 で始まらない
    [InlineData("95 32 0001 0001", "typecheck")]   // 表現が 50 以上
    [InlineData("95 20 0003 0001", "rangecheck")]  // 個数より短い
    [InlineData("95 20", "typecheck")]
    public void InvalidStrings(string hex, string error)
    {
        Assert.Equal(error, Assert.Throws<PsException>(() => Decode(hex)).ErrorName);
    }

    [Fact]
    public void RectOperatorsAcceptEncodedStrings()
    {
        // rectfill: 2 つの矩形 (10 10 20 20) (60 60 20 20)
        using var fill = SkiaRenderer.Render("<95 20 0008 000A 000A 0014 0014 003C 003C 0014 0014> rectfill", 100, 100);
        Assert.Equal(SKColors.Black, fill.Bitmap.GetPixel(20, 80));
        Assert.Equal(SKColors.Black, fill.Bitmap.GetPixel(70, 30));
        Assert.Equal(SKColors.White, fill.Bitmap.GetPixel(50, 50));

        // rectclip
        using var clip = SkiaRenderer.Render("<95 20 0004 000A 000A 0014 0014> rectclip 0 0 100 100 rectfill", 100, 100);
        Assert.Equal(SKColors.Black, clip.Bitmap.GetPixel(20, 80));
        Assert.Equal(SKColors.White, clip.Bitmap.GetPixel(50, 50));

        // rectstroke（行列付きも）
        using var stroke = SkiaRenderer.Render("4 setlinewidth <95 20 0004 000A 000A 0050 0050> rectstroke", 100, 100);
        Assert.Equal(SKColors.Black, stroke.Bitmap.GetPixel(10, 50));
        Assert.Equal(SKColors.White, stroke.Bitmap.GetPixel(50, 50));
        using var withMatrix = SkiaRenderer.Render("1 setlinewidth <95 20 0004 000A 000A 0050 0050> [4 0 0 4 0 0] rectstroke", 100, 100);
        Assert.Equal(SKColors.Black, withMatrix.Bitmap.GetPixel(11, 50));   // 線幅は行列で 4 倍
    }

    [Theory]
    [InlineData("<95 20 0003 0001 0002 0003> rectfill", "rangecheck", "rectfill")]   // 4 の倍数でない
    [InlineData("(abcd) rectfill", "typecheck", "rectfill")]
    [InlineData("<95 20 0005 0001> rectclip", "rangecheck", "rectclip")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }
}
