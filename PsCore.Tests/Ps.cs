using PsCore.Engine;

namespace PsCore.Tests;

/// <summary>テスト用ヘルパー。PostScript を実行してオペランドスタックを文字列として取り出す。</summary>
internal static class Ps
{
    public static PsInterpreter Run(string source)
    {
        var interp = new PsInterpreter();
        interp.Execute(source);
        return interp;
    }

    /// <summary>実行後のオペランドスタックをボトムからトップの順に空白区切りで返す（例: <c>"1 2.5 /a (s)"</c>）。</summary>
    public static string Eval(string source) => Format(Run(source));

    public static string Format(PsInterpreter interp) => string.Join(" ", interp.Operands.Select(o => o.ToString()));

    /// <summary>実行して数値 1 つだけが残ることを確認し、その値を返す。</summary>
    public static double EvalNumber(string source)
    {
        var interp = Run(source);
        Assert.Equal(1, interp.Operands.Count);
        return interp.Operands.PopNumber();
    }

    /// <summary>実行が PostScript エラーになることを確認し、例外を返す。</summary>
    public static PsException Error(string source, string expectedError, string? expectedOperator = null)
    {
        var interp = new PsInterpreter();
        var ex = Assert.Throws<PsException>(() => interp.Execute(source));
        Assert.Equal(expectedError, ex.ErrorName);
        if (expectedOperator is not null)
        {
            Assert.Equal(expectedOperator, ex.OperatorName);
        }

        Assert.Equal(0, interp.Execution.Count);
        return ex;
    }
}
