using PsCore.Types;

namespace PsCore.Engine;

/// <summary>
/// PostScript の標準エラー（<c>stackunderflow</c>, <c>typecheck</c>, <c>undefined</c> など）。
/// <see cref="OperatorName"/> には発生元のオペレータ（PLRM の OffendingCommand）が入る。
/// オペレータ本体からは未設定のままスローすればよく、<see cref="PsInterpreter"/> が呼び出し時に補完する。
/// <para>
/// スローされたエラーはまず PostScript 側の <c>errordict</c> のハンドラに渡され、<c>stopped</c> で捕捉されなかった場合だけ
/// ホスト（<see cref="PsInterpreter.Execute(string)"/> の呼び出し元）に届く。
/// </para>
/// </summary>
public sealed class PsException : Exception
{
    public PsException(string errorName, string? operatorName = null, string? detail = null)
        : base(null)
    {
        ErrorName = errorName;
        OperatorName = operatorName;
        Detail = detail;
    }

    /// <summary>PostScript のエラー名（例: <c>typecheck</c>）。</summary>
    public string ErrorName { get; }

    /// <summary>エラーを起こしたオペレータ名（不明なら null）。</summary>
    public string? OperatorName { get; internal set; }

    /// <summary>エラーを起こしたオブジェクト（オペレータまたは未定義の名前）。ハンドラにはこれがオペランドスタックに積まれて渡る。</summary>
    public PsObject? Command { get; internal set; }

    public string? Detail { get; }

    public override string Message =>
        $"%%[ Error: {ErrorName}; OffendingCommand: {OperatorName ?? "--unknown--"} ]%%"
        + (Detail is null ? "" : " " + Detail);

    public static PsException StackUnderflow() => new("stackunderflow");
    public static PsException TypeCheck(string? detail = null) => new("typecheck", detail: detail);
    public static PsException RangeCheck(string? detail = null) => new("rangecheck", detail: detail);
    public static PsException Undefined(string name) => new("undefined", operatorName: name) { Command = PsName.Executable(name) };
    public static PsException UndefinedResult() => new("undefinedresult");
    public static PsException UnmatchedMark() => new("unmatchedmark");
    public static PsException DictStackUnderflow() => new("dictstackunderflow");
    public static PsException SyntaxError(string detail) => new("syntaxerror", detail: detail);
}
