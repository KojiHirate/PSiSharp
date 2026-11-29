using System.Diagnostics.CodeAnalysis;
using PsCore.Types;

namespace PsCore.Engine;

/// <summary>
/// ループ系フレームの基底。毎回の反復でプロシージャを「直接実行」として供給し、
/// <c>exit</c> の対象になる。最後の反復でも自分自身を早期に取り除かない（内側の <c>exit</c> が外側のループを抜けないように）。
/// </summary>
public abstract class LoopFrame(PsObject procedure) : ExecFrame
{
    protected PsObject Procedure { get; } = procedure;

    public override IEnumerable<PsObject> References => [Procedure, .. Sources];

    /// <summary>ループが反復している対象（forall の配列・辞書・文字列）。</summary>
    protected virtual IEnumerable<PsObject> Sources => [];

    public sealed override bool YieldsTokens => false;

    public sealed override bool IsLoop => true;

    public sealed override bool IsExhausted => false;
}

/// <summary><c>n proc repeat</c></summary>
public sealed class RepeatFrame(int count, PsObject procedure) : LoopFrame(procedure)
{
    private int remaining = count;

    public override bool TryGetNext(PsInterpreter interpreter, [MaybeNullWhen(false)] out PsObject obj)
    {
        if (remaining <= 0)
        {
            obj = null;
            return false;
        }

        remaining--;
        obj = Procedure;
        return true;
    }
}

/// <summary><c>proc loop</c>（<c>exit</c> されるまで無限に繰り返す）</summary>
public sealed class InfiniteLoopFrame(PsObject procedure) : LoopFrame(procedure)
{
    public override bool TryGetNext(PsInterpreter interpreter, [MaybeNullWhen(false)] out PsObject obj)
    {
        obj = Procedure;
        return true;
    }
}

/// <summary>
/// <c>initial increment limit proc for</c>。
/// initial と increment が共に整数なら制御変数は整数、それ以外は実数になる。
/// </summary>
public sealed class ForFrame : LoopFrame
{
    private readonly bool isInteger;
    private readonly double increment;
    private readonly double limit;
    private long intCurrent;
    private double realCurrent;

    public ForFrame(PsObject initial, PsObject increment, double limit, PsObject procedure)
        : base(procedure)
    {
        this.limit = limit;
        if (initial is PsInt i && increment is PsInt inc)
        {
            isInteger = true;
            intCurrent = i.Value;
            this.increment = inc.Value;
        }
        else
        {
            realCurrent = ToDouble(initial);
            this.increment = ToDouble(increment);
        }
    }

    public override bool TryGetNext(PsInterpreter interpreter, [MaybeNullWhen(false)] out PsObject obj)
    {
        var current = isInteger ? intCurrent : realCurrent;
        if (increment >= 0 ? current > limit : current < limit)
        {
            obj = null;
            return false;
        }

        if (isInteger)
        {
            interpreter.Operands.Push(new PsInt((int)intCurrent));
            intCurrent += (long)increment;
        }
        else
        {
            interpreter.Operands.Push(new PsReal(realCurrent));
            realCurrent += increment;
        }

        obj = Procedure;
        return true;
    }

    private static double ToDouble(PsObject n) => n switch
    {
        PsInt i => i.Value,
        PsReal r => r.Value,
        _ => throw PsException.TypeCheck(),
    };
}

/// <summary>
/// <c>array|dict|string proc forall</c>。
/// 配列は要素、辞書はキーと値、文字列は各バイトの整数値をプッシュしてからプロシージャを実行する。
/// </summary>
public sealed class ForallFrame : LoopFrame
{
    private readonly PsArray? array;
    private readonly PsString? str;
    private readonly KeyValuePair<PsObject, PsObject>[]? entries;
    private readonly PsObject? source;
    private readonly int length;
    private int index;

    public ForallFrame(PsObject source, PsObject procedure)
        : base(procedure)
    {
        this.source = source;
        switch (source)
        {
            case PsArray a:
                array = a;
                length = a.Length;
                break;
            case PsString s:
                str = s;
                length = s.Length;
                break;
            case PsDict d:
                // 反復中の辞書の変更に影響されないようスナップショットを取る
                entries = [.. d.Entries];
                length = entries.Length;
                break;
            default:
                throw PsException.TypeCheck();
        }
    }

    protected override IEnumerable<PsObject> Sources => source is null ? [] : [source];

    public override bool TryGetNext(PsInterpreter interpreter, [MaybeNullWhen(false)] out PsObject obj)
    {
        if (index >= length)
        {
            obj = null;
            return false;
        }

        var operands = interpreter.Operands;
        if (array is not null)
        {
            operands.Push(array[index]);
        }
        else if (str is not null)
        {
            operands.Push(str[index]);
        }
        else
        {
            var (key, value) = entries![index];
            operands.Push(key);
            operands.Push(value);
        }

        index++;
        obj = Procedure;
        return true;
    }
}

/// <summary>
/// <c>move line curve close pathforall</c>: パスの要素ごとに座標（ユーザー空間）を積んで、種類に応じたプロシージャを実行する。
/// 要素は開始時点のパスと CTM で決めておく（プロシージャがパスを変えても影響しない）。
/// </summary>
public sealed class PathForallFrame(IReadOnlyList<(int Kind, double[] Coordinates)> elements, PsObject[] procedures)
    : LoopFrame(procedures[0])
{
    private int index;

    protected override IEnumerable<PsObject> Sources => procedures;

    public override bool TryGetNext(PsInterpreter interpreter, [MaybeNullWhen(false)] out PsObject obj)
    {
        if (index >= elements.Count)
        {
            obj = null;
            return false;
        }

        var (kind, coordinates) = elements[index++];
        foreach (var c in coordinates)
        {
            interpreter.Operands.Push(c);
        }

        obj = procedures[kind];
        return true;
    }
}