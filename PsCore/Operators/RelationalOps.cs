using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Operators;

/// <summary>比較・論理演算: eq ne gt ge lt le and or not xor true false</summary>
public static class RelationalOps
{
    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("eq", 2, i => Equality(i, negate: false));
        interp.RegisterOperator("ne", 2, i => Equality(i, negate: true));
        interp.RegisterOperator("gt", 2, i => Compare(i, c => c > 0));
        interp.RegisterOperator("ge", 2, i => Compare(i, c => c >= 0));
        interp.RegisterOperator("lt", 2, i => Compare(i, c => c < 0));
        interp.RegisterOperator("le", 2, i => Compare(i, c => c <= 0));
        interp.RegisterOperator("and", 2, i => Logical(i, (a, b) => a & b, (a, b) => a & b));
        interp.RegisterOperator("or", 2, i => Logical(i, (a, b) => a | b, (a, b) => a | b));
        interp.RegisterOperator("xor", 2, i => Logical(i, (a, b) => a ^ b, (a, b) => a ^ b));
        interp.RegisterOperator("not", 1, Not);
        interp.RegisterOperator("bitshift", 2, BitShift);
        interp.RegisterOperator("true", 0, i => i.Operands.Push(true));
        interp.RegisterOperator("false", 0, i => i.Operands.Push(false));
    }

    /// <summary>
    /// PostScript の <c>eq</c> の意味での等価性。数値は値で、文字列と名前は内容で比較し、
    /// それ以外の composite object は同一実体かどうかで比較する。実行属性は無視する。
    /// </summary>
    public static bool PsEquals(PsObject a, PsObject b) => PsKeyComparer.Instance.Equals(a, b);

    private static void Equality(PsInterpreter i, bool negate)
    {
        var ops = i.Operands;
        ops.EnsureCount(2);
        var equal = PsEquals(ops.Peek(1), ops.Peek(0));
        ops.Discard(2);
        ops.Push(equal != negate);
    }

    private static void Compare(PsInterpreter i, Func<int, bool> predicate)
    {
        var ops = i.Operands;
        ops.EnsureCount(2);
        var comparison = (ops.Peek(1), ops.Peek(0)) switch
        {
            (PsString a, PsString b) => ((ReadOnlySpan<byte>)a.AsSpan()).SequenceCompareTo(b.AsSpan()),
            _ => ops.PeekNumber(1).CompareTo(ops.PeekNumber(0)),
        };
        ops.Discard(2);
        ops.Push(predicate(comparison));
    }

    private static void Logical(PsInterpreter i, Func<bool, bool, bool> boolOp, Func<int, int, int> intOp)
    {
        var ops = i.Operands;
        ops.EnsureCount(2);
        PsObject result = (ops.Peek(1), ops.Peek(0)) switch
        {
            (PsBool a, PsBool b) => PsBool.Of(boolOp(a.Value, b.Value)),
            (PsInt a, PsInt b) => new PsInt(intOp(a.Value, b.Value)),
            _ => throw PsException.TypeCheck("expected two booleans or two integers"),
        };
        ops.Discard(2);
        ops.Push(result);
    }

    /// <summary>
    /// <c>int1 shift bitshift → int2</c>: shift が正なら左へ、負なら右へずらす（32 ビット。右は符号を広げない＝PLRM の論理シフト）。
    /// </summary>
    private static void BitShift(PsInterpreter i)
    {
        var ops = i.Operands;
        var shift = ops.Peek<PsInt>(0).Value;
        var value = (uint)ops.Peek<PsInt>(1).Value;
        ops.Discard(2);
        var result = shift >= 32 || shift <= -32 ? 0u : shift >= 0 ? value << shift : value >> -shift;
        ops.Push((int)result);
    }

    private static void Not(PsInterpreter i)
    {
        PsObject result = i.Operands.Peek() switch
        {
            PsBool b => PsBool.Of(!b.Value),
            PsInt n => new PsInt(~n.Value),
            _ => throw PsException.TypeCheck("expected boolean or integer"),
        };
        i.Operands.Pop();
        i.Operands.Push(result);
    }
}
