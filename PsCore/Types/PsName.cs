namespace PsCore.Types;

/// <summary>名前オブジェクト。<c>/foo</c> はリテラル、<c>foo</c> は実行可能名。</summary>
public sealed record PsName(string Name) : PsObject
{
    public static PsName Literal(string name) => new(name);

    public static PsName Executable(string name) => new(name) { IsExecutable = true };

    public override string TypeName => "nametype";
    public override string ToString() => IsExecutable ? Name : "/" + Name;
}
