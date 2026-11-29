using System.Buffers.Binary;
using PsCore.Engine;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Graphics;

/// <summary>
/// Type 42 フォント（TrueType のデータを PostScript に埋め込んだフォント。Adobe TN #5012）。
/// <list type="bullet">
/// <item><c>/sfnts</c>: TrueType ファイルを分割した文字列の配列。つなげて読む（長さが奇数の文字列は最後の 1 バイトを捨てる＝古いドライバの詰め物）。</item>
/// <item><c>/CharStrings</c>: グリフ名 → グリフ番号。<c>/Encoding</c> で文字コードをグリフ名にし、その番号の字形を描く。</item>
/// <item>字形は <c>glyf</c> テーブル（<c>loca</c> で位置）の 2 次ベジェの輪郭（単純な字形と、他の字形を組み合わせる複合字形）。
/// <c>glyf</c> の代わりに <c>/GlyphDirectory</c>（番号 → 字形のデータ。先頭 <c>/MetricsCount</c> × 2 バイトは字送りなど）があればそれを使う
/// （LanguageLevel 3 の分割ダウンロード。後から追加された字形も描ける）。</item>
/// <item>字送りは <c>hmtx</c>。座標は <c>head</c> の unitsPerEm を 1 em として 1000 単位に直す。/FontMatrix はふつう単位行列（1 em → 1）。</item>
/// </list>
/// OS のフォント機構を使わず自前で読むのは、ドライバが埋め込むフォントは字形を絞ってあり、cmap・name などが無いことが多いため。
/// </summary>
public sealed class Type42Font : OutlineFont
{
    private const int MaxCompositeDepth = 8;
    private readonly byte[] data;
    private readonly Dictionary<string, (int Offset, int Length)> tables;
    private readonly int unitsPerEm;
    private readonly bool longLoca;
    private readonly int numberOfHMetrics;
    private readonly Dictionary<int, Glyph> cache = [];

    private Type42Font(PsDict fontDict, byte[] data, Dictionary<string, (int, int)> tables) : base(fontDict)
    {
        this.data = data;
        this.tables = tables;
        if (Table("head") is not { } head || head.Length < 54)
        {
            throw Invalid("the TrueType data has no head table");
        }

        unitsPerEm = U16(head.Offset + 18) is var upem and > 0 ? upem : 1000;
        longLoca = I16(head.Offset + 50) == 1;
        numberOfHMetrics = Table("hhea") is { Length: >= 36 } hhea ? U16(hhea.Offset + 34) : 0;
    }

    /// <summary>フォント辞書が Type 42 フォントなら読む（<c>/sfnts</c> が文字列の配列であること）。壊れていれば invalidfont。</summary>
    public static Type42Font? From(PsDict fontDict)
    {
        if (!fontDict.TryGet("sfnts", out var s) || s is not PsArray sfnts)
        {
            return null;
        }

        var bytes = new List<byte>();
        foreach (var item in sfnts.Items)
        {
            var piece = item is PsString str ? str.AsSpan() : throw Invalid("/sfnts must contain strings");
            bytes.AddRange(piece.Length % 2 == 1 ? piece[..^1].ToArray() : piece.ToArray());   // 奇数長の最後の 1 バイトは詰め物
        }

        var data = bytes.ToArray();
        if (data.Length < 12)
        {
            throw Invalid("the TrueType data is too short");
        }

        var count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4));
        var tables = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        for (var k = 0; k < count; k++)
        {
            var record = 12 + 16 * k;
            if (record + 16 > data.Length)
            {
                throw Invalid("the TrueType table directory is truncated");
            }

            var tag = System.Text.Encoding.ASCII.GetString(data, record, 4);
            var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(record + 8));
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(record + 12));
            if (offset >= 0 && length >= 0 && (long)offset + length <= data.Length)
            {
                tables[tag] = (offset, length);
            }
        }

        return new Type42Font(fontDict, data, tables);
    }

    private static PsException Invalid(string message) => new("invalidfont", detail: message);

    private (int Offset, int Length)? Table(string tag) => tables.TryGetValue(tag, out var t) ? t : null;

    private int U16(int offset) => offset + 2 <= data.Length ? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset)) : 0;

    private int I16(int offset) => offset + 2 <= data.Length ? BinaryPrimitives.ReadInt16BigEndian(data.AsSpan(offset)) : 0;

    /// <summary>グリフ名 → グリフ番号（/CharStrings。無ければ .notdef、それも無ければ 0）。</summary>
    public int GlyphIndex(string name)
    {
        var charStrings = FontDict.TryGet("CharStrings", out var cs) ? cs as PsDict : null;
        if (charStrings?.TryGet(name, out var index) == true && index is PsInt n)
        {
            return n.Value;
        }

        return charStrings?.TryGet(GlyphNames.NotDef, out var notdef) == true && notdef is PsInt d ? d.Value : 0;
    }

    public override Glyph? GetGlyph(string name) => GetGlyph(GlyphIndex(name));

    /// <summary>番号の字形（1000 単位のグリフ空間）。</summary>
    public Glyph GetGlyph(int index)
    {
        if (cache.TryGetValue(index, out var cached))
        {
            return cached;
        }

        var (glyphData, advance) = GlyphData(index);
        using var builder = new SKPathBuilder();
        if (glyphData.Length > 0)
        {
            foreach (var contour in Outline(glyphData, index, 0))
            {
                AddContour(builder, contour);
            }
        }

        var scale = 1000.0 / unitsPerEm;
        var path = builder.Detach();
        path.Transform(SKMatrix.CreateScale((float)scale, (float)scale));
        var glyph = new Glyph(path, advance * scale, 0);
        if (glyphData.Length > 0 || !FontDict.ContainsKey("GlyphDirectory"))
        {
            cache[index] = glyph;   // GlyphDirectory に後から追加される字形は覚えない
        }

        return glyph;
    }

    /// <summary>字形のデータ（glyf の 1 字分）と字送り（フォントの単位）。</summary>
    private (byte[] Glyph, double Advance) GlyphData(int index)
    {
        // 分割ダウンロード: /GlyphDirectory（辞書か配列）
        if (FontDict.TryGet("GlyphDirectory", out var directory))
        {
            var entry = directory switch
            {
                PsDict dict => dict.TryGet(new PsInt(index), out var e) ? e as PsString : null,
                PsArray array => index >= 0 && index < array.Length ? array[index] as PsString : null,
                _ => null,
            };
            var metricsCount = FontDict.TryGet("MetricsCount", out var mc) && mc is PsInt m ? m.Value : 0;
            if (entry is not null)
            {
                var bytes = entry.ToArray();
                var skip = Math.Min(bytes.Length, metricsCount * 2);
                var advance = metricsCount >= 2 && bytes.Length >= 2 ? BinaryPrimitives.ReadUInt16BigEndian(bytes) : HorizontalAdvance(index);
                return (bytes[skip..], advance);
            }

            if (Table("glyf") is null)
            {
                return ([], HorizontalAdvance(index));
            }
        }

        if (Table("glyf") is not { } glyf || Table("loca") is not { } loca)
        {
            throw Invalid("the TrueType data has no glyf / loca table");
        }

        int start, end;
        if (longLoca)
        {
            if (loca.Offset + 4 * index + 8 > data.Length || 4 * index + 8 > loca.Length)
            {
                return ([], HorizontalAdvance(index));
            }

            start = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(loca.Offset + 4 * index));
            end = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(loca.Offset + 4 * index + 4));
        }
        else
        {
            if (2 * index + 4 > loca.Length)
            {
                return ([], HorizontalAdvance(index));
            }

            start = U16(loca.Offset + 2 * index) * 2;
            end = U16(loca.Offset + 2 * index + 2) * 2;
        }

        if (end <= start || end > glyf.Length)
        {
            return ([], HorizontalAdvance(index));
        }

        return (data.AsSpan(glyf.Offset + start, end - start).ToArray(), HorizontalAdvance(index));
    }

    private double HorizontalAdvance(int index)
    {
        if (Table("hmtx") is not { } hmtx || numberOfHMetrics == 0)
        {
            return 0;
        }

        var i = Math.Min(index, numberOfHMetrics - 1);
        return 4 * i + 2 <= hmtx.Length ? U16(hmtx.Offset + 4 * i) : 0;
    }

    /// <summary>輪郭の点（フォントの単位）と、曲線上の点か。</summary>
    private readonly record struct OutlinePoint(double X, double Y, bool On);

    /// <summary>字形の輪郭（点の並びの並び。フォントの単位）。複合字形は部品の輪郭を変換して並べる。</summary>
    private List<List<OutlinePoint>> Outline(byte[] glyph, int index, int depth)
    {
        if (glyph.Length < 10)
        {
            return [];
        }

        var contours = BinaryPrimitives.ReadInt16BigEndian(glyph);
        if (contours >= 0)
        {
            return SimpleOutline(glyph, contours);
        }

        return depth < MaxCompositeDepth ? CompositeOutline(glyph, index, depth) : [];
    }

    private static List<List<OutlinePoint>> SimpleOutline(byte[] g, int contourCount)
    {
        var p = 10;
        var endPoints = new int[contourCount];
        for (var k = 0; k < contourCount; k++)
        {
            endPoints[k] = Read16(g, ref p);
        }

        var pointCount = contourCount == 0 ? 0 : endPoints[^1] + 1;
        // 命令（ヒント）は読み飛ばす（p += Read16(g, ref p) と書くと、Read16 が進めた分が失われるので分ける）
        var instructionLength = Read16(g, ref p);
        p += instructionLength;

        var flags = new byte[pointCount];
        for (var k = 0; k < pointCount;)
        {
            var flag = ReadByte(g, ref p);
            flags[k++] = flag;
            if ((flag & 8) != 0)
            {
                var repeat = ReadByte(g, ref p);
                for (var r = 0; r < repeat && k < pointCount; r++)
                {
                    flags[k++] = flag;
                }
            }
        }

        var xs = ReadCoordinates(g, ref p, flags, shortBit: 2, sameBit: 16);
        var ys = ReadCoordinates(g, ref p, flags, shortBit: 4, sameBit: 32);

        var outline = new List<List<OutlinePoint>>(contourCount);
        var start = 0;
        foreach (var end in endPoints)
        {
            var contour = new List<OutlinePoint>(Math.Max(0, end - start + 1));
            for (var k = start; k <= end && k < pointCount; k++)
            {
                contour.Add(new OutlinePoint(xs[k], ys[k], (flags[k] & 1) != 0));
            }

            outline.Add(contour);
            start = end + 1;
        }

        return outline;
    }

    private static int[] ReadCoordinates(byte[] g, ref int p, byte[] flags, int shortBit, int sameBit)
    {
        var values = new int[flags.Length];
        var value = 0;
        for (var k = 0; k < flags.Length; k++)
        {
            var flag = flags[k];
            if ((flag & shortBit) != 0)
            {
                var delta = ReadByte(g, ref p);
                value += (flag & sameBit) != 0 ? delta : -delta;
            }
            else if ((flag & sameBit) == 0)
            {
                value += (short)Read16(g, ref p);
            }

            values[k] = value;
        }

        return values;
    }

    /// <summary>
    /// 複合字形: 部品ごとに、部品の輪郭を拡大縮小・回転し、ずらして並べる。ずらし方は座標（ARGS_ARE_XY_VALUES）か、
    /// 点の番号で合わせる（それまでの点の arg1 番に、部品の点の arg2 番が重なるように）。SCALED_COMPONENT_OFFSET なら座標のずらしも変換する。
    /// </summary>
    private List<List<OutlinePoint>> CompositeOutline(byte[] g, int glyphIndex, int depth)
    {
        var result = new List<List<OutlinePoint>>();
        var p = 10;
        while (true)
        {
            var flags = Read16(g, ref p);
            var index = Read16(g, ref p);
            var xyValues = (flags & 0x0002) != 0;
            int arg1, arg2;
            if ((flags & 0x0001) != 0)   // ARG_1_AND_2_ARE_WORDS
            {
                arg1 = Read16(g, ref p);
                arg2 = Read16(g, ref p);
                if (xyValues)
                {
                    (arg1, arg2) = ((short)arg1, (short)arg2);
                }
            }
            else
            {
                arg1 = ReadByte(g, ref p);
                arg2 = ReadByte(g, ref p);
                if (xyValues)
                {
                    (arg1, arg2) = ((sbyte)arg1, (sbyte)arg2);
                }
            }

            double a = 1, b = 0, c = 0, d = 1;
            if ((flags & 0x0008) != 0)        // WE_HAVE_A_SCALE
            {
                a = d = F2Dot14(g, ref p);
            }
            else if ((flags & 0x0040) != 0)   // WE_HAVE_AN_X_AND_Y_SCALE
            {
                a = F2Dot14(g, ref p);
                d = F2Dot14(g, ref p);
            }
            else if ((flags & 0x0080) != 0)   // WE_HAVE_A_TWO_BY_TWO
            {
                a = F2Dot14(g, ref p);
                b = F2Dot14(g, ref p);
                c = F2Dot14(g, ref p);
                d = F2Dot14(g, ref p);
            }

            // 部品の輪郭を変換する（x' = a·x + c·y, y' = b·x + d·y）
            var (part, _) = GlyphData(index);
            var component = Outline(part, index, depth + 1)
                .Select(contour => contour.Select(pt => pt with { X = a * pt.X + c * pt.Y, Y = b * pt.X + d * pt.Y }).ToList())
                .ToList();

            double dx, dy;
            if (xyValues)
            {
                (dx, dy) = (arg1, arg2);
                if ((flags & 0x0800) != 0 && (flags & 0x1000) == 0)   // SCALED_COMPONENT_OFFSET
                {
                    (dx, dy) = (a * arg1 + c * arg2, b * arg1 + d * arg2);
                }
            }
            else
            {
                // 点の番号で合わせる。輪郭の点の後に 4 つの仮想の点（原点・字送りの点・縦の 2 点）が続く（TrueType の phantom points）
                var parentPoints = WithPhantomPoints(result.SelectMany(x => x), HorizontalAdvance(glyphIndex));
                var childPoints = WithPhantomPoints(component.SelectMany(x => x), HorizontalAdvance(index), a, b);
                (dx, dy) = arg1 < parentPoints.Count && arg2 < childPoints.Count
                    ? (parentPoints[arg1].X - childPoints[arg2].X, parentPoints[arg1].Y - childPoints[arg2].Y)
                    : (0, 0);
            }

            foreach (var contour in component)
            {
                result.Add(contour.Select(pt => pt with { X = pt.X + dx, Y = pt.Y + dy }).ToList());
            }

            if ((flags & 0x0020) == 0)   // MORE_COMPONENTS
            {
                break;
            }
        }

        return result;
    }

    /// <summary>
    /// 輪郭の点に、仮想の 4 点（原点 (0, 0)・字送りの点 (advance, 0)・縦の 2 点 (0, 0)）を加えた並び。
    /// 部品の仮想の点は部品と同じ変換（x 方向の列 a, b）を受ける。
    /// </summary>
    private static List<OutlinePoint> WithPhantomPoints(IEnumerable<OutlinePoint> points, double advance, double a = 1, double b = 0)
    {
        var list = points.ToList();
        list.Add(new OutlinePoint(0, 0, true));
        list.Add(new OutlinePoint(a * advance, b * advance, true));
        list.Add(new OutlinePoint(0, 0, true));
        list.Add(new OutlinePoint(0, 0, true));
        return list;
    }

    /// <summary>1 つの輪郭をパスにする（2 次ベジェ。曲線上でない点が続くときは間に曲線上の点＝中点を補う）。</summary>
    private static void AddContour(SKPathBuilder builder, List<OutlinePoint> points)
    {
        var count = points.Count;
        if (count == 0)
        {
            return;
        }

        SKPoint Point(int k) => new((float)points[k].X, (float)points[k].Y);
        static SKPoint Mid(SKPoint a, SKPoint b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

        // 始点: 曲線上の点があればそこから（点の並びをそこから始まるように回す）。無ければ最後と最初の点の中点
        var first = points.FindIndex(pt => pt.On);
        var sequence = new List<(SKPoint Point, bool On)>(count + 1);
        SKPoint startPoint;
        if (first >= 0)
        {
            startPoint = Point(first);
            for (var n = 1; n < count; n++)
            {
                var k = (first + n) % count;
                sequence.Add((Point(k), points[k].On));
            }
        }
        else
        {
            startPoint = Mid(Point(count - 1), Point(0));
            for (var k = 0; k < count; k++)
            {
                sequence.Add((Point(k), false));
            }
        }

        sequence.Add((startPoint, true));   // 始点に戻る

        builder.MoveTo(startPoint);
        SKPoint? control = null;
        foreach (var (point, on) in sequence)
        {
            if (on)
            {
                if (control is { } ctl)
                {
                    builder.QuadTo(ctl, point);
                    control = null;
                }
                else
                {
                    builder.LineTo(point);
                }
            }
            else
            {
                if (control is { } ctl)
                {
                    builder.QuadTo(ctl, Mid(ctl, point));
                }

                control = point;
            }
        }

        builder.Close();
    }
    private static int Read16(byte[] g, ref int p)
    {
        if (p + 2 > g.Length)
        {
            throw Invalid("truncated TrueType glyph");
        }

        var value = (g[p] << 8) | g[p + 1];
        p += 2;
        return value;
    }

    private static byte ReadByte(byte[] g, ref int p) => p < g.Length ? g[p++] : throw Invalid("truncated TrueType glyph");

    private static double F2Dot14(byte[] g, ref int p) => (short)Read16(g, ref p) / 16384.0;
}
