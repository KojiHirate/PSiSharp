using System.Buffers.Binary;
using PsCore.Engine;
using SkiaSharp;

namespace PsCore.Graphics.Cff;

/// <summary>CFF の 1 つのフォントの「Private DICT」に由来する値（字形の命令列の解釈に使う）。</summary>
internal sealed record CffPrivate(byte[][] LocalSubrs, double DefaultWidthX, double NominalWidthX);

/// <summary>
/// CFF（Compact Font Format、Adobe Technical Note #5176）の 1 つのフォント。
/// 名前で引くフォント（charset はグリフ番号 → SID）と、CID で引くフォント（ROS を持つ。charset はグリフ番号 → CID、
/// FDArray / FDSelect でグリフごとに Private DICT とフォント行列が違う）がある。
/// </summary>
internal sealed class CffFontData
{
    public required string Name { get; init; }
    public required bool IsCid { get; init; }
    public required byte[][] CharStrings { get; init; }
    public required byte[][] GlobalSubrs { get; init; }

    /// <summary>グリフ番号 → SID（名前で引くフォント）または CID。</summary>
    public required int[] Charset { get; init; }

    /// <summary>名前で引くフォントの Private DICT（CID フォントでは使わない）。</summary>
    public CffPrivate? Private { get; init; }

    /// <summary>トップ DICT の FontMatrix（既定 [0.001 0 0 0.001 0 0]）。</summary>
    public required SKMatrix FontMatrix { get; init; }

    public double[] FontBBox { get; init; } = [0, 0, 0, 0];
    public int PaintType { get; init; }

    /// <summary>文字コード → グリフ番号（名前で引くフォント。null は StandardEncoding）。</summary>
    public int[]? Encoding { get; init; }

    /// <summary>CID フォント: Registry / Ordering / Supplement。</summary>
    public (string Registry, string Ordering, int Supplement) Ros { get; init; }
    public int CidCount { get; init; }

    /// <summary>CID フォント: FDArray のフォントごとの (Private, FontMatrix)。FontMatrix が無ければ null（トップの行列だけ）。</summary>
    public (CffPrivate Private, SKMatrix? FontMatrix)[] FdArray { get; init; } = [];

    /// <summary>CID フォント: グリフ番号 → FDArray の番号。</summary>
    public byte[] FdSelect { get; init; } = [];

    public required string[] Strings { get; init; }

    /// <summary>SID → 名前（標準文字列とフォントの String INDEX）。</summary>
    public string StringOf(int sid) =>
        sid < CffStandardStrings.Names.Length ? CffStandardStrings.Names[sid]
        : sid - CffStandardStrings.Names.Length < Strings.Length ? Strings[sid - CffStandardStrings.Names.Length] : ".notdef";
}

/// <summary>CFF のデータ（FontSet）を読む。形が壊れていれば invalidfont。</summary>
internal static class CffParser
{
    public static List<CffFontData> Parse(byte[] data)
    {
        try
        {
            return ParseCore(data);
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException or ArgumentException or OverflowException)
        {
            throw new PsException("invalidfont", detail: "the CFF data is broken: " + e.Message);
        }
    }

    private static List<CffFontData> ParseCore(byte[] data)
    {
        if (data.Length < 4 || data[0] != 1)
        {
            throw new PsException("invalidfont", detail: "not CFF data (version 1 expected)");
        }

        var position = (int)data[2];   // hdrSize
        var names = ReadIndex(data, ref position);
        var topDicts = ReadIndex(data, ref position);
        var strings = ReadIndex(data, ref position).Select(s => System.Text.Encoding.Latin1.GetString(s)).ToArray();
        var globalSubrs = ReadIndex(data, ref position);

        var fonts = new List<CffFontData>();
        for (var k = 0; k < names.Length && k < topDicts.Length; k++)
        {
            if (names[k].Length == 0 || names[k][0] == 0)
            {
                continue;   // 削除されたフォント
            }

            fonts.Add(ReadFont(data, System.Text.Encoding.Latin1.GetString(names[k]), ReadDict(topDicts[k]), strings, globalSubrs));
        }

        return fonts;
    }

    private static CffFontData ReadFont(byte[] data, string name, Dictionary<int, double[]> top, string[] strings, byte[][] globalSubrs)
    {
        if (!top.TryGetValue(17, out var charStringsOffset))
        {
            throw new PsException("invalidfont", detail: $"the CFF font {name} has no CharStrings");
        }

        var p = (int)charStringsOffset[0];
        var charStrings = ReadIndex(data, ref p);
        var glyphCount = charStrings.Length;
        var isCid = top.ContainsKey(1230);
        var charset = ReadCharset(data, top.TryGetValue(15, out var cs) ? (int)cs[0] : 0, glyphCount, isCid);
        var matrix = top.TryGetValue(1207, out var m) && m.Length == 6 ? ToMatrix(m) : SKMatrix.CreateScale(0.001f, 0.001f);
        var bbox = top.TryGetValue(5, out var b) && b.Length == 4 ? b : [0, 0, 0, 0];
        var paintType = top.TryGetValue(1205, out var pt) ? (int)pt[0] : 0;

        if (!isCid)
        {
            return new CffFontData
            {
                Name = name,
                IsCid = false,
                CharStrings = charStrings,
                GlobalSubrs = globalSubrs,
                Charset = charset,
                Private = ReadPrivate(data, top),
                FontMatrix = matrix,
                FontBBox = bbox,
                PaintType = paintType,
                Encoding = ReadEncoding(data, top.TryGetValue(16, out var e) ? (int)e[0] : 0, charset),
                Strings = strings,
            };
        }

        var ros = top[1230];
        string Str(double sid) => (int)sid < CffStandardStrings.Names.Length ? CffStandardStrings.Names[(int)sid] : strings[(int)sid - CffStandardStrings.Names.Length];
        var fdArray = Array.Empty<(CffPrivate, SKMatrix?)>();
        if (top.TryGetValue(1236, out var fda))
        {
            var q = (int)fda[0];
            fdArray = ReadIndex(data, ref q).Select(fd =>
            {
                var dict = ReadDict(fd);
                SKMatrix? fdMatrix = dict.TryGetValue(1207, out var fm) && fm.Length == 6 ? ToMatrix(fm) : null;
                return (ReadPrivate(data, dict), fdMatrix);
            }).ToArray();
        }

        if (fdArray.Length == 0)
        {
            fdArray = [(ReadPrivate(data, top), null)];
        }

        return new CffFontData
        {
            Name = name,
            IsCid = true,
            CharStrings = charStrings,
            GlobalSubrs = globalSubrs,
            Charset = charset,
            FontMatrix = matrix,
            FontBBox = bbox,
            PaintType = paintType,
            Ros = (Str(ros[0]), Str(ros[1]), (int)ros[2]),
            CidCount = top.TryGetValue(1234, out var cc) ? (int)cc[0] : 8720,
            FdArray = fdArray,
            FdSelect = top.TryGetValue(1237, out var fs) ? ReadFdSelect(data, (int)fs[0], glyphCount) : new byte[glyphCount],
            Strings = strings,
        };
    }

    private static SKMatrix ToMatrix(double[] m) =>
        new((float)m[0], (float)m[2], (float)m[4], (float)m[1], (float)m[3], (float)m[5], 0, 0, 1);

    private static CffPrivate ReadPrivate(byte[] data, Dictionary<int, double[]> dict)
    {
        if (!dict.TryGetValue(18, out var priv) || priv.Length < 2)
        {
            return new CffPrivate([], 0, 0);
        }

        var (size, offset) = ((int)priv[0], (int)priv[1]);
        var privateDict = ReadDict(data.AsSpan(offset, size));
        var subrs = Array.Empty<byte[]>();
        if (privateDict.TryGetValue(19, out var subrsOffset))
        {
            var p = offset + (int)subrsOffset[0];
            subrs = ReadIndex(data, ref p);
        }

        return new CffPrivate(subrs,
            privateDict.TryGetValue(20, out var dw) ? dw[0] : 0,
            privateDict.TryGetValue(21, out var nw) ? nw[0] : 0);
    }

    /// <summary>charset: グリフ番号 → SID（または CID）。0 番は常に .notdef（0）。定義済みの 0〜2 は番号そのまま（ISOAdobe の SID はグリフ番号と同じ）。</summary>
    private static int[] ReadCharset(byte[] data, int offset, int glyphCount, bool isCid)
    {
        var charset = new int[glyphCount];
        if (offset <= 2)
        {
            for (var g = 0; g < glyphCount; g++)
            {
                charset[g] = g;
            }

            return charset;
        }

        var p = offset;
        var format = data[p++];
        var gid = 1;
        if (format == 0)
        {
            for (; gid < glyphCount; gid++)
            {
                charset[gid] = Read16(data, ref p);
            }

            return charset;
        }

        while (gid < glyphCount)
        {
            var first = Read16(data, ref p);
            var left = format == 1 ? data[p++] : Read16(data, ref p);
            for (var k = 0; k <= left && gid < glyphCount; k++)
            {
                charset[gid++] = first + k;
            }
        }

        return charset;
    }

    /// <summary>Encoding: 文字コード → グリフ番号（null は StandardEncoding、1 = Expert も StandardEncoding で代用）。</summary>
    private static int[]? ReadEncoding(byte[] data, int offset, int[] charset)
    {
        if (offset <= 1)
        {
            return null;
        }

        var encoding = new int[256];
        var p = offset;
        var format = data[p++];
        switch (format & 0x7F)
        {
            case 0:
            {
                int count = data[p++];
                for (var gid = 1; gid <= count; gid++)
                {
                    encoding[data[p++]] = gid;
                }

                break;
            }

            case 1:
            {
                int ranges = data[p++];
                var gid = 1;
                for (var r = 0; r < ranges; r++)
                {
                    int first = data[p++];
                    int left = data[p++];
                    for (var k = 0; k <= left; k++)
                    {
                        encoding[(first + k) & 0xFF] = gid++;
                    }
                }

                break;
            }
        }

        if ((format & 0x80) != 0)
        {
            // 補足: コード → SID（同じ字形を別のコードにも割り当てる）
            int supplements = data[p++];
            for (var k = 0; k < supplements; k++)
            {
                int code = data[p++];
                var sid = Read16(data, ref p);
                var gid = Array.IndexOf(charset, sid);
                if (gid > 0)
                {
                    encoding[code] = gid;
                }
            }
        }

        return encoding;
    }

    private static byte[] ReadFdSelect(byte[] data, int offset, int glyphCount)
    {
        var select = new byte[glyphCount];
        var p = offset;
        var format = data[p++];
        if (format == 0)
        {
            Array.Copy(data, p, select, 0, glyphCount);
            return select;
        }

        // 形式 3: 範囲の並び（最初のグリフ番号と FD）と、終わりの番兵
        var ranges = Read16(data, ref p);
        var first = Read16(data, ref p);
        for (var r = 0; r < ranges; r++)
        {
            var fd = data[p++];
            var next = Read16(data, ref p);
            for (var g = first; g < next && g < glyphCount; g++)
            {
                select[g] = fd;
            }

            first = next;
        }

        return select;
    }

    /// <summary>INDEX（個数・オフセットの大きさ・オフセット・データ）を読み、要素の配列にする。</summary>
    public static byte[][] ReadIndex(byte[] data, ref int position)
    {
        var count = Read16(data, ref position);
        if (count == 0)
        {
            return [];
        }

        int offSize = data[position++];
        var offsets = new int[count + 1];
        for (var k = 0; k <= count; k++)
        {
            var value = 0;
            for (var b = 0; b < offSize; b++)
            {
                value = (value << 8) | data[position++];
            }

            offsets[k] = value;
        }

        var dataStart = position - 1;   // オフセットは 1 から数える
        var items = new byte[count][];
        for (var k = 0; k < count; k++)
        {
            items[k] = data[(dataStart + offsets[k])..(dataStart + offsets[k + 1])];
        }

        position = dataStart + offsets[count];
        return items;
    }

    /// <summary>DICT（オペランドの並びと演算子）を「演算子 → オペランド」にする。2 バイトの演算子は 1200 + 2 バイト目。</summary>
    public static Dictionary<int, double[]> ReadDict(ReadOnlySpan<byte> dict)
    {
        var result = new Dictionary<int, double[]>();
        var operands = new List<double>();
        var p = 0;
        while (p < dict.Length)
        {
            int b0 = dict[p++];
            switch (b0)
            {
                case <= 21:
                    var op = b0 == 12 ? 1200 + dict[p++] : b0;
                    result[op] = [.. operands];
                    operands.Clear();
                    break;
                case 28:
                    operands.Add((short)((dict[p] << 8) | dict[p + 1]));
                    p += 2;
                    break;
                case 29:
                    operands.Add(BinaryPrimitives.ReadInt32BigEndian(dict[p..]));
                    p += 4;
                    break;
                case 30:
                    operands.Add(ReadReal(dict, ref p));
                    break;
                case >= 32 and <= 246:
                    operands.Add(b0 - 139);
                    break;
                case >= 247 and <= 250:
                    operands.Add((b0 - 247) * 256 + dict[p++] + 108);
                    break;
                case >= 251 and <= 254:
                    operands.Add(-(b0 - 251) * 256 - dict[p++] - 108);
                    break;
                default:
                    break;   // 予約
            }
        }

        return result;
    }

    // 実数: 4 ビットずつの数字（0〜9、a = 小数点、b = E、c = E−、e = −、f = 終わり）
    private static double ReadReal(ReadOnlySpan<byte> dict, ref int p)
    {
        var text = new System.Text.StringBuilder();
        while (p < dict.Length)
        {
            var b = dict[p++];
            foreach (var nibble in new[] { b >> 4, b & 0xF })
            {
                switch (nibble)
                {
                    case <= 9: text.Append((char)('0' + nibble)); break;
                    case 0xA: text.Append('.'); break;
                    case 0xB: text.Append('E'); break;
                    case 0xC: text.Append("E-"); break;
                    case 0xE: text.Append('-'); break;
                    case 0xF:
                        return double.TryParse(text.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
                }
            }
        }

        return 0;
    }

    private static int Read16(byte[] data, ref int p)
    {
        var value = (data[p] << 8) | data[p + 1];
        p += 2;
        return value;
    }
}
