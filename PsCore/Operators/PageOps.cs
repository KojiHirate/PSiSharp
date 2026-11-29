using PsCore.Engine;

namespace PsCore.Operators;

/// <summary>
/// ページ制御: showpage copypage erasepage。
/// <para>
/// ホストがページ単位の出力（<see cref="PsInterpreter.PageCompleted"/>）を購読している場合は PLRM どおり:
/// <c>showpage</c> はページを渡してから <c>erasepage</c> と <c>initgraphics</c> を行い、<c>copypage</c> は消去せずにページを渡す。
/// </para>
/// <para>
/// 購読していない場合（1 枚の画像として最後に保存する使い方）は、<c>showpage</c> はページ数を数えるだけで消去せず
/// （消去すると出力が空白になるため）、<c>copypage</c> も数えるだけ。
/// </para>
/// <c>erasepage</c> は常に PLRM どおりページを背景色で塗りつぶす。<c>nulldevice</c>（<see cref="Graphics.GraphicsState.NullDevice"/>）では 3 つとも何もしない（showpage は initgraphics だけ）。
/// </summary>
public static class PageOps
{
    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("showpage", 0, ShowPage);
        interp.RegisterOperator("copypage", 0, i =>
        {
            if (!i.Graphics.NullDevice)
            {
                i.CompletePage(isCopy: true);
            }
        });
        interp.RegisterOperator("erasepage", 0, i =>
        {
            if (!i.Graphics.NullDevice)
            {
                i.Renderer.Erase();
            }
        });
    }

    private static void ShowPage(PsInterpreter i)
    {
        if (i.Graphics.NullDevice)
        {
            // nulldevice: ページは出力も消去もしない（Ghostscript と同じ）。initgraphics だけ行う
            i.InitGraphics();
            return;
        }

        i.CompletePage(isCopy: false);
        if (i.EmitsPages)
        {
            i.Renderer.Erase();
            i.InitGraphics();
        }
    }
}
