using System.Diagnostics.CodeAnalysis;
using PsCore.Operators;
using PsCore.Types;

namespace PsCore.Engine;

/// <summary>
/// <c>kshow</c>: 1 文字描くごとに、次の文字があればその 2 つの文字コードを積んで proc を実行する。
/// 各文字はその時点の現在のフォントで描く（proc がフォントを変えてもよい）。
/// </summary>
public sealed class KShowFrame(PsString text, PsArray procedure) : ExecFrame
{
    private int index;

    public override bool YieldsTokens => false;

    public override IEnumerable<PsObject> References => [text, procedure];

    public override bool TryGetNext(PsInterpreter interpreter, [MaybeNullWhen(false)] out PsObject obj)
    {
        var font = TextShowOps.RequireFontAndPoint(interpreter);
        var units = TextShowOps.Units(font, text);
        if (index >= units.Length)
        {
            obj = null;
            return false;
        }

        TextShowOps.ShowUnit(interpreter, font, units[index]);
        index++;
        if (index >= units.Length)
        {
            obj = null;
            return false;
        }

        interpreter.Operands.Push(units[index - 1].Code);
        interpreter.Operands.Push(units[index].Code);
        obj = procedure;
        return true;
    }
}

/// <summary>
/// <c>cshow</c>: 文字ごとに「文字コード wx wy」（その文字の字送り、ユーザー空間）を積んで proc を実行する。cshow 自身は描かない。
/// </summary>
public sealed class CShowFrame(PsString text, PsArray procedure) : ExecFrame
{
    private int index;

    public override bool YieldsTokens => false;

    public override IEnumerable<PsObject> References => [text, procedure];

    public override bool TryGetNext(PsInterpreter interpreter, [MaybeNullWhen(false)] out PsObject obj)
    {
        var font = interpreter.Graphics.Font ?? throw new PsException("invalidfont", detail: "no current font (use setfont)");
        var units = TextShowOps.Units(font, text);
        if (index >= units.Length)
        {
            obj = null;
            return false;
        }

        var unit = units[index++];
        var advance = Graphics.TextRenderer.MeasureAdvance(font, unit.Text);
        interpreter.Operands.Push(unit.Code);
        interpreter.Operands.Push((double)advance.X);
        interpreter.Operands.Push((double)advance.Y);
        obj = procedure;
        return true;
    }
}
