using System.Collections;
using PsCore.Types;

namespace PsCore.Engine;

/// <summary>
/// オペランドスタック。インデックスは常に「トップからの深さ」（0 = トップ）で指定する。
/// 型付き Pop は型チェックに失敗した場合スタックを変更しない（PostScript のエラー時の挙動に合わせる）。
/// </summary>
public sealed class OperandStack : IEnumerable<PsObject>
{
    private readonly List<PsObject> items = [];

    public int Count => items.Count;

    /// <summary>トップからの深さで要素を参照する（0 = トップ）。</summary>
    public PsObject this[int depth] => Peek(depth);

    public void Push(PsObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        items.Add(obj);
    }

    public void Push(int value) => Push(new PsInt(value));

    public void Push(double value) => Push(new PsReal(value));

    public void Push(bool value) => Push(PsBool.Of(value));

    public PsObject Pop()
    {
        EnsureCount(1);
        var top = items[^1];
        items.RemoveAt(items.Count - 1);
        return top;
    }

    public PsObject Peek(int depth = 0)
    {
        if (depth < 0)
        {
            throw PsException.RangeCheck();
        }

        EnsureCount(depth + 1);
        return items[items.Count - 1 - depth];
    }

    /// <summary>深さ <paramref name="depth"/> の要素が型 <typeparamref name="T"/> であることを確認して返す（取り除かない）。</summary>
    public T Peek<T>(int depth = 0) where T : PsObject =>
        Peek(depth) as T ?? throw PsException.TypeCheck($"expected {typeof(T).Name}, got {Peek(depth).TypeName}");

    public T Pop<T>() where T : PsObject
    {
        var top = Peek<T>();
        items.RemoveAt(items.Count - 1);
        return top;
    }

    public int PopInt() => Pop<PsInt>().Value;

    public bool PopBool() => Pop<PsBool>().Value;

    /// <summary>整数または実数を double として取り出す。</summary>
    public double PopNumber()
    {
        var value = PeekNumber();
        items.RemoveAt(items.Count - 1);
        return value;
    }

    public double PeekNumber(int depth = 0) => Peek(depth) switch
    {
        PsInt i => i.Value,
        PsReal r => r.Value,
        var other => throw PsException.TypeCheck($"expected number, got {other.TypeName}"),
    };

    /// <summary>
    /// トップ <paramref name="count"/> 個がすべて数値であることを確認してから取り除き、ボトム→トップの順で返す。
    /// 型チェックに失敗した場合スタックは変更しない。
    /// </summary>
    public double[] PopNumbers(int count)
    {
        EnsureCount(count);
        var values = new double[count];
        for (var i = 0; i < count; i++)
        {
            values[i] = PeekNumber(count - 1 - i);
        }

        Discard(count);
        return values;
    }

    /// <summary>スタック上に少なくとも <paramref name="count"/> 個の要素があることを確認する。</summary>
    public void EnsureCount(int count)
    {
        if (items.Count < count)
        {
            throw PsException.StackUnderflow();
        }
    }

    /// <summary>トップから <paramref name="count"/> 個の要素を取り除く。</summary>
    public void Discard(int count)
    {
        EnsureCount(count);
        items.RemoveRange(items.Count - count, count);
    }

    public void Clear() => items.Clear();

    /// <summary>トップから <paramref name="count"/> 個を取り除き、ボトム→トップの順で返す。</summary>
    public PsObject[] PopTop(int count)
    {
        EnsureCount(count);
        var result = items.GetRange(items.Count - count, count).ToArray();
        items.RemoveRange(items.Count - count, count);
        return result;
    }

    /// <summary>トップ <paramref name="count"/> 個を複製して積む（<c>n copy</c>）。</summary>
    public void Copy(int count)
    {
        if (count < 0)
        {
            throw PsException.RangeCheck();
        }

        EnsureCount(count);
        items.AddRange(items.GetRange(items.Count - count, count));
    }

    /// <summary>
    /// トップ <paramref name="count"/> 個を <paramref name="shift"/> だけ回転する（<c>n j roll</c>）。
    /// 正の値はトップ方向への回転: <c>(a b c) 3 1 roll → (c a b)</c>。
    /// </summary>
    public void Roll(int count, int shift)
    {
        if (count < 0)
        {
            throw PsException.RangeCheck();
        }

        EnsureCount(count);
        if (count == 0)
        {
            return;
        }

        var start = items.Count - count;
        var segment = items.GetRange(start, count);
        var j = ((shift % count) + count) % count;
        for (var i = 0; i < count; i++)
        {
            items[start + (i + j) % count] = segment[i];
        }
    }

    /// <summary>トップから最も近いマークまで（マークを含む）を取り除く。</summary>
    public void ClearToMark() => Discard(CountToMark() + 1);

    /// <summary>トップから最も近いマークまでの要素数（マーク自身は含まない）。</summary>
    public int CountToMark()
    {
        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (items[i] is PsMark)
            {
                return items.Count - 1 - i;
            }
        }

        throw PsException.UnmatchedMark();
    }

    /// <summary>ボトムからトップの順に並べた配列を返す。</summary>
    public PsObject[] ToArray() => [.. items];

    /// <summary>ボトムからトップの順に列挙する。</summary>
    public IEnumerator<PsObject> GetEnumerator() => items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
