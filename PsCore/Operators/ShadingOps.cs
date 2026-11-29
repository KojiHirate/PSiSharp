using PsCore.Engine;
using PsCore.Graphics;
using PsCore.Types;

namespace PsCore.Operators;

/// <summary>
/// シェーディング: shfill（LanguageLevel 3）。<c>dict shfill</c> でシェーディング辞書の色の変化をクリップ領域に塗る。
/// 対応する種類は <see cref="Shading"/> を参照（関数ベース・軸方向・放射状・メッシュ）。現在のパスは変更しない。
/// </summary>
public static class ShadingOps
{
    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("shfill", 1, ShFill);
    }

    private static void ShFill(PsInterpreter i)
    {
        var shading = Shading.FromDictionary(i.Operands.Peek<PsDict>(), i);   // 検査を終えてからオペランドを取り除く
        i.Operands.Pop();
        i.Renderer.FillShading(i.Graphics, shading);
    }
}
