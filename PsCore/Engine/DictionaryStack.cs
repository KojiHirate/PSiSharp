using System.Diagnostics.CodeAnalysis;
using PsCore.Types;

namespace PsCore.Engine;

/// <summary>
/// 辞書スタック。ボトムから <c>systemdict</c>, <c>globaldict</c>, <c>userdict</c> の 3 つは常駐し、
/// <c>end</c> で取り除くことはできない。名前解決はトップからボトムへ向かって行う。
/// </summary>
public sealed class DictionaryStack
{
    public const int PermanentCount = 3;

    private readonly List<PsDict> stack;

    public DictionaryStack()
    {
        SystemDict = new PsDict(256);
        GlobalDict = new PsDict(64);
        UserDict = new PsDict(200);
        stack = [SystemDict, GlobalDict, UserDict];
    }

    public PsDict SystemDict { get; }
    public PsDict GlobalDict { get; }
    public PsDict UserDict { get; }

    public int Count => stack.Count;

    public PsDict Current => stack[^1];

    public void Begin(PsDict dict)
    {
        ArgumentNullException.ThrowIfNull(dict);
        stack.Add(dict);
    }

    public PsDict End()
    {
        if (stack.Count <= PermanentCount)
        {
            throw PsException.DictStackUnderflow();
        }

        var top = stack[^1];
        stack.RemoveAt(stack.Count - 1);
        return top;
    }

    /// <summary><c>begin</c> で積まれた辞書をすべて取り除き、常駐の 3 辞書だけに戻す。</summary>
    public void Reset() => stack.RemoveRange(PermanentCount, stack.Count - PermanentCount);

    public bool TryLookup(PsObject key, [MaybeNullWhen(false)] out PsObject value)
    {
        for (var i = stack.Count - 1; i >= 0; i--)
        {
            if (stack[i].TryGet(key, out value))
            {
                return true;
            }
        }

        value = null;
        return false;
    }

    public PsObject Lookup(PsObject key) =>
        TryLookup(key, out var value) ? value : throw PsException.Undefined(KeyName(key));

    public PsObject Lookup(string name) => Lookup(PsName.Literal(name));

    /// <summary>キーを定義している最上位の辞書（<c>where</c> 相当）。見つからなければ null。</summary>
    public PsDict? Where(PsObject key)
    {
        for (var i = stack.Count - 1; i >= 0; i--)
        {
            if (stack[i].ContainsKey(key))
            {
                return stack[i];
            }
        }

        return null;
    }

    /// <summary>現在の辞書に定義する（<c>def</c> 相当）。</summary>
    public void Define(PsObject key, PsObject value) => Current.Put(key, value);

    public void Define(string name, PsObject value) => Define(PsName.Literal(name), value);

    /// <summary>キーを定義している最上位の辞書を更新し、無ければ現在の辞書に定義する（<c>store</c> 相当）。</summary>
    public void Store(PsObject key, PsObject value) => (Where(key) ?? Current).Put(key, value);

    /// <summary>ボトムからトップの順に並べた配列を返す。</summary>
    public PsDict[] ToArray() => [.. stack];

    private static string KeyName(PsObject key) => key switch
    {
        PsName n => n.Name,
        PsString s => s.Text,
        _ => key.ToString(),
    };
}
