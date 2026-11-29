using PsCore.Engine;
using PsCore.Graphics;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Operators;

/// <summary>
/// フォント・テキスト: findfont scalefont makefont setfont currentfont show stringwidth glyphshow
/// definefont undefinefont selectfont findencoding と、StandardEncoding / ISOLatin1Encoding / FontDirectory。
/// <para>
/// フォントは <see cref="PsFont"/>（不変）だが、<c>get</c> / <c>known</c> / <c>length</c> / <c>forall</c> / <c>copy</c> などでは
/// 辞書として読める（<see cref="ToDict"/>: FontName FontType FontMatrix Encoding FontBBox PaintType WMode FID）。
/// これで再エンコードの定番の書き方（フォント辞書を複製して /Encoding を差し替え、<c>definefont</c>）が動く。
/// 辞書の FontMatrix は Type 1 フォントと同じく 1000 単位のグリフ空間に対するもの（[0.001 0 0 0.001 0 0] など）。
/// </para>
/// </summary>
public static class FontOps
{
    // 辞書の FontMatrix（1000 単位のグリフ空間）と PsFont.FontMatrix（1 単位）の換算
    private static readonly SKMatrix Thousandth = SKMatrix.CreateScale(0.001f, 0.001f);
    private static readonly SKMatrix Thousand = SKMatrix.CreateScale(1000f, 1000f);

    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("findfont", 1, FindFont);
        interp.RegisterOperator("scalefont", 2, ScaleFont);
        interp.RegisterOperator("makefont", 2, MakeFont);
        interp.RegisterOperator("setfont", 1, SetFont);
        interp.RegisterOperator("currentfont", 0, i => i.Operands.Push(i.Graphics.Font is { } f ? f : PsNull.Instance));
        // rootfont: 合成フォントの中で描いているときの最も外側のフォント。PSiSharp の合成フォントは中で BuildChar などを
        // 実行しないので、いつも現在のフォントと同じ（Ghostscript も合成フォントの外では currentfont と同じ）
        interp.RegisterOperator("rootfont", 0, i => i.Operands.Push(i.Graphics.Font is { } f ? f : PsNull.Instance));
        interp.RegisterOperator("show", 1, Show);
        interp.RegisterOperator("stringwidth", 1, StringWidth);
        interp.RegisterOperator("glyphshow", 1, GlyphShow);
        interp.RegisterOperator("definefont", 2, DefineFont);
        interp.RegisterOperator("undefinefont", 1, UndefineFont);
        interp.RegisterOperator("selectfont", 2, SelectFont);
        interp.RegisterOperator("findencoding", 1, FindEncoding);
        interp.RegisterOperator("setcharwidth", 2, i => SetCharWidth(i, 2, 0));
        interp.RegisterOperator("setcachedevice", 6, i => SetCharWidth(i, 6, 4));
        interp.RegisterOperator("setcachedevice2", 10, i => SetCharWidth(i, 10, 8));

        var system = interp.Dictionaries.SystemDict;
        system.Put("StandardEncoding", interp.StandardEncoding);
        system.Put("ISOLatin1Encoding", interp.IsoLatin1Encoding);
        system.Put("FontDirectory", interp.FontDirectory);
        system.Put("GlobalFontDirectory", interp.FontDirectory);
    }

    /// <summary>
    /// <c>key findfont → font</c>。<c>definefont</c> で定義したフォント（FontDirectory）を先に探し、無ければ OS のフォントに対応付ける。
    /// 未知の名前でもエラーにせず代替フォントを返す。日本語の合成フォント名（例: <c>Ryumin-Light-RKSJ-H</c>）は OS の日本語フォントに対応付け、
    /// 末尾の CMap から文字列の解釈規則（Shift_JIS / EUC-JP / JIS / UTF-8 / UTF-16）を決める。欧文フォントの符号化は StandardEncoding
    /// （Symbol・Dingbats 系は Latin-1 のまま）。
    /// </summary>
    private static void FindFont(PsInterpreter i)
    {
        var key = i.Operands.Peek();
        var name = key switch
        {
            PsName n => n.Name,
            PsString s => s.Text,
            _ => throw PsException.TypeCheck("font name must be a name or string"),
        };
        PsFont font;
        if (i.FontDirectory.TryGet(key, out var defined) && FontOf(i, defined) is { } known)
        {
            font = known;
        }
        else if (CidOps.ComposeByName(i, name) is { } composite)
        {
            // 「埋め込みの CIDFont 名-CMap 名」: 合成フォントを作って定義しておく
            font = DefineFontDict(i, key, composite);
        }
        else
        {
            font = Resolve(i, name);
        }

        i.Operands.Pop();
        i.Operands.Push(font);
    }

    /// <summary>名前から OS のフォントに対応付ける（<c>composefont</c> で CIDFont が埋め込まれていない場合にも使う）。</summary>
    internal static PsFont ResolveName(PsInterpreter i, string name) => Resolve(i, name);

    /// <summary>フォント辞書を definefont と同じく定義する（辞書に /FID を加え、FontDirectory と Font リソースに入れる）。</summary>
    internal static PsFont DefineFontDict(PsInterpreter i, PsObject key, PsDict dict)
    {
        var font = FromDict(i, dict, key);
        dict.Put("FID", font);
        i.FontDirectory.Put(key, font);
        ResourceOps.Instances(i, "Font").Put(key, font);
        return font;
    }

    /// <summary>名前から OS のフォントに対応付ける。</summary>
    private static PsFont Resolve(PsInterpreter i, string name)
    {
        CidFontMap map;
        try
        {
            map = i.CidFontMap ?? CidFontMap.Default;
        }
        catch (CidFontMapFormatException e)
        {
            // 既定の cidfmap が壊れている（設定の誤り）
            throw new PsException("configurationerror", detail: e.Message);
        }

        var encoding = FontResolver.ResolveEncoding(name, map);
        return new PsFont(name, FontResolver.Resolve(name, map), SKMatrix.Identity)
        {
            TextEncoding = encoding,
            WritingMode = FontResolver.ResolveWritingMode(name, map),
            Encoding = encoding == PsTextEncoding.Latin1 && !IsSymbolic(name) ? i.StandardEncoding : null,
        };
    }

    // 記号フォントは独自の符号化（SymbolEncoding など）なので Encoding 配列を使わずバイトをそのまま渡す
    private static bool IsSymbolic(string name) =>
        name.Contains("Symbol", StringComparison.OrdinalIgnoreCase) || name.Contains("Dingbat", StringComparison.OrdinalIgnoreCase);

    /// <summary>フォントとして使えるオブジェクトなら PsFont にする（辞書は <see cref="FromDict"/>）。</summary>
    private static PsFont? FontOf(PsInterpreter i, PsObject obj) => obj switch
    {
        PsFont f => f,
        PsDict d => FromDict(i, d, null),
        _ => null,
    };

    /// <summary>
    /// フォント辞書から PsFont を作る。基にするフォントは /FID（あれば）か /FontName（無ければ <paramref name="key"/>）で探し、
    /// /FontMatrix /Encoding /WMode を辞書の値にする。
    /// </summary>
    private static PsFont FromDict(PsInterpreter i, PsDict dict, PsObject? key)
    {
        if (dict.TryGet("FontType", out var fontType) && fontType is PsInt { Value: 3 })
        {
            return Type3FromDict(dict, key);
        }

        if (fontType is PsInt { Value: 0 } && dict.TryGet("FMapType", out var fmap) && fmap is PsInt { Value: 9 })
        {
            return CompositeFromDict(i, dict, key);
        }

        if (dict.TryGet("CharStrings", out var cs) && cs is PsDict { Attachment: Graphics.Cff.CffOutlineFont cff })
        {
            // CFF の名前で引くフォント（再エンコードした複製も CharStrings の辞書を共有している）
            return OutlineFromDict(dict, key, cff.WithDict(dict), "CFF", thousandUnits: true);
        }

        if (dict.TryGet("FontType", out var t42) && t42 is PsInt { Value: 42 } && Type42Font.From(dict) is { } type42)
        {
            return OutlineFromDict(dict, key, type42, "Type42", thousandUnits: false);
        }

        if (Type1Font.From(dict) is { } type1)
        {
            return OutlineFromDict(dict, key, type1, "Type1", thousandUnits: true);
        }

        PsFont baseFont;
        if (dict.TryGet("FID", out var fid) && fid is PsFont f)
        {
            baseFont = f;
        }
        else
        {
            var nameObj = dict.TryGet("FontName", out var n) ? n : key ?? throw new PsException("invalidfont", detail: "the font dictionary has no /FontName");
            var name = nameObj switch
            {
                PsName fn => fn.Name,
                PsString s => s.Text,
                _ => throw new PsException("invalidfont", detail: "/FontName must be a name"),
            };
            baseFont = Resolve(i, name);
        }

        var matrix = dict.TryGet("FontMatrix", out var m)
            ? GraphicsOps.ToMatrix(m as PsArray ?? throw new PsException("invalidfont", detail: "/FontMatrix must be an array")).PreConcat(Thousand)
            : baseFont.FontMatrix;
        var encoding = dict.TryGet("Encoding", out var e)
            ? e as PsArray ?? throw new PsException("invalidfont", detail: "/Encoding must be an array")
            : baseFont.Encoding;
        var writingMode = dict.TryGet("WMode", out var w) && w is PsInt wm ? wm.Value : baseFont.WritingMode;
        var fontName = key switch
        {
            PsName kn => kn.Name,
            PsString ks => ks.Text,
            _ => dict.TryGet("FontName", out var fn2) && fn2 is PsName fnn ? fnn.Name : baseFont.Name,
        };

        // CID フォント（日本語）は Encoding 配列を使わない
        return baseFont with
        {
            Name = fontName,
            FontMatrix = matrix,
            Encoding = baseFont.TextEncoding == PsTextEncoding.Latin1 ? encoding : null,
            WritingMode = writingMode,
        };
    }

    /// <summary>
    /// Type 3 フォント（<c>/FontType 3</c>）: <c>/FontMatrix</c>・<c>/Encoding</c>（配列）・<c>/BuildGlyph</c> か <c>/BuildChar</c>（プロシージャ）が要る
    /// （無ければ invalidfont）。字形は文字ごとにプロシージャを実行して描く（<see cref="Type3ShowFrame"/>）。
    /// </summary>
    private static PsFont Type3FromDict(PsDict dict, PsObject? key)
    {
        var matrix = dict.TryGet("FontMatrix", out var m) && m is PsArray { Length: 6 } array
            ? GraphicsOps.ToMatrix(array)
            : throw new PsException("invalidfont", detail: "a Type 3 font needs /FontMatrix");
        var encoding = dict.TryGet("Encoding", out var e) && e is PsArray encodingArray
            ? encodingArray
            : throw new PsException("invalidfont", detail: "a Type 3 font needs an /Encoding array");
        var hasProcedure = (dict.TryGet("BuildGlyph", out var g) && g.IsExecutable) || (dict.TryGet("BuildChar", out var c) && c.IsExecutable);
        if (!hasProcedure)
        {
            throw new PsException("invalidfont", detail: "a Type 3 font needs a /BuildGlyph or /BuildChar procedure");
        }

        var name = key switch
        {
            PsName kn => kn.Name,
            PsString ks => ks.Text,
            _ => dict.TryGet("FontName", out var fn) && fn is PsName fontName ? fontName.Name : "Type3",
        };
        return new PsFont(name, SKTypeface.Default, matrix.PreConcat(Thousand))
        {
            Encoding = encoding,
            Type3 = dict,
            WritingMode = dict.TryGet("WMode", out var w) && w is PsInt wm ? wm.Value : 0,
        };
    }

    /// <summary>
    /// 合成フォント（FontType 0、FMapType 9）: /CMap（CMap の辞書か名前）と /FDepVector（CIDFont の辞書の配列）。
    /// /FontMatrix は無ければ単位行列、/WMode は無ければ CMap の WMode。
    /// </summary>
    private static PsFont CompositeFromDict(PsInterpreter i, PsDict dict, PsObject? key)
    {
        var cmap = dict.TryGet("CMap", out var c) ? CidOps.CMapOf(i, c) : null;
        if (cmap is null)
        {
            throw new PsException("invalidfont", detail: "a Type 0 font needs a /CMap that is available");
        }

        if (!dict.TryGet("FDepVector", out var v) || v is not PsArray { Length: > 0 } vector)
        {
            throw new PsException("invalidfont", detail: "a Type 0 font needs /FDepVector");
        }

        var descendants = vector.Items.Select(o => o is PsDict d && CidFont.From(d, i) is { } cid
            ? cid
            : throw new PsException("invalidfont", detail: "/FDepVector must contain CIDFonts")).ToArray();
        var matrix = dict.TryGet("FontMatrix", out var m) && m is PsArray { Length: 6 } array ? GraphicsOps.ToMatrix(array) : SKMatrix.Identity;
        var name = key switch
        {
            PsName kn => kn.Name,
            PsString ks => ks.Text,
            _ => dict.TryGet("FontName", out var fn) && fn is PsName fontName ? fontName.Name : "Type0",
        };
        return new PsFont(name, SKTypeface.Default, matrix)
        {
            Composite = new CompositeFont(cmap, descendants, dict),
            WritingMode = dict.TryGet("WMode", out var w) && w is PsInt wm ? wm.Value : cmap.WMode,
        };
    }

    /// <summary>
    /// 辞書の /FontMatrix（1000 単位のグリフ空間 → ユーザー空間 = <see cref="PsFont.FontMatrix"/> × 0.001）。
    /// 単精度の行列の積では 0.04 が 0.040000003 になるので倍精度で計算する。
    /// </summary>
    private static PsArray FontMatrixArray(PsFont font)
    {
        var m = font.FontMatrix;
        // Type 42 の /FontMatrix は 1 em（1 単位）のグリフ空間に対するもの（ふつう単位行列）なので換算しない
        var factor = font.Outline is Type42Font || font.IsComposite ? 1.0 : 0.001;
        double Scaled(float v) => GraphicsOps.ToDouble(v) * factor;
        return new PsArray([
            new PsReal(Scaled(m.ScaleX)), new PsReal(Scaled(m.SkewY)), new PsReal(Scaled(m.SkewX)),
            new PsReal(Scaled(m.ScaleY)), new PsReal(GraphicsOps.ToDouble(m.TransX)), new PsReal(GraphicsOps.ToDouble(m.TransY))]);
    }

    /// <summary>
    /// フォント自身のデータで描くフォント: 埋め込み Type 1（<c>/CharStrings</c> と <c>/Private</c> を持つ辞書。<see cref="Type1Font"/>）と
    /// Type 42（<c>/FontType 42</c> で <c>/sfnts</c> を持つ辞書。<see cref="Type42Font"/>）。
    /// <c>/FontMatrix</c> が無ければ invalidfont。<c>/Encoding</c> が無ければ StandardEncoding。
    /// <paramref name="thousandUnits"/>: 辞書の /FontMatrix が 1000 単位のグリフ空間に対するものか（Type 1）、1 em に対するものか（Type 42）。
    /// </summary>
    private static PsFont OutlineFromDict(PsDict dict, PsObject? key, OutlineFont outline, string fallbackName, bool thousandUnits)
    {
        var matrix = dict.TryGet("FontMatrix", out var m) && m is PsArray { Length: 6 } array
            ? GraphicsOps.ToMatrix(array)
            : throw new PsException("invalidfont", detail: $"a {fallbackName} font needs /FontMatrix");
        var encoding = dict.TryGet("Encoding", out var e) && e is PsArray encodingArray
            ? encodingArray
            : GlyphNames.ToArray(GlyphNames.StandardEncoding);
        var name = key switch
        {
            PsName kn => kn.Name,
            PsString ks => ks.Text,
            _ => dict.TryGet("FontName", out var fn) && fn is PsName fontName ? fontName.Name : fallbackName,
        };
        return new PsFont(name, SKTypeface.Default, thousandUnits ? matrix.PreConcat(Thousand) : matrix)
        {
            Encoding = encoding,
            Outline = outline,
        };
    }

    /// <summary>フォントを読み取り用の辞書にする（<c>get</c> / <c>forall</c> などで使う）。</summary>
    public static PsDict ToDict(PsFont font)
    {
        if ((font.Type3 ?? font.Outline?.FontDict ?? font.Composite?.Dict) is { } type3)
        {
            // Type 3 / 埋め込み Type 1 / Type 42: 元の辞書の中身に、今のフォント行列（scalefont などを反映）と FID を加えたもの（BuildChar に渡す辞書・再エンコードで複製する辞書）
            var copy = new PsDict(type3.Count + 2);
            foreach (var (key, value) in type3.Entries)
            {
                copy.Put(key, value);
            }

            copy.Put("FontMatrix", FontMatrixArray(font));
            copy.Put("FID", font);
            return copy;
        }

        var dict = new PsDict(10);
        dict.Put("FontName", PsName.Literal(font.Name));
        dict.Put("FontType", new PsInt(font.TextEncoding == PsTextEncoding.Latin1 ? 1 : 0));
        dict.Put("FontMatrix", FontMatrixArray(font));
        if (font.Encoding is { } encoding)
        {
            dict.Put("Encoding", encoding);
        }

        using var skFont = new SKFont(font.Typeface, 1000);
        var metrics = skFont.Metrics;
        dict.Put("FontBBox", new PsArray([new PsReal(metrics.XMin), new PsReal(-metrics.Bottom), new PsReal(metrics.XMax), new PsReal(-metrics.Top)]));
        dict.Put("PaintType", new PsInt(0));
        dict.Put("WMode", new PsInt(font.WritingMode));
        dict.Put("FID", font);
        return dict;
    }

    /// <summary>
    /// <c>key font definefont → font</c>: フォント（またはフォント辞書）を FontDirectory に登録し、以後 <c>findfont</c> で使えるようにする。
    /// 辞書を渡した場合は辞書に /FID を加える。
    /// </summary>
    private static void DefineFont(PsInterpreter i)
    {
        var ops = i.Operands;
        var key = ops.Peek(1);
        var font = ops.Peek(0) switch
        {
            PsFont f => f with { Name = key is PsName n ? n.Name : f.Name },
            PsDict d => FromDict(i, d, key),
            _ => throw PsException.TypeCheck("definefont needs a font dictionary"),
        };

        if (ops.Peek(0) is PsDict dict)
        {
            dict.Put("FID", font);
        }

        ops.Discard(2);
        i.FontDirectory.Put(key, font);
        ops.Push(font);
    }

    /// <summary><c>key undefinefont</c>: FontDirectory から取り除く（無くてもエラーにしない）。</summary>
    private static void UndefineFont(PsInterpreter i)
    {
        var key = i.Operands.Peek();
        if (key is not (PsName or PsString))
        {
            throw PsException.TypeCheck("font name must be a name or string");
        }

        i.Operands.Pop();
        i.FontDirectory.Remove(key);
    }

    /// <summary><c>key scale|matrix selectfont</c>: <c>findfont</c> + <c>scalefont</c> / <c>makefont</c> + <c>setfont</c>。</summary>
    private static void SelectFont(PsInterpreter i)
    {
        var ops = i.Operands;
        var transform = ops.Peek(0) switch
        {
            PsInt or PsReal => SKMatrix.CreateScale((float)ops.PeekNumber(0), (float)ops.PeekNumber(0)),
            PsArray a => GraphicsOps.ToMatrix(a),
            _ => throw PsException.TypeCheck("selectfont needs a scale or a matrix"),
        };

        // findfont と同じ検査をしてからオペランドを取り除く
        ops.Push(ops.Peek(1));
        try
        {
            FindFont(i);
        }
        catch
        {
            ops.Pop();
            throw;
        }

        var font = ops.Pop<PsFont>();
        ops.Discard(2);
        i.Graphics.Font = font.Transform(transform);
    }

    /// <summary><c>key findencoding → array</c>（StandardEncoding / ISOLatin1Encoding。他は undefinedresource）。</summary>
    private static void FindEncoding(PsInterpreter i)
    {
        var array = i.Operands.Peek() switch
        {
            PsName { Name: "StandardEncoding" } => i.StandardEncoding,
            PsName { Name: "ISOLatin1Encoding" } => i.IsoLatin1Encoding,
            PsName or PsString => throw new PsException("undefinedresource", detail: "only StandardEncoding and ISOLatin1Encoding are available"),
            _ => throw PsException.TypeCheck("encoding name must be a name"),
        };
        i.Operands.Pop();
        i.Operands.Push(array);
    }

    /// <summary><c>font|dict setfont</c>（辞書は <c>definefont</c> せずにそのままフォントとして使う）。</summary>
    private static void SetFont(PsInterpreter i)
    {
        var font = FontOf(i, i.Operands.Peek()) ?? throw PsException.TypeCheck("setfont needs a font");
        i.Operands.Pop();
        i.Graphics.Font = font;
    }

    /// <summary>文字列のバイト列をフォントの規則で文字に変換する（文字列自体はバイト列のまま変更しない）。</summary>
    /// <remarks>埋め込み Type 1 フォントはバイトをそのまま 1 文字ずつ（Latin-1）返し、描くときに Encoding でグリフ名にする（Unicode にできない名前の字形も描けるように）。</remarks>
    internal static string DecodeFor(PsFont font, PsString text) =>
        font.Outline is not null || font.IsComposite
            ? System.Text.Encoding.Latin1.GetString(text.AsSpan())
            : font.Encoding is { } encoding
                ? GlyphNames.Decode(text.AsSpan(), encoding)
                : TextDecoder.Decode(text.AsSpan(), font.TextEncoding);

    /// <summary><c>font scale scalefont → font'</c></summary>
    private static void ScaleFont(PsInterpreter i)
    {
        var scale = (float)i.Operands.PeekNumber(0);
        var font = FontOf(i, i.Operands.Peek(1)) ?? throw PsException.TypeCheck("scalefont needs a font");
        i.Operands.Discard(2);
        i.Operands.Push(font.Transform(SKMatrix.CreateScale(scale, scale)));
    }

    /// <summary><c>font matrix makefont → font'</c></summary>
    private static void MakeFont(PsInterpreter i)
    {
        var matrix = i.Operands.Peek<PsArray>(0);
        var font = FontOf(i, i.Operands.Peek(1)) ?? throw PsException.TypeCheck("makefont needs a font");
        var m = GraphicsOps.ToMatrix(matrix);
        i.Operands.Discard(2);
        i.Operands.Push(font.Transform(m));
    }

    /// <summary><c>string show</c>: カレントポイントから描画し、カレントポイントを文字列の幅だけ進める。</summary>
    private static void Show(PsInterpreter i)
    {
        var text = i.Operands.Peek<PsString>();
        var gs = i.Graphics;
        var font = gs.Font ?? throw new PsException("invalidfont", detail: "no current font (use setfont)");
        gs.RequireCurrentPoint();
        i.Operands.Pop();
        if (font.IsType3)
        {
            i.Execution.Push(new Type3ShowFrame(font, Type3ShowFrame.Units(font, text.AsSpan()), Type3ShowFrame.Mode.Show));
            return;
        }

        ShowText(i, font, DecodeFor(font, text));
    }

    /// <summary>
    /// <c>wx wy setcharwidth</c> / <c>wx wy llx lly urx ury setcachedevice</c> / <c>w0x w0y llx lly urx ury w1x w1y vx vy setcachedevice2</c>:
    /// Type 3 の BuildChar / BuildGlyph の中で字送り（グリフ空間）を決める。キャッシュはしないので外接矩形などは使わない。
    /// BuildChar の外では undefined。
    /// </summary>
    private static void SetCharWidth(PsInterpreter i, int count, int widthDepth)
    {
        var values = new double[count];
        for (var k = 0; k < count; k++)
        {
            values[k] = i.Operands.PeekNumber(count - 1 - k);
        }

        if (i.Type3Glyphs.Count == 0)
        {
            throw new PsException("undefined", detail: "only allowed inside BuildChar or BuildGlyph of a Type 3 font");
        }

        i.Operands.Discard(count);
        i.Type3Glyphs.Peek().Width = (values[count - 2 - widthDepth], values[count - 1 - widthDepth]);
    }

    /// <summary><c>name glyphshow</c>: グリフ名の文字を 1 つ描く（Encoding に無いグリフも描ける）。対応しない名前は何も描かない。</summary>
    private static void GlyphShow(PsInterpreter i)
    {
        var name = i.Operands.Peek() as PsName ?? throw PsException.TypeCheck("glyphshow needs a glyph name");
        var gs = i.Graphics;
        var font = gs.Font ?? throw new PsException("invalidfont", detail: "no current font (use setfont)");
        if (font.IsComposite)
        {
            throw new PsException("invalidfont", detail: "glyphshow cannot be used with a composite font");
        }

        gs.RequireCurrentPoint();
        i.Operands.Pop();
        if (font.Outline is { } type1)
        {
            // 埋め込み Type 1: 名前で CharStrings の字形を描く（Encoding に無い字形も）
            IReadOnlyList<string> names = [name.Name];
            var origin = gs.RequireCurrentPoint();
            i.CountText(gs.Ctm, font.FontMatrix, 1);
            i.Renderer.DrawMasked(gs, canvas => TextRenderer.DrawGlyphNames(canvas, gs, font, type1, names, origin));
            var advance = TextRenderer.MeasureGlyphNames(font, type1, names);
            gs.RelativeMoveTo(advance.X, advance.Y);
            return;
        }

        if (font.IsType3)
        {
            // BuildGlyph には名前をそのまま、BuildChar には Encoding でその名前を持つ文字コード（無ければ 0）を渡す
            var code = font.Encoding is { } encoding ? Math.Max(0, encoding.Items.ToList().FindIndex(o => o is PsName n && n.Name == name.Name)) : 0;
            i.Execution.Push(new Type3ShowFrame(font, [new Type3Unit(code, PsName.Literal(name.Name))], Type3ShowFrame.Mode.Show));
            return;
        }

        ShowText(i, font, GlyphNames.ToUnicode(name.Name) ?? "");
    }

    private static void ShowText(PsInterpreter i, PsFont font, string decoded)
    {
        DrawText(i, font, decoded);
        var advance = TextRenderer.MeasureAdvance(font, decoded);
        i.Graphics.RelativeMoveTo(advance.X, advance.Y);
    }

    /// <summary>カレントポイントから文字を描く（カレントポイントは動かさない）。</summary>
    internal static void DrawText(PsInterpreter i, PsFont font, string decoded)
    {
        var gs = i.Graphics;
        var origin = gs.RequireCurrentPoint();
        if (decoded.Length > 0)
        {
            i.CountText(gs.Ctm, font.FontMatrix, decoded.Length);
            var asPaths = i.Renderer.TextAsPaths;
            i.Renderer.DrawMasked(gs, canvas => TextRenderer.Draw(canvas, gs, font, decoded, origin, asPaths));
        }
    }

    /// <summary><c>string stringwidth → wx wy</c>（ユーザー空間）</summary>
    private static void StringWidth(PsInterpreter i)
    {
        var text = i.Operands.Peek<PsString>();
        var font = i.Graphics.Font ?? throw new PsException("invalidfont", detail: "no current font (use setfont)");
        i.Operands.Pop();
        if (font.IsType3)
        {
            // Type 3 の字送りは BuildChar を実行しないと分からない（描いたものは捨てる）
            i.Execution.Push(new Type3ShowFrame(font, Type3ShowFrame.Units(font, text.AsSpan()), Type3ShowFrame.Mode.StringWidth));
            return;
        }

        var advance = TextRenderer.MeasureAdvance(font, DecodeFor(font, text));
        i.Operands.Push(GraphicsOps.ToDouble(advance.X));   // 単精度の値を最も短い 10 進表記に（146.26 が 146.25999450683594 にならないように）
        i.Operands.Push(GraphicsOps.ToDouble(advance.Y));
    }
}
