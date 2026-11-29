using System.Text;

namespace PsCore.Graphics;

/// <summary>
/// CMap（文字コード → CID の対応。PLRM 5.11.4、Adobe Technical Note #5014 / #5099）。
/// <list type="bullet">
/// <item>codespace の範囲: 文字コードのバイト数と、各バイトのとりうる範囲。文字列の先頭から 1〜4 バイトを順に試し、
/// どれかの範囲に入った長さを 1 文字とする（どれにも入らなければ 1 バイトを .notdef（CID 0）にする）。</item>
/// <item>cidrange / cidchar: コード → CID。notdefrange / notdefchar: 対応の無いコードに使う CID。後で定義したものが優先。</item>
/// <item>usecmap: 別の CMap の内容をそのまま取り込む。</item>
/// </list>
/// </summary>
public sealed class CMap
{
    // 範囲が広すぎる対応（Identity など）は個々の表にせず範囲のまま持つ
    private const long MaxExpandedRange = 0x10000;

    private readonly List<(byte[] Low, byte[] High)> codespace = [];
    private readonly Dictionary<long, int> cids = [];
    private readonly List<(int Length, uint Low, uint High, int Cid)> largeRanges = [];
    private readonly Dictionary<long, int> notdefs = [];
    private readonly List<(int Length, uint Low, uint High, int Cid)> notdefRanges = [];

    public CMap(string name) => Name = name;

    public string Name { get; set; }

    /// <summary>書字方向（0 = 横、1 = 縦）。</summary>
    public int WMode { get; set; }

    public (string Registry, string Ordering, int Supplement) SystemInfo { get; set; } = ("Adobe", "Identity", 0);

    /// <summary>codespace の範囲が 1 つも無い（形の正しくない CMap）。</summary>
    public bool IsEmpty => codespace.Count == 0;

    /// <summary>Identity-H / Identity-V: 2 バイトのコードがそのまま CID。</summary>
    public static CMap Identity(bool vertical)
    {
        var cmap = new CMap(vertical ? "Identity-V" : "Identity-H") { WMode = vertical ? 1 : 0 };
        cmap.AddCodespace([0, 0], [0xFF, 0xFF]);
        cmap.AddCidRange([0, 0], [0xFF, 0xFF], 0);
        return cmap;
    }

    private static long Key(int length, uint code) => ((long)length << 32) | code;

    private static uint ToCode(ReadOnlySpan<byte> bytes)
    {
        uint code = 0;
        foreach (var b in bytes)
        {
            code = (code << 8) | b;
        }

        return code;
    }

    public void AddCodespace(byte[] low, byte[] high)
    {
        if (low.Length == high.Length && low.Length is >= 1 and <= 4)
        {
            codespace.Add((low, high));
        }
    }

    public void AddCidRange(byte[] low, byte[] high, int cid) => AddRange(cids, largeRanges, low, high, cid);

    public void AddCidChar(byte[] code, int cid) => AddRange(cids, largeRanges, code, code, cid);


    public void AddNotdefChar(byte[] code, int cid) => AddRange(notdefs, notdefRanges, code, code, cid);

    private static void AddRange(Dictionary<long, int> table, List<(int, uint, uint, int)> ranges, byte[] low, byte[] high, int cid)
    {
        if (low.Length != high.Length || low.Length is < 1 or > 4)
        {
            return;
        }

        var (lo, hi) = (ToCode(low), ToCode(high));
        if (hi < lo)
        {
            return;
        }

        if (hi - lo >= MaxExpandedRange)
        {
            ranges.Add((low.Length, lo, hi, cid));
            return;
        }

        for (var code = lo; ; code++)
        {
            table[Key(low.Length, code)] = cid + (int)(code - lo);
            if (code == hi)
            {
                break;
            }
        }
    }

    /// <summary>usecmap: <paramref name="parent"/> の内容を取り込む（後から加える対応が優先）。</summary>
    public void Use(CMap parent)
    {
        codespace.AddRange(parent.codespace);
        foreach (var (k, v) in parent.cids)
        {
            cids[k] = v;
        }

        largeRanges.AddRange(parent.largeRanges);
        foreach (var (k, v) in parent.notdefs)
        {
            notdefs[k] = v;
        }

        notdefRanges.AddRange(parent.notdefRanges);
    }

    /// <summary>1 文字: 文字列の中の位置と長さ、文字コード（上位バイトから並べた値）、CID。</summary>
    public readonly record struct Character(int Start, int Length, int Code, int Cid);

    /// <summary>バイト列を文字に分けて CID にする。</summary>
    public List<Character> Decode(ReadOnlySpan<byte> bytes)
    {
        var result = new List<Character>();
        var p = 0;
        while (p < bytes.Length)
        {
            var length = MatchLength(bytes[p..]);
            if (length == 0)
            {
                result.Add(new Character(p, 1, bytes[p], 0));
                p++;
                continue;
            }

            var code = ToCode(bytes.Slice(p, length));
            result.Add(new Character(p, length, (int)code, Lookup(length, code)));
            p += length;
        }

        return result;
    }

    private int MatchLength(ReadOnlySpan<byte> bytes)
    {
        for (var length = 1; length <= 4 && length <= bytes.Length; length++)
        {
            foreach (var (low, high) in codespace)
            {
                if (low.Length != length)
                {
                    continue;
                }

                var inside = true;
                for (var k = 0; k < length && inside; k++)
                {
                    inside = bytes[k] >= low[k] && bytes[k] <= high[k];
                }

                if (inside)
                {
                    return length;
                }
            }
        }

        return 0;
    }

    private int Lookup(int length, uint code)
    {
        if (cids.TryGetValue(Key(length, code), out var cid))
        {
            return cid;
        }

        for (var k = largeRanges.Count - 1; k >= 0; k--)
        {
            var (len, lo, hi, start) = largeRanges[k];
            if (len == length && code >= lo && code <= hi)
            {
                return start + (int)(code - lo);
            }
        }

        if (notdefs.TryGetValue(Key(length, code), out var notdef))
        {
            return notdef;
        }

        foreach (var (len, lo, hi, start) in notdefRanges)
        {
            if (len == length && code >= lo && code <= hi)
            {
                return start;   // notdefrange は範囲のすべてのコードが同じ CID
            }
        }

        return 0;
    }

    /// <summary>
    /// CMap のリソースファイル（PostScript で書かれた CMap。Adobe の cmap-resources・Ghostscript の Resource/CMap など）を読む。
    /// PostScript として実行せず、begincodespacerange などの区切りと usecmap・/CMapName・/WMode・/CIDSystemInfo だけを解釈する。
    /// </summary>
    public static CMap Parse(string text, string name, Func<string, CMap?> resolveUseCMap)
    {
        var cmap = new CMap(name);
        var operands = new List<object>();
        string? registry = null, ordering = null;
        var supplement = 0;
        foreach (var token in Tokens(text))
        {
            if (token is not Keyword keyword)
            {
                operands.Add(token);
                continue;
            }

            switch (keyword.Text)
            {
                case "endcodespacerange":
                    for (var k = 0; k + 1 < operands.Count; k += 2)
                    {
                        if (operands[k] is byte[] lo && operands[k + 1] is byte[] hi)
                        {
                            cmap.AddCodespace(lo, hi);
                        }
                    }

                    break;
                case "endcidrange" or "endnotdefrange":
                    for (var k = 0; k + 2 < operands.Count; k += 3)
                    {
                        if (operands[k] is byte[] lo && operands[k + 1] is byte[] hi && operands[k + 2] is int cid)
                        {
                            if (keyword.Text == "endcidrange")
                            {
                                cmap.AddCidRange(lo, hi, cid);
                            }
                            else
                            {
                                cmap.AddNotdefRange(lo, hi, cid);
                            }
                        }
                    }

                    break;
                case "endcidchar" or "endnotdefchar":
                    for (var k = 0; k + 1 < operands.Count; k += 2)
                    {
                        if (operands[k] is byte[] code && operands[k + 1] is int cid)
                        {
                            if (keyword.Text == "endcidchar")
                            {
                                cmap.AddCidChar(code, cid);
                            }
                            else
                            {
                                cmap.AddNotdefChar(code, cid);
                            }
                        }
                    }

                    break;
                case "usecmap":
                    if (operands.Count > 0 && operands[^1] is NameToken parentName && resolveUseCMap(parentName.Text) is { } parent)
                    {
                        cmap.Use(parent);
                    }

                    break;
                case "def" when operands.Count >= 2 && operands[^2] is NameToken key:
                    switch (key.Text, operands[^1])
                    {
                        case ("WMode", int wmode):
                            cmap.WMode = wmode;
                            break;
                        case ("CMapName", NameToken cmapName):
                            cmap.Name = cmapName.Text;
                            break;
                        case ("Registry", byte[] r):
                            registry = Encoding.Latin1.GetString(r);
                            break;
                        case ("Ordering", byte[] o):
                            ordering = Encoding.Latin1.GetString(o);
                            break;
                        case ("Supplement", int s):
                            supplement = s;
                            break;
                    }

                    break;
            }

            operands.Clear();
        }

        if (registry is not null && ordering is not null)
        {
            cmap.SystemInfo = (registry, ordering, supplement);
        }

        return cmap;
    }

    /// <summary>notdefrange: 範囲のすべてのコードを同じ CID にする。</summary>
    public void AddNotdefRange(byte[] low, byte[] high, int cid)
    {
        if (low.Length != high.Length || low.Length is < 1 or > 4)
        {
            return;
        }

        notdefRanges.Add((low.Length, ToCode(low), ToCode(high), cid));
    }

    private sealed record NameToken(string Text);

    private sealed record Keyword(string Text);

    /// <summary>CMap ファイル用の最小限の字句解析: 16 進文字列（byte[]）・括弧の文字列（byte[]）・整数・名前・キーワード。</summary>
    private static IEnumerable<object> Tokens(string text)
    {
        var p = 0;
        while (p < text.Length)
        {
            var c = text[p];
            if (char.IsWhiteSpace(c) || c == '\0')
            {
                p++;
            }
            else if (c == '%')
            {
                while (p < text.Length && text[p] is not ('\n' or '\r'))
                {
                    p++;
                }
            }
            else if (c == '<' && p + 1 < text.Length && text[p + 1] == '<')
            {
                p += 2;
                yield return new Keyword("<<");
            }
            else if (c == '>' && p + 1 < text.Length && text[p + 1] == '>')
            {
                p += 2;
                yield return new Keyword(">>");
            }
            else if (c == '<')
            {
                var end = text.IndexOf('>', p);
                if (end < 0)
                {
                    yield break;
                }

                var hex = new string(text[(p + 1)..end].Where(char.IsAsciiHexDigit).ToArray());
                if (hex.Length % 2 == 1)
                {
                    hex += "0";
                }

                yield return Convert.FromHexString(hex);
                p = end + 1;
            }
            else if (c == '(')
            {
                var bytes = new List<byte>();
                var depth = 1;
                p++;
                while (p < text.Length && depth > 0)
                {
                    var ch = text[p++];
                    if (ch == '\\' && p < text.Length)
                    {
                        bytes.Add((byte)text[p++]);
                        continue;
                    }

                    depth += ch == '(' ? 1 : ch == ')' ? -1 : 0;
                    if (depth > 0)
                    {
                        bytes.Add((byte)ch);
                    }
                }

                yield return bytes.ToArray();
            }
            else if (c is '[' or ']' or '{' or '}')
            {
                p++;
                yield return new Keyword(c.ToString());
            }
            else
            {
                var start = p;
                if (c == '/')
                {
                    p++;
                }

                while (p < text.Length && !char.IsWhiteSpace(text[p]) && text[p] is not ('/' or '<' or '>' or '(' or ')' or '[' or ']' or '{' or '}' or '%'))
                {
                    p++;
                }

                if (p == start)
                {
                    p++;   // 対応の無い ) など
                    continue;
                }

                var word = text[start..p];
                if (word.StartsWith('/'))
                {
                    yield return new NameToken(word[1..]);
                }
                else if (int.TryParse(word, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var number))
                {
                    yield return number;
                }
                else
                {
                    yield return new Keyword(word);
                }
            }
        }
    }
}
