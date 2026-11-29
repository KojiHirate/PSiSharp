using PsCore.Engine;
using PsCore.Graphics;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>save / restore（PLRM 3.7.3）と vmstatus。</summary>
public class SaveRestoreTests
{
    [Theory]
    // 辞書の変更・追加は戻る
    [InlineData("/x 1 def save /x 2 def restore x", "1")]
    [InlineData("save /y 3 def restore /y where", "false")]
    [InlineData("/d 2 dict def d /k 1 put save d /k 2 put d /k2 0 put restore d /k get d length", "1 1")]
    // undef で消した定義も restore で戻る
    [InlineData("/x 1 def save userdict /x undef restore x", "1")]
    [InlineData("/d 2 dict def d /a 1 put d /b 2 put save d /a undef d /b undef restore d length", "2")]
    // 配列の変更（put / putinterval / astore / copy / 部分配列経由）は戻る
    [InlineData("/a [1 2 3] def save a 0 99 put restore a", "[1 2 3]")]
    [InlineData("/a [1 2 3] def save a 1 [8 9] putinterval restore a", "[1 2 3]")]
    [InlineData("/a 3 array def save 4 5 6 a astore pop restore a", "[null null null]")]
    [InlineData("/a [1 2 3] def save [7 8] a copy pop restore a", "[1 2 3]")]
    [InlineData("/a [1 2 3] def save a 1 2 getinterval 0 99 put restore a", "[1 2 3]")]
    // 文字列の内容は戻らない（PLRM どおり。save / restore の外へ結果を持ち出す慣用に使われる）
    [InlineData("/s (abc) def save s 0 65 put restore s", "(Abc)")]
    [InlineData("/s 10 string def save 42 s cvs pop restore s 0 2 getinterval", "(42)")]
    // 入れ子
    [InlineData("/x 1 def save /x 2 def save /x 3 def restore x exch restore x", "2 1")]
    // 外側の save を restore すると内側の save も取り消される
    [InlineData("/x 1 def save /x 2 def save /x 3 def exch restore pop x", "1")]
    // 同じ save の間に何度変更しても、restore で save 時点に戻る
    [InlineData("/a [0] def save a 0 1 put a 0 2 put a 0 3 put restore a", "[0]")]
    // restore の後に作ったものは普通に使える
    [InlineData("save restore /z [5] def z", "[5]")]
    // save より後に作った配列でも、restore 前に捨てれば問題ない
    [InlineData("save [1 2] pop restore 7", "7")]
    // save オブジェクト
    [InlineData("save type", "savetype")]
    public void Operations(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Fact]
    public void ErrordictChangesAreReverted()
    {
        // errordict はローカル VM: save 中に差し替えたハンドラは restore で元に戻る
        Assert.Equal("1 42 2", Ps.Eval("save errordict /undefined { pop 42 } put 1 nosuch 2 4 -1 roll restore"));
        Ps.Error("save errordict /undefined { pop 42 } put restore nosuch", "undefined", "nosuch");
    }

    [Fact]
    public void GlobaldictIsNotReverted()
    {
        // globaldict はグローバル VM なので save / restore の対象外
        Assert.Equal("1", Ps.Eval("save globaldict /g 1 put restore globaldict /g get"));
    }

    [Fact]
    public void PageLoopIdiom()
    {
        // ページごとに save ... restore で、ページ内の定義を次のページに持ち越さない。
        // 結果は文字列に書く（文字列の内容は restore で戻らないので、save / restore の外へ持ち出せる）
        Assert.Equal("(TF)", Ps.Eval("""
            /page { save exch exec restore } def          % proc -> -
            /result (..) def
            { /local 1 def  result 0 /local where { pop 84 } { 70 } ifelse put } page   % T: 定義されている
            {               result 1 /local where { pop 84 } { 70 } ifelse put } page   % F: 前のページの定義は消えた
            result
            """));
        Assert.Equal("false", Ps.Eval("/page { save exch exec restore } def { /local 1 def } page /local where"));
    }

    [Theory]
    // save より後に作った composite object がスタックに残っていると invalidrestore
    [InlineData("save [1 2] exch restore")]
    [InlineData("save (abc) exch restore")]
    [InlineData("save 1 dict exch restore")]
    [InlineData("save 1 dict begin restore")]               // 辞書スタック
    // restore 済み・取り消し済みの save
    [InlineData("save dup restore restore")]
    [InlineData("save save exch restore restore")]          // 外側の restore で内側の save も無効
    public void InvalidRestore(string source)
    {
        var interp = new PsInterpreter();
        var ex = Assert.Throws<PsException>(() => interp.Execute(source));
        Assert.Equal("invalidrestore", ex.ErrorName);
        Assert.Equal("restore", ex.OperatorName);
        Assert.IsType<PsSave>(interp.Operands.Peek());   // エラー時はオペランドを変更しない
    }

    [Fact]
    public void OlderAndSimpleObjectsOnStacksAreFine()
    {
        Assert.Equal("[1] 5 (s) /n true", Ps.Eval("[1] 5 (s) /n true save restore"));
        Assert.Equal("1", Ps.Eval("/d 1 dict def d begin save restore /k 1 def end d /k get"));
    }

    [Fact]
    public void InvalidRestoreCanBeCaughtWithStopped()
    {
        Assert.Equal("true /invalidrestore", Ps.Eval("save [1] exch { restore } stopped 3 1 roll pop pop $error /errorname get"));
    }

    // ---- グラフィックス状態 ----

    [Fact]
    public void RestoreRevertsGraphicsState()
    {
        var interp = Ps.Run("1 0 0 setrgbcolor 2 setlinewidth save 0 0 1 setrgbcolor 5 setlinewidth gsave 10 10 translate gsave restore");
        Assert.Equal(new SKColor(255, 0, 0), interp.Graphics.Color);
        Assert.Equal(2.0, interp.Graphics.LineWidth, precision: 4);
        Assert.Equal(interp.Renderer.DefaultMatrix, interp.Graphics.Ctm);
        Assert.Equal(0, interp.GraphicsSaveDepth);
    }

    [Fact]
    public void GrestoreDoesNotPopTheSavesGraphicsState()
    {
        // save の保存した状態は grestore で戻せるが取り除かれない（restore だけが取り除く）
        var interp = Ps.Run("1 0 0 setrgbcolor save 0 0 1 setrgbcolor grestore");
        Assert.Equal(new SKColor(255, 0, 0), interp.Graphics.Color);
        Assert.Equal(1, interp.GraphicsSaveDepth);

        interp.Execute("0 1 0 setrgbcolor grestore restore");
        Assert.Equal(new SKColor(255, 0, 0), interp.Graphics.Color);
        Assert.Equal(0, interp.GraphicsSaveDepth);
    }

    [Fact]
    public void GrestoreallStopsAtInnermostSave()
    {
        var interp = Ps.Run("1 setlinewidth gsave 2 setlinewidth save 3 setlinewidth gsave 4 setlinewidth gsave 5 setlinewidth grestoreall");
        Assert.Equal(2.0, interp.Graphics.LineWidth, precision: 4);
        Assert.Equal(2, interp.GraphicsSaveDepth);     // 外側の gsave と save の分は残る

        interp.Execute("restore grestoreall");
        Assert.Equal(1.0, interp.Graphics.LineWidth, precision: 4);
        Assert.Equal(0, interp.GraphicsSaveDepth);
    }

    [Fact]
    public void RestoreDoesNotEraseThePage()
    {
        // restore は VM とグラフィックス状態を戻すだけで、描いた内容は消さない
        using var r = SkiaRenderer.Render("save 1 0 0 setrgbcolor 0 0 10 10 rectfill restore", 20, 20);
        Assert.Equal(new SKColor(255, 0, 0), r.Bitmap.GetPixel(5, 15));
    }

    // ---- vmstatus ----

    [Theory]
    [InlineData("vmstatus pop pop", "0")]
    [InlineData("save pop vmstatus pop pop", "1")]
    [InlineData("save save vmstatus pop pop 3 1 roll restore restore", "2")]
    [InlineData("save vmstatus pop pop exch restore vmstatus pop pop", "1 0")]
    public void VmstatusReportsSaveLevel(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Fact]
    public void VmstatusReportsUsedBelowMaximum()
    {
        var v = Ps.Run("vmstatus").Operands.ToArray().Select(o => ((PsInt)o).Value).ToArray();
        Assert.True(v[1] < v[2]);
    }

    // ---- VM の仕組み ----

    [Fact]
    public void ObjectsCreatedOutsideInterpreterAreNotTracked()
    {
        // インタプリタの外で作ったオブジェクトは VM に属さない（save / restore の対象外）
        Assert.Null(new PsArray([]).Tag);
        Assert.Null(new PsDict().Tag);
        Assert.NotNull(Ps.Run("[1]").Operands.Pop<PsArray>().Tag);
        Assert.NotNull(Ps.Run("(x)").Operands.Pop<PsString>().Tag);
        Assert.NotNull(new PsInterpreter().Dictionaries.UserDict.Tag);
        Assert.Null(new PsInterpreter().Dictionaries.GlobalDict.Tag);
    }
}
