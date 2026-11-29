using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Operators;

/// <summary>
/// エラー処理: stop stopped handleerror と errordict の既定ハンドラ。
/// <para>
/// エラー発生時、インタプリタはエラーを起こしたオブジェクトをオペランドスタックに積み、<c>errordict</c> のエラー名の
/// ハンドラを実行する。既定ハンドラはそのオブジェクトを取り除いて <c>$error</c> に情報を記録し、<c>stop</c> する。
/// オペランドスタックはエラーを起こしたオペレータの実行前の状態に保たれる（オペレータは型チェック前にオペランドを取り除かない）。
/// </para>
/// </summary>
public static class ErrorOps
{
    /// <summary>errordict に既定ハンドラを登録するエラー名（PLRM Level 2 の標準エラー）。</summary>
    public static readonly string[] StandardErrors =
    [
        "configurationerror", "dictfull", "dictstackoverflow", "dictstackunderflow", "execstackoverflow",
        "interrupt", "invalidaccess", "invalidexit", "invalidfileaccess", "invalidfont", "invalidrestore",
        "ioerror", "limitcheck", "nocurrentpoint", "rangecheck", "stackoverflow", "stackunderflow",
        "syntaxerror", "timeout", "typecheck", "undefined", "undefinedfilename", "undefinedresource",
        "undefinedresult", "unmatchedmark", "unregistered", "VMerror",
    ];

    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("stop", 0, i => i.Stop());
        interp.RegisterOperator("stopped", 1, i => i.Execution.Push(new StoppedFrame(i.Operands.Pop())));

        foreach (var name in StandardErrors)
        {
            interp.ErrorDict.Put(name, new PsOperator(name, i => i.RecordErrorAndStop(name)));
        }

        var handleError = new PsOperator("handleerror", HandleError);
        interp.ErrorDict.Put("handleerror", handleError);
        // Level 2 の慣用（{ ... } stopped { handleerror } if）のため systemdict からも errordict の定義を呼べるようにする
        interp.RegisterOperator("handleerror", 0, i => i.ExecuteDirect(i.ErrorDict.TryGet("handleerror", out var h) ? h : handleError));

        interp.ErrorInfo.Put("newerror", PsBool.False);
        interp.ErrorInfo.Put("recordstacks", PsBool.True);
    }

    /// <summary>
    /// <c>$error</c> の内容をエラーメッセージとして <see cref="PsInterpreter.Output"/> に書き出し、<c>newerror</c> を false にする。
    /// 新しいエラーが無ければ何もしない。
    /// </summary>
    private static void HandleError(PsInterpreter i)
    {
        var info = i.ErrorInfo;
        if (!info.TryGet("newerror", out var newError) || newError is not PsBool { Value: true })
        {
            return;
        }

        var name = info.TryGet("errorname", out var n) && n is PsName errorName ? errorName.Name : "unknown";
        var command = info.TryGet("command", out var c) ? ConversionOps.ToText(c) : "--unknown--";
        i.Output.WriteLine($"%%[ Error: {name}; OffendingCommand: {command} ]%%");
        info.Put("newerror", PsBool.False);
    }
}
