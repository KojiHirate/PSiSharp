using System.Diagnostics.CodeAnalysis;
using PsCore.Graphics;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Engine;

/// <summary>
/// <c>makepattern</c>（タイリングパターン）: <c>/PaintProc</c> を実行スタックで実行し、描いたものをセルとして記録するフレーム。
/// <para>
/// 開始時にグラフィックス状態をセル用のもの（CTM = パターン空間、クリップ = /BBox）に切り替え、描画先を記録用のキャンバスにして、
/// パターン辞書を積んで PaintProc を呼ぶ。戻ってきたら記録をセルとして確定し、元の状態に戻してパターン辞書を結果として積む。
/// PaintProc がエラーなどで中断された場合（<see cref="Discard"/>）も元の状態に戻す。
/// </para>
/// </summary>
public sealed class PatternFrame(PsDict patternDict, Pattern pattern, PsArray paintProc, GraphicsState cellState, SKRect cellBounds) : ExecFrame
{
    private PsInterpreter? interpreter;
    private int savedDepth = -1;
    private bool finished;

    public override bool YieldsTokens => false;

    public override IEnumerable<PsObject> References => [patternDict, paintProc];

    public override bool TryGetNext(PsInterpreter interp, [MaybeNullWhen(false)] out PsObject obj)
    {
        if (interpreter is null)
        {
            interpreter = interp;
            savedDepth = interp.BeginPatternCell(cellState, cellBounds, captureStencil: pattern.IsUncolored);
            interp.Operands.Push(patternDict);
            obj = paintProc;
            return true;
        }

        (pattern.Cell, pattern.Stencil) = End() ?? default;
        interp.Operands.Push(patternDict);
        obj = null;
        return false;
    }

    public override void Discard() => End()?.Picture.Dispose();

    private (SKPicture Picture, IReadOnlyList<(SKPath Path, SKPath? Clip)>? Stencil)? End()
    {
        if (interpreter is null || finished)
        {
            return null;
        }

        finished = true;
        return interpreter.EndPatternCell(savedDepth);
    }
}
