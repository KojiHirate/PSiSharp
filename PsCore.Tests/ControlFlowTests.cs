using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Tests;

public class ControlFlowTests
{
    [Theory]
    // プロシージャの遅延評価
    [InlineData("{ 1 2 add }", "{1 2 add}")]
    [InlineData("1 { { 5 } } repeat", "{5}")]
    [InlineData("{ 1 2 add } exec", "3")]
    [InlineData("/x exec", "/x")]
    [InlineData("3 exec", "3")]
    // if / ifelse
    [InlineData("true { 1 } if", "1")]
    [InlineData("false { 1 } if", "")]
    [InlineData("1 2 lt { (yes) } { (no) } ifelse", "(yes)")]
    [InlineData("1 2 gt { (yes) } { (no) } ifelse", "(no)")]
    // for
    [InlineData("0 1 1 10 { add } for", "55")]
    [InlineData("1 2 7 { } for", "1 3 5 7")]
    [InlineData("10 -3 1 { } for", "10 7 4 1")]
    [InlineData("1 1 0 { } for", "")]
    [InlineData("0 0.5 1.5 { } for", "0.0 0.5 1.0 1.5")]
    [InlineData("1 1 2.5 { } for", "1 2")]
    // repeat / loop
    [InlineData("0 5 { 1 add } repeat", "5")]
    [InlineData("0 0 { 1 add } repeat", "0")]
    [InlineData("0 { 1 add dup 5 eq { exit } if } loop", "5")]
    // quit
    [InlineData("1 quit 2", "1")]
    [InlineData("1 { 2 quit 3 } repeat 4", "2")]
    public void Operations(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Theory]
    // 内側のループだけを抜ける
    [InlineData("0 3 { 10 { 1 add exit } repeat } repeat", "3")]
    // 内側ループの最後の反復での exit が外側を抜けない
    [InlineData("0 3 { 1 { 1 add exit } repeat } repeat", "3")]
    [InlineData("0 { 2 { 1 add } repeat 1 add dup 9 ge { exit } if } loop", "9")]
    // for と for のネスト（j > i で内側だけ抜ける）
    [InlineData(
        "[ 1 1 3 { /i exch def 1 1 3 { /j exch def j i gt { exit } if i j } for } for ]",
        "[1 1 2 1 2 2 3 1 3 2 3 3]")]
    // forall の中の exit
    [InlineData("0 [1 2 3 4] { dup 3 eq { pop exit } if add } forall", "3")]
    // ifelse の奥深くからの exit
    [InlineData("0 { 1 add dup 3 lt { } { true { { exit } exec } if } ifelse } loop", "3")]
    public void ExitLeavesOnlyInnermostLoop(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Theory]
    [InlineData("exit", "invalidexit", "exit")]
    [InlineData("{ exit } exec", "invalidexit", "exit")]
    [InlineData("1 { 2 } if", "typecheck", "if")]
    [InlineData("true 1 if", "typecheck", "if")]
    [InlineData("true { } ifelse", "stackunderflow", "ifelse")]
    [InlineData("true 1 { } ifelse", "typecheck", "ifelse")]
    [InlineData("-1 { } repeat", "rangecheck", "repeat")]
    [InlineData("1.5 { } repeat", "typecheck", "repeat")]
    [InlineData("(a) 1 2 { } for", "typecheck", "for")]
    [InlineData("exec", "stackunderflow", "exec")]
    [InlineData("3 { nosuchop } repeat", "undefined", "nosuchop")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }

    [Fact]
    public void ErrorInsideLoopUnwindsExecutionStack()
    {
        var interp = new PsInterpreter();
        Assert.Throws<PsException>(() => interp.Execute("0 { 1 add dup 3 eq { 0 0 div } if } loop"));
        Assert.Equal(0, interp.Execution.Count);

        // エラー後も同じインタプリタで実行を続けられる
        interp.Operands.Clear();
        interp.Execute("2 3 add");
        Assert.Equal("5", Ps.Format(interp));
    }

    [Fact]
    public void LongLoopsDoNotUseNativeRecursion()
    {
        Assert.Equal("100000", Ps.Eval("0 100000 { 1 add } repeat"));
        Assert.Equal("100000", Ps.Eval("0 1 1 100000 { pop 1 add } for"));
    }

    [Fact]
    public void ForLoopControlVariableIsIntegerOnlyWhenInitialAndIncrementAre()
    {
        var interp = Ps.Run("1 1 2 { } for 1.0 1 2 { } for");
        Assert.IsType<PsInt>(interp.Operands[3]);
        Assert.IsType<PsReal>(interp.Operands[0]);
    }
}

/// <summary>プロシージャ定義・変数代入・ループを組み合わせたスクリプトの総合テスト。</summary>
public class ScriptTests
{
    private const string RecursiveFactorial = """
        % 再帰版: n fact -> n!
        /fact {
            dup 1 le
            { pop 1 }
            { dup 1 sub fact mul }
            ifelse
        } def
        """;

    private const string IterativeFactorial = """
        % for ループと変数代入による反復版
        /factorial {
            /n exch def
            /result 1 def
            1 1 n { /result exch result mul def } for
            result
        } def
        """;

    private const string LocalDictFactorial = """
        % ローカル辞書（begin/end）を使った再帰版
        /fact2 {
            1 dict begin
                /n exch def
                n 1 le { 1 } { n 1 sub fact2 n mul } ifelse
            end
        } def
        """;

    private const string IterativeFibonacci = """
        % (a b) -> (b a+b) を n 回繰り返して F(n) を得る
        /fib {
            /n exch def
            0 1
            n { exch 1 index add } repeat
            pop
        } def
        """;

    private const string RecursiveFibonacci = """
        /fibr {
            dup 2 lt
            { }
            { dup 1 sub fibr exch 2 sub fibr add }
            ifelse
        } def
        """;

    [Theory]
    [InlineData("0 fact", 1)]
    [InlineData("1 fact", 1)]
    [InlineData("5 fact", 120)]
    [InlineData("10 fact", 3628800)]
    [InlineData("12 fact", 479001600)]
    public void RecursiveFactorialComputesResult(string call, int expected)
    {
        Assert.Equal(expected.ToString(), Ps.Eval(RecursiveFactorial + "\n" + call));
    }

    [Fact]
    public void FactorialPromotesToRealOnOverflow()
    {
        var interp = Ps.Run(RecursiveFactorial + "\n13 fact");
        var result = Assert.IsType<PsReal>(Assert.Single(interp.Operands));
        Assert.Equal(6227020800.0, result.Value, precision: 4);
    }

    [Fact]
    public void IterativeFactorialUsesVariablesAndForLoop()
    {
        Assert.Equal("1 120 3628800", Ps.Eval(IterativeFactorial + "\n0 factorial 5 factorial 10 factorial"));
    }

    [Fact]
    public void FactorialWithLocalDictionaries()
    {
        var interp = Ps.Run(LocalDictFactorial + "\n6 fact2");
        Assert.Equal("720", Ps.Format(interp));
        Assert.Equal(DictionaryStack.PermanentCount, interp.Dictionaries.Count);
    }

    [Theory]
    [InlineData("0 fib", "0")]
    [InlineData("1 fib", "1")]
    [InlineData("10 fib", "55")]
    [InlineData("30 fib", "832040")]
    [InlineData("15 fibr", "610")]
    [InlineData("10 fibr 10 fib eq", "true")]
    public void Fibonacci(string call, string expected)
    {
        Assert.Equal(expected, Ps.Eval(IterativeFibonacci + RecursiveFibonacci + "\n" + call));
    }

    [Fact]
    public void FibonacciSequenceIntoArray()
    {
        Assert.Equal(
            "[0 1 1 2 3 5 8 13 21 34 55 89 144 233 377 610 987 1597 2584 4181]",
            Ps.Eval("[ 0 1 18 { 2 copy add } repeat ]"));
    }

    [Fact]
    public void FirstFibonacciAboveThousandWithLoopAndExit()
    {
        Assert.Equal("1597", Ps.Eval("0 1 { dup 1000 gt { exit } if exch 1 index add } loop exch pop"));
    }

    [Fact]
    public void SumOfFactorialsWithNestedProcedures()
    {
        // 1! + 2! + ... + 6! = 873
        Assert.Equal("873", Ps.Eval(IterativeFactorial + "\n0 1 1 6 { factorial add } for"));
    }
}
