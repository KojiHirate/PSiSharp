using PsCore.Operators;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Graphics.Cff;

/// <summary>
/// CFF の名前で引くフォント（FontType 2）の字形。<c>/CharStrings</c>（グリフ名 → グリフ番号）の辞書に結び付けておく
/// （再エンコードでフォント辞書を複製しても CharStrings の辞書は共有されるので、複製からも字形を引ける）。
/// </summary>
internal sealed class CffOutlineFont : OutlineFont
{
    private readonly CffFontData data;
    private readonly Dictionary<string, int> glyphOfName = [];
    private readonly Dictionary<int, Glyph?> cache = [];

    public CffOutlineFont(PsDict fontDict, CffFontData data) : base(fontDict)
    {
        this.data = data;
        for (var gid = data.Charset.Length - 1; gid >= 0; gid--)
        {
            glyphOfName[data.StringOf(data.Charset[gid])] = gid;
        }
    }

    // 同じ字形を別のフォント辞書（再エンコードした複製）から使う
    private CffOutlineFont(PsDict fontDict, CffOutlineFont shared) : base(fontDict)
    {
        data = shared.data;
        glyphOfName = shared.glyphOfName;
        cache = shared.cache;
    }

    /// <summary>字形を共有し、フォント辞書だけ <paramref name="fontDict"/> にしたもの。</summary>
    public CffOutlineFont WithDict(PsDict fontDict) => ReferenceEquals(fontDict, FontDict) ? this : new CffOutlineFont(fontDict, this);

    public IEnumerable<(string Name, int Gid)> Names => glyphOfName.Select(e => (e.Key, e.Value));

    public override Glyph? GetGlyph(string name) =>
        glyphOfName.TryGetValue(name, out var gid) ? GetGlyph(gid) : name == GlyphNames.NotDef ? GetGlyph(0) : GetGlyph(GlyphNames.NotDef);

    private Glyph? GetGlyph(int gid)
    {
        if (cache.TryGetValue(gid, out var glyph))
        {
            return glyph;
        }

        cache[gid] = null;   // seac が自分を参照しても終わるように
        if (gid >= data.CharStrings.Length)
        {
            return null;
        }

        var result = Type2Charstring.Run(data.CharStrings[gid], data.GlobalSubrs, data.Private!, code =>
            GetGlyph(GlyphNames.StandardEncoding[code]) is { } g ? new Type2Charstring.Result(g.Path, g.AdvanceX) : null);
        glyph = new Glyph(result.Path, result.Width, 0);
        cache[gid] = glyph;
        return glyph;
    }
}

/// <summary>CFF のフォントから PostScript のフォント辞書・CIDFont 辞書を作る（<c>StartData</c> が使う）。</summary>
internal static class CffFonts
{
    private static PsArray MatrixArray(SKMatrix m) => new([
        new PsReal(GraphicsOps.ToDouble(m.ScaleX)), new PsReal(GraphicsOps.ToDouble(m.SkewY)), new PsReal(GraphicsOps.ToDouble(m.SkewX)),
        new PsReal(GraphicsOps.ToDouble(m.ScaleY)), new PsReal(GraphicsOps.ToDouble(m.TransX)), new PsReal(GraphicsOps.ToDouble(m.TransY))]);

    private static PsArray BBoxArray(double[] b) => new([.. b.Select(v => (PsObject)new PsReal(v))]);

    /// <summary>名前で引くフォント: FontType 2 のフォント辞書（definefont に渡す）。</summary>
    public static PsDict FontDict(CffFontData data)
    {
        var dict = new PsDict(12);
        dict.Put("FontName", PsName.Literal(data.Name));
        dict.Put("FontType", new PsInt(2));
        dict.Put("FontMatrix", MatrixArray(data.FontMatrix));
        dict.Put("FontBBox", BBoxArray(data.FontBBox));
        dict.Put("PaintType", new PsInt(data.PaintType));
        dict.Put("Private", new PsDict(0));

        var charStrings = new PsDict(data.CharStrings.Length);
        var outline = new CffOutlineFont(dict, data);
        foreach (var (name, gid) in outline.Names)
        {
            charStrings.Put(name, new PsInt(gid));
        }

        charStrings.Attachment = outline;
        dict.Put("CharStrings", charStrings);

        // Encoding: CFF の組み込みの符号化（無ければ StandardEncoding）をグリフ名の配列にする
        var names = new PsObject[256];
        for (var code = 0; code < 256; code++)
        {
            var name = data.Encoding is { } encoding
                ? encoding[code] > 0 && encoding[code] < data.Charset.Length ? data.StringOf(data.Charset[encoding[code]]) : GlyphNames.NotDef
                : GlyphNames.StandardEncoding[code];
            names[code] = PsName.Literal(name);
        }

        dict.Put("Encoding", new PsArray(names));
        return dict;
    }

    /// <summary>CID フォント: CIDFontType 0 の CIDFont 辞書（字形は <see cref="CffCidFont"/>）。</summary>
    public static PsDict CidFontDict(CffFontData data)
    {
        var dict = new PsDict(12);
        dict.Put("CIDFontName", PsName.Literal(data.Name));
        dict.Put("CIDFontType", new PsInt(0));
        dict.Put("FontType", new PsInt(9));
        var info = new PsDict(3);
        info.Put("Registry", new PsString(System.Text.Encoding.Latin1.GetBytes(data.Ros.Registry)));
        info.Put("Ordering", new PsString(System.Text.Encoding.Latin1.GetBytes(data.Ros.Ordering)));
        info.Put("Supplement", new PsInt(data.Ros.Supplement));
        dict.Put("CIDSystemInfo", info);
        dict.Put("FontMatrix", MatrixArray(data.FontMatrix));
        dict.Put("FontBBox", BBoxArray(data.FontBBox));
        dict.Put("CIDCount", new PsInt(data.CidCount));
        dict.Attachment = new CffCidFont(dict, data);
        return dict;
    }
}
