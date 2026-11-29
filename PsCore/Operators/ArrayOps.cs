using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Operators;

/// <summary>配列操作: array [ ] aload astore forall</summary>
public static class ArrayOps
{
    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("array", 1, Array);
        interp.RegisterOperator("[", 0, i => i.Operands.Push(PsMark.Instance));
        interp.RegisterOperator("]", 0, EndArray);
        interp.RegisterOperator("aload", 1, Aload);
        interp.RegisterOperator("astore", 1, Astore);
        interp.RegisterOperator("forall", 2, Forall);
        interp.RegisterOperator("packedarray", 1, PackedArray);
        // パック配列は普通の配列として扱う（setpacking は記録するだけ）
        interp.RegisterOperator("setpacking", 1, i => i.Packing = i.Operands.Pop<PsBool>().Value);
        interp.RegisterOperator("currentpacking", 0, i => i.Operands.Push(i.Packing));
    }

    /// <summary><c>any0 … anyn−1 n packedarray → packedarray</c>（PSiSharp では普通のリテラル配列）。</summary>
    private static void PackedArray(PsInterpreter i)
    {
        var ops = i.Operands;
        var count = ops.Peek<PsInt>().Value;
        if (count < 0)
        {
            throw PsException.RangeCheck("count must not be negative");
        }

        ops.EnsureCount(count + 1);
        ops.Pop();
        ops.Push(new PsArray(ops.PopTop(count)));
    }

    /// <summary><c>n array → array</c>（要素は null で初期化）</summary>
    private static void Array(PsInterpreter i)
    {
        var size = i.Operands.Peek<PsInt>().Value;
        if (size < 0)
        {
            throw PsException.RangeCheck();
        }

        i.Operands.Pop();
        var items = new PsObject[size];
        System.Array.Fill(items, PsNull.Instance);
        i.Operands.Push(new PsArray(items));
    }

    /// <summary><c>mark obj0 … objn-1 ] → array</c></summary>
    private static void EndArray(PsInterpreter i)
    {
        var ops = i.Operands;
        var items = ops.PopTop(ops.CountToMark());
        ops.Pop(); // mark
        ops.Push(new PsArray(items));
    }

    /// <summary><c>array aload → any0 … anyn-1 array</c></summary>
    private static void Aload(PsInterpreter i)
    {
        var array = i.Operands.Pop<PsArray>();
        foreach (var item in array.Items)
        {
            i.Operands.Push(item);
        }

        i.Operands.Push(array);
    }

    /// <summary><c>any0 … anyn-1 array astore → array</c></summary>
    private static void Astore(PsInterpreter i)
    {
        var array = i.Operands.Peek<PsArray>();
        i.Operands.EnsureCount(array.Length + 1);
        i.Operands.Pop();
        var values = i.Operands.PopTop(array.Length);
        array.SetRange(0, values);
        i.Operands.Push(array);
    }

    /// <summary><c>array|dict|string proc forall</c></summary>
    private static void Forall(PsInterpreter i)
    {
        var ops = i.Operands;
        var proc = ops.Peek<PsArray>(0);
        var frame = new ForallFrame(ops.Peek(1) is PsFont font ? FontOps.ToDict(font) : ops.Peek(1), proc);
        ops.Discard(2);
        i.Execution.Push(frame);
    }
}
