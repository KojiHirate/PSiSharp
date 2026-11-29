using PsCore.Graphics;

namespace PsCore.Types;

/// <summary>
/// グラフィックス状態オブジェクト（<c>gstate</c> が作り、<c>currentgstate</c> が書き換え、<c>setgstate</c> で現在の状態にする）。
/// composite object なので、複製（<c>dup</c> など）は同じ中身を共有する。
/// </summary>
public sealed record PsGState(PsGState.Holder Content) : PsObject
{
    /// <summary>中身（書き換えられるので参照で共有する）。</summary>
    public sealed class Holder(GraphicsState state)
    {
        public GraphicsState State { get; set; } = state;
    }

    public override string TypeName => "gstatetype";
    public override string ToString() => "-gstate-";
}
