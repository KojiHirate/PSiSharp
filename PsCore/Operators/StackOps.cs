using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Operators;

/// <summary>オペランドスタック操作: pop exch dup copy index roll clear count mark cleartomark counttomark</summary>
public static class StackOps
{
    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("pop", 1, Pop);
        interp.RegisterOperator("exch", 2, Exch);
        interp.RegisterOperator("dup", 1, Dup);
        interp.RegisterOperator("copy", 1, Copy);
        interp.RegisterOperator("index", 1, Index);
        interp.RegisterOperator("roll", 2, Roll);
        interp.RegisterOperator("clear", 0, i => i.Operands.Clear());
        interp.RegisterOperator("count", 0, i => i.Operands.Push(i.Operands.Count));
        interp.RegisterOperator("mark", 0, i => i.Operands.Push(PsMark.Instance));
        interp.RegisterOperator("cleartomark", 0, i => i.Operands.ClearToMark());
        interp.RegisterOperator("counttomark", 0, i => i.Operands.Push(i.Operands.CountToMark()));
    }

    private static void Pop(PsInterpreter i) => i.Operands.Pop();

    private static void Exch(PsInterpreter i) => i.Operands.Roll(2, 1);

    private static void Dup(PsInterpreter i) => i.Operands.Push(i.Operands.Peek());

    /// <summary>
    /// <c>any1 … anyn n copy</c>、または composite 形式:
    /// <c>array1 array2 copy → subarray2</c> / <c>string1 string2 copy → substring2</c> / <c>dict1 dict2 copy → dict2</c>。
    /// 配列・文字列は 2 番目の先頭に上書きし、書き込んだ範囲の部分配列・部分文字列（2 番目とバッファ共有）を返す。
    /// </summary>
    private static void Copy(PsInterpreter i)
    {
        var top = i.Operands.Peek(0);
        if (top is not PsInt count)
        {
            CopyComposite(i, top);
            return;
        }

        var n = count.Value;
        if (n < 0)
        {
            throw PsException.RangeCheck();
        }

        i.Operands.EnsureCount(n + 1);
        i.Operands.Pop();
        i.Operands.Copy(n);
    }

    private static void CopyComposite(PsInterpreter i, PsObject destination)
    {
        // トップがどの形式にも当てはまらなければ、2 番目のオペランドを見る前に typecheck
        if (destination is not (PsArray or PsString or PsDict))
        {
            throw PsException.TypeCheck("expected int, or two arrays, strings or dictionaries");
        }

        PsObject result = (i.Operands.Peek(1), destination) switch
        {
            (PsArray src, PsArray dst) when src.Length <= dst.Length => CopyArray(src, dst),
            (PsString src, PsString dst) when src.Length <= dst.Length => CopyString(src, dst),
            (PsDict src, PsDict dst) => CopyDict(src, dst),
            (PsFont src, PsDict dst) => CopyDict(FontOps.ToDict(src), dst),   // フォントは辞書として複製できる
            (PsArray, PsArray) or (PsString, PsString) => throw PsException.RangeCheck("destination is too small"),
            _ => throw PsException.TypeCheck("expected int, or two arrays, strings or dictionaries"),
        };
        i.Operands.Discard(2);
        i.Operands.Push(result);
    }

    private static PsArray CopyArray(PsArray src, PsArray dst)
    {
        dst.SetRange(0, src.AsSpan());
        return dst.Subarray(0, src.Length);
    }

    private static PsString CopyString(PsString src, PsString dst)
    {
        src.AsSpan().CopyTo(dst.AsSpan());
        return dst.Substring(0, src.Length);
    }

    private static PsDict CopyDict(PsDict src, PsDict dst)
    {
        foreach (var (key, value) in src.Entries.ToArray())
        {
            dst.Put(key, value);
        }

        return dst;
    }

    /// <summary><c>anyn … any0 n index → anyn … any0 anyn</c></summary>
    private static void Index(PsInterpreter i)
    {
        var n = i.Operands.Peek<PsInt>().Value;
        if (n < 0)
        {
            throw PsException.RangeCheck();
        }

        var target = i.Operands.Peek(n + 1);
        i.Operands.Pop();
        i.Operands.Push(target);
    }

    /// <summary><c>any(n-1) … any0 n j roll</c></summary>
    private static void Roll(PsInterpreter i)
    {
        var j = i.Operands.Peek<PsInt>(0).Value;
        var n = i.Operands.Peek<PsInt>(1).Value;
        if (n < 0)
        {
            throw PsException.RangeCheck();
        }

        i.Operands.EnsureCount(n + 2);
        i.Operands.Discard(2);
        i.Operands.Roll(n, j);
    }
}
