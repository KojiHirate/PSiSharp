using System.Diagnostics.CodeAnalysis;
using PsCore.Lexer;
using PsCore.Types;

namespace PsCore.Engine;

/// <summary>
/// <c>executive</c> の実行環境。入力のオブジェクトを 1 つずつ <c>{ obj } stopped { handleerror } if</c> の形で実行し、
/// エラーが起きても報告して次のオブジェクトへ進む。字句のエラー（syntaxerror）も同じく報告して続ける。
/// 入力が尽きたら終わる。中の <c>currentfile</c> はこの入力（<see cref="LexerFrame"/> の派生のため）。
/// </summary>
public sealed class ExecutiveFrame(PsLexer lexer) : LexerFrame(lexer)
{
    private static readonly PsName Stopped = PsName.Executable("stopped");
    private static readonly PsName If = PsName.Executable("if");
    private static readonly PsArray HandleError = new([PsName.Executable("handleerror")]) { IsExecutable = true };

    public override bool TryGetNext(PsInterpreter interpreter, [MaybeNullWhen(false)] out PsObject obj)
    {
        PsObject statement;
        try
        {
            if (!Lexer.TryReadObject(out var next))
            {
                obj = null;
                return false;
            }

            // 1 要素の手続きに包む: 名前は実行し、ソースのプロシージャ { } やリテラルは積む（LexerFrame と同じ）。
            // バイナリオブジェクト列はその場で実行する
            statement = Lexer.LastObjectWasSequence ? next : new PsArray([next]) { IsExecutable = true };
        }
        catch (PsException e)
        {
            // 字句のエラーも stopped の中で起こし直して、handleerror で報告してから続ける
            statement = new PsArray([new PsOperator(e.OperatorName ?? "executive", _ => throw e)]) { IsExecutable = true };
        }

        obj = new PsArray([statement, Stopped, HandleError, If]) { IsExecutable = true };
        return true;
    }

    /// <summary>取り出したものは実行するための手続きなので、そのまま実行する。</summary>
    public override bool YieldsTokens => false;
}
