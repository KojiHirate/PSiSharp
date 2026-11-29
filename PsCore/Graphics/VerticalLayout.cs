using System.Globalization;
using SkiaSharp;

namespace PsCore.Graphics;

/// <summary>縦書きで 1 文字をどう置くか。</summary>
public enum VerticalGlyphKind
{
    /// <summary>そのまま正立させて置く（漢字・かな・欧文など）。</summary>
    Upright,

    /// <summary>Unicode の縦書き用表示形（例: 「 → ﹁）に置き換えて正立させる。</summary>
    PresentationForm,

    /// <summary>90° 時計回りに回転させる（長音記号・波ダッシュ・ダッシュ、表示形の無い括弧類）。</summary>
    Rotated,

    /// <summary>正立のまま字面を右上へずらす（句読点・小書きの仮名）。</summary>
    Shifted,
}

/// <param name="Text">描くテキスト要素（表示形に置き換えた後のもの）。</param>
/// <param name="Kind">置き方。</param>
/// <param name="Dx">追加のずらし量（em、右が正）。</param>
/// <param name="Dy">追加のずらし量（em、上が正）。</param>
public readonly record struct VerticalGlyph(string Text, VerticalGlyphKind Kind, float Dx = 0, float Dy = 0);

/// <summary>
/// 縦書き（WMode 1）の字送りと字形の選択。
/// <para>
/// PLRM の CID フォントの既定の縦書きメトリクス（DW2 = [880 −1000]）に従い、各文字の原点は字面の上端中央、
/// 位置ベクトル v = (横幅 / 2, 0.88 em)、送りは (0, −1 em)。座標はグリフ空間（1 em = 1、Y 上向き）。
/// </para>
/// <para>
/// 本来はフォントの OpenType <c>vert</c> 機能で縦書き用グリフに置き換えるが、Skia は文字の整形を行わないため、
/// 日本語で頻出する記号だけを規則で処理する。
/// </para>
/// </summary>
public static class VerticalLayout
{
    /// <summary>縦書きの原点から横書きのベースラインまでの距離（em）。PLRM 既定の DW2 の 880。</summary>
    public const float VerticalOriginY = 0.88f;

    /// <summary>1 文字あたりの縦の送り（em）。PLRM 既定の DW2 の −1000。</summary>
    public const float VerticalAdvance = 1f;

    // 全角の字面の枠（−0.12〜0.88 em）の中心。回転した文字を左右中央に置くのに使う
    private const float EmBoxCenterY = 0.38f;

    /// <summary>縦書き用表示形（Vertical Forms / CJK Compatibility Forms）への対応。</summary>
    private static readonly Dictionary<string, string> PresentationForms = new()
    {
        ["，"] = "︐", ["、"] = "︑", ["。"] = "︒", ["："] = "︓", ["；"] = "︔",
        ["！"] = "︕", ["？"] = "︖", ["〖"] = "︗", ["〗"] = "︘", ["…"] = "︙",
        ["‥"] = "︰", ["—"] = "︱", ["―"] = "︱", ["（"] = "︵", ["）"] = "︶",
        ["｛"] = "︷", ["｝"] = "︸", ["〔"] = "︹", ["〕"] = "︺", ["【"] = "︻",
        ["】"] = "︼", ["《"] = "︽", ["》"] = "︾", ["〈"] = "︿", ["〉"] = "﹀",
        ["「"] = "﹁", ["」"] = "﹂", ["『"] = "﹃", ["』"] = "﹄", ["［"] = "﹇",
        ["］"] = "﹈", ["＿"] = "︳",
    };

    /// <summary>常に 90° 回転させる文字（縦書き用の表示形が無いもの）。</summary>
    private static readonly HashSet<string> AlwaysRotated =
    [
        "ー", "－", "～", "〜", "‐", "＝", "→", "←", "≒", "｜",
    ];

    /// <summary>表示形が無ければ 90° 回転で代用する文字（括弧類・リーダー・ダッシュ）。</summary>
    private static readonly HashSet<string> RotatedFallback =
    [
        "（", "）", "｛", "｝", "〔", "〕", "【", "】", "《", "》", "〈", "〉", "「", "」", "『", "』",
        "［", "］", "〖", "〗", "…", "‥", "—", "―", "＿",
    ];

    /// <summary>表示形が無ければ右上へずらす句読点（横書きでは左下に置かれる字形）。</summary>
    private static readonly HashSet<string> Punctuation = ["、", "。", "，", "．"];

    /// <summary>小書きの仮名（縦書きでは右上寄りに置く）。</summary>
    private static readonly HashSet<string> SmallKana =
    [
        "ぁ", "ぃ", "ぅ", "ぇ", "ぉ", "っ", "ゃ", "ゅ", "ょ", "ゎ", "ゕ", "ゖ",
        "ァ", "ィ", "ゥ", "ェ", "ォ", "ッ", "ャ", "ュ", "ョ", "ヮ", "ヵ", "ヶ",
    ];

    /// <summary>文字列をテキスト要素（結合文字・サロゲートペアを 1 つとして）に分ける。</summary>
    public static IEnumerable<string> TextElements(string text)
    {
        var e = StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext())
        {
            yield return e.GetTextElement();
        }
    }

    /// <summary>1 文字の置き方を決める。<paramref name="hasGlyph"/> はフォントがその文字のグリフを持つか。</summary>
    public static VerticalGlyph Classify(string element, Func<string, bool> hasGlyph)
    {
        if (PresentationForms.TryGetValue(element, out var form) && hasGlyph(form))
        {
            return new VerticalGlyph(form, VerticalGlyphKind.PresentationForm);
        }

        if (AlwaysRotated.Contains(element) || RotatedFallback.Contains(element))
        {
            return new VerticalGlyph(element, VerticalGlyphKind.Rotated);
        }

        if (Punctuation.Contains(element))
        {
            // 横書きの句読点（左下）を縦書きの位置（右上）へ
            return new VerticalGlyph(element, VerticalGlyphKind.Shifted, 0.55f, 0.6f);
        }

        if (SmallKana.Contains(element))
        {
            return new VerticalGlyph(element, VerticalGlyphKind.Shifted, 0.1f, 0.1f);
        }

        return new VerticalGlyph(element, VerticalGlyphKind.Upright);
    }

    /// <summary>
    /// 1 文字分の変換（横書きのグリフ空間 → 縦書きの文字の原点を基準にしたグリフ空間）。
    /// <paramref name="width"/> はその文字の横書きでの送り幅（em）。
    /// </summary>
    public static SKMatrix GlyphTransform(VerticalGlyph glyph, float width) => glyph.Kind switch
    {
        // 横書きのグリフを 90° 時計回り: ベースラインが下向き、字の「上」が右向きになる。
        // 字面の枠の中心を左右中央に、文字の長さを 1 em の枠の上下中央に置く
        VerticalGlyphKind.Rotated => SKMatrix
            .CreateTranslation(-EmBoxCenterY, -(VerticalAdvance - width) / 2)
            .PreConcat(new SKMatrix(0, 1, 0, -1, 0, 0, 0, 0, 1)),
        // 正立: 原点 = 字面の上端中央 → 横書きの原点は v = (w/2, 0.88) だけ左下
        _ => SKMatrix.CreateTranslation(-width / 2 + glyph.Dx, -VerticalOriginY + glyph.Dy),
    };
}
