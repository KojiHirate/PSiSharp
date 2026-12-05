using PsCore.Engine;
using PsCore.Graphics;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>
/// PostScript を実行して SKBitmap に描画し、ピクセル色を検証する。
/// 座標はすべて PostScript のユーザー空間（左下原点・Y 軸上向き、pt）で指定し、<see cref="Pixel"/> でビットマップ座標に変換する。
/// サンプル点はアンチエイリアスの影響を受けないよう図形の縁から十分離して選ぶ。
/// </summary>
public class RenderTests
{
    private const int Size = 200;

    private static readonly SKColor White = SKColors.White;
    private static readonly SKColor Black = new(0, 0, 0);
    private static readonly SKColor Red = new(255, 0, 0);
    private static readonly SKColor Green = new(0, 255, 0);
    private static readonly SKColor Blue = new(0, 0, 255);
    private static readonly SKColor Yellow = new(255, 255, 0);
    private static readonly SKColor Magenta = new(255, 0, 255);

    private static SkiaRenderer Render(string source, double pixelsPerPoint = 1.0) =>
        SkiaRenderer.Render(source, Size, Size, pixelsPerPoint);

    /// <summary>PostScript 座標 (x, y) にあたるピクセルの色。</summary>
    private static SKColor Pixel(SkiaRenderer r, double x, double y)
    {
        var px = (int)Math.Floor(x * r.PixelsPerPoint);
        var py = (int)Math.Floor((r.PageHeight - y) * r.PixelsPerPoint);
        return r.Bitmap.GetPixel(px, py);
    }

    private static void AssertColor(SKColor expected, SkiaRenderer r, double x, double y)
    {
        var actual = Pixel(r, x, y);
        const int tolerance = 2;
        Assert.True(
            Math.Abs(expected.Red - actual.Red) <= tolerance
            && Math.Abs(expected.Green - actual.Green) <= tolerance
            && Math.Abs(expected.Blue - actual.Blue) <= tolerance,
            $"pixel at PS ({x}, {y}): expected {expected}, actual {actual}");
    }

    [Fact]
    public void TransformsWithGsaveGrestoreDrawColoredRectangles()
    {
        using var r = Render("""
            % 赤: translate のみ → (20..60, 20..60)
            gsave
                1 0 0 setrgbcolor
                20 20 translate
                0 0 40 40 rectfill
            grestore

            % 緑: (150, 50) を中心に 45° 回転した一辺 30 の正方形（ひし形）
            gsave
                0 1 0 setrgbcolor
                150 50 translate
                45 rotate
                -15 -15 30 30 rectfill
            grestore

            % 青: 非等方スケール → (100..140, 120..180)
            gsave
                0 0 1 setrgbcolor
                100 120 translate
                2 3 scale
                0 0 20 20 rectfill
            grestore

            % 入れ子の gsave: 内側の色は外側に漏れず、translate は累積する
            gsave
                50 100 translate
                gsave
                    0 1 0 0 setcmykcolor
                    0 0 10 10 rectfill
                grestore
                20 0 translate
                0 0 10 10 rectfill
            grestore

            % grestore 後は CTM が初期状態に戻っている → (10..30, 170..190)
            gsave
                1 1 0 setrgbcolor
                10 170 20 20 rectfill
            grestore
            """);

        // 赤い正方形
        AssertColor(Red, r, 40, 40);
        AssertColor(Red, r, 22, 58);
        AssertColor(White, r, 70, 40);
        AssertColor(White, r, 10, 10);

        // 回転したひし形: 軸方向には中心から約 21.2 まで伸び、元の正方形の角 (±13, ±13) は外れる
        AssertColor(Green, r, 150, 50);
        AssertColor(Green, r, 150, 68);
        AssertColor(Green, r, 168, 50);
        AssertColor(White, r, 163, 63);
        AssertColor(White, r, 137, 37);

        // 2×3 にスケールした矩形
        AssertColor(Blue, r, 105, 125);
        AssertColor(Blue, r, 135, 175);
        AssertColor(White, r, 135, 185);
        AssertColor(White, r, 145, 130);

        // 入れ子の gsave
        AssertColor(Magenta, r, 55, 105);
        AssertColor(Black, r, 75, 105);
        AssertColor(White, r, 65, 105);

        // CTM が復元されていること
        AssertColor(Yellow, r, 20, 180);
        AssertColor(Yellow, r, 28, 172);
        AssertColor(White, r, 35, 180);
    }

    [Fact]
    public void ArcsAndCurvesAreFilledAndStroked()
    {
        using var r = Render("""
            % 赤い円（塗り）: 中心 (60, 60) 半径 30
            1 0 0 setrgbcolor
            newpath 60 60 30 0 360 arc closepath fill

            % 青い円周（線）: 中心 (150, 60) 半径 30、線幅 4
            0 0 1 setrgbcolor
            4 setlinewidth
            newpath 150 60 30 0 360 arc stroke

            % 緑のベジェ曲線で囲まれた山型: 頂点は (60, 172.5)
            0 1 0 setrgbcolor
            newpath 20 120 moveto 20 190 100 190 100 120 curveto closepath fill

            % arcn（時計回り）で 0° → 180° は下半分を通る
            0 0 0 setrgbcolor
            newpath 150 150 30 0 180 arcn closepath fill
            """);

        // 塗りつぶした円: 中心付近は赤、外接矩形の角は白（矩形ではなく円である）
        AssertColor(Red, r, 60, 60);
        AssertColor(Red, r, 75, 75);
        AssertColor(Red, r, 60, 35);
        AssertColor(White, r, 85, 85);
        AssertColor(White, r, 35, 35);

        // stroke した円周: 円周上は青、内側は塗られない
        AssertColor(Blue, r, 180, 60);
        AssertColor(Blue, r, 120, 60);
        AssertColor(Blue, r, 150, 90);
        AssertColor(Blue, r, 150, 30);
        AssertColor(White, r, 150, 60);
        AssertColor(White, r, 170, 60);
        AssertColor(White, r, 186, 60);

        // ベジェ曲線: 内側は緑、頂点より上と制御点付近（曲線の外）は白
        AssertColor(Green, r, 60, 150);
        AssertColor(Green, r, 60, 168);
        AssertColor(White, r, 60, 178);
        AssertColor(White, r, 25, 170);

        // arcn の半円: 下半分だけが塗られる
        AssertColor(Black, r, 150, 135);
        AssertColor(Black, r, 135, 140);
        AssertColor(White, r, 150, 165);
    }

    [Fact]
    public void FillAndStrokeResetTheCurrentPath()
    {
        using var r = Render("""
            1 0 0 setrgbcolor
            newpath 50 50 moveto 150 50 lineto 150 150 lineto closepath fill
            % パスがリセットされていれば、この stroke は何も描かない
            0 0 1 setrgbcolor 20 setlinewidth stroke
            """);

        AssertColor(Red, r, 140, 60);
        AssertColor(White, r, 158, 100);
        AssertColor(White, r, 100, 42);

        var interp = new PsInterpreter(r);
        Ps_ErrorOn(interp, "10 10 moveto 20 20 lineto stroke currentpoint", "nocurrentpoint");
        Ps_ErrorOn(interp, "10 10 moveto 20 20 lineto 20 10 lineto fill currentpoint", "nocurrentpoint");
    }

    [Fact]
    public void PathIsFixedInDeviceSpaceWhenConstructed()
    {
        // パス構築後に CTM を変更しても、既に追加された点は動かない
        using var r = Render("""
            newpath 10 10 moveto 60 10 lineto 60 60 lineto 10 60 lineto closepath
            100 100 translate
            fill
            """);

        AssertColor(Black, r, 35, 35);
        AssertColor(White, r, 135, 135);
    }

    [Fact]
    public void LineWidthIsInUserSpace()
    {
        // 2 倍スケールで線幅 5 → デバイス上は 10pt（y = 95..105）
        using var r = Render("""
            2 2 scale 5 setlinewidth
            newpath 10 50 moveto 90 50 lineto stroke
            """);

        AssertColor(Black, r, 100, 100);
        AssertColor(Black, r, 100, 104);
        AssertColor(Black, r, 100, 96);
        AssertColor(White, r, 100, 107);
        AssertColor(White, r, 100, 93);
    }

    [Fact]
    public void LineCapsAffectLineEnds()
    {
        using var r = Render("""
            10 setlinewidth
            0 setlinecap newpath 50 50 moveto 100 50 lineto stroke
            2 setlinecap newpath 50 150 moveto 100 150 lineto stroke
            """);

        AssertColor(Black, r, 98, 50);
        AssertColor(White, r, 103, 50);   // butt: 端点で切れる
        AssertColor(Black, r, 103, 150);  // square: 線幅の半分だけ延長される
        AssertColor(White, r, 107, 150);
    }

    [Fact]
    public void EvenOddFillLeavesHole()
    {
        const string squares = "newpath 20 20 moveto 80 20 lineto 80 80 lineto 20 80 lineto closepath " +
                               "40 40 moveto 60 40 lineto 60 60 lineto 40 60 lineto closepath ";
        using var r = Render(squares + "fill 100 0 translate " + squares + "eofill");

        AssertColor(Black, r, 30, 30);
        AssertColor(Black, r, 50, 50);   // fill（非ゼロ巻き数）: 同じ向きなので穴は開かない
        AssertColor(Black, r, 130, 30);
        AssertColor(White, r, 150, 50);  // eofill: 内側の正方形は穴になる
    }

    [Fact]
    public void ClipRestrictsDrawingUntilGrestore()
    {
        using var r = Render("""
            gsave
                newpath 50 50 moveto 150 50 lineto 150 150 lineto 50 150 lineto closepath clip
                newpath
                1 0 0 setrgbcolor 0 0 200 200 rectfill
            grestore
            0 0 1 setrgbcolor 0 0 20 20 rectfill
            """);

        AssertColor(Red, r, 100, 100);
        AssertColor(Red, r, 55, 145);
        AssertColor(White, r, 160, 100);
        AssertColor(White, r, 100, 40);
        AssertColor(Blue, r, 10, 10);    // grestore でクリップが解除されている
    }

    [Fact]
    public void RectStrokeDrawsOutlineOnly()
    {
        using var r = Render("0 0 1 setrgbcolor 6 setlinewidth 50 50 100 100 rectstroke");

        AssertColor(Blue, r, 50, 100);
        AssertColor(Blue, r, 100, 150);
        AssertColor(White, r, 100, 100);
        AssertColor(White, r, 40, 100);
    }

    [Fact]
    public void RelativePathOperatorsAndSetGray()
    {
        using var r = Render("""
            0.5 setgray
            newpath 20 20 moveto 60 0 rlineto 0 60 rlineto -60 0 rlineto closepath fill
            % rmoveto + rcurveto: (100,100) から (160,100) への山型、頂点は (130, 145)
            0 setgray
            newpath 90 100 moveto 10 0 rmoveto 0 60 60 60 60 0 rcurveto closepath fill
            """);

        AssertColor(new SKColor(128, 128, 128), r, 50, 50);
        AssertColor(Black, r, 130, 115);
        AssertColor(Black, r, 130, 140);
        AssertColor(White, r, 130, 155);
        AssertColor(White, r, 95, 110);
    }

    [Fact]
    public void PixelsPerPointScalesTheDevice()
    {
        using var r = Render("1 0 0 setrgbcolor 10 10 20 20 rectfill", pixelsPerPoint: 2);

        Assert.Equal(400, r.Bitmap.Width);
        Assert.Equal(400, r.Bitmap.Height);
        Assert.Equal(Red, r.Bitmap.GetPixel(40, 360));     // PS (20, 20) → px (40, 360)
        Assert.Equal(White, r.Bitmap.GetPixel(70, 360));   // PS (35, 20)
    }

    [Fact]
    public void RenderedPageCanBeSavedAsPng()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"psisharp-{Guid.NewGuid():N}.png");
        try
        {
            SkiaRenderer.RenderToPng("0 0 1 setrgbcolor 50 50 100 100 rectfill", path, Size, Size);

            using var decoded = SKBitmap.Decode(path);
            Assert.NotNull(decoded);
            Assert.Equal(Size, decoded.Width);
            Assert.Equal(Size, decoded.Height);
            Assert.Equal(Blue, decoded.GetPixel(100, 100));
            Assert.Equal(White, decoded.GetPixel(10, 10));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void Ps_ErrorOn(PsInterpreter interp, string source, string error)
    {
        var ex = Assert.Throws<PsException>(() => interp.Execute(source));
        Assert.Equal(error, ex.ErrorName);
        interp.Operands.Clear();
    }

    // ---- 破線・マイター制限 ----

    /// <summary>y = 50 に x = 10..190 の太さ 10 の水平線を、指定した破線設定で描く。</summary>
    private static SkiaRenderer DashedLine(string dashSetup) =>
        Render($"10 setlinewidth {dashSetup} newpath 10 50 moveto 190 50 lineto stroke");

    [Fact]
    public void DashPatternIsApplied()
    {
        // [20 10]: 10..30 描画、30..40 空白、40..60 描画
        using var r = DashedLine("[20 10] 0 setdash");
        AssertColor(Black, r, 20, 50);
        AssertColor(White, r, 35, 50);
        AssertColor(Black, r, 50, 50);
    }

    [Fact]
    public void DashOffsetShiftsPattern()
    {
        // オフセット 10: パターンの途中から始まる → 10..20 描画、20..30 空白、30..50 描画
        using var r = DashedLine("[20 10] 10 setdash");
        AssertColor(Black, r, 15, 50);
        AssertColor(White, r, 25, 50);
        AssertColor(Black, r, 35, 50);
    }

    [Fact]
    public void OddDashPatternRepeats()
    {
        // [10] は 10 描いて 10 空ける
        using var r = DashedLine("[10] 0 setdash");
        AssertColor(Black, r, 15, 50);
        AssertColor(White, r, 25, 50);
        AssertColor(Black, r, 35, 50);
    }

    [Fact]
    public void EmptyDashArrayIsSolidAndGrestoreRestoresDash()
    {
        using var solid = DashedLine("[20 10] 0 setdash [] 0 setdash");
        AssertColor(Black, solid, 35, 50);

        using var restored = DashedLine("[20 10] 0 setdash gsave [] 0 setdash grestore");
        AssertColor(White, restored, 35, 50);
    }

    [Fact]
    public void DashLengthsAreInUserSpace()
    {
        // 2 倍スケールで [10 5] → デバイス上は [20 10]
        using var r = Render("5 setlinewidth 2 2 scale [10 5] 0 setdash newpath 5 25 moveto 95 25 lineto stroke");
        AssertColor(Black, r, 20, 50);
        AssertColor(White, r, 35, 50);
        AssertColor(Black, r, 50, 50);
    }

    [Fact]
    public void MiterLimitTurnsSharpJoinsIntoBevels()
    {
        // 頂点 (100, 150) の鋭角（約 53°）: マイター比は約 2.24 なので、制限 10 なら尖り、制限 2 なら面取りになる
        const string chevron = "20 setlinewidth newpath 50 50 moveto 100 150 lineto 150 50 lineto stroke";
        using var mitered = Render("10 setmiterlimit " + chevron);
        using var beveled = Render("2 setmiterlimit " + chevron);

        AssertColor(Black, mitered, 100, 165);
        AssertColor(White, beveled, 100, 165);
        AssertColor(Black, beveled, 100, 150);
    }

    // ---- クリッピング ----

    /// <summary>外側 20..180 と内側 70..130 の同じ向きの正方形を持つパス。</summary>
    private const string NestedSquares =
        "newpath 20 20 moveto 180 20 lineto 180 180 lineto 20 180 lineto closepath " +
        "70 70 moveto 130 70 lineto 130 130 lineto 70 130 lineto closepath ";

    [Fact]
    public void EoclipUsesEvenOddRule()
    {
        using var eo = Render(NestedSquares + "eoclip newpath 1 0 0 setrgbcolor 0 0 200 200 rectfill");
        AssertColor(Red, eo, 40, 100);
        AssertColor(White, eo, 100, 100);   // 内側の正方形は穴
        AssertColor(White, eo, 10, 10);

        using var nz = Render(NestedSquares + "clip newpath 1 0 0 setrgbcolor 0 0 200 200 rectfill");
        AssertColor(Red, nz, 100, 100);     // 非ゼロ巻き数では穴にならない
    }

    [Fact]
    public void InitclipRemovesClipping()
    {
        using var r = Render("""
            newpath 50 50 moveto 150 50 lineto 150 150 lineto 50 150 lineto closepath clip
            initclip
            newpath 1 0 0 setrgbcolor 0 0 200 200 rectfill
            """);
        AssertColor(Red, r, 10, 10);
        AssertColor(Red, r, 100, 100);
    }

    [Fact]
    public void ClippathReplacesCurrentPathWithClip()
    {
        // クリップを解除してから clippath で得た三角形を塗る → 三角形だけが塗られる
        using var r = Render("""
            newpath 50 50 moveto 150 50 lineto 100 150 lineto closepath clip
            newpath clippath
            initclip
            1 0 0 setrgbcolor fill
            """);
        AssertColor(Red, r, 100, 80);
        AssertColor(White, r, 55, 140);
        AssertColor(White, r, 10, 10);
    }

    [Fact]
    public void ClippathWithoutClipIsWholePage()
    {
        using var r = Render("clippath 0 0 1 setrgbcolor fill");
        AssertColor(Blue, r, 2, 2);
        AssertColor(Blue, r, 198, 198);
    }

    [Fact]
    public void ClippathOfEoclipKeepsHoleWhenFilled()
    {
        using var r = Render(NestedSquares + "eoclip newpath clippath initclip 1 0 0 setrgbcolor fill");
        AssertColor(Red, r, 40, 100);
        AssertColor(White, r, 100, 100);
    }

    // ---- rectclip ----

    [Fact]
    public void RectclipLimitsDrawing()
    {
        using var r = Render("50 50 100 100 rectclip 1 0 0 setrgbcolor 0 0 200 200 rectfill");
        AssertColor(Red, r, 100, 100);
        AssertColor(Red, r, 55, 145);
        AssertColor(White, r, 40, 100);
        AssertColor(White, r, 160, 100);
    }

    [Fact]
    public void RectclipWithArrayIsUnionOfRectangles()
    {
        // 逆向き（負の幅・高さ）で指定した矩形も打ち消し合わない
        using var r = Render("[10 10 30 30  100 100 30 30  160 160 -30 -30] rectclip 1 0 0 setrgbcolor 0 0 200 200 rectfill");
        AssertColor(Red, r, 25, 25);
        AssertColor(Red, r, 115, 115);
        AssertColor(Red, r, 145, 145);
        AssertColor(White, r, 70, 70);
    }

    [Fact]
    public void RectclipIntersectsExistingClipAndIsUndoneByGrestore()
    {
        using var r = Render("""
            gsave
                0 0 100 200 rectclip
                50 50 100 100 rectclip
                1 0 0 setrgbcolor 0 0 200 200 rectfill
            grestore
            0 0 1 setrgbcolor 180 180 20 20 rectfill
            """);
        AssertColor(Red, r, 75, 100);      // 2 つの矩形の共通部分
        AssertColor(White, r, 125, 100);   // 2 つ目の矩形だが 1 つ目の外
        AssertColor(White, r, 25, 100);    // 1 つ目の矩形だが 2 つ目の外
        AssertColor(Blue, r, 190, 190);    // grestore でクリップが解除されている
    }

    // ---- rectfill / rectstroke の配列・行列形式 ----

    [Fact]
    public void RectfillWithNumberArrayDrawsEachRectangle()
    {
        using var r = Render("[10 10 20 20  100 100 30 30] rectfill");
        AssertColor(Black, r, 20, 20);
        AssertColor(Black, r, 115, 115);
        AssertColor(White, r, 60, 60);
    }

    [Fact]
    public void RectfillDoesNotCancelOppositelyOrientedRectangles()
    {
        // 同じ正方形を逆向き（負の幅・高さ）で 2 回指定しても打ち消し合わない
        using var r = Render("[50 50 50 50  100 100 -50 -50] rectfill");
        AssertColor(Black, r, 75, 75);
    }

    [Fact]
    public void RectstrokeWithNumberArray()
    {
        using var r = Render("4 setlinewidth [20 20 60 60  120 120 50 50] rectstroke");
        AssertColor(Black, r, 20, 50);
        AssertColor(White, r, 50, 50);
        AssertColor(Black, r, 120, 145);
        AssertColor(White, r, 145, 145);
    }

    [Fact]
    public void RectstrokeMatrixScalesLineWidthOnly()
    {
        // 行列 [5 0 0 1 0 0]: 矩形の位置は CTM のまま、線幅は横方向だけ 5 倍（縦線は太さ 10、横線は太さ 2）
        using var r = Render("2 setlinewidth 50 50 100 100 [5 0 0 1 0 0] rectstroke");
        AssertColor(Black, r, 54, 100);     // 左の縦線（x = 45..55）
        AssertColor(White, r, 57, 100);
        AssertColor(Black, r, 100, 50);     // 下の横線（y = 49..51）
        AssertColor(White, r, 100, 54);

        using var arrayForm = Render("2 setlinewidth [50 50 100 100] [5 0 0 1 0 0] rectstroke");
        AssertColor(Black, arrayForm, 54, 100);
        AssertColor(White, arrayForm, 100, 54);
    }

    [Fact]
    public void RectOperatorsDoNotTouchCurrentPath()
    {
        var interp = new PsInterpreter(new SkiaRenderer(Size, Size));
        interp.Execute("10 20 moveto [0 0 5 5] rectfill [0 0 5 5] rectstroke currentpoint");
        Assert.Equal("10.0 20.0", Ps.Format(interp));
    }

    /// <summary>
    /// 装置の上で 1 ピクセルより細い線は、アンチエイリアスなしの 1 ピクセルの黒い線（PLRM の塗り方、Ghostscript と同じ）。
    /// 帳票によくある「.05 dup scale して既定の線幅 1（= 0.05 pt）で罫線を引く」書き方で、解像度を上げても罫線が薄くならないこと。
    /// </summary>
    [Theory]
    [InlineData(1.0)]
    [InlineData(4.0)]
    public void ThinLinesAreOneSolidPixel(double pixelsPerPoint)
    {
        using var r = Render(".05 dup scale 200 2000 moveto 3000 0 rlineto stroke 1000 200 moveto 0 3000 rlineto stroke", pixelsPerPoint);
        var y = (int)Math.Floor((Size - 100) * pixelsPerPoint);   // 横線は y = 100 pt
        var row = Enumerable.Range(0, r.Bitmap.Width).Select(x => r.Bitmap.GetPixel(x, y)).Concat(
                  Enumerable.Range(0, r.Bitmap.Width).Select(x => r.Bitmap.GetPixel(x, y - 1)));
        Assert.Contains(Black, row);
        var x0 = (int)Math.Floor(50 * pixelsPerPoint);             // 縦線は x = 50 pt
        var column = Enumerable.Range(0, r.Bitmap.Height).Select(yy => r.Bitmap.GetPixel(x0, yy)).Concat(
                     Enumerable.Range(0, r.Bitmap.Height).Select(yy => r.Bitmap.GetPixel(x0 - 1, yy)));
        Assert.Contains(Black, column);
        // 線幅 0 も同じ
        using var zero = Render("0 setlinewidth 0 100 moveto 200 100 lineto stroke", pixelsPerPoint);
        Assert.Contains(Black, Enumerable.Range(0, zero.Bitmap.Width).Select(x => zero.Bitmap.GetPixel(x, y)).Concat(
                               Enumerable.Range(0, zero.Bitmap.Width).Select(x => zero.Bitmap.GetPixel(x, y - 1))));
    }

    /// <summary>
    /// 1 ピクセルより細い線の破線（帳票の「.05 dup scale [20 40] 0 setdash」）。以前は細線の扱いで破線が失われ、実線になっていた。
    /// 線の部分（1 pt）と隙間（2 pt）が交互に並ぶ（Ghostscript も点線）。線幅 0 の破線も同じ。
    /// </summary>
    [Theory]
    [InlineData(".05 dup scale [20 40] 0 setdash 200 2000 moveto 3000 0 rlineto stroke", 1.0)]
    [InlineData(".05 dup scale [20 40] 0 setdash 200 2000 moveto 3000 0 rlineto stroke", 4.0)]
    [InlineData("0 setlinewidth [1 2] 0 setdash 10 100 moveto 160 100 lineto stroke", 4.0)]
    public void ThinDashedLinesKeepTheirGaps(string source, double pixelsPerPoint)
    {
        using var r = Render(source, pixelsPerPoint);
        var y = Enumerable.Range((int)((Size - 101) * pixelsPerPoint), (int)(2 * pixelsPerPoint) + 1)
            .MaxBy(yy => Enumerable.Range(0, r.Bitmap.Width).Count(x => r.Bitmap.GetPixel(x, yy) == Black));
        // 20 pt〜150 pt の区間（線は 10〜160 pt）: 黒い画素と白い画素がどちらも十分にあり、黒は 1/3 くらい
        var row = Enumerable.Range((int)(20 * pixelsPerPoint), (int)(130 * pixelsPerPoint)).Select(x => r.Bitmap.GetPixel(x, y)).ToArray();
        var black = row.Count(c => c == Black);
        Assert.InRange(black, row.Length / 5, row.Length / 2);
        Assert.Contains(White, row);

        // 点線の数: 3 pt ごとに 1 つ（130 pt で 43 前後）
        var dashes = row.Zip(row.Skip(1)).Count(p => p.First != Black && p.Second == Black);
        Assert.InRange(dashes, 38, 46);
    }

    [Fact]
    public void ThinDashedLinesAreDashedInSvgAndStrokepath()
    {
        // SVG: 細線の破線も線分に分けて書く
        using var vector = SkiaRenderer.CreateVector(200, 200);
        using (var interp = new PsInterpreter(vector))
        {
            interp.Execute(".05 dup scale [20 40] 0 setdash 200 2000 moveto 3000 0 rlineto stroke");
        }

        var svg = System.Text.Encoding.UTF8.GetString(vector.EncodeSvg());
        Assert.InRange(System.Text.RegularExpressions.Regex.Matches(svg, @"M[\d.]+ [\d.]+L").Count, 45, 55);   // 150 pt ÷ 3 pt = 50

        // strokepath: 線幅 0 の破線の輪郭も破線ごとに分かれる
        var interp2 = Ps.Run("0 setlinewidth [10 10] 0 setdash 0 0 moveto 100 0 lineto strokepath 0 { pop pop 1 add } { pop pop } { 6 { pop } repeat } { } pathforall");
        Assert.InRange(interp2.Operands.PopNumber(), 4, 6);   // 100 の長さに 10 の線が 5 本
    }
}
