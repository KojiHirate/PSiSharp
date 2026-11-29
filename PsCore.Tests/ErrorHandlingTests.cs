using PsCore.Engine;
using PsCore.Operators;

namespace PsCore.Tests;

public class StoppedTests
{
    [Theory]
    // 正常終了は false、stop は true
    [InlineData("{ 1 2 add } stopped", "3 false")]
    [InlineData("{ 1 stop 2 } stopped", "1 true")]
    [InlineData("5 stopped", "5 false")]
    [InlineData("{ } stopped", "false")]
    // エラーは捕捉され、オペランドスタックはエラーを起こしたオペレータの実行前の状態に戻る
    [InlineData("{ 1 0 div } stopped", "1 0 true")]
    [InlineData("{ 1 (a) add 99 } stopped", "1 (a) true")]
    [InlineData("{ nosuchname } stopped", "true")]
    [InlineData(@"(\(abc) cvx stopped", "true")]
    // 入れ子: stop は最も内側の stopped だけを抜ける
    [InlineData("{ { stop } stopped 9 } stopped", "true 9 false")]
    [InlineData("{ { 1 0 div } stopped pop pop pop 7 } stopped", "7 false")]
    // ループの中の stop はループごと抜ける
    [InlineData("{ 0 { 1 add dup 3 eq { stop } if } loop } stopped", "3 true")]
    [InlineData("{ 1 1 10 { dup 4 eq { stop } if } for } stopped", "1 2 3 4 true")]
    // stopped の中のループの exit は通常どおり
    [InlineData("{ 0 { 1 add dup 3 eq { exit } if } loop } stopped", "3 false")]
    // エラー捕捉後は実行が続く
    [InlineData("{ 1 0 div } stopped { pop pop (recovered) } if", "(recovered)")]
    public void Operations(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Fact]
    public void ExitCannotCrossStoppedContext()
    {
        // stopped の内側から外側のループへの exit は invalidexit（それ自体が stopped で捕捉される）
        Assert.Equal("true /invalidexit", Ps.Eval("1 { { exit } stopped } repeat $error /errorname get"));
    }

    [Fact]
    public void UncaughtStopEndsExecutionQuietly()
    {
        var interp = Ps.Run("1 stop 2");
        Assert.Equal("1", Ps.Format(interp));
        Assert.Equal(0, interp.Execution.Count);

        // 同じインタプリタで続けて実行できる
        interp.Execute("3");
        Assert.Equal("1 3", Ps.Format(interp));
    }

    [Fact]
    public void UncaughtErrorStillReachesHost()
    {
        Ps.Error("1 0 div", "undefinedresult", "div");
        Ps.Error("{ 1 0 div } exec", "undefinedresult", "div");
        Ps.Error("frobnicate", "undefined", "frobnicate");
        // 一度捕捉されたエラーの後でも、捕捉されない新しいエラーはホストに届く
        Ps.Error("{ 1 0 div } stopped pop pop pop 1 (a) add", "typecheck", "add");
    }

    [Fact]
    public void UncaughtErrorKeepsOperandsAsBeforeOperator()
    {
        var interp = new PsInterpreter();
        Assert.Throws<PsException>(() => interp.Execute("1 2 (x) roll"));
        Assert.Equal("1 2 (x)", Ps.Format(interp));
    }

    [Fact]
    public void NonTailRecursionOverflowsExecutionStack()
    {
        Ps.Error("/f { f 1 } def f", "execstackoverflow");
    }

    [Theory]
    [InlineData("stopped", "stackunderflow", "stopped")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }
}

public class ErrorDictTests
{
    [Fact]
    public void ErrorInfoIsRecordedInDollarError()
    {
        Assert.Equal(
            "1 (a) /typecheck --add-- true [1 (a)]",
            Ps.Eval("""
                { 1 (a) add } stopped pop
                $error /errorname get
                $error /command get
                $error /newerror get
                $error /ostack get
                """));

        Assert.Equal("true nosuch", Ps.Eval("{ nosuch } stopped $error /command get"));
        // dstack には begin した辞書も含まれる
        Assert.Equal("true 4", Ps.Eval("{ 1 dict begin nosuch } stopped end $error /dstack get length"));
    }

    [Fact]
    public void ErrordictHasStandardHandlers()
    {
        Assert.Equal("true true true", Ps.Eval("errordict /typecheck known errordict /undefined known errordict /handleerror known"));
        Assert.Equal(ErrorOps.StandardErrors.Length + 1, Ps.Run("errordict").Operands.Pop<PsCore.Types.PsDict>().Count);
        Assert.Equal("false", Ps.Eval("$error /newerror get"));
    }

    [Fact]
    public void CustomHandlerCanRecover()
    {
        // ハンドラにはエラーを起こしたオブジェクトが渡され、ハンドラ終了後はエラー箇所の直後から続く
        Assert.Equal("1 42 2", Ps.Eval("errordict /undefined { pop 42 } put 1 nosuch 2"));
        // caught の値は add オペレータそのもの（名前で実行すると add が走るので load で取り出す）
        Assert.Equal("1 (a) --add--", Ps.Eval("errordict /typecheck { /caught exch def } put 1 (a) add /caught load"));
        Assert.Equal("1 0 /inf", Ps.Eval("errordict /undefinedresult { pop /inf } put 1 0 div"));
    }

    [Fact]
    public void CustomHandlerCanStop()
    {
        Assert.Equal("-1 (custom) true", Ps.Eval("errordict /rangecheck { pop (custom) stop } put { -1 array } stopped"));
    }

    [Fact]
    public void SyntaxErrorHandlerCanSkipBadInput()
    {
        // 不正な文字は読み進めてからエラーになるので、ハンドラで無視すれば残りの入力が実行される
        Assert.Equal("1 2 3", Ps.Eval("errordict /syntaxerror { pop } put 1 ) 2 > 3"));
    }

    [Fact]
    public void DefaultHandlerCanBeInvokedExplicitly()
    {
        // ハンドラを直接呼んでエラーを発生させる（PostScript で独自にエラーを通知する慣用）
        Assert.Equal("true /rangecheck /myproc", Ps.Eval("{ /myproc errordict /rangecheck get exec } stopped $error /errorname get $error /command get"));
        Ps.Error("/myproc errordict /rangecheck get exec", "rangecheck", "myproc");
    }

    [Fact]
    public void HandleerrorWritesMessageAndClearsNewerror()
    {
        var output = new StringWriter();
        var interp = new PsInterpreter { Output = output };
        interp.Execute("{ 1 0 div } stopped { handleerror } if $error /newerror get");

        Assert.Equal("%%[ Error: undefinedresult; OffendingCommand: div ]%%" + Environment.NewLine, output.ToString());
        Assert.Equal("1 0 false", Ps.Format(interp));

        // 新しいエラーが無ければ何も出力しない
        interp.Execute("handleerror");
        Assert.Equal("%%[ Error: undefinedresult; OffendingCommand: div ]%%" + Environment.NewLine, output.ToString());
    }

    [Fact]
    public void ErrorsInsideCatchingScriptsWork()
    {
        // 典型的な使い方: 安全な除算
        Assert.Equal("5.0 (div by zero)", Ps.Eval("""
            /safediv {                       % a b -> a/b | (div by zero)
                { div } stopped { pop pop (div by zero) } if
            } def
            10 2 safediv
            1 0 safediv
            """));
    }
}
