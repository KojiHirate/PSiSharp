using SkiaSharp;

namespace PsCore.Graphics;

/// <summary>
/// <c>makepattern</c> で作ったパターン（PLRM 4.9）。
/// <list type="bullet">
/// <item>PatternType 1（タイリング）: <c>/PaintProc</c> が描いたセルを <c>/XStep</c> <c>/YStep</c> ごとに並べる。
/// セルは <c>makepattern</c> の時点で描画命令として記録する（<see cref="Cell"/>。座標はセルを記録したときのデバイス空間＝
/// パターン空間の原点のタイル）。PaintType 1 は色付き、2 は色なし（形だけを <c>setpattern</c> で指定した色で塗る）。</item>
/// <item>PatternType 2（シェーディング）: <c>/Shading</c> でパターン空間を塗る。</item>
/// </list>
/// </summary>
public sealed class Pattern
{
    private Pattern(int type, SKMatrix matrix)
    {
        Type = type;
        Matrix = matrix;
    }

    /// <summary>何も塗らないパターン（<c>/Pattern setcolorspace</c> の直後の色）。</summary>
    public static Pattern None { get; } = new(0, SKMatrix.Identity);

    public int Type { get; }

    /// <summary>パターン空間 → デバイス空間（<c>makepattern</c> の行列 × その時点の CTM）。</summary>
    public SKMatrix Matrix { get; }

    /// <summary>1 = 色付き、2 = 色なし（タイリングのみ）。</summary>
    public int PaintType { get; private init; } = 1;

    /// <summary>セルの範囲（パターン空間）。</summary>
    public SKRect BBox { get; private init; }

    public double XStep { get; private init; }

    public double YStep { get; private init; }

    /// <summary>記録したセル（デバイス空間）。<c>/PaintProc</c> の実行が終わるまでは null。</summary>
    public SKPicture? Cell { get; internal set; }

    /// <summary>
    /// 色なしパターンのセルの形（デバイス空間のパスと、塗ったときのクリップ）。セルがすべてパスで描かれた場合だけ。
    /// SVG 出力ではこれを指定の色で塗る。
    /// </summary>
    public IReadOnlyList<(SKPath Path, SKPath? Clip)>? Stencil { get; internal set; }

    /// <summary>シェーディングパターンのシェーディング（シェーディング空間＝パターン空間）。</summary>
    public Shading? Shading { get; private init; }

    public bool IsUncolored => Type == 1 && PaintType == 2;

    public static Pattern CreateTiling(SKMatrix matrix, int paintType, SKRect bbox, double xStep, double yStep) =>
        new(1, matrix) { PaintType = paintType, BBox = bbox, XStep = xStep, YStep = yStep };

    public static Pattern CreateShading(SKMatrix matrix, Shading shading) => new(2, matrix) { Shading = shading };
}

/// <summary>
/// 現在の色としてのパターン（<c>setpattern</c>）。色なしパターンでは形を塗る色 <see cref="Color"/> も持つ。
/// </summary>
public sealed record PatternPaint(Pattern Pattern, SKColor Color);
