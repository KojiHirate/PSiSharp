namespace PsCore.Types;

/// <summary>
/// PostScript の全オブジェクトの基底型。
/// 実行可能属性（literal / executable）はオブジェクトごとに持ち、値の実体（配列・辞書・文字列の中身）は
/// <c>with</c> によるコピー間で共有される（PostScript の composite object のセマンティクス）。
/// </summary>
public abstract record PsObject
{
    protected PsObject(bool isExecutable = false) => IsExecutable = isExecutable;

    public bool IsExecutable { get; init; }

    /// <summary><c>type</c> オペレータが返す型名（例: <c>integertype</c>）。</summary>
    public abstract string TypeName { get; }

    public PsObject AsExecutable() => IsExecutable ? this : this with { IsExecutable = true };

    public PsObject AsLiteral() => IsExecutable ? this with { IsExecutable = false } : this;
}
