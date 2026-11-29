using PsCore.Engine;

namespace PsCore.Types;

/// <summary>
/// <c>save</c> が返す save オブジェクト。<c>restore</c> に渡すと、VM（配列・辞書の内容）とグラフィックス状態を save の時点に戻す。
/// </summary>
/// <param name="Vm">対象の VM。</param>
/// <param name="Record">VM 側の save の記録。</param>
/// <param name="GraphicsDepth">save が暗黙に行った gsave を含む、gsave スタックの深さ。</param>
public sealed record PsSave(VirtualMemory Vm, VirtualMemory.SaveRecord Record, int GraphicsDepth) : PsObject
{
    public override string TypeName => "savetype";
    public override string ToString() => "-save-";
}
