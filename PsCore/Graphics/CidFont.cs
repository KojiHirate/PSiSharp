using PsCore.Engine;
using PsCore.Filters;
using PsCore.Graphics.Cff;
using PsCore.Operators;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Graphics;

/// <summary>
/// CIDFont の 1 文字の字形と寸法（1000 単位 = 1 em の空間）: パス、横書きの字送り w0、縦書きの字送り w1、
/// 縦書きの原点 v（横書きの原点から見た位置。縦書きでは字形を「ペンの位置 − v」に置く）。
/// </summary>
public sealed record CidGlyph(SKPath? Path, double W0x, double W0y, double W1x, double W1y, double Vx, double Vy);

/// <summary>
/// CIDFont（CID = 文字の番号で字形を引くフォント。合成フォントの子として使う）。字形と寸法は 1000 単位の空間
/// （CIDFont の /FontMatrix を反映し、1 em = 1000）で返す。
/// <list type="bullet">
/// <item>CIDFontType 0（FontType 9）: CFF の CID フォント（<see cref="CffCidFont"/>）か、Type 1 の命令列を GlyphData に並べたもの（<see cref="Type9CidFont"/>）。</item>
/// <item>CIDFontType 2（FontType 11）: TrueType（/sfnts）と CID → グリフ番号の /CIDMap（<see cref="Type11CidFont"/>）。</item>
/// </list>
/// 無い CID は CID 0（.notdef）の字形にする。
/// <para>
/// 寸法（PLRM 5.11.3、<see cref="Metrics"/>）: 既定は字形の字送りを w0、縦書きは PLRM 既定の w1 = (0, −1000)・v = (w0x / 2, 880)。
/// 辞書の /Metrics（CID → wx か [sbx wx] か [sbx sby wx wy]）と /Metrics2（CID → [w1x w1y vx vy]）で置き換え、
/// さらに /CDevProc（w0x w0y llx lly urx ury w1x w1y vx vy cid → 10 個）があれば呼んで置き換える。これらの値は字形の座標系
/// （CFF / Type 1 形式は 1000 単位、TrueType 形式は /FontMatrix の 1 em。Ghostscript と同じ）。/Metrics の sbx は左の余白を持つ
/// Type 1 形式だけで使う（TrueType 形式では Ghostscript も使わない）。
/// </para>
/// </summary>
public abstract class CidFont
{
    private readonly Dictionary<int, CidGlyph> cache = [];

    protected CidFont(PsDict dict) => Dict = dict;

    /// <summary>CIDFont の辞書（リソース）。</summary>
    public PsDict Dict { get; }

    /// <summary>/CDevProc を呼ぶインタプリタ（CIDFont を読んだときのもの。無ければ /CDevProc は使わない）。</summary>
    public PsInterpreter? Interpreter { get; set; }

    /// <summary>字形と寸法の素: 字形の座標系のパスと字送り、左の余白（分かれば）、パスと寸法をそれぞれ 1000 単位の空間に直す行列。</summary>
    protected sealed record RawGlyph(SKPath Path, double Width, double? SideBearing, SKMatrix PathToThousand, SKMatrix MetricsToThousand);

    protected abstract RawGlyph? LoadRaw(int cid);

    /// <summary>字形（字送りは横書きの w0）。字形が無ければ null。</summary>
    public OutlineFont.Glyph? GetGlyph(int cid) =>
        Metrics(cid) is { Path: { } path } m ? new OutlineFont.Glyph(path, m.W0x, m.W0y) : null;

    /// <summary>字形と寸法（<see cref="CidGlyph"/>）。</summary>
    public CidGlyph Metrics(int cid)
    {
        if (cache.TryGetValue(cid, out var cached))
        {
            return cached;
        }

        var glyph = Resolve(cid);
        cache[cid] = glyph;
        return glyph;
    }

    private CidGlyph Resolve(int cid)
    {
        var raw = LoadRaw(cid) ?? (cid != 0 ? LoadRaw(0) : null);
        if (raw is null)
        {
            return new CidGlyph(null, 0, 0, 0, -1000, 0, 880);
        }

        var path = new SKPath(raw.Path);
        path.Transform(raw.PathToThousand);
        var w0 = raw.PathToThousand.MapVector((float)raw.Width, 0);
        var m = raw.MetricsToThousand;
        SKPoint w1 = new(0, -1000), v = new(w0.X / 2, 880);
        var vSet = false;

        // /Metrics: wx、[sbx wx]、[sbx sby wx wy]
        if (MetricsEntry("Metrics", cid) is { } metrics)
        {
            var (sbx, sby, wx, wy) = metrics.Length switch
            {
                1 => ((double?)null, 0.0, metrics[0], 0.0),
                2 => (metrics[0], 0.0, metrics[1], 0.0),
                4 => (metrics[0], metrics[1], metrics[2], metrics[3]),
                _ => throw new PsException("invalidfont", detail: "/Metrics values must be wx, [sbx wx] or [sbx sby wx wy]"),
            };
            w0 = m.MapVector((float)wx, (float)wy);
            if (sbx is { } newSideBearing && raw.SideBearing is { } oldSideBearing)
            {
                var shift = m.MapVector((float)(newSideBearing - oldSideBearing), (float)sby);
                path.Transform(SKMatrix.CreateTranslation(shift.X, shift.Y));
            }
        }

        // /Metrics2: [w1x w1y vx vy]
        if (MetricsEntry("Metrics2", cid) is { } metrics2)
        {
            if (metrics2.Length != 4)
            {
                throw new PsException("invalidfont", detail: "/Metrics2 values must be [w1x w1y vx vy]");
            }

            w1 = m.MapVector((float)metrics2[0], (float)metrics2[1]);
            v = m.MapVector((float)metrics2[2], (float)metrics2[3]);
            vSet = true;
        }

        if (!vSet)
        {
            v = new SKPoint(w0.X / 2, 880);
        }

        // /CDevProc: 字形の座標系の 10 個の値と CID を渡し、10 個を受け取る
        if (Interpreter is { } interpreter && Dict.TryGet("CDevProc", out var cdev) && cdev.IsExecutable && m.TryInvert(out var inverse))
        {
            var proc = cdev as PsArray ?? new PsArray([cdev]) { IsExecutable = true };
            var bounds = path.IsEmpty ? SKRect.Empty : inverse.MapRect(path.TightBounds);
            var g0 = inverse.MapVector(w0);
            var g1 = inverse.MapVector(w1);
            var gv = inverse.MapVector(v);
            var result = interpreter.CallFunctionProcedure(proc,
                [g0.X, g0.Y, bounds.Left, bounds.Top, bounds.Right, bounds.Bottom, g1.X, g1.Y, gv.X, gv.Y, cid], 10);
            w0 = m.MapVector((float)result[0], (float)result[1]);
            w1 = m.MapVector((float)result[6], (float)result[7]);
            v = m.MapVector((float)result[8], (float)result[9]);
        }

        return new CidGlyph(path, w0.X, w0.Y, w1.X, w1.Y, v.X, v.Y);
    }

    /// <summary>/Metrics か /Metrics2 の CID の値（数値の配列。数 1 つなら 1 要素）。無ければ null。</summary>
    private double[]? MetricsEntry(string key, int cid)
    {
        if (!Dict.TryGet(key, out var d) || d is not PsDict dict || !dict.TryGet(new PsInt(cid), out var value))
        {
            return null;
        }

        static double Number(PsObject o) => o switch
        {
            PsInt n => n.Value,
            PsReal r => r.Value,
            _ => throw new PsException("invalidfont", detail: "metrics must be numbers"),
        };

        return value switch
        {
            PsInt or PsReal => [Number(value)],
            PsArray array => array.Items.Select(Number).ToArray(),
            _ => throw new PsException("invalidfont", detail: $"/{key} values must be numbers or arrays"),
        };
    }

    /// <summary>辞書の /FontMatrix（無ければ <paramref name="fallback"/>）。</summary>
    protected static SKMatrix MatrixOf(PsDict dict, SKMatrix fallback) =>
        dict.TryGet("FontMatrix", out var m) && m is PsArray { Length: 6 } array ? GraphicsOps.ToMatrix(array) : fallback;

    /// <summary>
    /// CIDFont の辞書を読む（読んだものは辞書に結び付けておく）。CIDFont でなければ null、形が正しくなければ invalidfont。
    /// <paramref name="interpreter"/> は /CDevProc を呼ぶのに使う。
    /// </summary>
    public static CidFont? From(PsDict dict, PsInterpreter? interpreter = null)
    {
        if (dict.Attachment is CidFont attached)
        {
            attached.Interpreter ??= interpreter;
            return attached;
        }

        if (!dict.TryGet("CIDFontType", out var t) || t is not PsInt type)
        {
            return null;
        }

        CidFont font = type.Value switch
        {
            0 => new Type9CidFont(dict),
            2 => new Type11CidFont(dict),
            _ => throw new PsException("invalidfont", detail: $"CIDFontType {type.Value} is not supported"),
        };
        font.Interpreter = interpreter;
        dict.Attachment = font;
        return font;
    }
    /// <summary>文字列か文字列の配列をつなげたバイト列。</summary>
    protected static byte[] Bytes(PsObject data) => data switch
    {
        PsString s => s.ToArray(),
        PsArray a => a.Items.OfType<PsString>().SelectMany(s => s.ToArray()).ToArray(),
        _ => throw new PsException("invalidfont", detail: "expected a string or an array of strings"),
    };

    protected static int ReadNumber(byte[] data, int offset, int length)
    {
        if (offset < 0 || offset + length > data.Length)
        {
            throw new PsException("invalidfont", detail: "the CIDFont data is truncated");
        }

        var value = 0;
        for (var k = 0; k < length; k++)
        {
            value = (value << 8) | data[offset + k];
        }

        return value;
    }

    protected static int IntOf(PsDict dict, string key, int fallback) =>
        dict.TryGet(key, out var v) && v is PsInt n ? n.Value : fallback;
}

/// <summary>CFF の CID フォント（ROS を持つ CFF）。charset でグリフ番号 → CID、FDSelect で Private DICT とフォント行列を選ぶ。</summary>
internal sealed class CffCidFont : CidFont
{
    private readonly CffFontData data;
    private readonly Dictionary<int, int> glyphOfCid = [];

    public CffCidFont(PsDict dict, CffFontData data) : base(dict)
    {
        this.data = data;
        for (var gid = data.Charset.Length - 1; gid >= 0; gid--)
        {
            glyphOfCid[data.Charset[gid]] = gid;
        }
    }

    protected override RawGlyph? LoadRaw(int cid)
    {
        if (!glyphOfCid.TryGetValue(cid, out var gid) || gid >= data.CharStrings.Length)
        {
            return null;
        }

        var fd = gid < data.FdSelect.Length && data.FdSelect[gid] < data.FdArray.Length ? data.FdArray[data.FdSelect[gid]] : data.FdArray[0];
        var result = Type2Charstring.Run(data.CharStrings[gid], data.GlobalSubrs, fd.Private);
        var toEm = fd.FontMatrix is { } fdMatrix ? data.FontMatrix.PreConcat(fdMatrix) : data.FontMatrix;
        var toThousand = SKMatrix.CreateScale(1000, 1000).PreConcat(toEm);
        return new RawGlyph(result.Path, result.Width, null, toThousand, toThousand);
    }
}

/// <summary>
/// CIDFontType 0 の Type 1 形式（Adobe Technical Note #5014）: /GlyphData に、CID ごとの「FD の番号（FDBytes）と字形の位置（GDBytes）」の表
/// （/CIDMapOffset から CIDCount + 1 個）と、Type 1 の暗号化された命令列が並ぶ。サブルーチンは FD の Private の
/// /SubrMapOffset /SDBytes /SubrCount で同じく GlyphData から引く。
/// </summary>
internal sealed class Type9CidFont : CidFont
{
    private readonly byte[] glyphData;
    private readonly int mapOffset;
    private readonly int fdBytes;
    private readonly int gdBytes;
    private readonly int cidCount;
    private readonly (PsDict Private, SKMatrix ToEm)[] fds;

    public Type9CidFont(PsDict dict) : base(dict)
    {
        if (!dict.TryGet("GlyphData", out var data) || data is PsInt)
        {
            throw new PsException("invalidfont", detail: "a CIDFontType 0 font needs /GlyphData in memory (strings)");
        }

        glyphData = Bytes(data);
        mapOffset = IntOf(dict, "CIDMapOffset", 0);
        fdBytes = IntOf(dict, "FDBytes", 1);
        gdBytes = IntOf(dict, "GDBytes", 2);
        cidCount = IntOf(dict, "CIDCount", 0);
        var top = MatrixOf(dict, SKMatrix.Identity);
        fds = dict.TryGet("FDArray", out var fdArray) && fdArray is PsArray array
            ? array.Items.OfType<PsDict>().Select(fd =>
                (fd.TryGet("Private", out var p) && p is PsDict priv ? priv : new PsDict(),
                 top.PreConcat(MatrixOf(fd, SKMatrix.CreateScale(0.001f, 0.001f))))).ToArray()
            : throw new PsException("invalidfont", detail: "a CIDFontType 0 font needs /FDArray");
        if (fds.Length == 0)
        {
            throw new PsException("invalidfont", detail: "/FDArray is empty");
        }
    }

    protected override RawGlyph? LoadRaw(int cid)
    {
        if (cid < 0 || cid >= cidCount)
        {
            return null;
        }

        var entry = mapOffset + cid * (fdBytes + gdBytes);
        var fd = ReadNumber(glyphData, entry, fdBytes);
        var start = ReadNumber(glyphData, entry + fdBytes, gdBytes);
        var end = ReadNumber(glyphData, entry + fdBytes + gdBytes + fdBytes, gdBytes);
        if (end <= start || fd >= fds.Length)
        {
            return null;
        }

        var (priv, toEm) = fds[fd];
        var lenIV = IntOf(priv, "lenIV", 4);
        var subrMapOffset = IntOf(priv, "SubrMapOffset", 0);
        var sdBytes = IntOf(priv, "SDBytes", 0);
        var subrCount = IntOf(priv, "SubrCount", 0);
        byte[] Decrypt(int from, int to) =>
            lenIV < 0 ? glyphData[from..to] : Type1Crypt.Decrypt(glyphData.AsSpan(from, to - from), Type1Crypt.CharStringKey, lenIV);
        byte[]? Subr(int index)
        {
            if (index < 0 || index >= subrCount || sdBytes <= 0)
            {
                return null;
            }

            var at = subrMapOffset + index * sdBytes;
            var (from, to) = (ReadNumber(glyphData, at, sdBytes), ReadNumber(glyphData, at + sdBytes, sdBytes));
            return to > from && to <= glyphData.Length ? Decrypt(from, to) : null;
        }

        if (end > glyphData.Length)
        {
            throw new PsException("invalidfont", detail: "the CIDFont glyph data is truncated");
        }

        var glyph = Type1Font.Interpret(Decrypt(start, end), Subr, null, 0);
        var toThousand = SKMatrix.CreateScale(1000, 1000).PreConcat(toEm);
        return new RawGlyph(glyph.Path, glyph.AdvanceX, glyph.SideBearingX, toThousand, toThousand);
    }
}

/// <summary>
/// CIDFontType 2: TrueType（/sfnts、<see cref="Type42Font"/> と同じ読み方）と、CID → グリフ番号の /CIDMap
/// （文字列か文字列の配列に GDBytes（既定 2）バイトずつ、辞書、または整数 n で「グリフ番号 = CID + n」。無ければ CID そのまま）。
/// </summary>
internal sealed class Type11CidFont : CidFont
{
    private readonly Type42Font trueType;
    private readonly PsObject? cidMap;
    private readonly byte[]? mapBytes;
    private readonly int gdBytes;
    private readonly SKMatrix pathToThousand;
    private readonly SKMatrix metricsToThousand;

    public Type11CidFont(PsDict dict) : base(dict)
    {
        trueType = Type42Font.From(dict) ?? throw new PsException("invalidfont", detail: "a CIDFontType 2 font needs /sfnts");
        gdBytes = IntOf(dict, "GDBytes", 2);
        cidMap = dict.TryGet("CIDMap", out var m) ? m : null;
        mapBytes = cidMap is PsString or PsArray ? Bytes(cidMap) : null;
        // Type42Font の字形は 1000 単位 = 1 em。CIDFont の /FontMatrix（ふつう単位行列）はその em に対するもの。
        // 寸法（/Metrics2 など）は字形の座標系 = /FontMatrix の空間（1 em）の値
        metricsToThousand = SKMatrix.CreateScale(1000, 1000).PreConcat(MatrixOf(dict, SKMatrix.Identity));
        pathToThousand = metricsToThousand.PreConcat(SKMatrix.CreateScale(0.001f, 0.001f));
    }

    private int GlyphIndex(int cid) => cidMap switch
    {
        PsInt offset => cid + offset.Value,
        PsDict dict => dict.TryGet(new PsInt(cid), out var g) && g is PsInt gid ? gid.Value : 0,
        _ when mapBytes is not null => (cid + 1) * gdBytes <= mapBytes.Length ? ReadNumber(mapBytes, cid * gdBytes, gdBytes) : 0,
        _ => cid,
    };

    protected override RawGlyph? LoadRaw(int cid)
    {
        var gid = GlyphIndex(cid);
        if (gid == 0 && cid != 0)
        {
            return null;
        }

        var glyph = trueType.GetGlyph(gid);
        return new RawGlyph(glyph.Path, glyph.AdvanceX, null, pathToThousand, metricsToThousand);
    }
}
