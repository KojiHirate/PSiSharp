using PsCore.Types;
using SkiaSharp;

namespace PsCore.Graphics;

/// <summary>
/// 字形をフォント自身のデータから作るフォント（埋め込み Type 1 = <see cref="Type1Font"/>、Type 42 = <see cref="Type42Font"/>）。
/// 字形はグリフ名で引き、パスと字送りは 1000 単位のグリフ空間（<see cref="PsFont.FontMatrix"/> × 0.001 でユーザー空間）。
/// </summary>
public abstract class OutlineFont
{
    protected OutlineFont(PsDict fontDict) => FontDict = fontDict;

    /// <summary>元のフォント辞書（<c>get</c> などで読む・再エンコードで複製する）。</summary>
    public PsDict FontDict { get; }

    /// <summary>1 つの字形: パス（1000 単位のグリフ空間、Y 上向き）と字送り。</summary>
    public sealed record Glyph(SKPath Path, double AdvanceX, double AdvanceY)
    {
        /// <summary>左の余白（Type 1 の hsbw / sbw の sbx。字形の座標系）。CIDFont の /Metrics の [sbx wx] で字形をずらすのに使う。</summary>
        public double SideBearingX { get; init; }
    }

    /// <summary>名前の字形（無ければ .notdef の字形、それも無ければ null）。</summary>
    public abstract Glyph? GetGlyph(string name);
}
