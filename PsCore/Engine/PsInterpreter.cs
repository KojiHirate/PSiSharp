using System.Runtime.ExceptionServices;
using PsCore.Graphics;
using PsCore.Lexer;
using PsCore.Operators;
using PsCore.Types;

namespace PsCore.Engine;

/// <summary>
/// PostScript 実行エンジン。オペランドスタック・辞書スタック・実行スタックと、グラフィックス状態を管理する。
/// </summary>
public sealed class PsInterpreter : IDisposable
{
    /// <summary>描画先を指定しない場合のページサイズ（US Letter, pt）。</summary>
    public const double DefaultPageWidth = 612;
    public const double DefaultPageHeight = 792;

    // gsave / save で保存したグラフィックス状態。FromSave は save が暗黙に行った gsave か
    private readonly List<(GraphicsState State, bool FromSave)> savedGraphics = [];
    private readonly PsOperator defaultErrorHandler;

    // Run の入れ子のうち最も内側の基底深さ（stop はこれより下の stopped を探さない）
    private int runBaseDepth;
    // errordict のハンドラに渡している最中のエラー
    private PsException? dispatchingError;
    // 既定ハンドラが記録し、stop が捕捉されなければホストへ投げるエラー
    private PsException? pendingError;
    private SkiaRenderer? renderer;
    private GraphicsState? graphics;
    private bool ownsRenderer;

    /// <param name="renderer">
    /// 描画先。null の場合は最初の描画系オペレータの実行時に US Letter サイズのページを内部で作成する。
    /// 渡したレンダラの破棄は呼び出し側の責任。
    /// </param>
    public PsInterpreter(SkiaRenderer? renderer = null)
    {
        this.renderer = renderer;
        var system = Dictionaries.SystemDict;
        system.Put("systemdict", Dictionaries.SystemDict);
        system.Put("globaldict", Dictionaries.GlobalDict);
        system.Put("userdict", Dictionaries.UserDict);
        system.Put("errordict", ErrorDict);
        system.Put("$error", ErrorInfo);
        defaultErrorHandler = new PsOperator("defaulterrorhandler", i => i.RecordErrorAndStop(i.dispatchingError?.ErrorName ?? "unregistered"));

        StackOps.Register(this);
        MathOps.Register(this);
        RelationalOps.Register(this);
        DictOps.Register(this);
        ArrayOps.Register(this);
        ControlOps.Register(this);
        StringOps.Register(this);
        ConversionOps.Register(this);
        ErrorOps.Register(this);
        GraphicsOps.Register(this);
        PathOps.Register(this);
        UserPathOps.Register(this);
        CidOps.Register(this);
        BinaryOps.Register(this);
        FontOps.Register(this);
        TextShowOps.Register(this);
        PageOps.Register(this);
        VmOps.Register(this);
        FileOps.Register(this);
        FileSystemOps.Register(this);
        ImageOps.Register(this);
        ShadingOps.Register(this);
        PatternOps.Register(this);
        OutputOps.Register(this);
        DeviceOps.Register(this);
        FormOps.Register(this);
        UserObjectOps.Register(this);
        ResourceOps.Register(this);

        // userdict と errordict はローカル VM（save / restore の対象）。systemdict と globaldict はグローバル VM なので対象外
        Dictionaries.UserDict.AttachTo(Vm);
        ErrorDict.AttachTo(Vm);
    }

    /// <summary>StandardEncoding（256 個のグリフ名。欧文フォントの既定の符号化）。</summary>
    public PsArray StandardEncoding { get; } = GlyphNames.ToArray(GlyphNames.StandardEncoding);

    /// <summary>ISOLatin1Encoding。</summary>
    public PsArray IsoLatin1Encoding { get; } = GlyphNames.ToArray(GlyphNames.ISOLatin1Encoding);

    /// <summary><c>definefont</c> で定義したフォント（<c>FontDirectory</c>）。<c>findfont</c> はここを先に探す。</summary>
    public PsDict FontDirectory { get; } = new(32);

    /// <summary>エラー名 → ハンドラ。PostScript から <c>errordict /typecheck {...} put</c> で差し替えられる。</summary>
    public PsDict ErrorDict { get; } = new(40);

    /// <summary><c>$error</c>: 直近のエラー情報（newerror, errorname, command, ostack, dstack, recordstacks）。</summary>
    public PsDict ErrorInfo { get; } = new(16);

    /// <summary>
    /// <c>findfont</c> が日本語の CIDFont 名を実体フォントに対応付けるのに使う cidfmap。
    /// null の場合は <see cref="Graphics.CidFontMap.Default"/>（環境変数 <c>PSISHARP_CIDFMAP</c> か実行ファイルの隣の <c>cidfmap</c>）。
    /// </summary>
    public CidFontMap? CidFontMap { get; set; }

    /// <summary>
    /// CMap リソースのファイルを探すディレクトリ（ファイル名 = CMap 名。Adobe の cmap-resources や Ghostscript の Resource/CMap など）。
    /// 既定は環境変数 <c>PSISHARP_CMAPDIR</c>（<see cref="Path.PathSeparator"/> 区切り）と、実行ファイルの隣の <c>CMap</c> ディレクトリ。
    /// PsCli は <c>--cmap-dir</c>。ディスク上のファイルの許可（<see cref="FileAccess"/>）とは別の、ホストの設定。
    /// </summary>
    public List<string> CMapDirectories { get; } = DefaultCMapDirectories();

    private static List<string> DefaultCMapDirectories()
    {
        var directories = (Environment.GetEnvironmentVariable("PSISHARP_CMAPDIR") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var besideExecutable = Path.Combine(AppContext.BaseDirectory, "CMap");
        if (Directory.Exists(besideExecutable))
        {
            directories.Add(besideExecutable);
        }

        return directories;
    }

    /// <summary><c>%stderr</c> の出力先（既定は破棄。PsCli は標準エラー）。</summary>
    public TextWriter ErrorOutput { get; set; } = TextWriter.Null;

    /// <summary><c>%stdin</c>（<c>%lineedit</c> / <c>%statementedit</c> も）の読み取り元（既定は空）。</summary>
    public Stream StandardInput { get; set; } = Stream.Null;

    /// <summary>
    /// ディスク上のファイルへのアクセスの許可（<c>file</c> / <c>run</c> / <c>deletefile</c> / <c>renamefile</c> / <c>status</c> /
    /// <c>filenameforall</c>）。既定はすべて不許可（<c>invalidfileaccess</c>）。PsCli は <c>--allow-file-read</c> / <c>--allow-file-write</c>。
    /// </summary>
    public FileAccessPolicy FileAccess { get; set; } = FileAccessPolicy.DenyAll;

    // file で開いたディスク上のファイル（Dispose で閉じる）
    private readonly List<FileStream> openedFiles = [];

    /// <summary><c>file</c> で開いたディスク上のファイルを記録する（インタプリタの破棄時に閉じる）。</summary>
    internal void TrackFile(FileStream stream)
    {
        openedFiles.RemoveAll(f => !f.CanRead && !f.CanWrite);   // 閉じたものは忘れる
        openedFiles.Add(stream);
    }

    // CallProcedure の入れ子の深さ（プロシージャをデータソース・出力先にするフィルタが互いに呼び合っても終わるように）
    private int procedureCallDepth;

    /// <summary>
    /// プロシージャを完了まで実行する（フィルタのデータソース・出力先のプロシージャ用）。<paramref name="argument"/> があれば積んでから呼ぶ。
    /// 引数が無い場合はプロシージャが返した値（オペランドスタックのトップ）を取り除いて返す。
    /// <para>
    /// フィルタはオペレータ（<c>read</c> / <c>writestring</c> / <c>image</c> など）の途中で読み書きされるので、実行スタックにフレームを積んで
    /// 戻ることができない。そのためここだけは実行ループを入れ子に回す（深さは 16 まで。超えると limitcheck）。
    /// </para>
    /// </summary>
    public PsObject? CallProcedure(PsArray procedure, PsObject? argument)
    {
        if (argument is not null)
        {
            Operands.Push(argument);
        }

        RunProcedure(procedure);
        if (argument is not null)
        {
            return null;
        }

        return Operands.Count > 0 ? Operands.Pop() : throw PsException.StackUnderflow();
    }

    // 実行ループを入れ子に回してプロシージャを完了まで実行する（深さ 16 まで）
    private void RunProcedure(PsArray procedure)
    {
        if (procedureCallDepth >= 16)
        {
            throw new PsException("limitcheck", detail: "procedures called from filters or color spaces are nested too deeply");
        }

        procedureCallDepth++;
        try
        {
            Execute(procedure.AsExecutable());
        }
        finally
        {
            procedureCallDepth--;
        }
    }

    /// <summary>
    /// 数を受け取り数を返すプロシージャ（tintTransform・Indexed の表）を呼ぶ: <paramref name="inputs"/> を積んで実行し、
    /// <paramref name="outputCount"/> 個の数を取り除いて返す（下から順）。数でなければ typecheck、足りなければ stackunderflow。
    /// </summary>
    public double[] CallFunctionProcedure(PsArray procedure, double[] inputs, int outputCount)
    {
        var baseCount = Operands.Count;
        foreach (var x in inputs)
        {
            Operands.Push(x == Math.Floor(x) && Math.Abs(x) < int.MaxValue ? new PsInt((int)x) : new PsReal(x));
        }

        RunProcedure(procedure);
        var results = new double[outputCount];
        if (Operands.Count - baseCount < outputCount)
        {
            throw PsException.StackUnderflow();
        }

        for (var k = outputCount - 1; k >= 0; k--)
        {
            results[k] = Operands.PopNumber();
        }

        while (Operands.Count > baseCount)
        {
            Operands.Pop();   // 余った値（使わなかった入力など）は捨てる
        }

        return results;
    }

    /// <summary><c>handleerror</c> などのテキスト出力先（既定は破棄）。</summary>
    public TextWriter Output { get; set; } = TextWriter.Null;

    /// <summary>
    /// <c>print</c> / <c>=</c> などが文字列（バイト列）を <see cref="Output"/> の文字にする文字コード。
    /// 既定は Latin-1（1 バイト = 1 文字。ソースを Latin-1 で読む PsCli と対応する）。日本語の文字列を出力するなら Shift_JIS や UTF-8 にする。
    /// </summary>
    public System.Text.Encoding OutputEncoding { get; set; } = System.Text.Encoding.Latin1;

    /// <summary><c>usertime</c> の基準（インタプリタを作った時点から）。</summary>
    public System.Diagnostics.Stopwatch Clock { get; } = System.Diagnostics.Stopwatch.StartNew();

    /// <summary><c>setscreen</c> などで記録した値（名前 → current… が返すオペランド）。</summary>
    public Dictionary<string, PsObject[]> DeviceSettings { get; } = [];

    /// <summary><c>setpagedevice</c> の値（初回の問い合わせで今のページの大きさから作る）。</summary>
    public PsDict? PageDevice { get; set; }

    /// <summary>
    /// true なら <c>setpagedevice</c> の /PageSize（と statusdict の a4 / letter など）で出力の大きさを変えない（記録するだけ）。
    /// PsCli はページの大きさをコマンドライン（--width / --height）か EPS の %%BoundingBox で決めたとき true にする。
    /// </summary>
    public bool FixedPageSize { get; set; }

    /// <summary><c>setobjectformat</c> の値（0 = 二進の書き出しを使わない、1〜4 = バイトの順と実数の形式）。</summary>
    public int ObjectFormat { get; set; }

    /// <summary><c>setglobal</c> の値（PSiSharp はローカル VM とグローバル VM を分けないので記録するだけ）。</summary>
    public bool GlobalAllocation { get; set; }

    /// <summary><c>setuserparams</c> / <c>setsystemparams</c> / <c>setdevparams</c> の値。</summary>
    public PsDict UserParams { get; } = new(16);

    public PsDict SystemParams { get; } = new(16);

    public Dictionary<string, PsDict> DevParams { get; } = [];

    /// <summary><c>1183615869 internaldict</c> が返す辞書。</summary>
    public PsDict InternalDict { get; } = new(16);

    /// <summary>
    /// リソース（<c>defineresource</c> で定義したもの）。カテゴリ名 → インスタンスの辞書。Font は FontDirectory、
    /// Encoding は StandardEncoding / ISOLatin1Encoding も探す（<see cref="Operators.ResourceOps"/>）。
    /// </summary>
    public Dictionary<string, PsDict> Resources { get; } = [];

    /// <summary><c>setpacking</c> の値（PSiSharp ではパック配列を区別しないので記録するだけ）。</summary>
    public bool Packing { get; set; }

    /// <summary><c>showpage</c> が実行された回数。</summary>
    public int PagesShown { get; set; }

    /// <summary>
    /// <c>showpage</c> / <c>copypage</c> でページが出来上がったときに呼ばれる（ページ単位の出力用）。
    /// 購読者がいる場合、<c>showpage</c> は PLRM どおりページを渡した後に <c>erasepage</c> と <c>initgraphics</c> を行い、
    /// <c>copypage</c> は消去せずにページを渡す。購読者がいなければ従来どおり 1 枚の画像に描き重ねる（<c>showpage</c> は消去しない）。
    /// </summary>
    public event EventHandler<PageCompletedEventArgs>? PageCompleted;

    /// <summary>ページ単位の出力を行っているか（<see cref="PageCompleted"/> の購読者がいるか）。</summary>
    public bool EmitsPages => PageCompleted is not null;

    /// <summary>
    /// <c>showpage</c> / <c>copypage</c> のたびに（1 枚に描き重ねる出力でも）呼ばれる。引数はページ番号（1 始まり）。
    /// <see cref="PageCompleted"/> と違い、購読してもページ単位の出力にはならない（PsCli が出力するページの範囲を扱うのに使う）。
    /// </summary>
    public event Action<int>? PageShown;

    /// <summary>
    /// 今のページに描いた文字の数を、字形の向きごとに数えたもの（PDF の自動回転用。Ghostscript の AutoRotatePages と同じ考え方）。
    /// 添字はページを時計回りに何回 90° 回すと字形が正立するか（= <see cref="Graphics.PageRotation"/> の値）。ホストがページごとに 0 に戻す。
    /// </summary>
    public int[] TextOrientationCounts { get; } = new int[4];

    /// <summary>
    /// 描いた文字を数える。字形の向きは「フォント行列 × CTM で回した字形の横軸」の向き（縦書きの日本語も字形は正立なので 0）。
    /// </summary>
    internal void CountText(SkiaSharp.SKMatrix ctm, SkiaSharp.SKMatrix fontMatrix, int characters)
    {
        if (characters <= 0 || Graphics.NullDevice)   // nulldevice に描いた文字は数えない
        {
            return;
        }

        var axis = ctm.MapVector(fontMatrix.MapVector(1, 0));
        if (axis.X == 0 && axis.Y == 0)
        {
            return;
        }

        // デバイス空間は Y 下向きなので、ページの向き（Y 上向き）の角度にする。90° 単位に丸める
        var degrees = Math.Atan2(-axis.Y, axis.X) * 180 / Math.PI;
        var quarter = ((int)Math.Round(degrees / 90) % 4 + 4) % 4;
        TextOrientationCounts[quarter] += characters;
    }

    /// <summary>現在のページを出力済みとして通知する。<paramref name="isCopy"/> は <c>copypage</c> によるものか。</summary>
    internal void CompletePage(bool isCopy)
    {
        PagesShown++;
        PageCompleted?.Invoke(this, new PageCompletedEventArgs(PagesShown, Renderer, isCopy));
        PageShown?.Invoke(PagesShown);
    }

    public SkiaRenderer Renderer
    {
        get
        {
            if (renderer is null)
            {
                renderer = new SkiaRenderer(DefaultPageWidth, DefaultPageHeight);
                ownsRenderer = true;
            }

            return renderer;
        }
    }

    /// <summary>現在のグラフィックス状態。初回アクセス時に <c>initgraphics</c> 相当の状態で作成される。</summary>
    public GraphicsState Graphics => graphics ??= new GraphicsState(Renderer.DefaultMatrix);

    /// <summary><c>gsave</c>（と <c>save</c>）で保存されたグラフィックス状態の数。</summary>
    public int GraphicsSaveDepth => savedGraphics.Count;

    public void GSave() => savedGraphics.Add((Graphics.Clone(), FromSave: false));

    /// <summary><c>setgstate</c>: 現在のグラフィックス状態を <paramref name="state"/> の複製で置き換える（gsave スタックは変えない）。</summary>
    public void SetGraphics(GraphicsState state)
    {
        var copy = state.Clone();
        graphics?.Dispose();
        graphics = copy;
    }

    /// <summary>
    /// <c>grestore</c>。対応する <c>gsave</c> がなければ何もしない。
    /// 一番上が <c>save</c> の保存したものなら、その状態に戻すが取り除かない（PLRM: 取り除けるのは対応する <c>restore</c> だけ）。
    /// </summary>
    public void GRestore()
    {
        if (savedGraphics.Count == 0)
        {
            return;
        }

        var (saved, fromSave) = savedGraphics[^1];
        graphics?.Dispose();
        if (fromSave)
        {
            graphics = saved.Clone();
        }
        else
        {
            savedGraphics.RemoveAt(savedGraphics.Count - 1);
            graphics = saved;
        }
    }

    /// <summary>
    /// <c>grestoreall</c>。最も内側の <c>save</c> が保存した状態（無ければ最も外側の <c>gsave</c> の状態）に戻す。
    /// </summary>
    public void GRestoreAll()
    {
        while (savedGraphics.Count > 0 && !savedGraphics[^1].FromSave)
        {
            GRestore();
        }

        GRestore();
    }

    /// <summary>
    /// パターンのセルの記録を始める: 現在のグラフィックス状態を退避して <paramref name="cell"/> に切り替え、
    /// 描画先を記録用にする。戻り値は <see cref="EndPatternCell"/> に渡す。
    /// </summary>
    internal int BeginPatternCell(GraphicsState cell, SkiaSharp.SKRect deviceBounds, bool captureStencil)
    {
        var depth = savedGraphics.Count;
        savedGraphics.Add((Graphics, FromSave: false));
        graphics = cell;
        Renderer.BeginPatternCell(deviceBounds, captureStencil);
        return depth;
    }

    /// <summary>セルの記録を終え、グラフィックス状態を記録前に戻す（PaintProc の gsave / save の残りも捨てる）。</summary>
    internal (SkiaSharp.SKPicture Picture, IReadOnlyList<(SkiaSharp.SKPath Path, SkiaSharp.SKPath? Clip)>? Stencil) EndPatternCell(int depth)
    {
        var picture = Renderer.EndPatternCell();
        if (savedGraphics.Count <= depth)
        {
            return picture;   // PaintProc が記録前の状態まで grestore した
        }

        while (savedGraphics.Count > depth + 1)
        {
            savedGraphics[^1].State.Dispose();
            savedGraphics.RemoveAt(savedGraphics.Count - 1);
        }

        graphics?.Dispose();
        graphics = savedGraphics[depth].State;
        savedGraphics.RemoveAt(depth);
        return picture;
    }

    /// <summary>
    /// グラフィックス状態を gsave スタックの深さ <paramref name="depth"/> の時点に戻す（そこで保存した状態を取り除いて現在の状態にする）。
    /// Type 3 フォントの BuildChar の後始末など、途中で gsave / save が残っていても確実に戻す用途。
    /// </summary>
    internal void UnwindGraphics(int depth)
    {
        if (savedGraphics.Count <= depth)
        {
            return;
        }

        while (savedGraphics.Count > depth + 1)
        {
            savedGraphics[^1].State.Dispose();
            savedGraphics.RemoveAt(savedGraphics.Count - 1);
        }

        graphics?.Dispose();
        graphics = savedGraphics[depth].State;
        savedGraphics.RemoveAt(depth);
    }

    /// <summary>
    /// 実行中の Type 3 フォントの BuildChar / BuildGlyph（内側が先頭）。<c>setcharwidth</c> / <c>setcachedevice</c> が字送りを書き込む。
    /// </summary>
    public Stack<Type3Glyph> Type3Glyphs { get; } = new();

    /// <summary><c>initgraphics</c>。</summary>
    public void InitGraphics() => Graphics.Reset(DefaultMatrix);

    /// <summary>デフォルトの行列（<c>defaultmatrix</c> / <c>initmatrix</c> / <c>initgraphics</c>）。<c>nulldevice</c> では単位行列（PLRM）。</summary>
    public SkiaSharp.SKMatrix DefaultMatrix => Graphics.NullDevice ? SkiaSharp.SKMatrix.Identity : Renderer.DefaultMatrix;

    // ---- save / restore ----

    /// <summary>ローカル VM（配列・辞書の内容の save / restore）。</summary>
    public VirtualMemory Vm { get; } = new();

    /// <summary><c>save</c>: VM の状態を記録し、グラフィックス状態も gsave と同様に保存する。</summary>
    public PsSave Save()
    {
        savedGraphics.Add((Graphics.Clone(), FromSave: true));
        return new PsSave(Vm, Vm.Save(), savedGraphics.Count);
    }

    /// <summary>
    /// <c>restore</c>: 配列・辞書の内容（文字列を除く）と、グラフィックス状態を <paramref name="save"/> の時点に戻す。
    /// save より後に作られた composite object がオペランド・辞書・実行スタックに残っていれば <c>invalidrestore</c>。
    /// </summary>
    public void Restore(PsSave save)
    {
        if (save.Vm != Vm || !Vm.IsActive(save.Record) || savedGraphics.Count < save.GraphicsDepth)
        {
            throw new PsException("invalidrestore", detail: "the save object has already been restored");
        }

        var newer = Operands.Where(o => o != save)
            .Concat(Dictionaries.ToArray())
            .Concat(Execution.ReferencedObjects())
            .FirstOrDefault(o => Vm.IsNewerThan(TagOf(o), save.Record));
        if (newer is not null)
        {
            throw new PsException("invalidrestore", detail: $"{newer} was created after the save and is still in use");
        }

        Vm.Restore(save.Record);

        // save が保存したグラフィックス状態まで戻し、それ自体も取り除く
        while (savedGraphics.Count > save.GraphicsDepth)
        {
            savedGraphics[^1].State.Dispose();
            savedGraphics.RemoveAt(savedGraphics.Count - 1);
        }

        var (state, _) = savedGraphics[^1];
        savedGraphics.RemoveAt(savedGraphics.Count - 1);
        graphics?.Dispose();
        graphics = state;
    }

    private static VmTag? TagOf(PsObject obj) => obj switch
    {
        PsArray a => a.Tag,
        PsDict d => d.Tag,
        PsString s => s.Tag,
        _ => null,
    };

    public void Dispose()
    {
        foreach (var file in openedFiles)
        {
            file.Dispose();
        }

        openedFiles.Clear();
        graphics?.Dispose();
        foreach (var (saved, _) in savedGraphics)
        {
            saved.Dispose();
        }

        savedGraphics.Clear();
        if (ownsRenderer)
        {
            renderer?.Dispose();
        }
    }

    public OperandStack Operands { get; } = new();

    /// <summary><c>rand</c> / <c>srand</c> の乱数状態（Park–Miller 法、1 以上 2^31-2 以下）。</summary>
    public int RandomSeed { get; set; } = 1;

    public DictionaryStack Dictionaries { get; } = new();

    public ExecutionStack Execution { get; } = new();

    /// <summary>組み込みオペレータを <c>systemdict</c> に登録する。</summary>
    /// <param name="name">オペレータ名。</param>
    /// <param name="minOperands">最低限必要なオペランド数（<see cref="PsOperator.MinOperands"/>）。不足は本体実行前に stackunderflow。</param>
    /// <param name="body">本体。</param>
    public PsOperator RegisterOperator(string name, int minOperands, Action<PsInterpreter> body)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minOperands);
        var op = new PsOperator(name, body) { MinOperands = minOperands };
        Dictionaries.SystemDict.Put(name, op);
        return op;
    }

    /// <summary>PostScript ソースを実行する。</summary>
    public void Execute(string source)
    {
        var baseDepth = Execution.Count;
        Execution.Push(new LexerFrame(CreateLexer(source)));
        Run(baseDepth);
    }

    /// <summary>オブジェクトを <c>exec</c> と同じ意味で実行し、完了するまで実行ループを回す。</summary>
    public void Execute(PsObject obj)
    {
        var baseDepth = Execution.Count;
        Execution.Push(new SingleObjectFrame(obj));
        Run(baseDepth);
    }

    /// <summary>
    /// オブジェクトを直接実行する（<c>exec</c> 相当）。プロシージャやソース文字列は実行スタックに積まれるだけで、
    /// 実際の実行は呼び出し元の実行ループが続けて行う。オペレータ実装からはこちらを使う。
    /// </summary>
    public void ExecuteDirect(PsObject obj)
    {
        if (!obj.IsExecutable)
        {
            Operands.Push(obj);
            return;
        }

        switch (obj)
        {
            case PsArray proc:
                Execution.Push(new ProcedureFrame(proc));
                break;
            case PsName name:
                ExecuteDirect(Dictionaries.Lookup(name));
                break;
            case PsOperator op:
                Invoke(op);
                break;
            case PsString source:
                Execution.Push(new LexerFrame(CreateLexer(source.Text)));
                break;
            case PsFile file:
                // 実行可能なファイル（currentfile /ASCII85Decode filter /FlateDecode filter cvx exec など、圧縮したプログラム）:
                // 終わり（デコードフィルタは EOD）まで読んでプログラムとして実行する（中の currentfile はその内容）。
                // 読み終えたファイルは閉じる（PLRM: 実行がファイルの終わりに達すると閉じる）。run と同じく 1 バイト 1 文字で読む
                Execution.Push(new LexerFrame(CreateLexer(System.Text.Encoding.Latin1.GetString(ReadToEnd(file)))));
                break;
            case PsNull:
                break;
            default:
                // 実行可能属性を持つ数値などは自分自身をプッシュする
                Operands.Push(obj);
                break;
        }
    }

    /// <summary>ファイルを終わりまで読んで閉じる（実行可能なファイルの実行用）。</summary>
    private static byte[] ReadToEnd(PsFile file)
    {
        var stream = file.Stream;   // 書き込み専用なら invalidaccess
        using var output = new MemoryStream();
        var buffer = new byte[4096];
        int count;
        while ((count = stream.Read(buffer)) > 0)
        {
            output.Write(buffer, 0, count);
        }

        file.Close();
        return output.ToArray();
    }

    /// <summary>最も内側のループを、その中で実行中のプロシージャごと終了する（<c>exit</c>）。</summary>
    public void ExitInnermostLoop()
    {
        var loop = Execution.FindInnermostLoop();
        if (loop < 0)
        {
            throw new PsException("invalidexit");
        }

        Execution.TruncateTo(loop);
    }

    /// <summary>実行中のすべての処理を終了する（<c>quit</c>）。<see cref="Execute(string)"/> は正常に戻る。</summary>
    public void Quit() => Execution.TruncateTo(0);

    public PsLexer CreateLexer(string source) => new(source, ResolveImmediateName);

    private PsObject ResolveImmediateName(PsName name) => Dictionaries.Lookup(name);

    // ---- エラー処理（errordict / $error / stop / stopped） ----

    /// <summary>
    /// <c>stop</c>: 最も内側の <c>stopped</c> まで実行スタックを巻き戻し、<c>true</c> を積む。
    /// 捕捉する <c>stopped</c> が無ければ現在の <see cref="Execute(string)"/> を終了する
    /// （エラー由来の stop ならその <see cref="PsException"/> をホストへ投げ、そうでなければ正常に戻る）。
    /// </summary>
    public void Stop()
    {
        var stopped = Execution.FindInnermostStopped(runBaseDepth);
        if (stopped < 0)
        {
            throw new StopSignal();
        }

        Execution.TruncateTo(stopped);
        Operands.Push(true);
        pendingError = null;
    }

    /// <summary>
    /// <c>errordict</c> の既定ハンドラ。オペランドスタックのトップ（エラーを起こしたオブジェクト）を取り除き、
    /// エラー情報を <c>$error</c> に記録してから <c>stop</c> する。
    /// </summary>
    public void RecordErrorAndStop(string errorName)
    {
        var command = Operands.Count > 0 ? Operands.Pop() : PsNull.Instance;
        var error = dispatchingError is { } e && e.ErrorName == errorName
            ? e
            : new PsException(errorName, Describe(command)) { Command = command };

        ErrorInfo.Put("newerror", PsBool.True);
        ErrorInfo.Put("errorname", PsName.Literal(errorName));
        ErrorInfo.Put("command", command);
        ErrorInfo.Put("ostack", new PsArray(Operands.ToArray()));
        ErrorInfo.Put("dstack", new PsArray([.. Dictionaries.ToArray()]));
        ErrorInfo.Put("estack", new PsArray(Execution.ToObjects()));
        ErrorInfo.Put("recordstacks", PsBool.True);

        pendingError = error;
        Stop();
    }

    /// <summary>
    /// エラーを PostScript 側に渡す: エラーを起こしたオブジェクトを積み、<c>errordict</c> のハンドラを実行する。
    /// ハンドラが既定のもの（オペレータ）ならその場で <see cref="RecordErrorAndStop"/> → <see cref="Stop"/> まで進む。
    /// ユーザー定義のプロシージャなら実行スタックに積まれ、エラー箇所の直後から実行が続く。
    /// </summary>
    private void DispatchError(PsException error, PsObject? current)
    {
        var command = error.Command ?? current ?? PsNull.Instance;
        error.Command ??= command;
        error.OperatorName ??= current is null ? null : Describe(command);

        var handler = ErrorDict.TryGet(error.ErrorName, out var h) ? h : defaultErrorHandler;
        Operands.Push(command);
        dispatchingError = error;
        try
        {
            ExecuteDirect(handler);
        }
        finally
        {
            dispatchingError = null;
        }
    }

    private static string Describe(PsObject command) => command switch
    {
        PsOperator op => op.Name,
        PsName n => n.Name,
        _ => command.ToString(),
    };

    // stop が stopped に捕捉されなかったことを実行ループへ伝える内部シグナル（PostScript のエラーではない）
    private sealed class StopSignal : Exception;

    private void Run(int baseDepth)
    {
        // 実行中に作られる配列・辞書・文字列はこのインタプリタのローカル VM に属する（save / restore の対象）
        using var vmScope = Vm.Enter();
        var outerBaseDepth = runBaseDepth;
        runBaseDepth = baseDepth;
        try
        {
            while (Execution.Count > baseDepth)
            {
                PsObject? current = null;
                try
                {
                    var frame = Execution.Top;
                    if (!frame.TryGetNext(this, out var obj))
                    {
                        Execution.Pop();
                        continue;
                    }

                    if (frame.IsExhausted)
                    {
                        Execution.Pop();
                    }

                    current = obj;
                    if (frame.YieldsTokens && obj is PsArray { IsExecutable: true })
                    {
                        // トークン列の中に現れたプロシージャは実行せずそのまま積む（遅延評価）
                        Operands.Push(obj);
                    }
                    else
                    {
                        ExecuteDirect(obj);
                    }
                }
                catch (PsException e) when (e.ErrorName != "execstackoverflow")
                {
                    // execstackoverflow はハンドラを積む余地がないので PostScript 側に渡さずホストへ投げる
                    DispatchError(e, current);
                }
            }
        }
        catch (StopSignal)
        {
            Execution.TruncateTo(baseDepth);
            if (pendingError is { } error)
            {
                pendingError = null;
                ExceptionDispatchInfo.Capture(error).Throw();
            }
        }
        catch
        {
            Execution.TruncateTo(baseDepth);
            pendingError = null;
            throw;
        }
        finally
        {
            runBaseDepth = outerBaseDepth;
        }
    }

    private void Invoke(PsOperator op)
    {
        try
        {
            // オペランドの型より先に数を検査する（PLRM: 必要数に満たなければ stackunderflow）
            if (Operands.Count < op.MinOperands)
            {
                throw PsException.StackUnderflow();
            }

            op.Body(this);
        }
        catch (PsException e) when (e.OperatorName is null)
        {
            e.OperatorName = op.Name;
            e.Command ??= op;
            throw;
        }
    }
}
