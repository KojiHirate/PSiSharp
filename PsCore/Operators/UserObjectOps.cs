using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Operators;

/// <summary>
/// ユーザーオブジェクト: <c>defineuserobject</c> <c>execuserobject</c> <c>undefineuserobject</c>。
/// <para>
/// 番号で引くオブジェクトの表は userdict の /UserObjects（配列）。<c>defineuserobject</c> は表が無いか小さければ
/// 大きな配列を作って中身を写し、userdict に定義し直す（大きさは「番号 + 1」と「今の大きさ + 10」の大きい方。Ghostscript と同じ）。
/// 表が無ければ <c>execuserobject</c> / <c>undefineuserobject</c> は undefined、番号が範囲外なら rangecheck（Ghostscript と同じ）。
/// </para>
/// </summary>
public static class UserObjectOps
{
    private static readonly PsName UserObjects = PsName.Literal("UserObjects");

    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("defineuserobject", 2, DefineUserObject);
        interp.RegisterOperator("execuserobject", 1, i =>
        {
            var obj = Lookup(i, i.Operands.Peek<PsInt>().Value);
            i.Operands.Pop();
            i.ExecuteDirect(obj);
        });
        interp.RegisterOperator("undefineuserobject", 1, i =>
        {
            var index = i.Operands.Peek<PsInt>().Value;
            var table = Table(i, index);
            i.Operands.Pop();
            table[index] = PsNull.Instance;
        });
    }

    /// <summary><c>index any defineuserobject</c></summary>
    private static void DefineUserObject(PsInterpreter i)
    {
        var ops = i.Operands;
        var index = ops.Peek<PsInt>(1).Value;
        if (index < 0)
        {
            throw PsException.RangeCheck("the user object index must not be negative");
        }

        var value = ops.Peek(0);
        var userdict = i.Dictionaries.UserDict;
        var table = userdict.TryGet(UserObjects, out var existing) && existing is PsArray array ? array : null;
        ops.Discard(2);
        if (table is null || index >= table.Length)
        {
            var length = Math.Max(index + 1, (table?.Length ?? 0) + 10);
            var grown = new PsObject[length];
            Array.Fill(grown, PsNull.Instance);
            table?.AsSpan().CopyTo(grown);
            table = new PsArray(grown);
            userdict.Put(UserObjects, table);
        }

        table[index] = value;
    }

    /// <summary>表（userdict の /UserObjects）。無ければ undefined、番号が範囲外なら rangecheck。</summary>
    private static PsArray Table(PsInterpreter i, int index)
    {
        if (!i.Dictionaries.TryLookup(UserObjects, out var found) || found is not PsArray table)
        {
            throw new PsException("undefined", detail: "UserObjects is not defined");
        }

        if (index < 0 || index >= table.Length)
        {
            throw PsException.RangeCheck("the user object index is out of range");
        }

        return table;
    }

    private static PsObject Lookup(PsInterpreter i, int index) => Table(i, index)[index];
}
