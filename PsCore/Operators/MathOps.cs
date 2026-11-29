using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Operators;

/// <summary>
/// 算術演算: add sub mul div idiv mod abs neg sqrt sin cos atan rand srand
/// 整数同士の演算は整数で行い、32 ビットを超えた場合は実数に昇格する。三角関数は度数法。
/// </summary>
public static class MathOps
{
    private const int RandModulus = int.MaxValue; // 2^31 - 1
    private const long RandMultiplier = 16807;

    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("add", 2, i => Binary(i, (a, b) => a + b, (a, b) => a + b));
        interp.RegisterOperator("sub", 2, i => Binary(i, (a, b) => a - b, (a, b) => a - b));
        interp.RegisterOperator("mul", 2, i => Binary(i, (a, b) => a * b, (a, b) => a * b));
        interp.RegisterOperator("div", 2, Div);
        interp.RegisterOperator("idiv", 2, i => IntegerBinary(i, (a, b) => a / b));
        interp.RegisterOperator("mod", 2, i => IntegerBinary(i, (a, b) => a % b));
        interp.RegisterOperator("abs", 1, i => Unary(i, Math.Abs, Math.Abs));
        interp.RegisterOperator("neg", 1, i => Unary(i, a => -a, a => -a));
        interp.RegisterOperator("sqrt", 1, Sqrt);
        interp.RegisterOperator("sin", 1, i => RealUnary(i, d => double.SinPi(d / 180)));
        interp.RegisterOperator("cos", 1, i => RealUnary(i, d => double.CosPi(d / 180)));
        interp.RegisterOperator("atan", 2, Atan);
        interp.RegisterOperator("rand", 0, Rand);
        interp.RegisterOperator("srand", 1, Srand);
        interp.RegisterOperator("rrand", 0, i => i.Operands.Push(i.RandomSeed));
        // 整数はそのまま、実数は実数のまま丸める（PLRM: 結果の型はオペランドと同じ）
        interp.RegisterOperator("floor", 1, i => Unary(i, a => a, Math.Floor));
        interp.RegisterOperator("ceiling", 1, i => Unary(i, a => a, Math.Ceiling));
        interp.RegisterOperator("round", 1, i => Unary(i, a => a, a => Math.Floor(a + 0.5)));   // .5 は大きい方へ
        interp.RegisterOperator("truncate", 1, i => Unary(i, a => a, Math.Truncate));
        interp.RegisterOperator("exp", 2, Exp);
        interp.RegisterOperator("ln", 1, i => Logarithm(i, Math.Log));
        interp.RegisterOperator("log", 1, i => Logarithm(i, Math.Log10));
    }

    /// <summary><c>base exponent exp → real</c>。負の底に整数でない指数は undefinedresult。</summary>
    private static void Exp(PsInterpreter i)
    {
        var ops = i.Operands;
        var exponent = ops.PeekNumber(0);
        var @base = ops.PeekNumber(1);
        var result = Math.Pow(@base, exponent);
        if (double.IsNaN(result) || double.IsInfinity(result))
        {
            throw PsException.UndefinedResult();
        }

        ops.Discard(2);
        ops.Push(result);
    }

    /// <summary><c>num ln|log → real</c>。0 以下は rangecheck。</summary>
    private static void Logarithm(PsInterpreter i, Func<double, double> log)
    {
        var value = i.Operands.PeekNumber();
        if (value <= 0)
        {
            throw PsException.RangeCheck("logarithm of a non-positive number");
        }

        i.Operands.Pop();
        i.Operands.Push(log(value));
    }

    /// <summary>整数範囲に収まれば <see cref="PsInt"/>、収まらなければ <see cref="PsReal"/>。</summary>
    internal static PsObject Number(long value) =>
        value is >= int.MinValue and <= int.MaxValue ? new PsInt((int)value) : new PsReal(value);

    private static void Binary(PsInterpreter i, Func<long, long, long> intOp, Func<double, double, double> realOp)
    {
        var ops = i.Operands;
        ops.EnsureCount(2);
        PsObject result = (ops.Peek(1), ops.Peek(0)) is (PsInt a, PsInt b)
            ? Number(intOp(a.Value, b.Value))
            : new PsReal(realOp(ops.PeekNumber(1), ops.PeekNumber(0)));
        ops.Discard(2);
        ops.Push(result);
    }

    private static void IntegerBinary(PsInterpreter i, Func<long, long, long> op)
    {
        var ops = i.Operands;
        var b = ops.Peek<PsInt>(0).Value;
        var a = ops.Peek<PsInt>(1).Value;
        if (b == 0)
        {
            throw PsException.UndefinedResult();
        }

        ops.Discard(2);
        ops.Push(Number(op(a, b)));
    }

    private static void Unary(PsInterpreter i, Func<long, long> intOp, Func<double, double> realOp)
    {
        var ops = i.Operands;
        PsObject result = ops.Peek() is PsInt a ? Number(intOp(a.Value)) : new PsReal(realOp(ops.PeekNumber()));
        ops.Pop();
        ops.Push(result);
    }

    private static void RealUnary(PsInterpreter i, Func<double, double> op)
    {
        var value = i.Operands.PopNumber();
        i.Operands.Push(op(value));
    }

    private static void Div(PsInterpreter i)
    {
        var ops = i.Operands;
        var b = ops.PeekNumber(0);
        var a = ops.PeekNumber(1);
        if (b == 0)
        {
            throw PsException.UndefinedResult();
        }

        ops.Discard(2);
        ops.Push(a / b);
    }

    private static void Sqrt(PsInterpreter i)
    {
        var value = i.Operands.PeekNumber();
        if (value < 0)
        {
            throw PsException.RangeCheck();
        }

        i.Operands.Pop();
        i.Operands.Push(Math.Sqrt(value));
    }

    /// <summary><c>num den atan → angle</c>。結果は 0 以上 360 未満の度数。</summary>
    private static void Atan(PsInterpreter i)
    {
        var ops = i.Operands;
        var den = ops.PeekNumber(0);
        var num = ops.PeekNumber(1);
        if (num == 0 && den == 0)
        {
            throw PsException.UndefinedResult();
        }

        var degrees = Math.Atan2(num, den) * 180 / Math.PI;
        if (degrees < 0)
        {
            degrees += 360;
        }

        ops.Discard(2);
        ops.Push(degrees);
    }

    private static void Rand(PsInterpreter i)
    {
        var next = (int)(i.RandomSeed * RandMultiplier % RandModulus);
        i.RandomSeed = next;
        i.Operands.Push(next);
    }

    private static void Srand(PsInterpreter i)
    {
        var seed = i.Operands.PopInt();
        // Park–Miller 法の状態は 1..2^31-2 でなければならないため正規化する
        var normalized = (int)(((long)seed % RandModulus + RandModulus) % RandModulus);
        i.RandomSeed = normalized == 0 ? 1 : normalized;
    }
}
