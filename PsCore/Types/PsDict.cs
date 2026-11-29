using System.Diagnostics.CodeAnalysis;
using PsCore.Engine;

namespace PsCore.Types;

/// <summary>
/// 辞書オブジェクト。Level 2 と同様に容量を超えても自動的に拡張する（<see cref="MaxLength"/> は報告用）。
/// キーの同一性は <see cref="PsKeyComparer"/> に従う（名前と文字列は内容で、整数と実数は数値で比較）。
/// 内容の変更は save / restore の対象（<see cref="VirtualMemory"/>）。
/// </summary>
public sealed record PsDict : PsObject
{
    // 実体。with によるコピー（cvx 等）と共有される。
    private sealed class Storage(int capacity, VmTag? tag)
    {
        public readonly Dictionary<PsObject, PsObject> Entries = new(capacity, PsKeyComparer.Instance);
        public int MaxLength = capacity;
        public VmTag? Tag = tag;
        public object? Attachment;
    }

    private readonly Storage storage;

    public PsDict(int capacity = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        storage = new Storage(capacity, VirtualMemory.NewTagForCurrent());
    }

    /// <summary>VM の情報（インタプリタの外で作られた辞書やグローバル VM の辞書は null）。</summary>
    public VmTag? Tag => storage.Tag;

    /// <summary>インタプリタの外で作った辞書（userdict など）を、後から VM の save / restore の対象にする。</summary>
    internal void AttachTo(VirtualMemory vm) => storage.Tag ??= vm.NewTag();

    /// <summary>
    /// 辞書に結び付けた、解釈済みの実体（CIDFont の字形の読み取り・CMap・CFF フォントなど）。PostScript からは見えない。
    /// 複製（<c>with</c>）とも共有する。
    /// </summary>
    public object? Attachment
    {
        get => storage.Attachment;
        set => storage.Attachment = value;
    }

    public int Count => storage.Entries.Count;

    public int MaxLength => storage.MaxLength;

    public IEnumerable<KeyValuePair<PsObject, PsObject>> Entries => storage.Entries;

    public bool TryGet(PsObject key, [MaybeNullWhen(false)] out PsObject value) => storage.Entries.TryGetValue(key, out value);

    public bool TryGet(string name, [MaybeNullWhen(false)] out PsObject value) => TryGet(PsName.Literal(name), out value);

    public bool ContainsKey(PsObject key) => storage.Entries.ContainsKey(key);

    public bool ContainsKey(string name) => ContainsKey(PsName.Literal(name));

    public void Put(PsObject key, PsObject value)
    {
        BeforeWrite();
        storage.Entries[NormalizeKey(key)] = value;
        storage.MaxLength = Math.Max(storage.MaxLength, storage.Entries.Count);
    }

    public void Put(string name, PsObject value) => Put(PsName.Literal(name), value);

    public bool Remove(PsObject key)
    {
        BeforeWrite();
        return storage.Entries.Remove(key);
    }

    public override string TypeName => "dicttype";
    public override string ToString() => "-dict-";

    // save 中なら変更前の内容（全エントリ）を記録し、restore で戻せるようにする
    private void BeforeWrite() => storage.Tag?.BeforeWrite(() =>
    {
        var snapshot = storage.Entries.ToArray();
        var maxLength = storage.MaxLength;
        return () =>
        {
            storage.Entries.Clear();
            foreach (var (key, value) in snapshot)
            {
                storage.Entries[key] = value;
            }

            storage.MaxLength = maxLength;
        };
    });

    // 文字列キーは名前に変換して格納する（PLRM の規定どおり）。実行属性はキーとしては無視する。
    private static PsObject NormalizeKey(PsObject key) => key switch
    {
        PsString s => PsName.Literal(s.Text),
        _ => key.AsLiteral(),
    };

    public bool Equals(PsDict? other) =>
        other is not null && ReferenceEquals(storage, other.storage) && IsExecutable == other.IsExecutable;

    public override int GetHashCode() => storage.GetHashCode();
}
