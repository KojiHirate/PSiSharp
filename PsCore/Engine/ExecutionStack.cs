using System.Diagnostics.CodeAnalysis;
using PsCore.Lexer;
using PsCore.Types;

namespace PsCore.Engine;

/// <summary>
/// 実行スタックのフレーム。フレームは実行すべきオブジェクトを 1 つずつ供給する。
/// 制御オペレータ（<c>repeat</c>, <c>for</c>, <c>loop</c> など）は専用のフレームを積むことで、
/// C# の再帰を使わずに制御構文を実現する。
/// </summary>
public abstract class ExecFrame
{
    /// <summary>
    /// 次に実行するオブジェクトを取り出す。尽きていれば false。
    /// ループ制御変数などをオペランドスタックに積む必要があるフレームは <paramref name="interpreter"/> を使う。
    /// </summary>
    public abstract bool TryGetNext(PsInterpreter interpreter, [MaybeNullWhen(false)] out PsObject obj);

    /// <summary>
    /// これ以上オブジェクトを供給しないことが確定しているか。
    /// true の場合、最後のオブジェクトを実行する前にフレームを取り除く（末尾呼び出しでスタックを伸ばさないため）。
    /// ループフレームは <c>exit</c> の探索対象なので true を返してはならない。
    /// </summary>
    public virtual bool IsExhausted => false;

    /// <summary>
    /// 取り出したオブジェクトがトークン列（ソースやプロシージャ本体）由来かどうか。
    /// true なら実行可能配列は実行せずオペランドスタックに積む（プロシージャの遅延評価）。
    /// </summary>
    public virtual bool YieldsTokens => true;

    /// <summary><c>exit</c> で抜ける対象のループフレームか。</summary>
    public virtual bool IsLoop => false;

    /// <summary><c>stopped</c> のコンテキストか（<c>stop</c> の捕捉先。<c>exit</c> はこれを越えられない）。</summary>
    public virtual bool IsStoppedContext => false;

    /// <summary>このフレームが参照している composite object（restore の invalidrestore 判定に使う）。</summary>
    public virtual IEnumerable<PsObject> References => [];

    /// <summary>
    /// 完了する前に取り除かれた（<c>exit</c>・<c>stop</c>・エラーで実行スタックが巻き戻された）ときに呼ばれる。
    /// 実行中に変更した状態を元に戻すフレームが使う。
    /// </summary>
    public virtual void Discard()
    {
    }

    /// <summary>
    /// <c>execstack</c> / <c>$error</c> の <c>estack</c> に見せるオブジェクト（ボトム → トップ）。
    /// 既定は参照しているオブジェクトと、フレームの種類を表す内部オペレータ（Ghostscript の <c>--%for_continue--</c> などに相当）。
    /// </summary>
    public virtual IEnumerable<PsObject> StackEntries => [.. References, Marker(MarkerName)];

    /// <summary>内部オペレータの名前（例: <c>%repeat_continue</c>）。</summary>
    protected virtual string MarkerName
    {
        get
        {
            var name = GetType().Name;
            name = name.EndsWith("Frame", StringComparison.Ordinal) ? name[..^5] : name;
            return "%" + name.ToLowerInvariant() + "_continue";
        }
    }

    /// <summary>実行しても何もしない、フレームの種類を表すオペレータ。</summary>
    protected static PsOperator Marker(string name) => new(name, _ => { });
}

/// <summary>
/// <c>any stopped</c>。対象を直接実行し、正常に終わったら <c>false</c> を積んで取り除かれる。
/// <c>stop</c> された場合は <see cref="PsInterpreter.Stop"/> がこのフレームまで巻き戻して <c>true</c> を積む。
/// 対象の実行中も捕捉先として残る必要があるため、早期に取り除かれない（<see cref="ExecFrame.IsExhausted"/> は常に false）。
/// </summary>
public sealed class StoppedFrame(PsObject target) : ExecFrame
{
    public override IEnumerable<PsObject> References => [target];

    private bool started;

    public override bool TryGetNext(PsInterpreter interpreter, [MaybeNullWhen(false)] out PsObject obj)
    {
        if (!started)
        {
            started = true;
            obj = target;
            return true;
        }

        interpreter.Operands.Push(false);
        obj = null;
        return false;
    }

    public override bool YieldsTokens => false;

    public override bool IsStoppedContext => true;

    protected override string MarkerName => "%stopped_push";
}

/// <summary>プロシージャ（実行可能配列）の本体を先頭から順に供給する。</summary>
public sealed class ProcedureFrame(PsArray procedure) : ExecFrame
{
    private int index;

    public PsArray Procedure { get; } = procedure;

    public override IEnumerable<PsObject> References => [Procedure];

    public override bool TryGetNext(PsInterpreter interpreter, [MaybeNullWhen(false)] out PsObject obj)
    {
        if (index < Procedure.Length)
        {
            obj = Procedure[index++];
            return true;
        }

        obj = null;
        return false;
    }

    public override bool IsExhausted => index >= Procedure.Length;

    /// <summary>まだ実行していない残りの部分（PLRM: 実行スタックのプロシージャは残りの部分）。</summary>
    public override IEnumerable<PsObject> StackEntries => [Procedure.Subarray(index, Procedure.Length - index)];
}

/// <summary>ソーステキストを字句解析しながら 1 オブジェクトずつ供給する。</summary>
public class LexerFrame(PsLexer lexer) : ExecFrame
{
    /// <summary>読み取り中のソース（<c>currentfile</c> はこれをファイルとして返す）。</summary>
    public PsLexer Lexer { get; } = lexer;

    public override bool TryGetNext(PsInterpreter interpreter, [MaybeNullWhen(false)] out PsObject obj) =>
        Lexer.TryReadObject(out obj);

    /// <summary>
    /// ソースに書いたプロシージャ <c>{ }</c> は積むが、バイナリオブジェクト列（最上位の並びの実行可能配列）はその場で実行する（PLRM 3.14.6）。
    /// </summary>
    public override bool YieldsTokens => !Lexer.LastObjectWasSequence;

    /// <summary>実行中のソースはファイル（<c>currentfile</c> と同じもの）として見せる。</summary>
    public override IEnumerable<PsObject> StackEntries => [new PsFile(new Filters.LexerInputStream(Lexer)) { IsExecutable = true }];
}

/// <summary>単一オブジェクトを直接実行する（<c>exec</c> 相当）。実行可能配列もそのまま実行される。</summary>
public sealed class SingleObjectFrame(PsObject target) : ExecFrame
{
    public override IEnumerable<PsObject> References => [target];

    private bool consumed;

    public override bool TryGetNext(PsInterpreter interpreter, [MaybeNullWhen(false)] out PsObject obj)
    {
        if (consumed)
        {
            obj = null;
            return false;
        }

        consumed = true;
        obj = target;
        return true;
    }

    public override bool IsExhausted => consumed;

    public override bool YieldsTokens => false;

    public override IEnumerable<PsObject> StackEntries => consumed ? [] : [target];
}

public sealed class ExecutionStack
{
    /// <summary>実行スタックの最大深さ。超えると <c>execstackoverflow</c>（末尾でない無限再帰の検出）。</summary>
    public const int MaxDepth = 10_000;

    private readonly List<ExecFrame> frames = [];

    public int Count => frames.Count;

    public ExecFrame Top => frames.Count > 0 ? frames[^1] : throw new InvalidOperationException("Execution stack is empty.");

    public void Push(ExecFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frames.Count >= MaxDepth)
        {
            throw new PsException("execstackoverflow");
        }

        frames.Add(frame);
    }

    public ExecFrame Pop()
    {
        var top = Top;
        frames.RemoveAt(frames.Count - 1);
        return top;
    }

    /// <summary>深さ <paramref name="count"/> になるまでフレームを取り除く。</summary>
    public void TruncateTo(int count)
    {
        if (count < frames.Count)
        {
            var removed = frames.GetRange(count, frames.Count - count);
            frames.RemoveRange(count, frames.Count - count);
            for (var k = removed.Count - 1; k >= 0; k--)
            {
                removed[k].Discard();
            }
        }
    }

    /// <summary>
    /// 最も内側（トップに近い）のループフレームのインデックス（ボトムから数えた位置）。
    /// 無い場合、または途中に <c>stopped</c> のコンテキストがある場合は -1（PLRM: exit は stopped を越えられない）。
    /// </summary>
    public int FindInnermostLoop()
    {
        for (var i = frames.Count - 1; i >= 0; i--)
        {
            if (frames[i].IsLoop)
            {
                return i;
            }

            if (frames[i].IsStoppedContext)
            {
                return -1;
            }
        }

        return -1;
    }

    /// <summary>インデックス <paramref name="floor"/> 以上で最も内側の <c>stopped</c> フレームのインデックス。無ければ -1。</summary>
    /// <summary>すべてのフレームが参照している composite object。</summary>
    public IEnumerable<PsObject> ReferencedObjects() => frames.SelectMany(f => f.References);

    /// <summary><c>execstack</c> / <c>estack</c> に見せるオブジェクト（ボトム → トップ）。</summary>
    public PsObject[] ToObjects() => [.. frames.SelectMany(f => f.StackEntries)];

    /// <summary>最も内側（トップに近い）で実行中のソーステキスト。無ければ null。</summary>
    public PsLexer? InnermostLexer()
    {
        for (var i = frames.Count - 1; i >= 0; i--)
        {
            if (frames[i] is LexerFrame source)
            {
                return source.Lexer;
            }
        }

        return null;
    }

    public int FindInnermostStopped(int floor)
    {
        for (var i = frames.Count - 1; i >= floor; i--)
        {
            if (frames[i].IsStoppedContext)
            {
                return i;
            }
        }

        return -1;
    }
}
