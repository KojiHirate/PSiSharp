using PsCore.Engine;
using PsCore.Graphics;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>グラフィックス状態・座標変換・パス構築のピクセルを伴わない単体テスト。</summary>
public class GraphicsTests
{
    private static double[] Numbers(PsInterpreter interp) =>
        interp.Operands.Select(o => o switch
        {
            PsInt i => i.Value,
            PsReal r => r.Value,
            _ => throw new InvalidOperationException($"not a number: {o}"),
        }).ToArray();

    private static double[] MatrixValues(PsObject obj) =>
        Assert.IsType<PsArray>(obj).Items.Select(o => ((PsReal)o).Value).ToArray();

    private static void AssertNumbers(double[] expected, double[] actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (var k = 0; k < expected.Length; k++)
        {
            Assert.Equal(expected[k], actual[k], precision: 4);
        }
    }

    [Fact]
    public void DefaultMatrixFlipsYAxisAndMovesOriginToBottomLeft()
    {
        var interp = Ps.Run("matrix currentmatrix");
        AssertNumbers([1, 0, 0, -1, 0, PsInterpreter.DefaultPageHeight], MatrixValues(interp.Operands.Pop()));

        using var renderer = new SkiaRenderer(100, 50, pixelsPerPoint: 2);
        var origin = renderer.DefaultMatrix.MapPoint(0, 0);
        var topRight = renderer.DefaultMatrix.MapPoint(100, 50);
        Assert.Equal(new SKPoint(0, 100), origin);
        Assert.Equal(new SKPoint(200, 0), topRight);
    }

    [Fact]
    public void MatrixOperatorsWithMatrixOperandDoNotChangeCtm()
    {
        var interp = Ps.Run("10 20 matrix translate 2 3 matrix scale 90 matrix rotate matrix currentmatrix");
        AssertNumbers([1, 0, 0, -1, 0, 792], MatrixValues(interp.Operands.Pop()));
        AssertNumbers([0, 1, -1, 0, 0, 0], MatrixValues(interp.Operands.Pop()));
        AssertNumbers([2, 0, 0, 3, 0, 0], MatrixValues(interp.Operands.Pop()));
        AssertNumbers([1, 0, 0, 1, 10, 20], MatrixValues(interp.Operands.Pop()));
        Assert.Equal("[1.0 0.0 0.0 1.0 0.0 0.0]", Ps.Eval("matrix"));
    }

    [Fact]
    public void TransformsComposeOnTheUserSide()
    {
        // translate してから scale: 原点は (10, 20)、単位は 2 倍
        var interp = Ps.Run("10 20 translate 2 2 scale matrix currentmatrix");
        AssertNumbers([2, 0, 0, -2, 10, 772], MatrixValues(interp.Operands.Pop()));

        var concat = Ps.Run("[1 0 0 1 5 5] concat [2 0 0 2 0 0] concat matrix currentmatrix");
        AssertNumbers([2, 0, 0, -2, 5, 787], MatrixValues(concat.Operands.Pop()));

        var set = Ps.Run("10 10 translate [1 0 0 1 3 4] setmatrix matrix currentmatrix");
        AssertNumbers([1, 0, 0, 1, 3, 4], MatrixValues(set.Operands.Pop()));
    }

    [Theory]
    [InlineData("100 100 translate 10 20 moveto currentpoint", 10, 20)]
    [InlineData("10 20 moveto 100 100 translate currentpoint", -90, -80)]
    [InlineData("10 20 moveto 2 2 scale currentpoint", 5, 10)]
    [InlineData("10 10 moveto 5 5 rlineto currentpoint", 15, 15)]
    [InlineData("2 2 scale 10 10 moveto 5 0 rlineto currentpoint", 15, 10)]
    [InlineData("10 10 moveto 5 -3 rmoveto currentpoint", 15, 7)]
    [InlineData("0 0 moveto 1 1 2 2 3 4 curveto currentpoint", 3, 4)]
    [InlineData("1 1 moveto 1 1 2 2 3 4 rcurveto currentpoint", 4, 5)]
    [InlineData("10 10 moveto 50 10 lineto 50 50 lineto closepath currentpoint", 10, 10)]
    [InlineData("0 0 10 0 90 arc currentpoint", 0, 10)]
    [InlineData("0 0 10 0 90 arcn currentpoint", 0, 10)]
    [InlineData("90 rotate 10 0 moveto currentpoint", 10, 0)]
    public void CurrentPointIsReportedInUserSpace(string source, double x, double y)
    {
        AssertNumbers([x, y], Numbers(Ps.Run(source)));
    }

    [Fact]
    public void ArcFromCurrentPointDrawsConnectingLine()
    {
        var interp = new PsInterpreter();
        interp.Execute("0 0 moveto 50 0 10 90 180 arc");
        using var path = interp.Graphics.SnapshotPath();
        // moveto + lineto（円弧の始点へ）+ 1 本のベジェ曲線
        Assert.Equal(3, path.VerbCount);
        AssertNumbers([40, 0], Numbers(Ps_Exec(interp, "currentpoint")));
    }

    [Fact]
    public void StyleOperatorsUpdateGraphicsState()
    {
        var interp = Ps.Run("3 setlinewidth 1 setlinecap 2 setlinejoin 0.2 0.4 0.6 0.2 setcmykcolor");
        var gs = interp.Graphics;
        Assert.Equal(3.0, gs.LineWidth, precision: 4);
        Assert.Equal(SKStrokeCap.Round, gs.LineCap);
        Assert.Equal(SKStrokeJoin.Bevel, gs.LineJoin);
        Assert.Equal(new SKColor(153, 102, 51), gs.Color);

        Assert.Equal(new SKColor(128, 128, 128), Ps.Run("0.5 setgray").Graphics.Color);
        Assert.Equal(new SKColor(255, 0, 128), Ps.Run("1 0 0.5 setrgbcolor").Graphics.Color);
        Assert.Equal(new SKColor(255, 0, 0), Ps.Run("2 -1 0 setrgbcolor").Graphics.Color);
        Assert.Equal("1.0", Ps.Eval("currentlinewidth"));
    }

    [Fact]
    public void GsaveGrestoreRestoresEverything()
    {
        var interp = Ps.Run("""
            3 setlinewidth 10 10 moveto
            gsave
                7 setlinewidth 1 0 0 setrgbcolor 50 50 translate 2 setlinecap
                newpath 0 0 moveto 5 5 lineto
            grestore
            currentlinewidth currentpoint
            """);

        AssertNumbers([3, 10, 10], Numbers(interp));
        Assert.Equal(SKColors.Black, interp.Graphics.Color);
        Assert.Equal(SKStrokeCap.Butt, interp.Graphics.LineCap);
        Assert.Equal(0, interp.GraphicsSaveDepth);
    }

    [Fact]
    public void GrestoreallAndUnmatchedGrestore()
    {
        Assert.Equal("1.0", Ps.Eval("grestore grestore currentlinewidth"));
        Assert.Equal("1.0", Ps.Eval("gsave 2 setlinewidth gsave 3 setlinewidth grestoreall currentlinewidth"));
    }

    [Fact]
    public void InitgraphicsResetsStateButNotSaveStack()
    {
        var interp = Ps.Run("gsave 5 setlinewidth 10 10 translate 1 0 0 setrgbcolor 0 0 moveto initgraphics currentlinewidth matrix currentmatrix");
        AssertNumbers([1, 0, 0, -1, 0, 792], MatrixValues(interp.Operands.Pop()));
        Assert.Equal("1.0", Ps.Format(interp));
        Assert.Equal(SKColors.Black, interp.Graphics.Color);
        Assert.Null(interp.Graphics.CurrentPoint);
        Assert.Equal(1, interp.GraphicsSaveDepth);
    }

    [Fact]
    public void CloneIsDeepCopy()
    {
        using var original = new GraphicsState(SKMatrix.Identity);
        original.MoveTo(0, 0);
        original.LineTo(10, 0);
        original.Clip(evenOdd: false);

        using var clone = original.Clone();
        clone.LineTo(10, 10);
        clone.LineTo(0, 10);
        clone.Concat(SKMatrix.CreateScale(2, 2));
        clone.LineWidth = 5;

        using var originalPath = original.SnapshotPath();
        using var clonePath = clone.SnapshotPath();
        Assert.Equal(2, originalPath.PointCount);
        Assert.Equal(4, clonePath.PointCount);
        Assert.Equal(SKMatrix.Identity, original.Ctm);
        Assert.Equal(1.0, original.LineWidth, precision: 4);
        Assert.NotSame(original.ClipPath, clone.ClipPath);
        Assert.Equal(new SKPoint(10, 0), original.CurrentPoint);
    }

    [Theory]
    [InlineData("10 10 lineto", "nocurrentpoint", "lineto")]
    [InlineData("1 1 rlineto", "nocurrentpoint", "rlineto")]
    [InlineData("1 1 rmoveto", "nocurrentpoint", "rmoveto")]
    [InlineData("1 2 3 4 5 6 curveto", "nocurrentpoint", "curveto")]
    [InlineData("currentpoint", "nocurrentpoint", "currentpoint")]
    [InlineData("1 moveto", "stackunderflow", "moveto")]
    [InlineData("(a) 1 moveto", "typecheck", "moveto")]
    [InlineData("3 setlinecap", "rangecheck", "setlinecap")]
    [InlineData("-1 setlinejoin", "rangecheck", "setlinejoin")]
    [InlineData("(a) setlinewidth", "typecheck", "setlinewidth")]
    [InlineData("1 0 setrgbcolor", "stackunderflow", "setrgbcolor")]
    [InlineData("[1 2 3] concat", "rangecheck", "concat")]
    [InlineData("[1 2 3 4 5 (x)] setmatrix", "typecheck", "setmatrix")]
    [InlineData("1 2 [1 2 3] translate", "rangecheck", "translate")]
    [InlineData("0 0 scale 0 0 moveto currentpoint", "undefinedresult", "currentpoint")]
    [InlineData("0.5 setmiterlimit", "rangecheck", "setmiterlimit")]
    [InlineData("(a) setmiterlimit", "typecheck", "setmiterlimit")]
    [InlineData("[1 -1] 0 setdash", "rangecheck", "setdash")]
    [InlineData("[0 0] 0 setdash", "rangecheck", "setdash")]
    [InlineData("[(a)] 0 setdash", "typecheck", "setdash")]
    [InlineData("1 0 setdash", "typecheck", "setdash")]
    [InlineData("[1 2] setdash", "stackunderflow", "setdash")]
    [InlineData("[1 2 3] rectfill", "rangecheck", "rectfill")]
    [InlineData("[1 2 (a) 4] rectfill", "typecheck", "rectfill")]
    [InlineData("(abcd) rectfill", "typecheck", "rectfill")]
    [InlineData("1 2 3 rectfill", "stackunderflow", "rectfill")]
    [InlineData("rectstroke", "stackunderflow", "rectstroke")]
    [InlineData("[1 2 3 4] [1 0 0 1 0 0 0] rectstroke", "rangecheck", "rectstroke")]
    [InlineData("1 2 3 4 [1 0 0 1 0 (x)] rectstroke", "typecheck", "rectstroke")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }

    [Fact]
    public void FailedPathOperatorLeavesOperandsIntact()
    {
        var interp = new PsInterpreter();
        Assert.Throws<PsException>(() => interp.Execute("10 20 lineto"));
        Assert.Equal("10 20", Ps.Format(interp));
    }

    [Theory]
    [InlineData("newpath 10 20 moveto 30 40 lineto 5 50 lineto pathbbox", 5, 20, 30, 50)]
    [InlineData("newpath 5 5 moveto pathbbox", 5, 5, 5, 5)]                                   // moveto だけでも点の外接矩形
    [InlineData("newpath 0 0 moveto 0 100 100 100 100 0 curveto pathbbox", 0, 0, 100, 100)]   // 曲線の制御点も含む（PLRM）
    [InlineData("newpath 50 50 10 0 360 arc pathbbox", 40, 40, 60, 60)]
    [InlineData("100 100 translate newpath 0 0 moveto 10 10 lineto pathbbox", 0, 0, 10, 10)]   // ユーザー空間で返す
    [InlineData("90 rotate newpath 0 0 moveto 10 20 lineto pathbbox", 0, 0, 10, 20)]           // 回転していても正確
    [InlineData("newpath 0 0 moveto 10 10 lineto 2 2 scale pathbbox", 0, 0, 5, 5)]             // 後から変えた CTM の空間で返す
    [InlineData("newpath 0 0 moveto 10 0 lineto 45 rotate pathbbox", 0, -7.0711, 7.0711, 0)]  // 回転したユーザー空間に沿った矩形
    [InlineData("20 30 40 50 rectclip clippath pathbbox", 20, 30, 60, 80)]                     // clippath と組み合わせる
    public void PathbboxReturnsUserSpaceBounds(string source, double llx, double lly, double urx, double ury)
    {
        // パスは Skia の単精度（float）でデバイス空間に保持し、逆行列でユーザー空間に戻すので、
        // 回転を含むと 1e-5 程度の誤差が出る。小数点以下 3 桁で比較する
        var v = Numbers(Ps.Run(source));
        Assert.Equal(4, v.Length);
        double[] expected = [llx, lly, urx, ury];
        for (var k = 0; k < 4; k++)
        {
            Assert.Equal(expected[k], v[k], precision: 3);
        }
    }

    [Fact]
    public void PathbboxReturnsRealsAndKeepsPath()
    {
        var interp = Ps.Run("newpath 1 2 moveto 3 4 lineto pathbbox");
        Assert.All(interp.Operands, o => Assert.IsType<PsReal>(o));
        Assert.NotNull(interp.Graphics.CurrentPoint);   // パスは変更しない
    }

    [Theory]
    [InlineData("newpath pathbbox", "nocurrentpoint", "pathbbox")]
    [InlineData("10 10 moveto 0 0 50 50 rectclip currentpoint", "nocurrentpoint", "currentpoint")]   // rectclip はパスを空にする
    [InlineData("1 2 3 rectclip", "stackunderflow", "rectclip")]
    [InlineData("/x rectclip", "typecheck", "rectclip")]
    [InlineData("[1 2 3] rectclip", "rangecheck", "rectclip")]
    public void PathbboxAndRectclipErrors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }

    [Fact]
    public void DrawingWithEmptyPathIsHarmless()
    {
        Assert.Equal("", Ps.Eval("fill stroke eofill newpath clip eoclip initclip"));
    }

    [Theory]
    [InlineData("currentdash", "[] 0")]
    [InlineData("[3 2] 1 setdash currentdash", "[3 2] 1")]
    [InlineData("[1.5] 0.5 setdash currentdash", "[1.5] 0.5")]
    [InlineData("[3 2] 0 setdash gsave [] 0 setdash grestore currentdash", "[3 2] 0")]
    [InlineData("currentmiterlimit", "10.0")]
    [InlineData("4 setmiterlimit currentmiterlimit", "4.0")]
    [InlineData("[3] 0 setdash 3 setmiterlimit initgraphics currentdash currentmiterlimit", "[] 0 10.0")]
    [InlineData("3 setmiterlimit gsave 5 setmiterlimit grestore currentmiterlimit", "3.0")]
    public void DashAndMiterLimitState(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Fact]
    public void CurrentdashReturnsTheSameArray()
    {
        // setdash に渡した配列オブジェクトそのものが返る（PostScript の eq で同一）
        Assert.Equal("true", Ps.Eval("/d [4 2] def d 0 setdash currentdash pop d eq"));
    }

    [Fact]
    public void ClippathSetsCurrentPointAndKeepsClip()
    {
        var interp = Ps.Run("clippath currentpoint");
        Assert.Equal(2, interp.Operands.Count);
        Assert.Null(interp.Graphics.ClipPath);

        var clipped = Ps.Run("newpath 0 0 moveto 10 0 lineto 10 10 lineto closepath clip clippath");
        Assert.NotNull(clipped.Graphics.ClipPath);
        Assert.NotNull(clipped.Graphics.CurrentPoint);
    }

    private static PsInterpreter Ps_Exec(PsInterpreter interp, string source)
    {
        interp.Operands.Clear();
        interp.Execute(source);
        return interp;
    }
}
