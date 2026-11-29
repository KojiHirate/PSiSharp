using PsCore.Graphics;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>
/// 縦書き（CMap が -V のフォント、WMode 1）。
/// 文字の原点は字面の上端中央、送りは 1 文字 (0, −1 em)（PLRM の既定の縦書きメトリクス DW2 = [880 −1000]）。
/// </summary>
public class VerticalTextTests
{
    private static bool JapaneseFontAvailable => FontResolver.SupportsJapanese(FontResolver.Resolve("Ryumin-Light-RKSJ-V"));

    private const string Utf8V = "/Ryumin-Light-UniJIS-UTF8-V findfont";
    private const string Utf8H = "/Ryumin-Light-UniJIS-UTF8-H findfont";

    // ---- 書字方向の判定 ----

    [Theory]
    [InlineData("Ryumin-Light-RKSJ-V", 1)]
    [InlineData("Ryumin-Light-90ms-RKSJ-V", 1)]
    [InlineData("GothicBBB-Medium-EUC-V", 1)]
    [InlineData("HeiseiMin-W3-UniJIS-UTF8-V", 1)]
    [InlineData("Ryumin-Light-V", 1)]
    [InlineData("Ryumin-Light-RKSJ-H", 0)]
    [InlineData("Ryumin-Light-H", 0)]
    [InlineData("Helvetica", 0)]
    [InlineData("MyFont-V", 0)]         // 日本語フォント名でなければ CMap ではない
    public void WritingModeComesFromCMap(string name, int expected)
    {
        Assert.Equal(expected, FontResolver.ResolveWritingMode(name));
        Assert.Equal(expected, Ps.Run($"/{name} findfont").Operands.Pop<PsFont>().WritingMode);
    }

    [Fact]
    public void WritingModeSurvivesScalefontAndMakefont()
    {
        var font = Ps.Run(Utf8V + " 10 scalefont [1 0 0 2 0 0] makefont").Operands.Pop<PsFont>();
        Assert.True(font.IsVertical);
    }

    // ---- 字送り（フォント不要: 縦書きの送りは文字数 × 1 em で決まる） ----

    [Theory]
    [InlineData(Utf8V + " 10 scalefont setfont (あいう) stringwidth", "0.0 -30.0")]
    [InlineData("/Ryumin-Light-RKSJ-V findfont 10 scalefont setfont <82A082A2> stringwidth", "0.0 -20.0")]   // バイト数ではなく文字数
    [InlineData("/Ryumin-Light-RKSJ-V findfont 10 scalefont setfont (\\202\\240\\202\\242) stringwidth", "0.0 -20.0")]
    [InlineData(Utf8V + " 10 scalefont setfont (AB) stringwidth", "0.0 -20.0")]
    [InlineData(Utf8V + " [10 0 0 20 0 0] makefont setfont (あい) stringwidth", "0.0 -40.0")]
    [InlineData(Utf8V + " 12 scalefont setfont 100 200 moveto (あいう) show currentpoint", "100.0 164.0")]
    [InlineData(Utf8V + " 10 scalefont setfont 100 200 moveto (あ) show (い) show currentpoint", "100.0 180.0")]
    [InlineData("90 rotate " + Utf8V + " 10 scalefont setfont 100 200 moveto (あい) show currentpoint", "100.0 180.0")]
    public void VerticalAdvanceIsOneEmDownPerCharacter(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Fact]
    public void HorizontalFontStillAdvancesRight()
    {
        var v = Ps.Run(Utf8H + " 10 scalefont setfont (あい) stringwidth").Operands;
        Assert.Equal(0.0, v.PopNumber(), precision: 4);
        Assert.True(v.PopNumber() > 0);
    }

    // ---- 字形の選択と配置 ----

    [Theory]
    [InlineData("あ", true, VerticalGlyphKind.Upright, "あ")]
    [InlineData("A", true, VerticalGlyphKind.Upright, "A")]
    [InlineData("ー", true, VerticalGlyphKind.Rotated, "ー")]
    [InlineData("〜", false, VerticalGlyphKind.Rotated, "〜")]
    [InlineData("「", true, VerticalGlyphKind.PresentationForm, "﹁")]
    [InlineData("「", false, VerticalGlyphKind.Rotated, "「")]
    [InlineData("…", true, VerticalGlyphKind.PresentationForm, "︙")]
    [InlineData("、", true, VerticalGlyphKind.PresentationForm, "︑")]
    [InlineData("、", false, VerticalGlyphKind.Shifted, "、")]
    [InlineData("。", false, VerticalGlyphKind.Shifted, "。")]
    [InlineData("ゃ", true, VerticalGlyphKind.Shifted, "ゃ")]
    [InlineData("ッ", false, VerticalGlyphKind.Shifted, "ッ")]
    public void CharactersAreClassifiedForVerticalWriting(string element, bool fontHasForms, VerticalGlyphKind kind, string text)
    {
        var glyph = VerticalLayout.Classify(element, _ => fontHasForms);
        Assert.Equal(kind, glyph.Kind);
        Assert.Equal(text, glyph.Text);
        if (kind == VerticalGlyphKind.Shifted)
        {
            Assert.True(glyph.Dx > 0 && glyph.Dy > 0, "shifted glyphs move toward the upper right");
        }
    }

    [Fact]
    public void TextElementsKeepCombiningCharactersTogether()
    {
        Assert.Single(VerticalLayout.TextElements("が"));
        Assert.Single(VerticalLayout.TextElements("が"));    // か + 結合用濁点
        Assert.Single(VerticalLayout.TextElements("𠮷"));          // サロゲートペア
        Assert.Equal(3, VerticalLayout.TextElements("あAー").Count());
    }

    [Fact]
    public void GlyphTransformsPlaceOriginAtTopCenter()
    {
        // 正立: 横書きの原点 (0,0) は縦書きの原点から (−w/2, −0.88)
        var upright = VerticalLayout.GlyphTransform(new VerticalGlyph("あ", VerticalGlyphKind.Upright), 1f);
        Assert.Equal(new SKPoint(-0.5f, -0.88f), upright.MapPoint(0, 0));

        // 回転: ベースラインは下向き、字の上（y = 0.88）は右向き。字面の枠（−0.12..0.88）が左右中央に来る
        var rotated = VerticalLayout.GlyphTransform(new VerticalGlyph("ー", VerticalGlyphKind.Rotated), 1f);
        AssertPoint(new SKPoint(-0.38f, 0f), rotated.MapPoint(0, 0));
        AssertPoint(new SKPoint(-0.38f, -1f), rotated.MapPoint(1, 0));
        AssertPoint(new SKPoint(0.5f, 0f), rotated.MapPoint(0, 0.88f));
        AssertPoint(new SKPoint(-0.5f, 0f), rotated.MapPoint(0, -0.12f));
    }

    private static void AssertPoint(SKPoint expected, SKPoint actual)
    {
        Assert.Equal(expected.X, actual.X, precision: 4);
        Assert.Equal(expected.Y, actual.Y, precision: 4);
    }

    // ---- HarfBuzz による整形（日本語フォントが必要） ----

    private static VerticalShaper? MinchoShaper => VerticalShaper.TryGet(FontResolver.Resolve("Ryumin-Light-UniJIS-UTF8-V"));

    /// <summary>
    /// GC が大きなオブジェクトのヒープまで詰め直しても、整形の結果が変わらないこと
    /// （以前は HarfBuzz に渡したフォントのデータが動いて、縦書きの字送りが 0 になることがあった）。
    /// </summary>
    [Fact]
    public void ShapingSurvivesCompactingGc()
    {
        if (MinchoShaper is not { } shaper)
        {
            return;
        }

        var before = shaper.Shape("あいう「ー」");
        for (var k = 0; k < 10; k++)
        {
            var garbage = new byte[k % 2 == 0 ? 20_000_000 : 3_000_000];
            garbage[0] = 1;
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        }

        var after = shaper.Shape("あいう「ー」");
        Assert.NotEqual(0, before.Advance);
        Assert.Equal(before.Advance, after.Advance);
        Assert.Equal(before.Glyphs, after.Glyphs);
    }

    private static ushort HorizontalGlyph(SKTypeface typeface, string ch)
    {
        using var font = new SKFont(typeface);
        return font.GetGlyphs(ch)[0];
    }

    [Fact]
    public void FontsWithoutVerticalMetricsFallBackToRules()
    {
        // 欧文フォント（vmtx が無い）は整形器を作らない
        Assert.Null(VerticalShaper.TryGet(FontResolver.Resolve("Helvetica")));

        // その場合の字送りは PLRM 既定の 1 文字 1 em
        var font = new PsFont("Test-V", FontResolver.Resolve("Helvetica"), SKMatrix.CreateScale(10, 10)) { WritingMode = 1 };
        Assert.Equal(new SKPoint(0, -30), TextRenderer.MeasureAdvance(font, "ABC"));
    }

    [Fact]
    public void ShapingSubstitutesFontsOwnVerticalGlyphs()
    {
        if (!JapaneseFontAvailable || MinchoShaper is not { } shaper)
        {
            return;
        }

        var typeface = FontResolver.Resolve("Ryumin-Light-UniJIS-UTF8-V");
        // 記号はフォントの縦書き用字形（GSUB vert）に置き換わり、かな・漢字はそのまま
        foreach (var ch in new[] { "ー", "「", "」", "、", "。", "ゃ", "…" })
        {
            Assert.NotEqual(HorizontalGlyph(typeface, ch), Assert.Single(shaper.Shape(ch).Glyphs));
        }

        foreach (var ch in new[] { "あ", "漢", "A" })
        {
            Assert.Equal(HorizontalGlyph(typeface, ch), Assert.Single(shaper.Shape(ch).Glyphs));
        }
    }

    [Fact]
    public void ShapedGlyphsUseVerticalOriginAndAdvance()
    {
        if (!JapaneseFontAvailable || MinchoShaper is not { } shaper)
        {
            return;
        }

        var typeface = FontResolver.Resolve("Ryumin-Light-UniJIS-UTF8-V");
        using var skFont = new SKFont(typeface, 100) { LinearMetrics = true, Hinting = SKFontHinting.None };

        var shaped = shaper.Shape("あいA");
        Assert.Equal(3, shaped.Glyphs.Length);
        Assert.Equal(-3, shaped.Advance, precision: 3);

        // 縦書きの原点から横書きのベースラインまでの距離はフォントの縦書きメトリクス次第
        // （Yu Mincho は 0.88 em、MS Mincho は 0.859 em）。全角の字面の上端付近にあること
        var originY = shaped.Origins[0].Y;
        Assert.InRange(originY, -0.95, -0.8);
        for (var k = 0; k < 3; k++)
        {
            // 各文字は 1 em ずつ下へ、左右は字幅の中央が列の中心に来る（欧文も正立のまま中央に置く）
            var width = skFont.MeasureText("あいA"[k].ToString()) / 100;
            Assert.Equal(-width / 2, shaped.Origins[k].X, precision: 2);
            Assert.Equal(originY - k, shaped.Origins[k].Y, precision: 3);
        }

        Assert.Equal("0.0 -60.0", Ps.Eval(Utf8V + " 10 scalefont setfont (縦書きAB、) stringwidth"));
    }

    [Fact]
    public void ShapingIsThreadSafe()
    {
        if (!JapaneseFontAvailable || MinchoShaper is not { } shaper)
        {
            return;
        }

        var expected = shaper.Shape("縦書き「テスト」、ー。");
        Parallel.For(0, 200, _ =>
        {
            var actual = shaper.Shape("縦書き「テスト」、ー。");
            Assert.Equal(expected.Glyphs, actual.Glyphs);
            Assert.Equal(expected.Advance, actual.Advance);
        });
    }

    // ---- 描画（日本語フォントが必要） ----

    private const double PageW = 120;
    private const double PageH = 200;

    private static SkiaRenderer Draw(string source) => SkiaRenderer.Render(source, PageW, PageH);

    /// <summary>インクの外接矩形（PostScript 座標）。</summary>
    private static (double MinX, double MaxX, double MinY, double MaxY) Ink(SkiaRenderer r)
    {
        int minPx = int.MaxValue, maxPx = -1, minPy = int.MaxValue, maxPy = -1;
        for (var py = 0; py < r.Bitmap.Height; py++)
        {
            for (var px = 0; px < r.Bitmap.Width; px++)
            {
                if (r.Bitmap.GetPixel(px, py).Red < 160)
                {
                    (minPx, maxPx, minPy, maxPy) = (Math.Min(minPx, px), Math.Max(maxPx, px), Math.Min(minPy, py), Math.Max(maxPy, py));
                }
            }
        }

        Assert.True(maxPx >= 0, "nothing was drawn");
        return (minPx, maxPx + 1, PageH - (maxPy + 1), PageH - minPy);
    }

    private static double Width((double MinX, double MaxX, double MinY, double MaxY) b) => b.MaxX - b.MinX;

    private static double Height((double MinX, double MaxX, double MinY, double MaxY) b) => b.MaxY - b.MinY;

    [Fact]
    public void ColumnRunsDownFromTopCenter()
    {
        if (!JapaneseFontAvailable)
        {
            return;
        }

        // (60, 180) から 30pt で 3 文字 → 字面は y = 90..180、x は 60 を中心に約 ±15
        using var r = Draw(Utf8V + " 30 scalefont setfont 60 180 moveto (あいう) show");
        var ink = Ink(r);
        Assert.InRange(ink.MaxY, 165, 181);
        Assert.InRange(ink.MinY, 88, 105);
        Assert.InRange((ink.MinX + ink.MaxX) / 2, 57, 63);
        Assert.True(Height(ink) > 2 * Width(ink), $"column should be tall: {ink}");
    }

    [Fact]
    public void UprightGlyphIsTheHorizontalGlyphMovedByPositionVector()
    {
        if (!JapaneseFontAvailable)
        {
            return;
        }

        // 縦書きの「あ」は、横書きの「あ」を位置ベクトル v だけ左下に置いたものと同じ。
        // v はフォントの縦書きメトリクスがあればそれ（HarfBuzz の整形結果）、無ければ PLRM 既定の (w/2, 0.88 em)
        var typeface = FontResolver.Resolve("Ryumin-Light-UniJIS-UTF8-V");
        var origin = VerticalShaper.TryGet(typeface) is { } shaper
            ? shaper.Shape("あ").Origins[0]
            : new SKPoint(-0.5f, -VerticalLayout.VerticalOriginY);
        var x = (60 + origin.X * 40).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var y = (150 + origin.Y * 40).ToString(System.Globalization.CultureInfo.InvariantCulture);

        using var vertical = Draw(Utf8V + " 40 scalefont setfont 60 150 moveto (あ) show");
        using var horizontal = Draw(Utf8H + $" 40 scalefont setfont {x} {y} moveto (あ) show");

        var maxDiff = 0;
        for (var py = 0; py < vertical.Bitmap.Height; py++)
        {
            for (var px = 0; px < vertical.Bitmap.Width; px++)
            {
                maxDiff = Math.Max(maxDiff, Math.Abs(vertical.Bitmap.GetPixel(px, py).Red - horizontal.Bitmap.GetPixel(px, py).Red));
            }
        }

        Assert.True(maxDiff <= 8, $"max channel difference {maxDiff}");
    }

    [Theory]
    [InlineData("ー")]
    [InlineData("「")]
    [InlineData("（")]
    public void RotatedOrVerticalFormsTurnShapeSideways(string ch)
    {
        if (!JapaneseFontAvailable)
        {
            return;
        }

        using var h = Draw(Utf8H + $" 40 scalefont setfont 10 100 moveto ({ch}) show");
        using var v = Draw(Utf8V + $" 40 scalefont setfont 60 150 moveto ({ch}) show");
        var hi = Ink(h);
        var vi = Ink(v);

        // 横書きで横長なら縦書きでは縦長、横書きで縦長なら縦書きでは横長
        Assert.True(Width(hi) > Height(hi) == Height(vi) > Width(vi), $"horizontal {hi}, vertical {vi}");
        Assert.InRange((vi.MinX + vi.MaxX) / 2, 48, 72);    // 列の中心付近
        Assert.InRange(vi.MaxY, 105, 151);                   // 文字の枠（150..110）の中
        Assert.InRange(vi.MinY, 109, 150);
    }

    [Fact]
    public void IdeographicCommaSitsInUpperRightOfCell()
    {
        if (!JapaneseFontAvailable)
        {
            return;
        }

        // 文字の枠は x = 40..80, y = 110..150。縦書きの「、」は右上、横書きの「、」は左下
        using var v = Draw(Utf8V + " 40 scalefont setfont 60 150 moveto (、) show");
        var vi = Ink(v);
        Assert.True((vi.MinX + vi.MaxX) / 2 > 60, $"comma should be right of center: {vi}");
        Assert.True((vi.MinY + vi.MaxY) / 2 > 130, $"comma should be above middle: {vi}");

        using var h = Draw(Utf8H + " 40 scalefont setfont 40 115 moveto (、) show");
        var hi = Ink(h);
        Assert.True((hi.MinX + hi.MaxX) / 2 < 60 && (hi.MinY + hi.MaxY) / 2 < 130, $"horizontal comma is lower left: {hi}");
    }
}
