using PsCore.Engine;
using PsCore.Filters;
using PsCore.Graphics;
using PsCore.Graphics.Cff;
using PsCore.Types;

namespace PsCore.Operators;

/// <summary>
/// CID フォントと CFF（LanguageLevel 3、Adobe Technical Note #5014 / #5099 / #5176）:
/// <list type="bullet">
/// <item><c>composefont</c>: CMap と CIDFont から合成フォント（Type 0、FMapType 9）を作って定義する。</item>
/// <item>ProcSet <c>/CIDInit</c>: CMap を書く演算子（begincmap endcmap usecmap begincodespacerange … endnotdefchar beginbfchar …）と
/// <c>StartData</c>（CIDFontType 0 の GlyphData を読む）。</item>
/// <item>ProcSet <c>/FontSetInit</c>: <c>StartData</c>（CFF のデータを読み、名前で引くフォントは definefont、CID フォントは CIDFont リソースにする）。</item>
/// <item>CMap リソース: 定義したもの・Identity-H / Identity-V・<see cref="PsInterpreter.CMapDirectories"/> のファイル。</item>
/// </list>
/// </summary>
public static class CidOps
{
    private const int MaxUseCMapDepth = 8;

    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("composefont", 3, ComposeFont);

        var startData = Operator("StartData", 2, StartData);
        var cidInit = new PsDict(32);
        foreach (var op in new[]
        {
            Operator("begincmap", 0, BeginCMap),
            Operator("endcmap", 0, EndCMap),
            Operator("usecmap", 1, UseCMap),
            Operator("usefont", 1, i => i.Operands.Pop<PsInt>()),
            Operator("begincodespacerange", 1, BeginSection),
            Operator("endcodespacerange", 0, i => EndSection(i, 2, (c, v) => c.AddCodespace(Bytes(v[0]), Bytes(v[1])))),
            Operator("begincidrange", 1, BeginSection),
            Operator("endcidrange", 0, i => EndSection(i, 3, (c, v) => c.AddCidRange(Bytes(v[0]), Bytes(v[1]), Cid(v[2])))),
            Operator("begincidchar", 1, BeginSection),
            Operator("endcidchar", 0, i => EndSection(i, 2, (c, v) => c.AddCidChar(Bytes(v[0]), Cid(v[1])))),
            Operator("beginnotdefrange", 1, BeginSection),
            Operator("endnotdefrange", 0, i => EndSection(i, 3, (c, v) => c.AddNotdefRange(Bytes(v[0]), Bytes(v[1]), Cid(v[2])))),
            Operator("beginnotdefchar", 1, BeginSection),
            Operator("endnotdefchar", 0, i => EndSection(i, 2, (c, v) => c.AddNotdefChar(Bytes(v[0]), Cid(v[1])))),
            // ToUnicode 用の対応（描画には使わない）
            Operator("beginbfchar", 1, BeginSection),
            Operator("endbfchar", 0, i => i.Operands.ClearToMark()),
            Operator("beginbfrange", 1, BeginSection),
            Operator("endbfrange", 0, i => i.Operands.ClearToMark()),
            startData,
        })
        {
            cidInit.Put(op.Name, op);
        }

        var fontSetInit = new PsDict(4);
        fontSetInit.Put("StartData", startData);

        var procSets = ResourceOps.Instances(interp, "ProcSet");
        procSets.Put("CIDInit", cidInit);
        procSets.Put("FontSetInit", fontSetInit);
    }

    private static PsOperator Operator(string name, int operands, Action<PsInterpreter> body) =>
        new(name, body) { MinOperands = operands };

    // ---- CMap ----

    /// <summary>CMap リソース（名前か CMap の辞書）を読んだもの。無ければ null。</summary>
    internal static CMap? CMapOf(PsInterpreter i, PsObject nameOrDict) => nameOrDict switch
    {
        PsDict dict => dict.Attachment as CMap,
        PsName or PsString => FindCMapDict(i, NameOf(nameOrDict))?.Attachment as CMap,
        _ => null,
    };

    private static string NameOf(PsObject o) => o switch
    {
        PsName n => n.Name,
        PsString s => s.Text,
        _ => "",
    };

    /// <summary>
    /// CMap リソースの辞書: 定義したもの → Identity-H / Identity-V → CMap のディレクトリのファイル（読んだものはリソースに加える）。無ければ null。
    /// </summary>
    internal static PsDict? FindCMapDict(PsInterpreter i, string name, int depth = 0)
    {
        var instances = ResourceOps.Instances(i, "CMap");
        if (instances.TryGet(name, out var defined))
        {
            return defined as PsDict;
        }

        var cmap = name switch
        {
            "Identity-H" => CMap.Identity(vertical: false),
            "Identity-V" => CMap.Identity(vertical: true),
            _ => depth < MaxUseCMapDepth ? LoadCMapFile(i, name, depth) : null,
        };
        if (cmap is null)
        {
            return null;
        }

        var dict = CMapDict(cmap);
        instances.Put(name, dict);
        return dict;
    }

    private static CMap? LoadCMapFile(PsInterpreter i, string name, int depth)
    {
        if (name.Length == 0 || name.IndexOfAny(['/', '\\', ':']) >= 0 || name.Contains(".."))
        {
            return null;
        }

        foreach (var directory in i.CMapDirectories)
        {
            var path = Path.Combine(directory, name);
            if (!File.Exists(path))
            {
                continue;
            }

            var text = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(path));
            var cmap = CMap.Parse(text, name, parent => FindCMapDict(i, parent, depth + 1)?.Attachment as CMap);
            return cmap.IsEmpty ? null : cmap;
        }

        return null;
    }

    /// <summary>CMap を、CMap リソースの辞書（/CMapName /CMapType /WMode /CIDSystemInfo）にする。</summary>
    private static PsDict CMapDict(CMap cmap)
    {
        var dict = new PsDict(6);
        dict.Put("CMapName", PsName.Literal(cmap.Name));
        dict.Put("CMapType", new PsInt(1));
        dict.Put("WMode", new PsInt(cmap.WMode));
        var info = new PsDict(3);
        info.Put("Registry", new PsString(System.Text.Encoding.Latin1.GetBytes(cmap.SystemInfo.Registry)));
        info.Put("Ordering", new PsString(System.Text.Encoding.Latin1.GetBytes(cmap.SystemInfo.Ordering)));
        info.Put("Supplement", new PsInt(cmap.SystemInfo.Supplement));
        dict.Put("CIDSystemInfo", info);
        dict.Attachment = cmap;
        return dict;
    }

    /// <summary>今書いている CMap（現在の辞書に結び付ける。begincmap が無くても作る）。</summary>
    private static CMap CurrentCMap(PsInterpreter i)
    {
        var dict = i.Dictionaries.Current;
        if (dict.Attachment is not CMap cmap)
        {
            cmap = new CMap("");
            dict.Attachment = cmap;
        }

        return cmap;
    }

    private static void BeginCMap(PsInterpreter i) => i.Dictionaries.Current.Attachment = new CMap("");

    /// <summary>endcmap: 現在の辞書の /CMapName /WMode /CIDSystemInfo を CMap に写す。</summary>
    private static void EndCMap(PsInterpreter i)
    {
        var dict = i.Dictionaries.Current;
        var cmap = CurrentCMap(i);
        if (dict.TryGet("CMapName", out var name) && name is PsName n)
        {
            cmap.Name = n.Name;
        }

        if (dict.TryGet("WMode", out var w) && w is PsInt wmode)
        {
            cmap.WMode = wmode.Value;
        }

        if (dict.TryGet("CIDSystemInfo", out var s) && s is PsDict info
            && info.TryGet("Registry", out var r) && r is PsString registry
            && info.TryGet("Ordering", out var o) && o is PsString ordering)
        {
            cmap.SystemInfo = (registry.Text, ordering.Text, info.TryGet("Supplement", out var sup) && sup is PsInt supplement ? supplement.Value : 0);
        }
    }

    /// <summary>
    /// <c>name usecmap</c>: その CMap の内容を取り込む。見つからなければ何もしない
    /// （標準の CMap を参照する埋め込みの CMap で、標準の CMap が無い環境でもジョブを止めないため）。
    /// </summary>
    private static void UseCMap(PsInterpreter i)
    {
        var name = i.Operands.Peek();
        if (name is not (PsName or PsString))
        {
            throw PsException.TypeCheck("usecmap needs a CMap name");
        }

        i.Operands.Pop();
        if (CMapOf(i, name) is { } parent)
        {
            CurrentCMap(i).Use(parent);
        }
    }

    /// <summary><c>n beginXXX</c>: 個数を捨てて mark を積む（endXXX が mark までを読む）。</summary>
    private static void BeginSection(PsInterpreter i)
    {
        i.Operands.Pop<PsInt>();
        i.Operands.Push(PsMark.Instance);
    }

    /// <summary><c>endXXX</c>: mark までのオペランドを <paramref name="group"/> 個ずつ読んで CMap に加える。</summary>
    private static void EndSection(PsInterpreter i, int group, Action<CMap, PsObject[]> add)
    {
        var count = i.Operands.CountToMark();
        if (count % group != 0)
        {
            throw PsException.RangeCheck($"expected groups of {group} operands");
        }

        var items = new PsObject[count];
        for (var k = 0; k < count; k++)
        {
            items[k] = i.Operands.Peek(count - 1 - k);
        }

        for (var k = 0; k < count; k += group)
        {
            var values = items[k..(k + group)];
            Bytes(values[0]);
            if (group == 3)
            {
                Bytes(values[1]);
            }

            if (values[^1] is not (PsInt or PsString))
            {
                throw PsException.TypeCheck("expected a CID or a code");
            }
        }

        var cmap = CurrentCMap(i);
        for (var k = 0; k < count; k += group)
        {
            add(cmap, items[k..(k + group)]);
        }

        i.Operands.ClearToMark();
    }

    private static byte[] Bytes(PsObject o) => o is PsString s ? s.ToArray() : throw PsException.TypeCheck("expected a code string");

    private static int Cid(PsObject o) => o is PsInt n ? n.Value : throw PsException.TypeCheck("expected a CID (integer)");

    // ---- CIDFont ----

    /// <summary>CIDFont リソースの辞書（定義したもの）。無ければ null。</summary>
    internal static PsDict? FindCidFontDict(PsInterpreter i, PsObject name) =>
        ResourceOps.Instances(i, "CIDFont").TryGet(name, out var dict) ? dict as PsDict : null;

    /// <summary><c>/CIDFont defineresource</c> の検査: CIDFont として読めること（読んだものは辞書に結び付ける）。</summary>
    internal static void CheckCidFont(PsInterpreter i, PsDict dict)
    {
        if (CidFont.From(dict, i) is null)
        {
            throw new PsException("invalidfont", detail: "a CIDFont needs /CIDFontType");
        }
    }

    // ---- StartData ----

    /// <summary>
    /// <c>/name length StartData</c>（FontSetInit）: 続く length バイトの CFF を読む。
    /// <c>(Binary)|(Hex) length StartData</c>（CIDInit）: 現在の辞書（CIDFontType 0 の CIDFont 辞書）の /GlyphData を読み、CIDFont として定義して
    /// その辞書と CIDInit の辞書を辞書スタックから外す。
    /// </summary>
    private static void StartData(PsInterpreter i)
    {
        var ops = i.Operands;
        var length = ops.Peek<PsInt>(0).Value;
        var kind = ops.Peek(1);
        if (kind is not (PsName or PsString))
        {
            throw PsException.TypeCheck("StartData needs a name or (Binary) / (Hex)");
        }

        if (length < 0)
        {
            throw PsException.RangeCheck("the data length must not be negative");
        }

        var lexer = i.Execution.InnermostLexer() ?? throw new PsException("ioerror", detail: "StartData must read from the current file");
        var stream = new LexerInputStream(lexer);
        var hex = kind is PsString { Text: "Hex" };
        var data = hex ? ReadHex(stream, length) : ReadBinary(stream, length);
        ops.Discard(2);

        if (kind is PsName)
        {
            DefineFontSet(i, data);

            // FontSetInit の辞書を外す（TN #5176: リソースは「/FontSetInit /ProcSet findresource begin … StartData <データ>」で終わり、end を書かない）
            if (i.Dictionaries.Count > DictionaryStack.PermanentCount
                && ResourceOps.Instances(i, "ProcSet").TryGet("FontSetInit", out var fontSetInit) && i.Dictionaries.Current.Equals(fontSetInit))
            {
                i.Dictionaries.End();
            }

            return;
        }

        DefineGlyphData(i, data);
    }

    private static byte[] ReadBinary(PsInputStream stream, int length)
    {
        var data = new byte[length];
        for (var k = 0; k < length; k++)
        {
            var b = stream.ReadByte();
            if (b < 0)
            {
                throw new PsException("ioerror", detail: "the data ended before the length given to StartData");
            }

            data[k] = (byte)b;
        }

        return data;
    }

    private static byte[] ReadHex(PsInputStream stream, int length)
    {
        var data = new byte[length];
        var nibbles = 0;
        while (nibbles < length * 2)
        {
            var b = stream.ReadByte();
            if (b < 0)
            {
                throw new PsException("ioerror", detail: "the data ended before the length given to StartData");
            }

            var value = b switch
            {
                >= '0' and <= '9' => b - '0',
                >= 'a' and <= 'f' => b - 'a' + 10,
                >= 'A' and <= 'F' => b - 'A' + 10,
                _ => -1,
            };
            if (value < 0)
            {
                continue;   // 空白など
            }

            data[nibbles / 2] |= (byte)(nibbles % 2 == 0 ? value << 4 : value);
            nibbles++;
        }

        return data;
    }

    /// <summary>CFF の FontSet: 名前で引くフォントは definefont（Font リソース）、CID フォントは CIDFont リソースにする。</summary>
    private static void DefineFontSet(PsInterpreter i, byte[] data)
    {
        foreach (var font in CffParser.Parse(data))
        {
            if (font.IsCid)
            {
                var dict = CffFonts.CidFontDict(font);
                CheckCidFont(i, dict);   // /CDevProc を呼ぶインタプリタを結び付ける
                ResourceOps.Instances(i, "CIDFont").Put(font.Name, dict);
            }
            else
            {
                FontOps.DefineFontDict(i, PsName.Literal(font.Name), CffFonts.FontDict(font));
            }
        }
    }

    /// <summary>CIDFontType 0（Type 1 形式）の /GlyphData を現在の辞書に入れて CIDFont として定義する。</summary>
    private static void DefineGlyphData(PsInterpreter i, byte[] data)
    {
        var dict = i.Dictionaries.Current;
        const int MaxString = 65535;
        dict.Put("GlyphData", data.Length <= MaxString
            ? new PsString(data)
            : new PsArray([.. data.Chunk(MaxString).Select(c => (PsObject)new PsString(c))]));
        var name = dict.TryGet("CIDFontName", out var n) ? n : throw new PsException("invalidfont", detail: "the CIDFont has no /CIDFontName");
        dict.Attachment = null;
        CheckCidFont(i, dict);
        ResourceOps.Instances(i, "CIDFont").Put(name, dict);

        // CIDFont の辞書と CIDInit の辞書を外す（ファイルはこの後 %%EndData で終わる）
        if (i.Dictionaries.Count > DictionaryStack.PermanentCount && i.Dictionaries.Current.Equals(dict))
        {
            i.Dictionaries.End();
        }

        if (i.Dictionaries.Count > DictionaryStack.PermanentCount
            && ResourceOps.Instances(i, "ProcSet").TryGet("CIDInit", out var cidInit) && i.Dictionaries.Current.Equals(cidInit))
        {
            i.Dictionaries.End();
        }
    }

    // ---- 合成フォント ----

    /// <summary>
    /// <c>key cmap array composefont → font</c>: CMap（名前か辞書）と CIDFont（名前か辞書）の配列から合成フォントを作り、key で定義する。
    /// CIDFont が埋め込まれていない（リソースに無い）名前なら、OS のフォントで描く日本語のフォント（<c>key-CMap名</c> と同じ）にする。
    /// </summary>
    private static void ComposeFont(PsInterpreter i)
    {
        var ops = i.Operands;
        var array = ops.Peek<PsArray>(0);
        var cmapObject = ops.Peek(1);
        var key = ops.Peek(2);
        if (cmapObject is not (PsName or PsString or PsDict) || key is not (PsName or PsString))
        {
            throw PsException.TypeCheck("composefont needs a key, a CMap and an array of CIDFonts");
        }

        if (array.Length == 0)
        {
            throw PsException.RangeCheck("composefont needs at least one CIDFont");
        }

        var cidFonts = array.Items.Select(o => o switch
        {
            PsDict d => d,
            PsName or PsString => FindCidFontDict(i, o),
            _ => throw PsException.TypeCheck("the CIDFonts must be names or dictionaries"),
        }).ToArray();
        var cmapDict = cmapObject as PsDict ?? FindCMapDict(i, NameOf(cmapObject));

        PsFont font;
        if (cidFonts.All(d => d is not null) && cmapDict?.Attachment is CMap)
        {
            var dict = Type0Dict(NameOf(key), cmapDict, cidFonts!);
            ops.Discard(3);
            font = FontOps.DefineFontDict(i, key, dict);
        }
        else if (cmapObject is PsName or PsString && array[0] is PsName or PsString)
        {
            // 埋め込まれていない CIDFont: 従来どおり名前から OS のフォントに対応付ける
            font = FontOps.ResolveName(i, NameOf(array[0]) + "-" + NameOf(cmapObject)) with { Name = NameOf(key) };
            ops.Discard(3);
            i.FontDirectory.Put(key, font);
        }
        else
        {
            throw new PsException(cmapDict is null ? "undefinedresource" : "invalidfont", detail: "the CMap or a CIDFont is not available");
        }

        ResourceOps.Instances(i, "Font").Put(key, font);
        ops.Push(font);
    }

    /// <summary>合成フォントの辞書（FontType 0・FMapType 9・CMap・FDepVector・Encoding・FontMatrix・WMode）。</summary>
    internal static PsDict Type0Dict(string name, PsDict cmapDict, PsDict[] cidFonts)
    {
        var dict = new PsDict(10);
        dict.Put("FontName", PsName.Literal(name));
        dict.Put("FontType", new PsInt(0));
        dict.Put("FMapType", new PsInt(9));
        dict.Put("CMap", cmapDict);
        dict.Put("FDepVector", new PsArray([.. cidFonts]));
        dict.Put("Encoding", new PsArray([.. Enumerable.Range(0, cidFonts.Length).Select(k => (PsObject)new PsInt(k))]));
        dict.Put("FontMatrix", new PsArray([new PsReal(1), new PsReal(0), new PsReal(0), new PsReal(1), new PsReal(0), new PsReal(0)]));
        dict.Put("WMode", new PsInt(cmapDict.Attachment is CMap cmap ? cmap.WMode : 0));
        return dict;
    }

    /// <summary>
    /// <c>findfont</c> の名前が「埋め込みの CIDFont 名-CMap 名」なら合成フォントを作る（CMap 名にも - が入るので区切りを順に試す）。
    /// 当てはまらなければ null。
    /// </summary>
    internal static PsDict? ComposeByName(PsInterpreter i, string name)
    {
        for (var k = name.IndexOf('-'); k > 0; k = name.IndexOf('-', k + 1))
        {
            if (FindCidFontDict(i, PsName.Literal(name[..k])) is { } cidFont && FindCMapDict(i, name[(k + 1)..]) is { Attachment: CMap } cmap)
            {
                return Type0Dict(name, cmap, [cidFont]);
            }
        }

        return null;
    }
}
