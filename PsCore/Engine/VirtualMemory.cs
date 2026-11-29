namespace PsCore.Engine;

/// <summary>
/// composite object（配列・辞書・文字列）の実体に付ける VM の情報。同じ実体を共有するビュー（部分配列など）は同じタグを持つ。
/// </summary>
public sealed class VmTag
{
    internal VmTag(VirtualMemory vm, int stamp)
    {
        Vm = vm;
        Stamp = stamp;
    }

    internal VirtualMemory Vm { get; }

    /// <summary>作られた時点の VM の時刻（<see cref="VirtualMemory"/> の save のたびに進む）。</summary>
    internal int Stamp { get; }

    // 最後に変更前の内容を記録した save の時刻（同じ save の間は 1 回だけ記録する）
    internal int LoggedStamp { get; set; } = -1;

    /// <summary>内容を書き換える直前に呼ぶ。必要なら変更前の内容を戻す処理を undo ログに積む。</summary>
    internal void BeforeWrite(Func<Action> captureUndo) => Vm.BeforeWrite(this, captureUndo);
}

/// <summary>
/// PostScript のローカル VM の save / restore（PLRM 3.7.3）。
/// <para>
/// 実装は undo ログ方式: <c>save</c> の後で、save より前に作られた配列・辞書が初めて書き換えられるときに
/// 変更前の内容をその save のログに記録し、<c>restore</c> で内側の save から順にログを逆順に適用して元に戻す。
/// save より後に作られたオブジェクトは restore で捨てられるので記録しない。
/// </para>
/// <para>
/// PLRM どおり文字列の内容は戻さない（タグは invalidrestore の判定にだけ使う）。
/// systemdict・globaldict（グローバル VM）とインタプリタの外で作られたオブジェクトはタグを持たず、save / restore の対象外。
/// </para>
/// </summary>
public sealed class VirtualMemory
{
    [ThreadStatic]
    private static VirtualMemory? current;

    private readonly List<SaveRecord> saves = [];
    private int clock;

    /// <summary>現在のスレッドで新しく作る composite object が属する VM（インタプリタの実行中だけ設定される）。</summary>
    public static VirtualMemory? Current => current;

    /// <summary>入れ子になっている save の数（<c>vmstatus</c> の level）。</summary>
    public int Level => saves.Count;

    /// <summary>これまでに作ったタグ付きオブジェクトの数（<c>vmstatus</c> の used の目安）。</summary>
    public long Allocations { get; private set; }

    /// <summary>現在のスレッドの割り当て先をこの VM にする（Dispose で元に戻す）。</summary>
    public Scope Enter() => new(this);

    /// <summary>新しく作るオブジェクトのタグ。割り当て先の VM が無ければ null（save / restore の対象外）。</summary>
    public static VmTag? NewTagForCurrent() => current?.NewTag();

    public VmTag NewTag()
    {
        Allocations++;
        return new VmTag(this, clock);
    }

    public SaveRecord Save()
    {
        clock++;
        var record = new SaveRecord(clock);
        saves.Add(record);
        return record;
    }

    /// <summary>まだ restore されておらず、外側の restore で捨てられてもいない save か。</summary>
    public bool IsActive(SaveRecord record) => saves.Contains(record);

    /// <summary>
    /// <paramref name="obj"/> が <paramref name="record"/> の後で作られた（restore で捨てられる）composite object か。
    /// </summary>
    public bool IsNewerThan(VmTag? tag, SaveRecord record) => tag is not null && tag.Vm == this && tag.Stamp >= record.Stamp;

    /// <summary><paramref name="record"/> とその内側の save をすべて取り消す（内側から順に undo ログを逆順に適用）。</summary>
    public void Restore(SaveRecord record)
    {
        var index = saves.IndexOf(record);
        if (index < 0)
        {
            throw new PsException("invalidrestore", detail: "the save object is no longer valid");
        }

        for (var k = saves.Count - 1; k >= index; k--)
        {
            var undo = saves[k].Undo;
            for (var u = undo.Count - 1; u >= 0; u--)
            {
                undo[u]();
            }

            saves.RemoveAt(k);
        }
    }

    internal void BeforeWrite(VmTag tag, Func<Action> captureUndo)
    {
        if (saves.Count == 0)
        {
            return;
        }

        var innermost = saves[^1];
        if (tag.Stamp >= innermost.Stamp || tag.LoggedStamp == innermost.Stamp)
        {
            return;   // save より後に作られた（捨てられる）か、この save では記録済み
        }

        tag.LoggedStamp = innermost.Stamp;
        innermost.Undo.Add(captureUndo());
    }

    /// <summary>1 回の save の記録。</summary>
    public sealed class SaveRecord
    {
        internal SaveRecord(int stamp) => Stamp = stamp;

        internal int Stamp { get; }

        internal List<Action> Undo { get; } = [];
    }

    public readonly struct Scope : IDisposable
    {
        private readonly VirtualMemory? previous;

        internal Scope(VirtualMemory vm)
        {
            previous = current;
            current = vm;
        }

        public void Dispose() => current = previous;
    }
}
