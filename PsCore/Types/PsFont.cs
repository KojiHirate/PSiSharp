using SkiaSharp;

namespace PsCore.Types;

/// <summary>
/// フォントオブジェクト（<c>findfont</c> / <c>scalefont</c> / <c>makefont</c> の結果）。
/// <para>
/// <see cref="FontMatrix"/> はグリフ空間（1 単位 = 1pt フォントの 1pt、Y 軸上向き）からユーザー空間への変換。
/// <c>findfont</c> 直後は単位行列（1pt）で、<c>scalefont</c> / <c>makefont</c> が新しい行列を持つ新しいフォントを返す。
/// 元のフォントは変更されない（不変）。
/// </para>
/// </summary>
public sealed record PsFont(string Name, SKTypeface Typeface, SKMatrix FontMatrix) : PsObject
{
    /// <summary>文字列のバイト列を文字に解釈する規則（日本語フォントは名前末尾の CMap で決まる。欧文フォントは Latin-1）。</summary>
    public PsTextEncoding TextEncoding { get; init; } = PsTextEncoding.Latin1;

    /// <summary>
    /// 書字方向（PostScript の WMode）。0 = 横書き、1 = 縦書き（CMap 名が <c>-V</c> で終わる日本語フォント）。
    /// 縦書きでは各文字の原点が字面の上端中央になり、カレントポイントは下へ 1 em ずつ進む。
    /// </summary>
    public int WritingMode { get; init; }

    public bool IsVertical => WritingMode == 1;

    /// <summary>
    /// 欧文フォントの <c>/Encoding</c> 配列（256 個のグリフ名）。文字列の各バイトをこの配列でグリフ名にして描く。
    /// null なら <see cref="TextEncoding"/> でそのまま文字にする（日本語の CID フォント、Symbol など）。
    /// </summary>
    public PsArray? Encoding { get; init; }

    /// <summary>
    /// Type 3 フォントのフォント辞書（<c>/BuildChar</c> か <c>/BuildGlyph</c> で文字ごとに字形を描く）。null なら OS のフォントで描く。
    /// Type 3 フォントの <see cref="FontMatrix"/> も他のフォントと同じく「辞書の /FontMatrix × 1000」（1 単位のグリフ空間 → ユーザー空間）。
    /// </summary>
    public PsDict? Type3 { get; init; }

    public bool IsType3 => Type3 is not null;

    /// <summary>
    /// フォント自身のデータで字形を描くフォント（埋め込み Type 1 = <see cref="Graphics.Type1Font"/>、Type 42 = <see cref="Graphics.Type42Font"/>）。
    /// null なら OS のフォントで描く。文字列の各バイトは <see cref="Encoding"/> でグリフ名にして、その字形を描く。
    /// </summary>
    public Graphics.OutlineFont? Outline { get; init; }

    /// <summary>
    /// 埋め込みの CIDFont を子に持つ合成フォント（Type 0、FMapType 9）。文字列は CMap で CID にして、子の CIDFont の字形を描く。
    /// <see cref="FontMatrix"/> は Type 0 の辞書の /FontMatrix そのまま（字形は 1000 単位の空間 → × 0.001）。
    /// null なら合成フォントでない（OS のフォントで描く日本語のフォントも null）。
    /// </summary>
    public Graphics.CompositeFont? Composite { get; init; }

    public bool IsComposite => Composite is not null;

    /// <summary><c>makefont</c>: フォント行列に <paramref name="matrix"/> を後置した新しいフォント（グリフ空間 → F → M）。</summary>
    public PsFont Transform(SKMatrix matrix) => this with { FontMatrix = matrix.PreConcat(FontMatrix) };

    public override string TypeName => "fonttype";
    public override string ToString() => "--font:" + Name + "--";
}
