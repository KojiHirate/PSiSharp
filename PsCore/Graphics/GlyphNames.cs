using System.Globalization;
using PsCore.Types;

namespace PsCore.Graphics;

/// <summary>
/// 欧文フォントの符号化（Encoding 配列）とグリフ名。
/// <para>
/// PostScript の欧文フォントは、文字列の各バイトを <c>/Encoding</c> 配列（256 個のグリフ名）でグリフ名にし、そのグリフを描く。
/// PSiSharp は OS の TrueType / OpenType フォントで描くので、グリフ名を Unicode の文字に変換して描く
/// （Adobe Glyph List の名前、<c>uniXXXX</c> / <c>uXXXX</c>〜<c>uXXXXXX</c>、<c>.</c> 以降の接尾辞は無視）。
/// 対応しない名前と <c>.notdef</c> は何も描かず、幅も 0。
/// </para>
/// </summary>
public static class GlyphNames
{
    public const string NotDef = ".notdef";

    /// <summary>StandardEncoding（PLRM 付録 E.6）。欧文フォントの既定。</summary>
    public static IReadOnlyList<string> StandardEncoding => Standard.Value;

    // 下の名前の表より先に初期化されないよう、最初に使うときに作る
    private static readonly Lazy<IReadOnlyList<string>> Standard = new(() => Build(new Dictionary<int, string>
    {
        [0x27] = "quoteright", [0x60] = "quoteleft",
        [0xA1] = "exclamdown", [0xA2] = "cent", [0xA3] = "sterling", [0xA4] = "fraction", [0xA5] = "yen", [0xA6] = "florin",
        [0xA7] = "section", [0xA8] = "currency", [0xA9] = "quotesingle", [0xAA] = "quotedblleft", [0xAB] = "guillemotleft",
        [0xAC] = "guilsinglleft", [0xAD] = "guilsinglright", [0xAE] = "fi", [0xAF] = "fl",
        [0xB1] = "endash", [0xB2] = "dagger", [0xB3] = "daggerdbl", [0xB4] = "periodcentered", [0xB6] = "paragraph",
        [0xB7] = "bullet", [0xB8] = "quotesinglbase", [0xB9] = "quotedblbase", [0xBA] = "quotedblright",
        [0xBB] = "guillemotright", [0xBC] = "ellipsis", [0xBD] = "perthousand", [0xBF] = "questiondown",
        [0xC1] = "grave", [0xC2] = "acute", [0xC3] = "circumflex", [0xC4] = "tilde", [0xC5] = "macron", [0xC6] = "breve",
        [0xC7] = "dotaccent", [0xC8] = "dieresis", [0xCA] = "ring", [0xCB] = "cedilla", [0xCD] = "hungarumlaut",
        [0xCE] = "ogonek", [0xCF] = "caron", [0xD0] = "emdash",
        [0xE1] = "AE", [0xE3] = "ordfeminine", [0xE8] = "Lslash", [0xE9] = "Oslash", [0xEA] = "OE", [0xEB] = "ordmasculine",
        [0xF1] = "ae", [0xF5] = "dotlessi", [0xF8] = "lslash", [0xF9] = "oslash", [0xFA] = "oe", [0xFB] = "germandbls",
    }));

    /// <summary>ISOLatin1Encoding（PLRM 付録 E.7）。0x27 / 0x60 は quoteright / quoteleft、0x2D は minus のまま（PLRM どおり）。</summary>
    public static IReadOnlyList<string> ISOLatin1Encoding => IsoLatin1.Value;

    private static readonly Lazy<IReadOnlyList<string>> IsoLatin1 = new(BuildIsoLatin1);

    // Latin-1 の上半分（0xA0〜0xFF）のグリフ名
    private static readonly string[] Latin1Upper =
    [
        "space", "exclamdown", "cent", "sterling", "currency", "yen", "brokenbar", "section",
        "dieresis", "copyright", "ordfeminine", "guillemotleft", "logicalnot", "hyphen", "registered", "macron",
        "degree", "plusminus", "twosuperior", "threesuperior", "acute", "mu", "paragraph", "periodcentered",
        "cedilla", "onesuperior", "ordmasculine", "guillemotright", "onequarter", "onehalf", "threequarters", "questiondown",
        "Agrave", "Aacute", "Acircumflex", "Atilde", "Adieresis", "Aring", "AE", "Ccedilla",
        "Egrave", "Eacute", "Ecircumflex", "Edieresis", "Igrave", "Iacute", "Icircumflex", "Idieresis",
        "Eth", "Ntilde", "Ograve", "Oacute", "Ocircumflex", "Otilde", "Odieresis", "multiply",
        "Oslash", "Ugrave", "Uacute", "Ucircumflex", "Udieresis", "Yacute", "Thorn", "germandbls",
        "agrave", "aacute", "acircumflex", "atilde", "adieresis", "aring", "ae", "ccedilla",
        "egrave", "eacute", "ecircumflex", "edieresis", "igrave", "iacute", "icircumflex", "idieresis",
        "eth", "ntilde", "ograve", "oacute", "ocircumflex", "otilde", "odieresis", "divide",
        "oslash", "ugrave", "uacute", "ucircumflex", "udieresis", "yacute", "thorn", "ydieresis",
    ];

    // ASCII の印字可能文字（0x20〜0x7E）のグリフ名
    private static readonly string[] Ascii =
    [
        "space", "exclam", "quotedbl", "numbersign", "dollar", "percent", "ampersand", "quotesingle",
        "parenleft", "parenright", "asterisk", "plus", "comma", "hyphen", "period", "slash",
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine",
        "colon", "semicolon", "less", "equal", "greater", "question", "at",
        "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M", "N", "O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z",
        "bracketleft", "backslash", "bracketright", "asciicircum", "underscore", "grave",
        "a", "b", "c", "d", "e", "f", "g", "h", "i", "j", "k", "l", "m", "n", "o", "p", "q", "r", "s", "t", "u", "v", "w", "x", "y", "z",
        "braceleft", "bar", "braceright", "asciitilde",
    ];

    // グリフ名 → Unicode（ASCII・Latin-1 は表から、それ以外は Adobe Glyph List の主なもの）
    private static readonly Dictionary<string, string> ToText = BuildToText();

    private static IReadOnlyList<string> Build(Dictionary<int, string> upper)
    {
        var names = Enumerable.Repeat(NotDef, 256).ToArray();
        for (var c = 0x20; c <= 0x7E; c++)
        {
            names[c] = Ascii[c - 0x20];
        }

        foreach (var (code, name) in upper)
        {
            names[code] = name;
        }

        return names;
    }

    private static IReadOnlyList<string> BuildIsoLatin1()
    {
        var names = Build(new Dictionary<int, string>
        {
            [0x27] = "quoteright", [0x2D] = "minus", [0x60] = "quoteleft",
            [0x90] = "dotlessi", [0x91] = "grave", [0x92] = "acute", [0x93] = "circumflex", [0x94] = "tilde", [0x95] = "macron",
            [0x96] = "breve", [0x97] = "dotaccent", [0x98] = "dieresis", [0x9A] = "ring", [0x9B] = "cedilla",
            [0x9D] = "hungarumlaut", [0x9E] = "ogonek", [0x9F] = "caron",
        }).ToArray();
        for (var c = 0xA0; c <= 0xFF; c++)
        {
            names[c] = Latin1Upper[c - 0xA0];
        }

        return names;
    }

    private static Dictionary<string, string> BuildToText()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var c = 0x20; c <= 0x7E; c++)
        {
            map[Ascii[c - 0x20]] = ((char)c).ToString();
        }

        for (var c = 0xA1; c <= 0xFF; c++)
        {
            map.TryAdd(Latin1Upper[c - 0xA0], ((char)c).ToString());
        }

        foreach (var (name, code) in new (string, int)[]
        {
            ("quoteright", 0x2019), ("quoteleft", 0x2018), ("quotedblleft", 0x201C), ("quotedblright", 0x201D),
            ("quotesinglbase", 0x201A), ("quotedblbase", 0x201E), ("guilsinglleft", 0x2039), ("guilsinglright", 0x203A),
            ("fraction", 0x2044), ("florin", 0x0192), ("fi", 0xFB01), ("fl", 0xFB02), ("endash", 0x2013), ("emdash", 0x2014),
            ("dagger", 0x2020), ("daggerdbl", 0x2021), ("bullet", 0x2022), ("ellipsis", 0x2026), ("perthousand", 0x2030),
            ("circumflex", 0x02C6), ("tilde", 0x02DC), ("breve", 0x02D8), ("dotaccent", 0x02D9), ("ring", 0x02DA),
            ("hungarumlaut", 0x02DD), ("ogonek", 0x02DB), ("caron", 0x02C7), ("dotlessi", 0x0131),
            ("Lslash", 0x0141), ("lslash", 0x0142), ("OE", 0x0152), ("oe", 0x0153), ("Scaron", 0x0160), ("scaron", 0x0161),
            ("Zcaron", 0x017D), ("zcaron", 0x017E), ("Ydieresis", 0x0178), ("minus", 0x2212), ("Euro", 0x20AC),
            ("trademark", 0x2122), ("space", 0x20), ("nbspace", 0xA0), ("sfthyphen", 0xAD), ("periodcentered", 0xB7),
            ("Delta", 0x2206), ("Omega", 0x2126), ("pi", 0x03C0), ("mu", 0xB5), ("lozenge", 0x25CA), ("notequal", 0x2260),
            ("lessequal", 0x2264), ("greaterequal", 0x2265), ("infinity", 0x221E), ("summation", 0x2211), ("product", 0x220F),
            ("integral", 0x222B), ("radical", 0x221A), ("approxequal", 0x2248), ("partialdiff", 0x2202),
        })
        {
            map[name] = char.ConvertFromUtf32(code);
        }

        map["hyphen"] = "-";
        map["grave"] = "`";
        return map;
    }

    /// <summary>グリフ名を描く文字に変換する。対応しなければ null（<c>.notdef</c> と同じく何も描かない）。</summary>
    public static string? ToUnicode(string name)
    {
        if (name == NotDef || name.Length == 0)
        {
            return null;
        }

        var dot = name.IndexOf('.', 1);
        var baseName = dot > 0 ? name[..dot] : name;   // a.sc → a（字形の別名）
        if (ToText.TryGetValue(baseName, out var text))
        {
            return text;
        }

        // uniXXXX（4 桁ずつ複数可）・uXXXX〜uXXXXXX
        if (baseName.StartsWith("uni", StringComparison.Ordinal) && baseName.Length >= 7 && (baseName.Length - 3) % 4 == 0)
        {
            var result = new System.Text.StringBuilder();
            for (var k = 3; k < baseName.Length; k += 4)
            {
                if (!int.TryParse(baseName.AsSpan(k, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code) || code is >= 0xD800 and <= 0xDFFF)
                {
                    return null;
                }

                result.Append((char)code);
            }

            return result.ToString();
        }

        if (baseName.Length is >= 5 and <= 7 && baseName[0] == 'u'
            && int.TryParse(baseName.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var scalar)
            && scalar is >= 0 and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF))
        {
            return char.ConvertFromUtf32(scalar);
        }

        return null;
    }

    /// <summary>
    /// 文字列のバイト列を Encoding 配列でグリフ名にし、描く文字列にする（<c>.notdef</c> や対応しない名前は飛ばす）。
    /// 配列の要素が名前でなければ（あるいは 256 個に満たなければ）その文字は .notdef として扱う。
    /// </summary>
    public static string Decode(ReadOnlySpan<byte> bytes, PsArray encoding)
    {
        var result = new System.Text.StringBuilder(bytes.Length);
        foreach (var b in bytes)
        {
            if (b < encoding.Length && encoding[b] is PsName name && ToUnicode(name.Name) is { } text)
            {
                result.Append(text);
            }
        }

        return result.ToString();
    }

    /// <summary>グリフ名の配列を PostScript の配列（リテラル名 256 個）にする。</summary>
    public static PsArray ToArray(IReadOnlyList<string> names) => new(names.Select(n => (PsObject)PsName.Literal(n)).ToArray());
}
