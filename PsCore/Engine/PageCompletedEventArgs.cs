using PsCore.Graphics;

namespace PsCore.Engine;

/// <summary>
/// <see cref="PsInterpreter.PageCompleted"/> の引数。<see cref="Renderer"/> の内容はハンドラから戻った後に消去される
/// （<c>showpage</c> の場合）ので、保存などはハンドラの中で行うこと。
/// </summary>
/// <param name="PageNumber">ページ番号（1 始まり。<c>showpage</c> と <c>copypage</c> の通算）。</param>
/// <param name="Renderer">出来上がったページ。</param>
/// <param name="IsCopy"><c>copypage</c> によるもの（ページは消去されずに描画が続く）。</param>
public sealed class PageCompletedEventArgs(int pageNumber, SkiaRenderer renderer, bool isCopy) : EventArgs
{
    public int PageNumber { get; } = pageNumber;
    public SkiaRenderer Renderer { get; } = renderer;
    public bool IsCopy { get; } = isCopy;
}
