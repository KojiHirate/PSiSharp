using SkiaSharp;

namespace PsCore.Graphics;

/// <summary>
/// Type 3 フォントの <c>charpath</c> 用: BuildChar / BuildGlyph の中で塗るもの・線を引くものを、描く代わりにパス（デバイス空間）として集める
/// （<see cref="SkiaRenderer.PathCapture"/>）。Ghostscript と同じく、塗りはパスそのまま（閉じていない部分は閉じない）、
/// 線は <c>false charpath</c> ならパスそのまま、<c>true charpath</c> なら線の輪郭（strokepath と同じ）。画像などパスで表せない描画は無視する。
/// </summary>
public sealed class PathCapture(bool strokeOutlines) : IDisposable
{
    private readonly SKPathBuilder builder = new();

    public void AddFill(SKPath devicePath) => builder.AddPath(devicePath);

    public void AddStroke(GraphicsState gs, SKPath devicePath, SKMatrix? strokeMatrix)
    {
        if (strokeOutlines)
        {
            using var outline = SkiaRenderer.StrokeOutline(gs, devicePath, strokeMatrix);
            builder.AddPath(outline);
        }
        else
        {
            builder.AddPath(devicePath);
        }
    }

    /// <summary>集めたパス（呼び出し側で Dispose する）。</summary>
    public SKPath Detach() => builder.Detach();

    public void Dispose() => builder.Dispose();
}
