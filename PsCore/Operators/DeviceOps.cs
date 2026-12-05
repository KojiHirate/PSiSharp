using System.Diagnostics;
using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Operators;

/// <summary>
/// 出力装置・処理系の設定と問い合わせ。プリンタドライバなどが出力する PostScript がよく使うが、画面への描画には影響しないものが多い。
/// 値は記録して <c>current…</c> で返す（ハーフトーン・トランスファーなどは gsave で保存しない）。
/// <list type="bullet">
/// <item>ページデバイス: setpagedevice currentpagedevice（/PageSize で出力の大きさ、/Orientation で出力の向き、/PageOffset /Margins で絵の位置を変え、ほかの値は記録して initgraphics）</item>
/// <item>処理系の情報: version languagelevel product revision serialnumber realtime usertime、statusdict / serverdict</item>
/// <item>ハーフトーン・色の変換: setscreen setcolorscreen sethalftone settransfer setcolortransfer setblackgeneration
/// setundercolorremoval setcolorrendering と current…</item>
/// <item>VM とパラメータ: setglobal currentglobal gcheck setshared currentshared shareddict SharedFontDirectory vmreclaim setvmthreshold
/// setuserparams currentuserparams setsystemparams currentsystemparams setdevparams currentdevparams setucacheparams ucachestatus</item>
/// <item>何も描かない装置: nulldevice。フォントのキャッシュ: setcachelimit setcacheparams currentcacheparams cachestatus（記録するだけ）</item>
/// <item>その他: internaldict echo prompt executive setbbox startjob scheck</item>
/// </list>
/// </summary>
public static class DeviceOps
{
    /// <summary>internaldict の鍵（Type 1 フォントの決まり文句）。</summary>
    public const int InternalDictPassword = 1183615869;

    public static void Register(PsInterpreter interp)
    {
        var system = interp.Dictionaries.SystemDict;

        // ---- ページデバイス ----
        interp.RegisterOperator("setpagedevice", 1, SetPageDevice);
        interp.RegisterOperator("currentpagedevice", 0, i => i.Operands.Push(CopyDict(PageDevice(i))));

        // ---- 処理系の情報 ----
        // version / languagelevel / product / revision はオペレータではなく systemdict の値（Ghostscript と同じ）。名前で実行すれば
        // 値が積まれ、Acrobat の出力のように systemdict /languagelevel get 2 ge と値として読むプログラムも動く
        system.Put("version", new PsString("3011"u8.ToArray()));
        system.Put("languagelevel", new PsInt(3));
        system.Put("product", new PsString("PSiSharp"u8.ToArray()));
        system.Put("revision", new PsInt(1));
        interp.RegisterOperator("serialnumber", 0, i => i.Operands.Push(0));
        interp.RegisterOperator("realtime", 0, i => i.Operands.Push((int)(Environment.TickCount64 & int.MaxValue)));
        interp.RegisterOperator("usertime", 0, i => i.Operands.Push((int)Math.Min(int.MaxValue, i.Clock.ElapsedMilliseconds)));
        system.Put("statusdict", CreateStatusDict());
        system.Put("serverdict", CreateServerDict());

        // ---- ハーフトーン・色の変換（記録するだけ） ----
        var spot = new PsArray([PsName.Executable("dup"), PsName.Executable("mul"), PsName.Executable("exch"), PsName.Executable("dup"),
            PsName.Executable("mul"), PsName.Executable("add"), new PsInt(1), PsName.Executable("exch"), PsName.Executable("sub")]) { IsExecutable = true };
        var identity = new PsArray([]) { IsExecutable = true };
        Recorded(interp, "screen", [Num, Num, ProcOrDict], [new PsInt(60), new PsInt(45), spot]);
        Recorded(interp, "colorscreen", [.. Enumerable.Repeat<Func<PsObject, bool>[]>([Num, Num, ProcOrDict], 4).SelectMany(x => x)],
            [.. Enumerable.Repeat<PsObject[]>([new PsInt(60), new PsInt(45), spot], 4).SelectMany(x => x)]);
        var halftone = new PsDict(4);
        halftone.Put("HalftoneType", new PsInt(1));
        halftone.Put("Frequency", new PsInt(60));
        halftone.Put("Angle", new PsInt(45));
        halftone.Put("SpotFunction", spot);
        Recorded(interp, "halftone", [Dict], [halftone]);
        Recorded(interp, "transfer", [Proc], [identity]);
        Recorded(interp, "colortransfer", [Proc, Proc, Proc, Proc], [identity, identity, identity, identity]);
        Recorded(interp, "blackgeneration", [Proc], [identity]);
        Recorded(interp, "undercolorremoval", [Proc], [new PsArray([PsName.Executable("pop"), new PsInt(0)]) { IsExecutable = true }]);
        Recorded(interp, "colorrendering", [Dict], [new PsDict(4)]);

        // ---- VM ----
        interp.RegisterOperator("setglobal", 1, i => i.GlobalAllocation = i.Operands.Pop<PsBool>().Value);
        interp.RegisterOperator("currentglobal", 0, i => i.Operands.Push(i.GlobalAllocation));
        interp.RegisterOperator("setshared", 1, i => i.GlobalAllocation = i.Operands.Pop<PsBool>().Value);
        interp.RegisterOperator("currentshared", 0, i => i.Operands.Push(i.GlobalAllocation));
        interp.RegisterOperator("gcheck", 1, GCheck);
        interp.RegisterOperator("scheck", 1, GCheck);   // gcheck の Level 1 互換の名前（共有 VM = グローバル VM）
        interp.RegisterOperator("vmreclaim", 1, i => i.Operands.Pop<PsInt>());
        interp.RegisterOperator("setvmthreshold", 1, i => i.Operands.Pop<PsInt>());
        system.Put("shareddict", interp.Dictionaries.GlobalDict);
        system.Put("SharedFontDirectory", interp.FontDirectory);

        // ---- パラメータ ----
        interp.RegisterOperator("setuserparams", 1, i => Merge(i.UserParams, i.Operands.Pop<PsDict>()));
        interp.RegisterOperator("currentuserparams", 0, i => i.Operands.Push(CopyDict(i.UserParams)));
        interp.RegisterOperator("setsystemparams", 1, i => Merge(i.SystemParams, i.Operands.Pop<PsDict>()));
        interp.RegisterOperator("currentsystemparams", 0, i => i.Operands.Push(CopyDict(i.SystemParams)));
        interp.RegisterOperator("setdevparams", 2, SetDevParams);
        interp.RegisterOperator("currentdevparams", 1, i => { var device = i.Operands.Pop<PsString>().Text; i.Operands.Push(CopyDict(DevParams(i, device))); });
        interp.RegisterOperator("setucacheparams", 1, i => i.Operands.ClearToMark());
        interp.RegisterOperator("ucachestatus", 0, UCacheStatus);
        interp.UserParams.Put("MaxOpStack", new PsInt(500));
        interp.UserParams.Put("MaxDictStack", new PsInt(1000));
        interp.UserParams.Put("MaxExecStack", new PsInt(ExecutionStack.MaxDepth));
        interp.UserParams.Put("JobName", new PsString([]));
        // PLRM の標準のパラメータ（値は Ghostscript 10 の既定と同じ。記録するだけで動作には影響しない）。
        // Acrobat の出力は currentsystemparams /MaxPatternCache get のように、無いとエラーになる読み方をする
        foreach (var (key, value) in new (string, PsObject)[]
        {
            ("MaxFontItem", new PsInt(10000)), ("MinFontCompress", new PsInt(1000)), ("MaxUPathItem", new PsInt(0)),
            ("MaxFormItem", new PsInt(100000)), ("MaxPatternItem", new PsInt(20000)), ("MaxScreenItem", new PsInt(48000)),
            ("MaxSuperScreen", new PsInt(1016)), ("MinScreenLevels", new PsInt(1)), ("MaxLocalVM", new PsInt(int.MaxValue)),
            ("VMReclaim", new PsInt(0)), ("VMThreshold", new PsInt(8000000)), ("AccurateScreens", PsBool.False),
            ("HalftoneMode", new PsInt(0)), ("IdiomRecognition", PsBool.True), ("JobTimeout", new PsInt(0)), ("WaitTimeout", new PsInt(0)),
        })
        {
            interp.UserParams.Put(key, value);
        }

        foreach (var (key, value) in new (string, PsObject)[]
        {
            ("BuildTime", new PsInt(0)), ("ByteOrder", PsBool.Of(BitConverter.IsLittleEndian)), ("RealFormat", new PsString("IEEE"u8.ToArray())),
            ("Revision", new PsInt(1)), ("PrinterName", new PsString("PSiSharp"u8.ToArray())), ("PageCount", new PsInt(0)),
            ("RamSize", new PsInt(4194304)), ("JobTimeout", new PsInt(0)), ("WaitTimeout", new PsInt(40)),
            ("MaxFontCache", new PsInt(1000000)), ("CurFontCache", new PsInt(0)), ("MaxFormCache", new PsInt(100000)), ("CurFormCache", new PsInt(0)),
            ("MaxPatternCache", new PsInt(100000)), ("CurPatternCache", new PsInt(0)), ("MaxUPathCache", new PsInt(300000)), ("CurUPathCache", new PsInt(0)),
            ("MaxOutlineCache", new PsInt(65000)), ("CurOutlineCache", new PsInt(0)), ("MaxScreenStorage", new PsInt(84000)), ("CurScreenStorage", new PsInt(0)),
            ("MaxDisplayList", new PsInt(140000)), ("CurDisplayList", new PsInt(0)), ("MaxSourceList", new PsInt(25000)), ("CurSourceList", new PsInt(0)),
            ("MaxDisplayAndSourceList", new PsInt(160000)), ("MaxImageBuffer", new PsInt(524288)), ("MaxGlobalVM", new PsInt(int.MaxValue)),
        })
        {
            interp.SystemParams.Put(key, value);
        }

        // ---- その他 ----
        interp.RegisterOperator("internaldict", 1, InternalDict);
        interp.RegisterOperator("echo", 1, i => i.Operands.Pop<PsBool>());
        interp.RegisterOperator("prompt", 0, _ => { });
        interp.RegisterOperator("executive", 0, Executive);

        // 何も描かない装置
        interp.RegisterOperator("nulldevice", 0, NullDevice);

        // フォントのキャッシュ（キャッシュはしないので値を記録して返すだけ。既定値と cachestatus の形は Ghostscript と同じ）
        interp.RegisterOperator("setcachelimit", 1, SetCacheLimit);
        interp.RegisterOperator("setcacheparams", 1, SetCacheParams);
        interp.RegisterOperator("currentcacheparams", 0, CurrentCacheParams);
        interp.RegisterOperator("cachestatus", 0, CacheStatus);
        interp.RegisterOperator("setbbox", 4, i => i.Operands.PopNumbers(4));
        interp.RegisterOperator("startjob", 2, StartJob);
    }

    private static readonly Func<PsObject, bool> Num = o => o is PsInt or PsReal;
    private static readonly Func<PsObject, bool> Proc = o => o is PsArray { IsExecutable: true } or PsOperator;
    private static readonly Func<PsObject, bool> Dict = o => o is PsDict;
    private static readonly Func<PsObject, bool> ProcOrDict = o => Proc(o) || Dict(o);

    /// <summary>
    /// <c>set<paramref name="name"/></c> / <c>current<paramref name="name"/></c> の組を登録する。set は型を検査して値を記録し、current は記録した値を積む。
    /// </summary>
    private static void Recorded(PsInterpreter interp, string name, Func<PsObject, bool>[] kinds, PsObject[] initial)
    {
        interp.DeviceSettings[name] = initial;
        interp.RegisterOperator("set" + name, kinds.Length, i =>
        {
            var ops = i.Operands;
            for (var k = 0; k < kinds.Length; k++)
            {
                if (!kinds[k](ops.Peek(kinds.Length - 1 - k)))
                {
                    throw PsException.TypeCheck($"set{name}: operand {k + 1} has the wrong type");
                }
            }

            i.DeviceSettings[name] = ops.PopTop(kinds.Length);
        });
        interp.RegisterOperator("current" + name, 0, i =>
        {
            foreach (var value in i.DeviceSettings[name])
            {
                i.Operands.Push(value);
            }
        });
    }

    /// <summary>ページデバイスの辞書（初回に今のページの大きさ・解像度で作る）。</summary>
    private static PsDict PageDevice(PsInterpreter i)
    {
        if (i.PageDevice is { } existing)
        {
            return existing;
        }

        var r = i.Renderer;
        var dpi = r.PixelsPerPoint * 72;
        var dict = new PsDict(16);
        dict.Put("PageSize", new PsArray([new PsReal(r.PageWidth), new PsReal(r.PageHeight)]));
        dict.Put("HWResolution", new PsArray([new PsReal(dpi), new PsReal(dpi)]));
        dict.Put("ImagingBBox", PsNull.Instance);
        dict.Put("Margins", new PsArray([new PsInt(0), new PsInt(0)]));
        dict.Put("PageOffset", new PsArray([new PsInt(0), new PsInt(0)]));
        dict.Put("Orientation", new PsInt(0));
        dict.Put("NumCopies", PsNull.Instance);
        dict.Put("Duplex", PsBool.False);
        dict.Put("Tumble", PsBool.False);
        dict.Put("Collate", PsBool.False);
        dict.Put("ManualFeed", PsBool.False);
        dict.Put("OutputDevice", PsName.Literal(r.IsVector ? "svg" : "png"));
        dict.Put("Policies", new PsDict(4));
        i.PageDevice = dict;
        return dict;
    }

    /// <summary>
    /// <c>dict setpagedevice</c>: 値をページデバイスの辞書に加えて <c>initgraphics</c> する。/PageSize は正の 2 つの数でなければ rangecheck。
    /// /PageSize が今のページの大きさと違えば、その大きさの白紙のページにする（<see cref="ApplyPageSize"/>）。
    /// 大きさが同じならページを消去しない（それまでの描画を残す。ドライバの出力は途中で両面印刷などだけを指定し直すことがある）。
    /// </summary>
    private static void SetPageDevice(PsInterpreter i)
    {
        var request = i.Operands.Peek<PsDict>();
        (double Width, double Height)? pageSize = null;
        if (request.TryGet("PageSize", out var size))
        {
            if (size is not PsArray { Length: 2 } array || !array.Items.All(o => o is PsInt or PsReal))
            {
                throw PsException.RangeCheck("/PageSize must be an array of 2 numbers");
            }

            var (width, height) = (Number(array[0]), Number(array[1]));
            if (!(width > 0 && height > 0 && double.IsFinite(width) && double.IsFinite(height)))
            {
                throw PsException.RangeCheck("/PageSize must be positive");
            }

            pageSize = (width, height);
        }

        var offset = Pair(request, "PageOffset");
        var margins = Pair(request, "Margins");
        if (request.TryGet("Orientation", out var o) && o is not PsNull && o is not PsInt { Value: >= 0 and <= 3 })
        {
            throw PsException.RangeCheck("/Orientation must be 0 to 3");
        }

        i.Operands.Pop();
        var device = PageDevice(i);
        Merge(device, request);
        if (pageSize is { } s)
        {
            ApplyPageSize(i, s.Width, s.Height);
        }

        if (offset is not null || margins is not null)
        {
            // /PageOffset は pt、/Margins は装置のピクセル。どちらも y は下向き（Ghostscript と同じ）
            var (ox, oy) = Pair(device, "PageOffset") ?? (0, 0);
            var (mx, my) = Pair(device, "Margins") ?? (0, 0);
            var ppp = i.Renderer.PixelsPerPoint;
            i.Renderer.DeviceOffset = new SkiaSharp.SKPoint((float)(ox * ppp + mx), (float)(oy * ppp + my));
        }

        i.Graphics.NullDevice = false;   // nulldevice からページの装置に戻る
        i.InitGraphics();
    }

    /// <summary>辞書の 2 つの数の配列（無ければ null、形が違えば rangecheck）。</summary>
    private static (double X, double Y)? Pair(PsDict dict, string key)
    {
        if (!dict.TryGet(key, out var value) || value is PsNull)
        {
            return null;
        }

        return value is PsArray { Length: 2 } array && array.Items.All(x => x is PsInt or PsReal)
            ? (Number(array[0]), Number(array[1]))
            : throw PsException.RangeCheck($"/{key} must be an array of 2 numbers");
    }

    /// <summary>
    /// ページデバイスの /Orientation を出力の回し方にする（0 = 回さない、1 = 反時計回りに 90°、2 = 180°、3 = 時計回りに 90°。Ghostscript の画像出力と同じ）。
    /// ページの解釈は回さず、出力のときに画像を回す（--orientation と同じ仕組み）。
    /// </summary>
    public static Graphics.PageRotation Orientation(PsInterpreter i) =>
        i.PageDevice is { } device && device.TryGet("Orientation", out var o) && o is PsInt n
            ? n.Value switch
            {
                1 => Graphics.PageRotation.CounterClockwise90,
                2 => Graphics.PageRotation.Rotate180,
                3 => Graphics.PageRotation.Clockwise90,
                _ => Graphics.PageRotation.None,
            }
            : Graphics.PageRotation.None;

    private static double Number(PsObject o) => o is PsInt n ? n.Value : ((PsReal)o).Value;

    // ページの大きさの比較の許容誤差（pt。595.276 と 595.28 のような表記の違いは同じ用紙とみなす）
    private const double SizeTolerance = 0.5;

    /// <summary>
    /// 出力のページの大きさを変える。変えないのは: 大きさが今と同じ・ホストが固定している（<see cref="PsInterpreter.FixedPageSize"/>）・
    /// 1 枚に描き重ねる出力（ページ単位の出力でない）で既に showpage した後（それまでのページを消さないため）。
    /// 変えたときはページを消去し（新しい白紙）、デフォルトの行列も新しい大きさのもの（原点は用紙の左下）になる。
    /// </summary>
    internal static void ApplyPageSize(PsInterpreter i, double width, double height)
    {
        var r = i.Renderer;
        if (i.FixedPageSize
            || (Math.Abs(r.PageWidth - width) < SizeTolerance && Math.Abs(r.PageHeight - height) < SizeTolerance && r.OriginX == 0 && r.OriginY == 0)
            || (!i.EmitsPages && i.PagesShown > 0))
        {
            return;
        }

        r.Resize(width, height);
    }

    private static PsDict CreateStatusDict()
    {
        var dict = new PsDict(32);
        void Op(string name, int operands, Action<PsInterpreter> body) => dict.Put(name, new PsOperator(name, body) { MinOperands = operands });

        dict.Put("product", new PsString("PSiSharp"u8.ToArray()));
        dict.Put("revision", new PsInt(1));
        dict.Put("waittimeout", new PsInt(0));
        dict.Put("manualfeed", PsBool.False);
        dict.Put("manualfeedtimeout", new PsInt(0));
        Op("setjobtimeout", 1, i => i.Operands.PopNumber());
        Op("jobtimeout", 0, i => i.Operands.Push(0));
        Op("setdefaulttimeouts", 3, i => i.Operands.PopNumbers(3));
        Op("defaulttimeouts", 0, i => { i.Operands.Push(0); i.Operands.Push(0); i.Operands.Push(0); });
        Op("setpapertray", 1, i => i.Operands.PopNumber());
        Op("papertray", 0, i => i.Operands.Push(1));
        Op("setduplexmode", 1, i => i.Operands.Pop<PsBool>());
        Op("duplexmode", 0, i => i.Operands.Push(false));
        Op("setmargins", 2, i => i.Operands.PopNumbers(2));
        Op("margins", 0, i => { i.Operands.Push(0); i.Operands.Push(0); });
        Op("setpageparams", 4, i => i.Operands.PopNumbers(4));
        Op("checkpassword", 1, i => { i.Operands.Pop(); i.Operands.Push(false); });
        Op("printername", 1, PrinterName);

        // 用紙の選択（ページデバイスの /PageSize を記録する）
        foreach (var (name, width, height) in new[] { ("letter", 612, 792), ("legal", 612, 1008), ("a4", 595, 842), ("a3", 842, 1191), ("a5", 420, 595), ("b5", 516, 729), ("note", 612, 792) })
        {
            Op(name, 0, i =>
            {
                PageDevice(i).Put("PageSize", new PsArray([new PsInt(width), new PsInt(height)]));
                ApplyPageSize(i, width, height);
                i.InitGraphics();
            });
        }

        return dict;
    }

    /// <summary><c>string printername → substring</c></summary>
    private static void PrinterName(PsInterpreter i)
    {
        var target = i.Operands.Peek<PsString>();
        var name = "PSiSharp"u8;
        if (target.Length < name.Length)
        {
            throw PsException.RangeCheck("the string is too short for the printer name");
        }

        i.Operands.Pop();
        name.CopyTo(target.AsSpan());
        i.Operands.Push(target.Substring(0, name.Length));
    }

    /// <summary>serverdict（<c>serverdict begin 0 exitserver</c> などの決まり文句用）。exitserver はパスワードを取り除くだけ。</summary>
    private static PsDict CreateServerDict()
    {
        var dict = new PsDict(4);
        dict.Put("exitserver", new PsOperator("exitserver", i => i.Operands.Pop()) { MinOperands = 1 });
        return dict;
    }

    /// <summary><c>bool password startjob → bool</c>（ジョブの区切りは扱わないので false）。</summary>
    private static void StartJob(PsInterpreter i)
    {
        i.Operands.Peek<PsBool>(1);
        i.Operands.Discard(2);
        i.Operands.Push(false);
    }

    /// <summary><c>any gcheck → bool</c>: グローバル VM のものか（単純なオブジェクトと、save / restore の対象外のものは true）。</summary>
    private static void GCheck(PsInterpreter i)
    {
        var obj = i.Operands.Pop();
        i.Operands.Push(obj switch
        {
            PsArray a => a.Tag is null,
            PsDict d => d.Tag is null,
            PsString s => s.Tag is null,
            _ => true,
        });
    }

    private static PsDict DevParams(PsInterpreter i, string device)
    {
        if (!i.DevParams.TryGetValue(device, out var dict))
        {
            dict = new PsDict(8);
            i.DevParams[device] = dict;
        }

        return dict;
    }

    /// <summary><c>string dict setdevparams</c></summary>
    private static void SetDevParams(PsInterpreter i)
    {
        var values = i.Operands.Peek<PsDict>(0);
        var device = i.Operands.Peek<PsString>(1).Text;
        i.Operands.Discard(2);
        Merge(DevParams(i, device), values);
    }

    /// <summary><c>ucachestatus → mark bsize bmax rsize rmax blimit</c>（ユーザーパスのキャッシュは無いので 0）</summary>
    private static void UCacheStatus(PsInterpreter i)
    {
        i.Operands.Push(PsMark.Instance);
        for (var k = 0; k < 5; k++)
        {
            i.Operands.Push(0);
        }
    }

    /// <summary><c>int internaldict → dict</c>（鍵が違えば invalidaccess）</summary>
    private static void InternalDict(PsInterpreter i)
    {
        if (i.Operands.Peek<PsInt>().Value != InternalDictPassword)
        {
            throw new PsException("invalidaccess", detail: "wrong internaldict password");
        }

        i.Operands.Pop();
        i.Operands.Push(i.InternalDict);
    }

    private static void Merge(PsDict target, PsDict source)
    {
        foreach (var (key, value) in source.Entries.ToArray())
        {
            target.Put(key, value);
        }
    }

    private static PsDict CopyDict(PsDict source)
    {
        var copy = new PsDict(source.Count + 1);
        Merge(copy, source);
        return copy;
    }

    /// <summary>
    /// <c>nulldevice</c>: 何も描かない装置にする（文字の大きさを測る前置きなどが使う）。CTM とデフォルトの行列は単位行列、
    /// クリップは原点の 1 点になる（Ghostscript と同じ）。グラフィックス状態の一部なので grestore で元の装置に戻る。
    /// showpage / copypage / erasepage はページに何もしない。setpagedevice でページの装置に戻る。
    /// </summary>
    private static void NullDevice(PsInterpreter i)
    {
        var gs = i.Graphics;
        gs.NullDevice = true;
        gs.Ctm = SkiaSharp.SKMatrix.Identity;
        gs.InitClip();
    }

    // ---- フォントのキャッシュ ----

    /// <summary>キャッシュの設定 [size lower upper]（Ghostscript の既定値）。</summary>
    private static int[] CacheParams(PsInterpreter i)
    {
        if (!i.DeviceSettings.TryGetValue("cacheparams", out var values))
        {
            i.DeviceSettings["cacheparams"] = values = [new PsInt(1000000), new PsInt(1000), new PsInt(10000)];
        }

        return [.. values.Select(v => ((PsInt)v).Value)];
    }

    private static void StoreCacheParams(PsInterpreter i, int[] values) =>
        i.DeviceSettings["cacheparams"] = [.. values.Select(v => (PsObject)new PsInt(v))];

    /// <summary><c>num setcachelimit</c>: キャッシュする 1 文字の最大のバイト数（upper）。</summary>
    private static void SetCacheLimit(PsInterpreter i)
    {
        var limit = i.Operands.Peek<PsInt>().Value;
        if (limit < 0)
        {
            throw PsException.RangeCheck("the cache limit must not be negative");
        }

        i.Operands.Pop();
        var values = CacheParams(i);
        values[2] = limit;
        StoreCacheParams(i, values);
    }

    /// <summary>
    /// <c>mark size lower upper setcacheparams</c>: 値はスタックの上から upper・lower・size に当てはめる（少なければ残りは変えない。
    /// Ghostscript と同じ）。
    /// </summary>
    private static void SetCacheParams(PsInterpreter i)
    {
        var ops = i.Operands;
        var count = ops.CountToMark();   // mark が無ければ unmatchedmark
        var given = new List<int>();
        for (var k = 0; k < count && k < 3; k++)
        {
            var value = ops.Peek<PsInt>(k).Value;
            if (value < 0)
            {
                throw PsException.RangeCheck("cache parameters must not be negative");
            }

            given.Add(value);
        }

        ops.ClearToMark();
        var values = CacheParams(i);
        for (var k = 0; k < given.Count; k++)
        {
            values[2 - k] = given[k];
        }

        StoreCacheParams(i, values);
    }

    /// <summary><c>currentcacheparams → mark size lower upper</c></summary>
    private static void CurrentCacheParams(PsInterpreter i)
    {
        var values = CacheParams(i);
        i.Operands.Push(PsMark.Instance);
        foreach (var v in values)
        {
            i.Operands.Push(v);
        }
    }

    /// <summary>
    /// <c>cachestatus → bsize bmax msize mmax csize cmax blimit</c>（使っている量は 0。最大は Ghostscript と同じ値で、
    /// bmax は size、blimit は upper）。
    /// </summary>
    private static void CacheStatus(PsInterpreter i)
    {
        var values = CacheParams(i);
        foreach (var v in new[] { 0, values[0], 0, 200, 0, 5000, values[2] })
        {
            i.Operands.Push(v);
        }
    }

    /// <summary>
    /// <c>executive</c>: 対話型の実行環境。標準入力（<see cref="PsInterpreter.StandardInput"/>）のプログラムを 1 つずつ実行し、
    /// エラーが起きたら <c>handleerror</c> で報告して続ける。入力の終わりで戻る。入力は最初に終わりまで読む（変換の用途で、
    /// 標準入力はファイルやパイプを想定している）。
    /// </summary>
    private static void Executive(PsInterpreter i)
    {
        using var buffer = new MemoryStream();
        i.StandardInput.CopyTo(buffer);
        var source = System.Text.Encoding.Latin1.GetString(buffer.ToArray());
        i.Execution.Push(new ExecutiveFrame(i.CreateLexer(source)));
    }}
