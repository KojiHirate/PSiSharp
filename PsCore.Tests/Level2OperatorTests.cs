using PsCore.Engine;
using PsCore.Graphics;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>
/// PLRM 第 2 版のオペレータのうち、後から加えたもの（Ghostscript にあるもの）: concatmatrix nulldevice execform rootfont
/// defineuserobject / execuserobject / undefineuserobject、setcachelimit / setcacheparams / currentcacheparams / cachestatus、
/// scheck、executive。期待値は Ghostscript 10.07 で同じプログラムを実行した結果。
/// </summary>
public class Level2OperatorTests
{
    // ---- concatmatrix ----

    [Theory]
    [InlineData("[1 0 0 1 10 20] [2 0 0 3 0 0]", new[] { 2.0, 0, 0, 3, 20, 60 })]      // 平行移動してから拡大
    [InlineData("[0 1 -1 0 0 0] [1 0 0 1 5 7]", new[] { 0.0, 1, -1, 0, 5, 7 })]        // 回転してから平行移動
    [InlineData("[2 1 3 4 5 6] [1 2 3 4 5 6]", new[] { 5.0, 8, 15, 22, 28, 40 })]
    public void ConcatMatrixMultipliesInOrder(string operands, double[] expected)
    {
        var interp = Ps.Run($"{operands} matrix concatmatrix");
        var result = Assert.IsType<Types.PsArray>(interp.Operands.Pop());
        Assert.Equal(expected, result.Items.Select(o => ((Types.PsReal)o).Value));
    }

    [Fact]
    public void ConcatMatrixWritesIntoTheGivenArrayAndChecksSizes()
    {
        Assert.Equal("true", Ps.Eval("/m 6 array def [1 0 0 1 0 0] [1 0 0 1 0 0] m concatmatrix m eq"));
        Ps.Error("[1 0 0 1 0 0] [1 0 0] matrix concatmatrix", "rangecheck", "concatmatrix");
        Ps.Error("[1 0 0 1 0 0] [1 0 0 1 0 0] 5 array concatmatrix", "rangecheck", "concatmatrix");
        Ps.Error("[1 0 0 1 0 (x)] [1 0 0 1 0 0] matrix concatmatrix", "typecheck", "concatmatrix");
    }

    // ---- nulldevice ----

    [Fact]
    public void NullDeviceDrawsNothingAndGrestoreReturnsToThePage()
    {
        using var r = SkiaRenderer.Render("""
            gsave nulldevice 0 0 1 setrgbcolor 0 0 1000 1000 rectfill
              /Helvetica findfont 50 scalefont setfont 0 0 moveto (XXXX) show showpage erasepage copypage
            grestore
            1 0 0 setrgbcolor 0 0 50 50 rectfill
            """, 100, 100);

        Assert.Equal(new SKColor(255, 0, 0), r.Bitmap.GetPixel(25, 75));     // grestore の後はページに描ける
        Assert.Equal(new SKColor(255, 255, 255), r.Bitmap.GetPixel(75, 25));  // nulldevice の中の塗りは描かれていない
    }

    /// <summary>スタックに残った数（配列は展開）を倍精度の並びで返す。</summary>
    private static double[] Numbers(string source)
    {
        var interp = Ps.Run(source);
        return [.. interp.Operands.SelectMany(o => o is Types.PsArray a ? a.Items : [o]).Select(o => o switch
        {
            Types.PsInt n => n.Value,
            Types.PsReal r => r.Value,
            Types.PsBool b => b.Value ? 1.0 : 0.0,
            _ => double.NaN,
        })];
    }

    [Fact]
    public void NullDeviceHasIdentityMatrixAndDegenerateClip()
    {
        // Ghostscript と同じ: CTM とデフォルトの行列は単位行列、clippath は原点の 1 点、パスの計算はできる
        Assert.Equal([1.0, 0, 0, 1, 0, 0], Numbers("10 20 translate nulldevice matrix currentmatrix"));
        Assert.Equal([1.0, 0, 0, 1, 0, 0], Numbers("nulldevice matrix defaultmatrix"));
        Assert.Equal([0.0, 0, 0, 0], Numbers("nulldevice clippath pathbbox"));
        Assert.Equal([0.0, 0, 0, 0], Numbers("nulldevice initclip clippath pathbbox"));
        Assert.Equal([0.0, 0, 100, 100], Numbers("nulldevice newpath 0 0 moveto 100 100 lineto pathbbox"));
        Assert.Equal([40.0, 20, 30], Numbers("/Helvetica findfont 10 scalefont setfont nulldevice 10 20 moveto 30 0 rlineto currentpoint (x) stringwidth pop 0 gt { 30 } if"));
        // grestore で元の装置（ページの行列）に戻る
        Assert.Equal([1.0, 0, 0, -1, 0, 792], Numbers("gsave nulldevice grestore matrix currentmatrix"));
    }
    [Fact]
    public void ShowpageOnNullDeviceEmitsNoPageAndSetpagedeviceReturns()
    {
        using var renderer = new SkiaRenderer(100, 100);
        using var interp = new PsInterpreter(renderer);
        var pages = 0;
        interp.PageCompleted += (_, _) => pages++;
        interp.Execute("nulldevice showpage copypage 0 0 10 10 rectfill << /PageSize [100 100] >> setpagedevice 0 0 10 10 rectfill showpage");
        Assert.Equal(1, pages);   // nulldevice の showpage / copypage はページを出さない
        Assert.False(interp.Graphics.NullDevice);
    }

    [Fact]
    public void TextOnNullDeviceIsNotCountedForAutoRotation()
    {
        using var interp = new PsInterpreter(SkiaRenderer.CreateVector(100, 100));
        interp.Execute("/Helvetica findfont 10 scalefont setfont gsave nulldevice 90 rotate 0 0 moveto (abc) show grestore 0 0 moveto (de) show");
        Assert.Equal([2, 0, 0, 0], interp.TextOrientationCounts);
    }

    // ---- execform ----

    private const string Form = """
        /F << /FormType 1 /BBox [0 0 10 10] /Matrix [2 0 0 2 0 0]
              /PaintProc { pop 1 0 0 setrgbcolor -100 -100 1000 1000 rectfill } >> def
        """;

    [Fact]
    public void ExecFormAppliesMatrixAndClipsToBBox()
    {
        using var r = SkiaRenderer.Render(Form + "\n30 30 translate F execform 0 0 1 setrgbcolor 0 0 5 5 rectfill F execform", 100, 100);
        Assert.Equal(new SKColor(255, 0, 0), r.Bitmap.GetPixel(40, 60));      // BBox × Matrix = (30, 30)〜(50, 50)
        Assert.Equal(new SKColor(255, 255, 255), r.Bitmap.GetPixel(60, 60));  // BBox の外はクリップされる
        Assert.Equal(new SKColor(255, 255, 255), r.Bitmap.GetPixel(20, 60));
        Assert.Equal(new SKColor(255, 0, 0), r.Bitmap.GetPixel(32, 67));      // 2 回目も描く（gsave / grestore で色は戻る）
    }

    [Fact]
    public void ExecFormPassesTheDictionaryAndRestoresState()
    {
        // PaintProc にはフォーム辞書が渡り、CTM は Matrix × CTM、クリップは BBox（フォームの空間で 0 0 10 10）
        var inside = Numbers("""
            /F << /FormType 1 /BBox [0 0 10 10] /Matrix [2 0 0 2 5 5]
                  /PaintProc { F eq matrix currentmatrix clippath pathbbox } >> def
            F execform
            """);
        Assert.Equal([1.0, 2, 0, 0, -2, 5, 787, 0, 0, 10, 10], inside);
        // 終わると元のグラフィックス状態に戻り、辞書に /Implementation が加わる
        Assert.Equal([1.0, 0, 0, -1, 0, 792, 1, 1], Numbers("""
            /F << /FormType 1 /BBox [0 0 10 10] /Matrix [2 0 0 2 5 5] /PaintProc { pop 7 setlinewidth } >> def
            F execform matrix currentmatrix currentlinewidth F /Implementation known
            """));
    }
    [Theory]
    [InlineData("<< /FormType 2 /BBox [0 0 1 1] /Matrix [1 0 0 1 0 0] /PaintProc { pop } >> execform", "undefined")]
    [InlineData("<< /FormType 1 /Matrix [1 0 0 1 0 0] /PaintProc { pop } >> execform", "undefined")]
    [InlineData("<< /BBox [0 0 1 1] /Matrix [1 0 0 1 0 0] /PaintProc { pop } >> execform", "undefined")]
    [InlineData("<< /FormType 1 /BBox [0 0 1 1] /PaintProc { pop } >> execform", "undefined")]
    [InlineData("<< /FormType 1 /BBox [0 0 1 1] /Matrix [1 0 0 1 0 0] >> execform", "undefined")]
    [InlineData("<< /FormType 1 /BBox [0 0 1] /Matrix [1 0 0 1 0 0] /PaintProc { pop } >> execform", "rangecheck")]
    [InlineData("5 execform", "typecheck")]
    public void ExecFormErrors(string source, string error) => Ps.Error(source, error, "execform");

    // ---- rootfont ----

    [Fact]
    public void RootFontIsTheCurrentFont()
    {
        Assert.Equal("true", Ps.Eval("/Helvetica findfont 10 scalefont setfont rootfont currentfont eq"));
        Assert.Equal("/Helvetica", Ps.Eval("/Helvetica findfont 10 scalefont setfont rootfont /FontName get"));
    }

    // ---- ユーザーオブジェクト ----

    [Fact]
    public void UserObjectsAreDefinedExecutedAndUndefined()
    {
        Assert.Equal("false 10 (five) 3 null", Ps.Eval("""
            userdict /UserObjects known
            5 (five) defineuserobject UserObjects length
            5 execuserobject
            0 { 1 2 add } defineuserobject 0 execuserobject
            5 undefineuserobject UserObjects 5 get
            """));
        // 大きさは「番号 + 1」と「今の大きさ + 10」の大きい方（Ghostscript と同じ）
        Assert.Equal("10 20 32 101", Ps.Eval("""
            0 1 defineuserobject UserObjects length
            10 1 defineuserobject UserObjects length
            31 1 defineuserobject UserObjects length
            100 1 defineuserobject UserObjects length
            """));
        Assert.Equal("null null", Ps.Eval("1 null defineuserobject 1 execuserobject 3 execuserobject"));   // null（リテラル）は exec しても積むだけ
    }

    [Theory]
    [InlineData("0 execuserobject", "undefined", "execuserobject")]
    [InlineData("0 undefineuserobject", "undefined", "undefineuserobject")]
    [InlineData("-1 1 defineuserobject", "rangecheck", "defineuserobject")]
    [InlineData("5 1 defineuserobject 100 execuserobject", "rangecheck", "execuserobject")]
    [InlineData("(x) 1 defineuserobject", "typecheck", "defineuserobject")]
    public void UserObjectErrors(string source, string error, string op) => Ps.Error(source, error, op);

    // ---- フォントのキャッシュ ----

    [Fact]
    public void CacheParametersAreRecordedLikeGhostscript()
    {
        Assert.Equal("0 1000000 0 200 0 5000 10000", Ps.Eval("cachestatus"));
        Assert.Equal("-mark- 1000000 1000 10000", Ps.Eval("currentcacheparams"));
        Assert.Equal("-mark- 100000 50 2000", Ps.Eval("mark 100000 50 2000 setcacheparams currentcacheparams"));
        Assert.Equal("-mark- 1000000 1000 5000", Ps.Eval("5000 setcachelimit currentcacheparams"));
        Assert.Equal("0 100000 0 200 0 5000 2000", Ps.Eval("mark 100000 50 2000 setcacheparams cachestatus"));
        Assert.Equal("-mark- 1000000 1000 10", Ps.Eval("mark 10 setcacheparams currentcacheparams"));   // 少なければ上から upper に
    }

    [Theory]
    [InlineData("1 2 setcacheparams", "unmatchedmark", "setcacheparams")]
    [InlineData("mark (x) setcacheparams", "typecheck", "setcacheparams")]
    [InlineData("-1 setcachelimit", "rangecheck", "setcachelimit")]
    public void CacheParameterErrors(string source, string error, string op) => Ps.Error(source, error, op);

    // ---- scheck ----

    [Fact]
    public void SCheckIsGCheck() => Assert.Equal("false true", Ps.Eval("[1 2] scheck 1 scheck"));

    // ---- executive ----

    [Fact]
    public void ExecutiveRunsStandardInputAndContinuesAfterErrors()
    {
        using var output = new StringWriter();
        using var interp = new PsInterpreter
        {
            Output = output,
            StandardInput = new MemoryStream(System.Text.Encoding.ASCII.GetBytes("1 2 add nosuchoperator { 3 } 10 20 add (done) =\n")),
        };
        interp.Execute("executive (after) =");

        var text = output.ToString().ReplaceLineEndings("\n");
        Assert.Contains("undefined", text);         // エラーは handleerror で報告して
        Assert.Contains("done", text);              // 次のオブジェクトへ進む
        Assert.True(text.EndsWith("after\n", StringComparison.Ordinal), text);   // 入力が尽きたら戻る
        Assert.Equal("3 {3} 30", Ps.Format(interp));          // プロシージャは積む
    }
}
