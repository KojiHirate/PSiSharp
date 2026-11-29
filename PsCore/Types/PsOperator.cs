using PsCore.Engine;

namespace PsCore.Types;

/// <summary>組み込みオペレータ。常に実行可能。</summary>
public sealed record PsOperator(string Name, Action<PsInterpreter> Body) : PsObject(isExecutable: true)
{
    /// <summary>
    /// 最低限必要なオペランド数。<see cref="PsInterpreter"/> は本体を呼ぶ前にこれを確認し、足りなければ
    /// 型にかかわらず <c>stackunderflow</c> にする（オペランドの型より先に数を検査する）。
    /// 可変個のオペランドを取るオペレータは最も少ない形式の数を指定する（例: <c>copy</c> は 1）。
    /// </summary>
    public int MinOperands { get; init; }

    public override string TypeName => "operatortype";
    public override string ToString() => "--" + Name + "--";
}
