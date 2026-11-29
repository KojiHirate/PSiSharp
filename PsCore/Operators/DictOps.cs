using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Operators;

/// <summary>
/// 辞書操作: dict length maxlength begin end def load store get put known where（および Level 2 の &lt;&lt; &gt;&gt;）。
/// <c>length</c>, <c>get</c>, <c>put</c> は配列・文字列にも対応する多相オペレータ。
/// </summary>
public static class DictOps
{
    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("dict", 1, Dict);
        interp.RegisterOperator("length", 1, Length);
        interp.RegisterOperator("maxlength", 1, i => i.Operands.Push(PopDict(i).MaxLength));
        interp.RegisterOperator("begin", 1, i => i.Dictionaries.Begin(PopDict(i)));
        interp.RegisterOperator("end", 0, i => i.Dictionaries.End());
        interp.RegisterOperator("def", 2, Def);
        interp.RegisterOperator("load", 1, Load);
        interp.RegisterOperator("store", 2, Store);
        interp.RegisterOperator("get", 2, Get);
        interp.RegisterOperator("put", 3, Put);
        interp.RegisterOperator("known", 2, Known);
        interp.RegisterOperator("undef", 2, Undef);
        interp.RegisterOperator("currentdict", 0, i => i.Operands.Push(i.Dictionaries.Current));
        interp.RegisterOperator("countdictstack", 0, i => i.Operands.Push(i.Dictionaries.Count));
        interp.RegisterOperator("dictstack", 1, DictStack);
        interp.RegisterOperator("cleardictstack", 0, i => i.Dictionaries.Reset());
        interp.RegisterOperator("where", 1, Where);
        interp.RegisterOperator("<<", 0, i => i.Operands.Push(PsMark.Instance));
        interp.RegisterOperator(">>", 0, EndDictLiteral);
    }

    private static void Dict(PsInterpreter i)
    {
        var size = i.Operands.Peek<PsInt>().Value;
        if (size < 0)
        {
            throw PsException.RangeCheck();
        }

        i.Operands.Pop();
        i.Operands.Push(new PsDict(size));
    }

    private static void Length(PsInterpreter i)
    {
        var length = i.Operands.Peek() switch
        {
            PsArray a => a.Length,
            PsString s => s.Length,
            PsDict d => d.Count,
            PsFont f => FontOps.ToDict(f).Count,
            PsName n => System.Text.Encoding.Latin1.GetByteCount(n.Name),
            _ => throw PsException.TypeCheck(),
        };
        i.Operands.Pop();
        i.Operands.Push(length);
    }

    private static void Def(PsInterpreter i)
    {
        var ops = i.Operands;
        ops.EnsureCount(2);
        var value = ops.Peek(0);
        var key = ops.Peek(1);
        ops.Discard(2);
        i.Dictionaries.Define(key, value);
    }

    private static void Load(PsInterpreter i)
    {
        var key = i.Operands.Peek();
        if (!i.Dictionaries.TryLookup(key, out var value))
        {
            throw new PsException("undefined", detail: $"key: {key}");
        }

        i.Operands.Pop();
        i.Operands.Push(value);
    }

    private static void Store(PsInterpreter i)
    {
        var ops = i.Operands;
        ops.EnsureCount(2);
        var value = ops.Peek(0);
        var key = ops.Peek(1);
        ops.Discard(2);
        i.Dictionaries.Store(key, value);
    }

    /// <summary><c>array index get</c> / <c>dict key get</c> / <c>string index get</c></summary>
    private static void Get(PsInterpreter i)
    {
        var ops = i.Operands;
        ops.EnsureCount(2);
        var key = ops.Peek(0);
        PsObject result = ops.Peek(1) switch
        {
            PsArray a => a[CheckIndex(key, a.Length)],
            PsString s => new PsInt(s[CheckIndex(key, s.Length)]),
            PsDict d => d.TryGet(key, out var v) ? v : throw new PsException("undefined", detail: $"key: {key}"),
            PsFont f => FontOps.ToDict(f).TryGet(key, out var fv) ? fv : throw new PsException("undefined", detail: $"key: {key}"),
            _ => throw PsException.TypeCheck(),
        };
        ops.Discard(2);
        ops.Push(result);
    }

    /// <summary><c>array index any put</c> / <c>dict key any put</c> / <c>string index int put</c></summary>
    private static void Put(PsInterpreter i)
    {
        var ops = i.Operands;
        ops.EnsureCount(3);
        var value = ops.Peek(0);
        var key = ops.Peek(1);
        switch (ops.Peek(2))
        {
            case PsArray a:
                a[CheckIndex(key, a.Length)] = value;
                break;
            case PsString s:
                var index = CheckIndex(key, s.Length);
                var b = value as PsInt ?? throw PsException.TypeCheck();
                if (b.Value is < 0 or > 255)
                {
                    throw PsException.RangeCheck();
                }

                s[index] = (byte)b.Value;
                break;
            case PsDict d:
                d.Put(key, value);
                break;
            default:
                throw PsException.TypeCheck();
        }

        ops.Discard(3);
    }

    private static void Known(PsInterpreter i)
    {
        var ops = i.Operands;
        var key = ops.Peek(0);
        var dict = AsDict(ops.Peek(1)) ?? throw PsException.TypeCheck("known needs a dictionary");
        ops.Discard(2);
        ops.Push(dict.ContainsKey(key));
    }

    /// <summary>
    /// <c>array dictstack → subarray</c>: 辞書スタックの辞書をボトムからトップの順に配列の先頭に書き込み、
    /// 書き込んだ部分（配列とバッファを共有）を返す。配列が短ければ rangecheck。
    /// </summary>
    private static void DictStack(PsInterpreter i)
    {
        var array = i.Operands.Peek<PsArray>();
        var dicts = i.Dictionaries.ToArray();
        if (array.Length < dicts.Length)
        {
            throw PsException.RangeCheck($"array is too short for {dicts.Length} dictionaries");
        }

        i.Operands.Pop();
        array.SetRange(0, dicts);
        i.Operands.Push(array.Subarray(0, dicts.Length));
    }

    /// <summary>
    /// <c>dict key undef</c>: 辞書からキーを取り除く。キーが無くてもエラーにしない（Level 2）。
    /// 取り除いた定義は save / restore の対象（restore で元に戻る）。
    /// </summary>
    private static void Undef(PsInterpreter i)
    {
        var ops = i.Operands;
        var key = ops.Peek(0);
        var dict = ops.Peek<PsDict>(1);
        ops.Discard(2);
        dict.Remove(key);
    }

    /// <summary><c>key where → dict true</c> または <c>false</c></summary>
    private static void Where(PsInterpreter i)
    {
        var dict = i.Dictionaries.Where(i.Operands.Pop());
        if (dict is not null)
        {
            i.Operands.Push(dict);
            i.Operands.Push(true);
        }
        else
        {
            i.Operands.Push(false);
        }
    }

    /// <summary><c>mark key1 value1 … keyn valuen &gt;&gt; → dict</c></summary>
    private static void EndDictLiteral(PsInterpreter i)
    {
        var ops = i.Operands;
        var count = ops.CountToMark();
        if (count % 2 != 0)
        {
            throw PsException.RangeCheck("odd number of elements in dictionary literal");
        }

        var items = ops.PopTop(count);
        ops.Pop(); // mark
        var dict = new PsDict(count / 2);
        for (var k = 0; k < count; k += 2)
        {
            dict.Put(items[k], items[k + 1]);
        }

        ops.Push(dict);
    }

    /// <summary>辞書として読めるオブジェクト（辞書、またはフォント＝読み取り用の辞書）。</summary>
    internal static PsDict? AsDict(PsObject obj) => obj switch
    {
        PsDict d => d,
        PsFont f => FontOps.ToDict(f),
        _ => null,
    };

    private static PsDict PopDict(PsInterpreter i)
    {
        var dict = AsDict(i.Operands.Peek()) ?? throw PsException.TypeCheck("a dictionary is required");
        i.Operands.Pop();
        return dict;
    }

    internal static int CheckIndex(PsObject index, int length)
    {
        var n = index as PsInt ?? throw PsException.TypeCheck("index must be an integer");
        return n.Value >= 0 && n.Value < length ? n.Value : throw PsException.RangeCheck();
    }
}
