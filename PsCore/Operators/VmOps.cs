using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Operators;

/// <summary>
/// VM: save restore vmstatus。
/// <para>
/// <c>save</c> は VM（配列・辞書の内容）とグラフィックス状態（gsave 相当）を記録して save オブジェクトを返し、
/// <c>restore</c> はそれらを save の時点に戻す。文字列の内容は戻らない（PLRM どおり）。
/// 典型的な使い方はページごとの <c>save ... restore showpage</c>（ページ内の定義や変更を次のページに持ち越さない）。
/// </para>
/// </summary>
public static class VmOps
{
    // vmstatus が返す最大量（実際の上限は無いので十分大きな値。プログラムが残量の判断に使う）
    private const int ReportedMaximum = 1 << 30;

    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("save", 0, i => i.Operands.Push(i.Save()));
        interp.RegisterOperator("restore", 1, Restore);
        interp.RegisterOperator("vmstatus", 0, VmStatus);
    }

    private static void Restore(PsInterpreter i)
    {
        var save = i.Operands.Peek<PsSave>();
        i.Restore(save);       // 検査（invalidrestore）を終えてから戻すので、エラー時はオペランドもそのまま
        i.Operands.Pop();
    }

    /// <summary><c>vmstatus → level used maximum</c>（level は入れ子になっている save の数）</summary>
    private static void VmStatus(PsInterpreter i)
    {
        i.Operands.Push(i.Vm.Level);
        i.Operands.Push((int)Math.Min(i.Vm.Allocations * 32, ReportedMaximum / 2));
        i.Operands.Push(ReportedMaximum);
    }
}
