using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Graphics;

/// <summary>
/// PostScript のフォント名（例: <c>Times-BoldItalic</c>）を OS で利用可能な <see cref="SKTypeface"/> に解決する。
/// 標準 35 フォントは代替ファミリー候補を順に試し、見つからなければ同系統の汎用ファミリー、最終的に
/// <see cref="SKTypeface.Default"/> にフォールバックする（findfont はエラーにしない）。
/// </summary>
public static partial class FontResolver
{
    private static readonly string[] SerifFamilies = ["Times New Roman", "Times", "Liberation Serif", "Nimbus Roman", "DejaVu Serif", "serif"];
    private static readonly string[] SansFamilies = ["Arial", "Helvetica", "Liberation Sans", "Nimbus Sans", "DejaVu Sans", "sans-serif"];
    private static readonly string[] MonoFamilies = ["Courier New", "Courier", "Liberation Mono", "Nimbus Mono PS", "DejaVu Sans Mono", "monospace"];

    // PostScript のファミリー名（スタイル接尾辞を除いた部分）→ 候補ファミリー
    private static readonly Dictionary<string, string[]> KnownFamilies = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Times"] = SerifFamilies,
        ["Helvetica"] = SansFamilies,
        ["Helvetica-Narrow"] = ["Arial Narrow", .. SansFamilies],
        ["Courier"] = MonoFamilies,
        ["Symbol"] = ["Symbol", "Standard Symbols PS", .. SerifFamilies],
        ["AvantGarde"] = ["Century Gothic", "URW Gothic", .. SansFamilies],
        ["Bookman"] = ["Bookman Old Style", "URW Bookman", .. SerifFamilies],
        ["NewCenturySchlbk"] = ["Century Schoolbook", "C059", .. SerifFamilies],
        ["Palatino"] = ["Palatino Linotype", "Palatino", "P052", .. SerifFamilies],
        ["ZapfChancery"] = ["Monotype Corsiva", "Z003", .. SerifFamilies],
        ["ZapfDingbats"] = ["Wingdings", "D050000L", .. SansFamilies],
    };

    // (cidfmap, フォント名) ごとに解決結果をキャッシュする（cidfmap が違えば結果も違う）
    private static readonly ConcurrentDictionary<(CidFontMap Map, string Name), SKTypeface> Cache = new();

    // ---- 日本語（Type 0 / CID）フォント ----

    private static readonly string[] MinchoFamilies =
    [
        "Yu Mincho", "MS Mincho", "MS PMincho", "Hiragino Mincho ProN", "Noto Serif CJK JP", "Noto Serif JP",
        "Source Han Serif JP", "IPAexMincho", "IPAMincho",
    ];

    private static readonly string[] GothicFamilies =
    [
        "Yu Gothic", "Meiryo", "MS Gothic", "MS PGothic", "Hiragino Sans", "Hiragino Kaku Gothic ProN",
        "Noto Sans CJK JP", "Noto Sans JP", "Source Han Sans JP", "IPAexGothic", "IPAGothic",
    ];

    // 単独の H / V（JIS 2 バイト）を CMap とみなすのは、日本語の CIDFont 名の場合だけ（欧文フォント名の誤判定を防ぐ）
    private static readonly string[] JapaneseBaseFonts =
    [
        "Ryumin", "GothicBBB", "HeiseiMin", "HeiseiKakuGo", "HeiseiMaruGo", "MidashiMin", "MidashiGo",
        "KozMin", "KozGo", "Jun101", "Jun201", "Jun34", "Jun501", "ShinGo", "FutoMinA101", "FutoGoB101", "MaruGo",
    ];

    /// <summary>
    /// 日本語の合成フォント名 <c>&lt;CIDFont&gt;-&lt;CMap&gt;</c> を分解する（例: <c>Ryumin-Light-RKSJ-H</c> → (Ryumin-Light, RKSJ-H)）。
    /// CMap が付いていなければ (name, null)。単独の H / V は、CIDFont 名が既知の日本語フォントか cidfmap に定義されている場合だけ CMap とみなす。
    /// </summary>
    public static (string BaseFont, string? CMap) SplitCMap(string postScriptName, CidFontMap? cidFontMap = null)
    {
        var m = CMapPattern().Match(postScriptName);
        if (!m.Success)
        {
            return (postScriptName, null);
        }

        var baseFont = m.Groups["base"].Value;
        var cmap = m.Groups["cmap"].Value;
        if (cmap is "H" or "V"
            && !JapaneseBaseFonts.Any(b => baseFont.StartsWith(b, StringComparison.OrdinalIgnoreCase))
            && !(cidFontMap ?? CidFontMap.Default).Contains(baseFont))
        {
            return (postScriptName, null);
        }

        return (baseFont, cmap);
    }

    /// <summary>フォント名から文字列の解釈規則を決める（CMap が無ければ Latin-1）。</summary>
    public static PsTextEncoding ResolveEncoding(string postScriptName, CidFontMap? cidFontMap = null)
    {
        var (_, cmap) = SplitCMap(postScriptName, cidFontMap);
        return cmap switch
        {
            null => PsTextEncoding.Latin1,
            _ when cmap.Contains("RKSJ", StringComparison.Ordinal) => PsTextEncoding.ShiftJis,
            _ when cmap.StartsWith("EUC", StringComparison.Ordinal) => PsTextEncoding.EucJp,
            _ when cmap.Contains("UTF8", StringComparison.Ordinal) => PsTextEncoding.Utf8,
            _ when cmap.Contains("UTF16", StringComparison.Ordinal) || cmap.Contains("UCS2", StringComparison.Ordinal) => PsTextEncoding.Utf16BE,
            _ when cmap.Contains("UTF32", StringComparison.Ordinal) => PsTextEncoding.Utf32BE,
            _ => PsTextEncoding.Jis,
        };
    }

    /// <summary>フォント名から書字方向（WMode）を決める。CMap が <c>-V</c>（または単独の <c>V</c>）なら 1 = 縦書き。</summary>
    public static int ResolveWritingMode(string postScriptName, CidFontMap? cidFontMap = null) =>
        SplitCMap(postScriptName, cidFontMap).CMap is { } cmap && (cmap == "V" || cmap.EndsWith("-V", StringComparison.Ordinal)) ? 1 : 0;

    /// <summary>
    /// フォント名を OS のフォントに解決する。日本語の合成フォント名は、まず cidfmap（省略時は <see cref="CidFontMap.Default"/>）で
    /// CIDFont 名を実体フォントに対応付け、定義が無いか実体が見つからなければ名前から明朝系／ゴシック系を推測する。
    /// </summary>
    public static SKTypeface Resolve(string postScriptName, CidFontMap? cidFontMap = null) =>
        Cache.GetOrAdd((cidFontMap ?? CidFontMap.Default, postScriptName), key => ResolveUncached(key.Name, key.Map));

    /// <summary>フォント名を (ファミリー, 太字, 斜体) に分解する。例: <c>Helvetica-BoldOblique</c> → (Helvetica, true, true)。</summary>
    public static (string Family, bool Bold, bool Italic) Parse(string postScriptName)
    {
        // Times は "Times-Roman" のように標準スタイルにも接尾辞が付く
        foreach (var family in KnownFamilies.Keys.OrderByDescending(k => k.Length))
        {
            if (postScriptName.Equals(family, StringComparison.OrdinalIgnoreCase)
                || postScriptName.StartsWith(family + "-", StringComparison.OrdinalIgnoreCase))
            {
                var style = postScriptName[family.Length..];
                return (family, IsBold(style), IsItalic(style));
            }
        }

        var dash = postScriptName.IndexOf('-');
        if (dash > 0)
        {
            var style = postScriptName[dash..];
            return (postScriptName[..dash], IsBold(style), IsItalic(style));
        }

        return (postScriptName, false, false);
    }

    private static SKTypeface ResolveUncached(string postScriptName, CidFontMap cidFontMap)
    {
        var (baseFont, cmap) = SplitCMap(postScriptName, cidFontMap);
        if (cmap is not null)
        {
            return cidFontMap.Resolve(baseFont) ?? ResolveJapanese(baseFont);
        }

        var (family, bold, italic) = Parse(postScriptName);
        var style = new SKFontStyle(
            bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
            SKFontStyleWidth.Normal,
            italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);

        var candidates = KnownFamilies.TryGetValue(family, out var known)
            ? known
            : [family, .. GuessFamilies(family)];

        foreach (var candidate in candidates)
        {
            var typeface = SKTypeface.FromFamilyName(candidate, style);
            // 見つからない場合 Skia は既定フォントを返すので、ファミリー名が一致したものだけ採用する
            if (typeface is not null && typeface.FamilyName.Equals(candidate, StringComparison.OrdinalIgnoreCase))
            {
                return typeface;
            }
        }

        // 汎用名（serif 等）や既定フォントでも、要求スタイルはできるだけ反映する
        return SKTypeface.FromFamilyName(null, style) ?? SKTypeface.Default;
    }

    /// <summary>
    /// 日本語の CIDFont 名からゴシック系／明朝系を判断し、OS の日本語フォントに対応付ける。
    /// 候補が無ければ「あ」を表示できるフォントを OS に探させる。
    /// </summary>
    private static SKTypeface ResolveJapanese(string baseFont)
    {
        var gothic = baseFont.Contains("Go", StringComparison.Ordinal)
                     || baseFont.Contains("Jun", StringComparison.Ordinal)
                     || baseFont.Contains("Gothic", StringComparison.OrdinalIgnoreCase);
        var weight = WeightOf(baseFont);
        var style = new SKFontStyle(weight, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);

        foreach (var candidate in gothic ? GothicFamilies : MinchoFamilies)
        {
            var typeface = SKTypeface.FromFamilyName(candidate, style);
            if (typeface is not null
                && typeface.FamilyName.Equals(candidate, StringComparison.OrdinalIgnoreCase)
                && SupportsJapanese(typeface))
            {
                return typeface;
            }
        }

        return SKFontManager.Default.MatchCharacter(null, style, ["ja-JP"], 'あ')
               ?? SKFontManager.Default.MatchCharacter('あ')
               ?? SKTypeface.Default;
    }

    /// <summary>かな・漢字のグリフを持つフォントか。</summary>
    public static bool SupportsJapanese(SKTypeface typeface)
    {
        using var font = new SKFont(typeface);
        return font.ContainsGlyphs("あア漢");
    }

    /// <summary>日本語フォント名の太さ表記（W3〜W9, Light, Medium, Bold など）を Skia の太さに変換する。</summary>
    private static SKFontStyleWeight WeightOf(string baseFont)
    {
        var w = WeightPattern().Match(baseFont);
        if (w.Success)
        {
            // W3 = 300 … W9 = 900（モリサワ・平成書体などの慣用）
            return (SKFontStyleWeight)(int.Parse(w.Groups[1].Value) * 100);
        }

        return baseFont switch
        {
            _ when baseFont.Contains("Heavy", StringComparison.OrdinalIgnoreCase) || baseFont.Contains("Black", StringComparison.OrdinalIgnoreCase) => SKFontStyleWeight.Black,
            _ when baseFont.Contains("Bold", StringComparison.OrdinalIgnoreCase) => SKFontStyleWeight.Bold,
            _ when baseFont.Contains("Light", StringComparison.OrdinalIgnoreCase) => SKFontStyleWeight.Normal,
            _ => SKFontStyleWeight.Normal,
        };
    }

    // <CIDFont>-<CMap>。CMap は Adobe-Japan1 の代表的なもの（横書き H / 縦書き V）
    [GeneratedRegex(@"^(?<base>.+?)-(?<cmap>(?:(?:90ms|90msp|90pv|83pv|Add|Ext)-)?RKSJ-[HV]|EUC-[HV]|UniJIS(?:2004|X|X2004)?-(?:UTF8|UTF16|UTF32|UCS2(?:-HW)?)-[HV]|[HV])$")]
    private static partial Regex CMapPattern();

    [GeneratedRegex(@"-W([1-9])\b")]
    private static partial Regex WeightPattern();

    private static string[] GuessFamilies(string family) =>
        family.Contains("Mono", StringComparison.OrdinalIgnoreCase) || family.Contains("Courier", StringComparison.OrdinalIgnoreCase)
            ? MonoFamilies
            : family.Contains("Serif", StringComparison.OrdinalIgnoreCase) && !family.Contains("Sans", StringComparison.OrdinalIgnoreCase)
                || family.Contains("Times", StringComparison.OrdinalIgnoreCase)
                ? SerifFamilies
                : SansFamilies;

    private static bool IsBold(string style) =>
        style.Contains("Bold", StringComparison.OrdinalIgnoreCase)
        || style.Contains("Black", StringComparison.OrdinalIgnoreCase)
        || style.Contains("Heavy", StringComparison.OrdinalIgnoreCase)
        || style.Contains("Demi", StringComparison.OrdinalIgnoreCase);

    private static bool IsItalic(string style) =>
        style.Contains("Italic", StringComparison.OrdinalIgnoreCase)
        || style.Contains("Oblique", StringComparison.OrdinalIgnoreCase);
}
