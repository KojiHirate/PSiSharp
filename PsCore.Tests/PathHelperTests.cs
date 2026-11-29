using PsCore.Graphics;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>
/// パスの補助オペレータ: pathforall strokepath flattenpath reversepath arct arcto、gstate、clipsave / cliprestore、
/// ユーザーパス（uappend ufill ueofill ustroke ustrokepath upath）、内側の判定（infill ineofill instroke inufill inueofill inustroke）。
/// 描画はページ 100 × 100。
/// </summary>
public class PathHelperTests
{
    private const string Forall = "{ (m) } { (l) } { (c) } { (z) } pathforall";

    private static SkiaRenderer Render(string program) => SkiaRenderer.Render(program, 100, 100);

    private static SKColor At(SkiaRenderer r, int x, int y) => r.Bitmap.GetPixel(x, 100 - y);

    // ---- pathforall ----

    [Fact]
    public void PathForallVisitsEveryElement()
    {
        Assert.Equal("10.0 20.0 (m) 30.0 40.0 (l) 1.0 2.0 3.0 4.0 5.0 6.0 (c) (z)",
            Ps.Eval("newpath 10 20 moveto 30 40 lineto 1 2 3 4 5 6 curveto closepath " + Forall));
        Assert.Equal("", Ps.Eval("newpath " + Forall));
    }

    [Fact]
    public void PathForallUsesTheCurrentUserSpace()
    {
        // パスは作った時点のデバイス座標で確定し、pathforall は今の CTM で戻した座標を返す
        Assert.Equal("5.0 5.0 (m)", Ps.Eval("newpath 10 10 moveto 2 2 scale " + Forall));
    }

    [Fact]
    public void ExitLeavesPathForall()
    {
        Assert.Equal("0 (after)",
            Ps.Eval("newpath 0 0 moveto 1 1 lineto 2 2 lineto { pop pop } { pop pop exit } { } { } pathforall count (after)"));
    }

    // ---- arct / arcto ----

    [Fact]
    public void ArcToReturnsTangentPoints()
    {
        Assert.Equal("90 0 100 10", Ps.Eval("newpath 0 0 moveto 100 0 100 100 10 arcto 4 array astore { round cvi } forall"));
        Assert.Equal("100 10", Ps.Eval("newpath 0 0 moveto 100 0 100 100 10 arct currentpoint exch round cvi exch round cvi"));
        // 一直線上なら (x1, y1) まで直線
        Assert.Equal("50.0 0.0 50.0 0.0 50.0 0.0", Ps.Eval("newpath 0 0 moveto 50 0 100 0 10 arcto currentpoint"));
    }

    [Fact]
    public void ArctDrawsRoundedCorners()
    {
        // 角を半径 30 で丸めた四角形: 角の外側は塗られず、辺の中ほどは塗られる
        using var r = Render("newpath 50 10 moveto 90 10 90 90 30 arct 90 90 10 90 30 arct 10 90 10 10 30 arct 10 10 90 10 30 arct closepath fill");
        Assert.Equal(SKColors.White, At(r, 13, 13));
        Assert.Equal(SKColors.White, At(r, 87, 87));
        Assert.Equal(SKColors.Black, At(r, 50, 12));
        Assert.Equal(SKColors.Black, At(r, 12, 50));
        Assert.Equal(SKColors.Black, At(r, 30, 30));
    }

    [Fact]
    public void ArctErrors()
    {
        Ps.Error("newpath 1 2 3 4 5 arct", "nocurrentpoint", "arct");
        Ps.Error("0 0 moveto 1 2 3 4 -5 arcto", "undefinedresult", "arcto");
    }

    // ---- strokepath / flattenpath / reversepath ----

    [Fact]
    public void StrokePathGivesTheOutline()
    {
        Assert.Equal("10.0 45.0 90.0 55.0", Ps.Eval("newpath 10 50 moveto 90 50 lineto 10 setlinewidth strokepath pathbbox"));
        using var r = Render("newpath 10 50 moveto 90 50 lineto 10 setlinewidth strokepath fill");
        Assert.Equal(SKColors.Black, At(r, 50, 53));
        Assert.Equal(SKColors.White, At(r, 50, 58));
        Assert.Equal(SKColors.White, At(r, 95, 50));
    }

    [Fact]
    public void StrokePathFollowsDashesAndScaling()
    {
        // 破線 [20 20]: 10..30 は線、30..50 は隙間
        using var r = Render("newpath 10 50 moveto 90 50 lineto 6 setlinewidth [20 20] 0 setdash strokepath fill");
        Assert.Equal(SKColors.Black, At(r, 20, 50));
        Assert.Equal(SKColors.White, At(r, 40, 50));
        // 線幅はユーザー空間: y 方向に 4 倍
        Assert.Equal("10.0 40.0 90.0 60.0", Ps.Eval("matrix currentmatrix newpath 1 4 scale 10 12.5 moveto 90 12.5 lineto 5 setlinewidth strokepath setmatrix pathbbox"));
    }

    [Fact]
    public void FlattenPathRemovesCurves()
    {
        const string count = "/c 0 def /l 0 def { pop pop } { pop pop /l l 1 add def } { 6 { pop } repeat /c c 1 add def } { } pathforall";
        Assert.Equal("0 true", Ps.Eval("newpath 50 50 40 0 360 arc flattenpath " + count + " c l 8 gt"));
        // setflat を小さくすると細かく分ける
        Assert.Equal("true", Ps.Eval($"newpath 50 50 40 0 360 arc flattenpath {count} l /coarse exch def 0.05 setflat newpath 50 50 40 0 360 arc flattenpath {count} l coarse gt"));
        // 折れ線の点は円の上（ベジェ曲線による円の近似の誤差は半径の 0.03% ほど）
        Assert.Equal("true", Ps.Eval("/ok true def newpath 50 50 40 0 360 arc flattenpath { 50 sub dup mul exch 50 sub dup mul add sqrt 40 sub abs 0.05 lt ok and /ok exch def } dup { } { } pathforall ok"));
    }

    [Fact]
    public void ReversePathReversesEachSubpath()
    {
        Assert.Equal("10.0 10.0 (m) 10.0 0.0 (l) 0.0 0.0 (l)", Ps.Eval("newpath 0 0 moveto 10 0 lineto 10 10 lineto reversepath " + Forall));
        Assert.Equal("5.0 6.0 (m) 3.0 4.0 1.0 2.0 0.0 0.0 (c)", Ps.Eval("newpath 0 0 moveto 1 2 3 4 5 6 curveto reversepath " + Forall));
        Assert.Equal("10.0 10.0 (m) 10.0 0.0 (l) 0.0 0.0 (l) (z) 20.0 20.0 (m) 30.0 30.0 (l)",
            Ps.Eval("newpath 0 0 moveto 10 0 lineto 10 10 lineto closepath 30 30 moveto 20 20 lineto reversepath " + Forall));
        // カレントポイントは最後のサブパスの終点（閉じていれば始点）
        Assert.Equal("0.0 0.0", Ps.Eval("newpath 0 0 moveto 10 0 lineto 10 10 lineto reversepath currentpoint"));
        Assert.Equal("10.0 10.0", Ps.Eval("newpath 0 0 moveto 10 0 lineto 10 10 lineto closepath reversepath currentpoint"));
    }

    // ---- gstate / clipsave ----

    [Fact]
    public void GStateObjects()
    {
        Assert.Equal("true", Ps.Eval("gstate type /gstatetype eq"));
        Assert.Equal("1.0", Ps.Eval("gstate 5 setlinewidth setgstate currentlinewidth"));
        Assert.Equal("5.0", Ps.Eval("gstate 5 setlinewidth currentgstate 1 setlinewidth setgstate currentlinewidth"));
        // 複製は同じ中身を共有する。setgstate の後で状態を変えても gstate は変わらない
        Assert.Equal("3.0", Ps.Eval("gstate dup 3 setlinewidth currentgstate pop 7 setlinewidth setgstate currentlinewidth"));
        Assert.Equal("3.0", Ps.Eval("gstate 3 setlinewidth currentgstate dup setgstate 9 setlinewidth setgstate currentlinewidth"));
        // パスもグラフィックス状態の一部
        Assert.Equal("1.0 2.0", Ps.Eval("newpath 1 2 moveto gstate newpath setgstate currentpoint"));
        Ps.Error("1 setgstate", "typecheck", "setgstate");
        Ps.Error("[] currentgstate", "typecheck", "currentgstate");
    }

    [Fact]
    public void ClipSaveAndRestore()
    {
        using (var r = Render("clipsave 0 0 50 100 rectclip cliprestore 0 0 100 100 rectfill"))
        {
            Assert.Equal(SKColors.Black, At(r, 75, 50));
        }

        using (var r = Render("0 0 50 100 rectclip clipsave initclip cliprestore 0 0 100 100 rectfill"))
        {
            Assert.Equal(SKColors.Black, At(r, 25, 50));
            Assert.Equal(SKColors.White, At(r, 75, 50));
        }

        // 空のスタックの cliprestore は何もしない。clipsave のスタックは gsave で保存される
        using (var r = Render("gsave clipsave grestore 0 0 50 100 rectclip cliprestore 0 0 100 100 rectfill"))
        {
            Assert.Equal(SKColors.White, At(r, 75, 50));
        }
    }

    // ---- ユーザーパス ----

    private const string Triangle = "{ 0 0 100 100 setbbox 10 10 moveto 90 10 lineto 90 90 lineto closepath }";

    [Fact]
    public void UFillPaintsTheUserPath()
    {
        using var r = Render(Triangle + " ufill");
        Assert.Equal(SKColors.Black, At(r, 80, 20));
        Assert.Equal(SKColors.White, At(r, 20, 80));
        // 現在のパスは変えない
        Assert.Equal("5.0 5.0", Ps.Eval("newpath 5 5 moveto " + Triangle + " ufill currentpoint"));
    }

    [Theory]
    [InlineData("[ [0 0 100 100 10 10 90 10 90 90] <000103030A> ] ufill")]
    [InlineData("[ [0 0 100 100 10 10 90 10 90 90] <000122030A> ] ufill")]   // 34 = 次の演算子（03 lineto）を 2 回
    [InlineData("[ <9520000A 0000 0000 0064 0064 000A 000A 005A 000A 005A 005A> <000122030A> ] ufill")]   // 数値は符号化数値文字列（16 ビット整数）
    public void EncodedUserPaths(string program)
    {
        using var r = Render(program);
        Assert.Equal(SKColors.Black, At(r, 80, 20));
        Assert.Equal(SKColors.White, At(r, 20, 80));
    }

    [Fact]
    public void UEoFillUsesEvenOdd()
    {
        const string squares = "{ 0 0 100 100 setbbox 10 10 moveto 90 10 lineto 90 90 lineto 10 90 lineto closepath 30 30 moveto 70 30 lineto 70 70 lineto 30 70 lineto closepath }";
        using (var r = Render(squares + " ueofill"))
        {
            Assert.Equal(SKColors.White, At(r, 50, 50));
            Assert.Equal(SKColors.Black, At(r, 20, 50));
        }

        using (var r = Render(squares + " ufill"))
        {
            Assert.Equal(SKColors.Black, At(r, 50, 50));
        }
    }

    [Fact]
    public void UStrokeWithMatrix()
    {
        // 線幅 1 を y 方向に 10 倍した空間で解釈する → 太さ 10
        using var r = Render("{ 0 0 100 100 setbbox 10 50 moveto 90 50 lineto } [1 0 0 10 0 0] ustroke");
        Assert.Equal(SKColors.Black, At(r, 50, 53));
        Assert.Equal(SKColors.White, At(r, 50, 57));
        using var thin = Render("{ 0 0 100 100 setbbox 10 50 moveto 90 50 lineto } ustroke");
        Assert.Equal(SKColors.White, At(thin, 50, 53));
    }

    [Fact]
    public void UAppendUPathAndUStrokePath()
    {
        Assert.Equal("3.0 4.0", Ps.Eval("newpath { 0 0 10 10 setbbox 1 2 moveto 3 4 lineto } uappend currentpoint"));
        Assert.Equal("{10.0 20.0 30.0 40.0 setbbox 10.0 20.0 moveto 30.0 40.0 lineto}", Ps.Eval("newpath 10 20 moveto 30 40 lineto false upath"));
        Assert.Equal("{ucache 0.0 0.0 0.0 0.0 setbbox}", Ps.Eval("newpath true upath"));
        // upath で取り出したものを uappend で戻せる
        Assert.Equal("50.0 60.0", Ps.Eval("newpath 10 20 moveto 30 40 lineto 50 60 lineto true upath newpath uappend currentpoint"));
        Assert.Equal("10.0 45.0 90.0 55.0", Ps.Eval("10 setlinewidth newpath { 0 0 100 100 setbbox 10 50 moveto 90 50 lineto } ustrokepath pathbbox"));
        Assert.Equal("100 10", Ps.Eval("newpath { 0 0 100 100 setbbox 0 0 moveto 100 0 100 100 10 arct } uappend currentpoint exch round cvi exch round cvi"));
    }

    [Theory]
    [InlineData("{ 0 0 moveto foo } ufill", "typecheck", "ufill")]
    [InlineData("{ 0 moveto } ufill", "typecheck", "ufill")]
    [InlineData("{ 0 0 moveto 1 } ufill", "typecheck", "ufill")]
    [InlineData("{ (a) } ufill", "typecheck", "ufill")]
    [InlineData("5 ufill", "typecheck", "ufill")]
    [InlineData("[ [] <0C> ] ufill", "rangecheck", "ufill")]
    [InlineData("[ [0] <01> ] ufill", "rangecheck", "ufill")]
    [InlineData("{ 1 1 lineto } uappend", "nocurrentpoint", "uappend")]
    public void UserPathErrors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }

    [Fact]
    public void FailedUAppendLeavesThePath()
    {
        Assert.Equal("5.0 5.0", Ps.Eval("newpath 5 5 moveto { { 0 0 moveto 9 9 lineto 1 1 2 2 -1 arct } uappend } stopped pop pop currentpoint"));
    }

    // ---- 内側の判定 ----

    private const string Square = "newpath 0 0 moveto 10 0 lineto 10 10 lineto 0 10 lineto closepath ";

    [Fact]
    public void InFillTestsPoints()
    {
        Assert.Equal("true false true", Ps.Eval(Square + "5 5 infill 15 5 infill 10 5 infill"));
        // 同じ向きの入れ子の四角形: 内側は非ゼロ巻き数では内、偶奇規則では外
        Assert.Equal("true false", Ps.Eval(Square + "3 3 moveto 7 3 lineto 7 7 lineto 3 7 lineto closepath 5 5 infill 5 5 ineofill"));
        Assert.Equal("false", Ps.Eval("newpath 5 5 infill"));
    }

    [Fact]
    public void InStrokeUsesLineWidth()
    {
        Assert.Equal("true false", Ps.Eval("newpath 0 0 moveto 100 0 lineto 4 setlinewidth 50 1 instroke 50 5 instroke"));
    }

    [Fact]
    public void InFillWithUserPathAperture()
    {
        Assert.Equal("true false",
            Ps.Eval(Square + "{ 0 0 1 1 setbbox 8 1 moveto 20 1 lineto 20 3 lineto closepath } infill { 0 0 1 1 setbbox 20 20 moveto 30 20 lineto 30 30 lineto closepath } infill"));
    }

    [Fact]
    public void InUserPathTests()
    {
        const string square = "{ 0 0 10 10 setbbox 0 0 moveto 10 0 lineto 10 10 lineto 0 10 lineto closepath }";
        Assert.Equal("true false", Ps.Eval($"5 5 {square} inufill 15 5 {square} inufill"));
        Assert.Equal("true", Ps.Eval($"{{ 0 0 1 1 setbbox 8 8 moveto 20 8 lineto 20 9 lineto closepath }} {square} inueofill"));
        const string line = "{ 0 0 100 100 setbbox 0 0 moveto 100 0 lineto }";
        Assert.Equal("true false", Ps.Eval($"50 4 {line} [1 0 0 10 0 0] inustroke 50 4 {line} inustroke"));
        // 現在のパスは使わない
        Assert.Equal("true", Ps.Eval($"newpath 5 5 {square} inufill"));
    }
}
