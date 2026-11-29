using System.Buffers.Binary;

namespace PsCore.Tests;

/// <summary>テスト用の小さな TrueType（head / hhea / maxp / hmtx / loca / glyf）を作る。</summary>
internal static class TrueTypeBuilder
{
    /// <summary>単純な字形: 輪郭ごとの (x, y, 曲線上か) の並び（座標はフォントの単位、16 ビットの差分で書く）。</summary>
    public static byte[] SimpleGlyph(params (int X, int Y, bool On)[][] contours)
    {
        var points = contours.SelectMany(c => c).ToArray();
        var output = new List<byte>();
        Add16(output, contours.Length);
        Add16(output, points.Min(p => p.X));
        Add16(output, points.Min(p => p.Y));
        Add16(output, points.Max(p => p.X));
        Add16(output, points.Max(p => p.Y));
        var end = -1;
        foreach (var contour in contours)
        {
            end += contour.Length;
            Add16(output, end);
        }

        Add16(output, 0);   // 命令なし
        foreach (var p in points)
        {
            output.Add((byte)(p.On ? 1 : 0));   // x, y とも 16 ビットの差分
        }

        int last = 0;
        foreach (var p in points)
        {
            Add16(output, p.X - last);
            last = p.X;
        }

        last = 0;
        foreach (var p in points)
        {
            Add16(output, p.Y - last);
            last = p.Y;
        }

        return [.. output];
    }

    /// <summary>
    /// フォント全体。glyphs[k] は k 番の字形のデータ（空なら輪郭なし）、advances[k] は字送り（フォントの単位）。
    /// </summary>
    public static byte[] Font(int unitsPerEm, IReadOnlyList<byte[]> glyphs, IReadOnlyList<int> advances, bool includeGlyf = true)
    {
        var glyf = new List<byte>();
        var loca = new List<byte>();
        foreach (var g in glyphs)
        {
            Add32(loca, glyf.Count);
            glyf.AddRange(g);
            while (glyf.Count % 4 != 0)
            {
                glyf.Add(0);
            }
        }

        Add32(loca, glyf.Count);

        var head = new byte[54];
        BinaryPrimitives.WriteUInt32BigEndian(head, 0x00010000);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(12), 0x5F0F3CF5);   // magic
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(18), (ushort)unitsPerEm);
        BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(50), 1);             // loca は 32 ビット

        var hhea = new byte[36];
        BinaryPrimitives.WriteUInt32BigEndian(hhea, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(hhea.AsSpan(34), (ushort)advances.Count);

        var maxp = new byte[6];
        BinaryPrimitives.WriteUInt32BigEndian(maxp, 0x00005000);
        BinaryPrimitives.WriteUInt16BigEndian(maxp.AsSpan(4), (ushort)glyphs.Count);

        var hmtx = new List<byte>();
        foreach (var advance in advances)
        {
            Add16(hmtx, advance);
            Add16(hmtx, 0);
        }

        var tables = new List<(string Tag, byte[] Data)>
        {
            ("head", head), ("hhea", hhea), ("hmtx", [.. hmtx]), ("maxp", maxp),
        };
        if (includeGlyf)
        {
            tables.Add(("glyf", [.. glyf]));
            tables.Add(("loca", [.. loca]));
        }

        tables.Sort((a, b) => string.CompareOrdinal(a.Tag, b.Tag));
        var output = new List<byte>();
        Add32(output, 0x00010000);
        Add16(output, tables.Count);
        Add16(output, 0);
        Add16(output, 0);
        Add16(output, 0);
        var offset = 12 + 16 * tables.Count;
        foreach (var (tag, data) in tables)
        {
            output.AddRange(System.Text.Encoding.ASCII.GetBytes(tag));
            Add32(output, 0);   // チェックサムは見ない
            Add32(output, offset);
            Add32(output, data.Length);
            offset += (data.Length + 3) / 4 * 4;
        }

        foreach (var (_, data) in tables)
        {
            output.AddRange(data);
            while (output.Count % 4 != 0)
            {
                output.Add(0);
            }
        }

        return [.. output];
    }

    /// <summary>フォントのデータを /sfnts の配列（16 進文字列。<paramref name="pieces"/> 個に分け、奇数長の詰め物 1 バイトを付ける）にする。</summary>
    public static string Sfnts(byte[] font, int pieces = 2)
    {
        var size = (font.Length + pieces - 1) / pieces;
        size += size % 2;   // 分け目は偶数の位置
        var strings = font.Chunk(size).Select(c => "<" + Convert.ToHexString(c) + "00>");   // 奇数長: 最後の 00 は詰め物
        return "[" + string.Join(" ", strings) + "]";
    }

    private static void Add16(List<byte> output, int value)
    {
        output.Add((byte)(value >> 8));
        output.Add((byte)value);
    }

    private static void Add32(List<byte> output, int value)
    {
        Add16(output, value >> 16);
        Add16(output, value & 0xFFFF);
    }
}
