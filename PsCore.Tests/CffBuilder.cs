using System.Text;

namespace PsCore.Tests;

/// <summary>
/// テスト用に CFF（Compact Font Format）を作る。名前で引くフォントと CID で引くフォント（ROS = Adobe-Identity-0、FD は 1 つ）。
/// 字形は Type 2 の命令列のテキスト（数と命令名を空白で区切る。<c>hintmask:FF</c> はマスクのバイト付き、小数は 16.16 固定小数点）。
/// </summary>
internal static class CffBuilder
{
    private static readonly Dictionary<string, byte[]> Commands = new()
    {
        ["hstem"] = [1],
        ["vstem"] = [3],
        ["vmoveto"] = [4],
        ["rlineto"] = [5],
        ["hlineto"] = [6],
        ["vlineto"] = [7],
        ["rrcurveto"] = [8],
        ["callsubr"] = [10],
        ["return"] = [11],
        ["endchar"] = [14],
        ["hstemhm"] = [18],
        ["rmoveto"] = [21],
        ["hmoveto"] = [22],
        ["vstemhm"] = [23],
        ["rcurveline"] = [24],
        ["rlinecurve"] = [25],
        ["vvcurveto"] = [26],
        ["hhcurveto"] = [27],
        ["callgsubr"] = [29],
        ["vhcurveto"] = [30],
        ["hvcurveto"] = [31],
        ["and"] = [12, 3],
        ["or"] = [12, 4],
        ["not"] = [12, 5],
        ["abs"] = [12, 9],
        ["add"] = [12, 10],
        ["sub"] = [12, 11],
        ["div"] = [12, 12],
        ["neg"] = [12, 14],
        ["eq"] = [12, 15],
        ["drop"] = [12, 18],
        ["put"] = [12, 20],
        ["get"] = [12, 21],
        ["ifelse"] = [12, 22],
        ["mul"] = [12, 24],
        ["sqrt"] = [12, 26],
        ["dup"] = [12, 27],
        ["exch"] = [12, 28],
        ["index"] = [12, 29],
        ["roll"] = [12, 30],
        ["hflex"] = [12, 34],
        ["flex"] = [12, 35],
        ["hflex1"] = [12, 36],
        ["flex1"] = [12, 37],
        ["bogus"] = [2],
    };

    /// <summary>Type 2 の命令列のテキストをバイト列にする。</summary>
    public static byte[] CharString(string program)
    {
        var output = new List<byte>();
        foreach (var token in program.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (Commands.TryGetValue(token, out var command))
            {
                output.AddRange(command);
            }
            else if (token.StartsWith("hintmask:", StringComparison.Ordinal) || token.StartsWith("cntrmask:", StringComparison.Ordinal))
            {
                output.Add((byte)(token[0] == 'h' ? 19 : 20));
                output.AddRange(Convert.FromHexString(token[9..]));
            }
            else if (token.Contains('.'))
            {
                var fixedValue = (int)Math.Round(double.Parse(token, System.Globalization.CultureInfo.InvariantCulture) * 65536);
                output.Add(255);
                output.AddRange(BitConverter.GetBytes(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(fixedValue)));
            }
            else
            {
                output.AddRange(Number(int.Parse(token, System.Globalization.CultureInfo.InvariantCulture)));
            }
        }

        return [.. output];
    }

    /// <summary>Type 2 の整数（−107〜107 は 1 バイト、±108〜1131 は 2 バイト、それ以外は 28 + 16 ビット）。</summary>
    private static byte[] Number(int v) => v switch
    {
        >= -107 and <= 107 => [(byte)(v + 139)],
        >= 108 and <= 1131 => [(byte)((v - 108) / 256 + 247), (byte)((v - 108) % 256)],
        >= -1131 and <= -108 => [(byte)((-v - 108) / 256 + 251), (byte)((-v - 108) % 256)],
        _ => [28, (byte)(v >> 8), (byte)v],
    };

    // DICT のオペランド: 位置などは長さを固定する（29 + 32 ビット）
    private static byte[] Fixed(int v) => [29, (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];

    private static byte[] DictInt(int v) => v switch
    {
        >= -107 and <= 107 => [(byte)(v + 139)],
        _ => Fixed(v),
    };

    // 実数（nibble 形式）
    private static byte[] DictReal(double v)
    {
        var text = v.ToString("R", System.Globalization.CultureInfo.InvariantCulture).Replace("E-", "c").Replace("E", "b");
        var nibbles = new List<int>();
        foreach (var c in text)
        {
            nibbles.Add(c switch { '.' => 0xA, '-' => 0xE, 'b' => 0xB, 'c' => 0xC, _ => c - '0' });
        }

        nibbles.Add(0xF);
        if (nibbles.Count % 2 == 1)
        {
            nibbles.Add(0xF);
        }

        var bytes = new List<byte> { 30 };
        for (var k = 0; k < nibbles.Count; k += 2)
        {
            bytes.Add((byte)((nibbles[k] << 4) | nibbles[k + 1]));
        }

        return [.. bytes];
    }

    private static byte[] Op(int op) => op >= 1200 ? [12, (byte)(op - 1200)] : [(byte)op];

    public static byte[] Index(IReadOnlyList<byte[]> items)
    {
        if (items.Count == 0)
        {
            return [0, 0];
        }

        // 個数・オフセットの大きさ（4）・オフセット（1 から数える）・データ
        var output = new List<byte> { (byte)(items.Count >> 8), (byte)items.Count, 4 };
        var offset = 1;
        for (var k = 0; k <= items.Count; k++)
        {
            output.AddRange([(byte)(offset >> 24), (byte)(offset >> 16), (byte)(offset >> 8), (byte)offset]);
            if (k < items.Count)
            {
                offset += items[k].Length;
            }
        }

        foreach (var item in items)
        {
            output.AddRange(item);
        }

        return [.. output];
    }

    /// <summary>
    /// 名前で引くフォント。<paramref name="glyphs"/> の最初は .notdef にすること（無ければ空の .notdef を加える）。
    /// <paramref name="encoding"/>: null は StandardEncoding、指定すると「コード → グリフ名」の独自の符号化（形式 0、2 つ目以降の同じ名前は補足）。
    /// </summary>
    public static byte[] NameKeyed(string fontName, IReadOnlyList<(string Name, string Program)> glyphs,
        IReadOnlyDictionary<int, string>? encoding = null, IReadOnlyList<string>? localSubrs = null, IReadOnlyList<string>? globalSubrs = null,
        int defaultWidth = 0, int nominalWidth = 0, double[]? fontMatrix = null)
    {
        var list = glyphs.Count > 0 && glyphs[0].Name == ".notdef" ? glyphs.ToList() : [(".notdef", "0 endchar"), .. glyphs];
        var strings = new List<string>();
        int Sid(string name)
        {
            var standard = Array.IndexOf(PsCore.Graphics.Cff.CffStandardStrings.Names, name);
            if (standard >= 0)
            {
                return standard;
            }

            if (!strings.Contains(name))
            {
                strings.Add(name);
            }

            return 391 + strings.IndexOf(name);
        }

        var charset = new List<byte> { 0 };
        foreach (var (name, _) in list.Skip(1))
        {
            var sid = Sid(name);
            charset.AddRange([(byte)(sid >> 8), (byte)sid]);
        }

        byte[]? encodingData = null;
        if (encoding is not null)
        {
            // 形式 0（グリフ番号 1.. の順にコード）+ 補足（同じグリフの別のコード）
            var codes = new List<byte>();
            var supplements = new List<(int Code, int Sid)>();
            var assigned = new HashSet<string>();
            for (var gid = 1; gid < list.Count; gid++)
            {
                var name = list[gid].Name;
                var code = encoding.FirstOrDefault(e => e.Value == name);
                if (code.Value is null)
                {
                    break;   // 形式 0 は先頭から連続したグリフにしかコードを付けられない
                }

                codes.Add((byte)code.Key);
                assigned.Add(name);
            }

            foreach (var (code, name) in encoding)
            {
                if (!codes.Contains((byte)code))
                {
                    supplements.Add((code, Sid(name)));
                }
            }

            var data = new List<byte> { (byte)(supplements.Count > 0 ? 0x80 : 0), (byte)codes.Count };
            data.AddRange(codes);
            if (supplements.Count > 0)
            {
                data.Add((byte)supplements.Count);
                foreach (var (code, sid) in supplements)
                {
                    data.AddRange([(byte)code, (byte)(sid >> 8), (byte)sid]);
                }
            }

            encodingData = [.. data];
        }

        var charStrings = Index([.. list.Select(g => CharString(g.Program))]);
        var subrs = localSubrs is { Count: > 0 } ? Index([.. localSubrs.Select(CharString)]) : null;
        var privateDict = PrivateDict(defaultWidth, nominalWidth, subrs is not null);
        var gsubrs = Index([.. (globalSubrs ?? []).Select(CharString)]);

        // トップ DICT の長さは固定なので、先に仮の値で作って位置を決める
        byte[] TopDict(int charsetOffset, int encodingOffset, int charStringsOffset, int privateOffset) =>
        [
            .. (fontMatrix is { } m ? m.SelectMany(DictReal).Concat(Op(1207)) : []),
            .. Fixed(charsetOffset), .. Op(15),
            .. Fixed(encodingOffset), .. Op(16),
            .. Fixed(charStringsOffset), .. Op(17),
            .. Fixed(privateDict.Length), .. Fixed(privateOffset), .. Op(18),
        ];

        var header = new byte[] { 1, 0, 4, 4 };
        var nameIndex = Index([Encoding.Latin1.GetBytes(fontName)]);
        var topLength = Index([TopDict(0, 0, 0, 0)]).Length;
        var stringIndex = Index([.. strings.Select(s => Encoding.Latin1.GetBytes(s))]);
        var start = header.Length + nameIndex.Length + topLength + stringIndex.Length + gsubrs.Length;
        var charsetOffset = start;
        var encodingOffset = encodingData is null ? 0 : charsetOffset + charset.Count;
        var charStringsOffset = charsetOffset + charset.Count + (encodingData?.Length ?? 0);
        var privateOffset = charStringsOffset + charStrings.Length;

        return
        [
            .. header, .. nameIndex, .. Index([TopDict(charsetOffset, encodingOffset, charStringsOffset, privateOffset)]),
            .. stringIndex, .. gsubrs, .. charset, .. (encodingData ?? []), .. charStrings, .. privateDict, .. (subrs ?? []),
        ];
    }

    private static byte[] PrivateDict(int defaultWidth, int nominalWidth, bool hasSubrs)
    {
        var dict = new List<byte>();
        dict.AddRange(DictInt(defaultWidth));
        dict.AddRange(Op(20));
        dict.AddRange(DictInt(nominalWidth));
        dict.AddRange(Op(21));
        if (hasSubrs)
        {
            var length = dict.Count + 6;   // Subrs の位置（Private DICT の先頭から）= この DICT の直後
            dict.AddRange(Fixed(length));
            dict.AddRange(Op(19));
        }

        return [.. dict];
    }

    /// <summary>CID で引くフォント（ROS = Adobe-Identity-0、FD 1 つ、FDSelect 形式 3）。<paramref name="glyphs"/> は CID と命令列（CID 0 が無ければ加える）。</summary>
    public static byte[] CidKeyed(string fontName, IReadOnlyList<(int Cid, string Program)> glyphs, int defaultWidth = 1000, int nominalWidth = 0)
    {
        var list = glyphs.Count > 0 && glyphs[0].Cid == 0 ? glyphs.ToList() : [(0, "0 endchar"), .. glyphs];
        var strings = new List<string> { "Adobe", "Identity" };
        var charset = new List<byte> { 0 };
        foreach (var (cid, _) in list.Skip(1))
        {
            charset.AddRange([(byte)(cid >> 8), (byte)cid]);
        }

        var charStrings = Index([.. list.Select(g => CharString(g.Program))]);
        var privateDict = PrivateDict(defaultWidth, nominalWidth, false);
        var fdSelect = new byte[] { 3, 0, 1, 0, 0, 0, (byte)(list.Count >> 8), (byte)list.Count };

        byte[] FdDict(int privateOffset) => [.. Fixed(privateDict.Length), .. Fixed(privateOffset), .. Op(18)];
        byte[] TopDict(int charsetOffset, int charStringsOffset, int fdArrayOffset, int fdSelectOffset) =>
        [
            .. DictInt(391), .. DictInt(392), .. DictInt(0), .. Op(1230),
            .. Fixed(list.Max(g => g.Cid) + 1), .. Op(1234),
            .. Fixed(charsetOffset), .. Op(15),
            .. Fixed(charStringsOffset), .. Op(17),
            .. Fixed(fdArrayOffset), .. Op(1236),
            .. Fixed(fdSelectOffset), .. Op(1237),
        ];

        var header = new byte[] { 1, 0, 4, 4 };
        var nameIndex = Index([Encoding.Latin1.GetBytes(fontName)]);
        var topLength = Index([TopDict(0, 0, 0, 0)]).Length;
        var stringIndex = Index([.. strings.Select(s => Encoding.Latin1.GetBytes(s))]);
        var gsubrs = Index([]);
        var charsetOffset = header.Length + nameIndex.Length + topLength + stringIndex.Length + gsubrs.Length;
        var fdSelectOffset = charsetOffset + charset.Count;
        var charStringsOffset = fdSelectOffset + fdSelect.Length;
        var fdArrayOffset = charStringsOffset + charStrings.Length;
        var fdArrayLength = Index([FdDict(0)]).Length;
        var privateOffset = fdArrayOffset + fdArrayLength;

        return
        [
            .. header, .. nameIndex, .. Index([TopDict(charsetOffset, charStringsOffset, fdArrayOffset, fdSelectOffset)]),
            .. stringIndex, .. gsubrs, .. charset, .. fdSelect, .. charStrings, .. Index([FdDict(privateOffset)]), .. privateDict,
        ];
    }

    /// <summary>FontSet のリソース（<c>/FontSetInit /ProcSet findresource begin … /name n StartData データ</c>）。</summary>
    public static string FontSet(string name, byte[] cff) =>
        $"/FontSetInit /ProcSet findresource begin\n/{name} {cff.Length} StartData " + Encoding.Latin1.GetString(cff) + "\n";
}
