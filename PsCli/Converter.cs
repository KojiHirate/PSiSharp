using System.Text;
using PsCore.Engine;
using PsCore.Graphics;
using PsCore.Lexer;

namespace PsCli;

/// <summary>.ps ファイルを PNG に変換する。</summary>
public static class Converter
{
    public const double A4Width = 595;
    public const double A4Height = 842;

    public const int ExitOk = 0;
    public const int ExitUsage = 1;
    public const int ExitPostScriptError = 2;
    public const int ExitIoError = 3;

    /// <summary>
    /// ページサイズと原点（ユーザー空間でページ左下にあたる点）。<c>Rotation</c> は 1 枚に描き重ねて出力するときの回し方
    /// （ページ単位の出力では <see cref="PageRotationFor(CliOptions, string, PageSetup, int)"/> でページごとに決める）。
    /// </summary>
    /// <c>Fixed</c>: 大きさをコマンドラインか EPS の %%BoundingBox で決めた（setpagedevice の /PageSize で変えない）。
    public readonly record struct PageSetup(double Width, double Height, double OriginX, double OriginY, PageRotation Rotation = PageRotation.None, bool Fixed = false);

    /// <summary>
    /// 向きを出力の回し方にする。auto（<paramref name="forced"/> が false）では縦長（高さ &gt; 幅）のページだけを
    /// Landscape は時計回り・Seascape は反時計回りに 90° 回す（もともと横長の用紙なら回さない）。Upside-Down は常に 180°。
    /// </summary>
    public static PageRotation RotationOf(DscOrientation? orientation, double width, double height, bool forced = false) => orientation switch
    {
        DscOrientation.Landscape when forced || height > width => PageRotation.Clockwise90,
        DscOrientation.Seascape when forced || height > width => PageRotation.CounterClockwise90,
        DscOrientation.UpsideDown => PageRotation.Rotate180,
        _ => PageRotation.None,
    };

    /// <summary>
    /// <paramref name="pageNumber"/> ページ目（1 始まり。n 番目の <c>%%Page:</c>）の回し方: --orientation で向きを指定すればその向き。
    /// 指定が無ければ回さない（Ghostscript と同じく DSC の向きでは回さない）。--orientation auto のときだけ DSC に従う:
    /// そのページの %%PageOrientation &gt; 最初のページより前の %%PageOrientation（既定）&gt; %%Orientation。
    /// </summary>
    public static PageRotation PageRotationFor(CliOptions options, string source, PageSetup page, int pageNumber) =>
        PageRotationFor(options, DscComments.FindPageOrientations(source), DscComments.FindOrientation(source), page, pageNumber);

    private static PageRotation PageRotationFor(CliOptions options, DscPageOrientations pages, DscOrientation? document, PageSetup page, int pageNumber)
    {
        if (options.Orientation is { } forced)
        {
            return RotationOf(forced, page.Width, page.Height, forced: true);
        }

        if (!options.OrientationFromDsc)
        {
            return PageRotation.None;
        }

        var own = pageNumber >= 1 && pageNumber <= pages.Pages.Count ? pages.Pages[pageNumber - 1] : null;
        return RotationOf(own ?? pages.Default ?? document, page.Width, page.Height);
    }

    /// <summary>
    /// ページサイズと向きを決める。
    /// <list type="bullet">
    /// <item>大きさ: コマンドライン指定 &gt; EPS の %%BoundingBox &gt; 用紙（%%DocumentMedia / %%DocumentPaperSizes / %%PaperSize）
    /// &gt; %%BoundingBox &gt; A4。BoundingBox を使う場合は、その左下がページ左下に来るよう原点をずらす（用紙なら原点は 0, 0）。
    /// コマンドラインと EPS 以外は最初のページの大きさで、プログラムの setpagedevice の /PageSize があればそちらに変わる。</item>
    /// <item>向き: --orientation で指定したときだけ回す。auto なら %%Orientation: Landscape で縦長（高さ &gt; 幅）のページのとき
    /// 出力を時計回りに 90° 回す（PostScript 側で <c>90 rotate</c> して横向きに描いた内容が正立する）。</item>
    /// </list>
    /// </summary>
    public static PageSetup ResolvePage(CliOptions options, string source)
    {
        var box = DscComments.FindBoundingBox(source);
        var paper = DscComments.IsEps(source) && box is not null ? null : DscComments.FindPaperSize(source);
        var width = options.Width ?? paper?.Width ?? box?.Width ?? A4Width;
        var height = options.Height ?? paper?.Height ?? box?.Height ?? A4Height;
        var (originX, originY) = paper is not null ? (0.0, 0.0) : (box?.Llx ?? 0, box?.Lly ?? 0);
        var isFixed = options.Width is not null || options.Height is not null || (DscComments.IsEps(source) && box is not null);
        // 1 枚に描き重ねる出力の向き: 文書の %%Orientation、無ければ既定の %%PageOrientation、無ければ 1 ページ目の %%PageOrientation
        var setup = new PageSetup(width, height, originX, originY, Fixed: isFixed);
        var pages = DscComments.FindPageOrientations(source);
        var document = DscComments.FindOrientation(source) ?? pages.Default ?? pages.Pages.FirstOrDefault();
        return setup with { Rotation = PageRotationFor(options, pages, document, setup, 0) };
    }

    /// <summary>2 つの回し方を続けて行う回し方（時計回りの 90° の数を足す）。</summary>
    public static PageRotation Combine(PageRotation a, PageRotation b) => (PageRotation)(((int)a + (int)b) % 4);

    /// <summary>出力ファイル名の拡張子が .svg なら SVG（ベクター）、それ以外は PNG。</summary>
    public static bool IsSvg(string outputPath) =>
        Path.GetExtension(outputPath).Equals(".svg", StringComparison.OrdinalIgnoreCase);

    /// <summary>出力ファイル名の拡張子が .pdf なら PDF（ベクター）。</summary>
    public static bool IsPdf(string outputPath) =>
        Path.GetExtension(outputPath).Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    /// <summary>DSC の <c>%%Title:</c> などの値（括弧で囲んだ文字列なら中身。UTF-8 でなければ Shift_JIS として読む）。無ければ null。</summary>
    private static string? DscText(string source, string key)
    {
        var match = System.Text.RegularExpressions.Regex.Match(source, $@"(?m)^%%{key}:[ \t]*(.*?)[ \t]*\r?$");
        if (!match.Success || match.Groups[1].Value.Length == 0 || match.Groups[1].Value == "(atend)")
        {
            return null;
        }

        var value = match.Groups[1].Value;
        if (value.Length >= 2 && value[0] == '(' && value[^1] == ')')
        {
            value = value[1..^1];
        }

        var bytes = Encoding.Latin1.GetBytes(value);
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return TextDecoder.Decode(bytes, PsCore.Types.PsTextEncoding.ShiftJis);
        }
    }

    /// <param name="stdin">PostScript の <c>%stdin</c>（省略時は空）。</param>
    public static int Run(IReadOnlyList<string> args, TextWriter stdout, TextWriter stderr, Stream? stdin = null)
    {
        CliOptions options;
        try
        {
            options = CliOptions.Parse(args);
        }
        catch (CliUsageException e)
        {
            stderr.WriteLine($"error: {e.Message}");
            stderr.WriteLine();
            stderr.WriteLine(CliOptions.Usage);
            return ExitUsage;
        }

        if (options.ShowHelp)
        {
            stdout.WriteLine(CliOptions.Usage);
            return ExitOk;
        }

        if (options.ShowLicense || options.ShowLicenseText)
        {
            if (options.ShowLicense)
            {
                Licenses.WriteSummary(stdout);
            }

            if (options.ShowLicenseText)
            {
                if (options.ShowLicense)
                {
                    stdout.WriteLine();
                }

                Licenses.WriteFullText(stdout);
            }

            return ExitOk;
        }

        string source;
        try
        {
            // PostScript はバイト列なので Latin-1 で 1 バイト = 1 文字として読む
            source = File.ReadAllText(options.InputPath, Encoding.Latin1);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            stderr.WriteLine($"error: cannot read '{options.InputPath}': {e.Message}");
            return ExitIoError;
        }

        CidFontMap? cidFontMap = null;
        if (options.CidFontMapPath is { } mapPath)
        {
            try
            {
                cidFontMap = CidFontMap.Load(mapPath);
            }
            catch (CidFontMapFormatException e)
            {
                stderr.WriteLine($"error: invalid cidfmap: {e.Message}");
                return ExitUsage;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                stderr.WriteLine($"error: cannot read '{mapPath}': {e.Message}");
                return ExitIoError;
            }
        }

        var page = ResolvePage(options, source);
        var pattern = options.OutputPattern;
        var svg = IsSvg(pattern.Pattern);
        var pdf = IsPdf(pattern.Pattern);
        using var renderer = svg || pdf
            ? SkiaRenderer.CreateVector(page.Width, page.Height, originX: page.OriginX, originY: page.OriginY)
            : new SkiaRenderer(page.Width, page.Height, options.Dpi / 72.0, originX: page.OriginX, originY: page.OriginY);
        renderer.ThinLinesAsHairlines = !pdf;   // PDF は線幅をそのまま書く（Ghostscript の pdfwrite と同じ）
        renderer.PngFilter = options.PngFilter;           // --png-filter（null = Skia の既定）
        renderer.PngZLibLevel = options.PngZLibLevel;     // --png-zlib-level（null = Skia の既定）
        if (pdf && options.PdfText)
        {
            renderer.TextAsPaths = false;   // --pdf-text: 文字を文字のまま（PdfWriter が使った字だけのフォントにする）
        }

        using var interp = new PsInterpreter(renderer) { Output = stdout, CidFontMap = cidFontMap };
        if (options.OutputEncoding is { } outputEncoding)
        {
            interp.OutputEncoding = outputEncoding;
        }

        interp.ErrorOutput = stderr;
        interp.StandardInput = stdin ?? Stream.Null;
        interp.FileAccess = new FileAccessPolicy(options.FileReadDirectories, options.FileWriteDirectories);
        interp.CMapDirectories.InsertRange(0, options.CMapDirectories);   // コマンドラインの指定を先に探す
        interp.FixedPageSize = page.Fixed;

        // ページごとの向き（%%PageOrientation）は出力するときに画像を回して表す（PostScript の解釈は変えない）
        var pageOrientations = DscComments.FindPageOrientations(source);
        var documentOrientation = DscComments.FindOrientation(source);
        // ページの大きさは setpagedevice で変わることがあるので、そのときの描画先の大きさで決める
        PageSetup Current() => page with { Width = renderer.PageWidth, Height = renderer.PageHeight };
        // ページデバイスの /Orientation（setpagedevice）も出力を回す。--orientation などの回し方と合わせる
        PageRotation RotationForPage(int number) =>
            Combine(PageRotationFor(options, pageOrientations, documentOrientation, Current(), number), PsCore.Operators.DeviceOps.Orientation(interp));

        // PDF（番号の書式なし）は全ページを 1 つの PDF に書く。showpage ごとに 1 ページ（ページ単位の出力と同じ流れ）
        var perPage = pattern.HasPagePlaceholder || pdf;
        PdfWriter? pdfDocument = null;
        var pagesWritten = 0;
        void Save(string path, bool partial, PageRotation rotation)
        {
            if (pdf && !pattern.HasPagePlaceholder && pdfDocument is null)
            {
                // 最初のページを書くときに PDF のファイルを作る（範囲にページが無ければ作らない）
                var pdfDirectory = Path.GetDirectoryName(Path.GetFullPath(path));
                if (pdfDirectory is not null)
                {
                    Directory.CreateDirectory(pdfDirectory);
                }

                pdfDocument = new PdfWriter(File.Create(path), DscText(source, "Title"), DscText(source, "For"));
            }

            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (directory is not null)
            {
                Directory.CreateDirectory(directory);
            }

            if (pdf && pdfDocument is not null)
            {
                // 1 つの PDF に全ページ: 1 ページとして書き足す（ファイルは最後に閉じる）
                pdfDocument.AddPage(renderer, rotation);
            }
            else if (pdf)
            {
                renderer.SavePdf(path, rotation);
            }
            else if (svg)
            {
                renderer.SaveSvg(path, rotation);
            }
            else
            {
                renderer.SavePng(path, rotation);
            }

            pagesWritten++;
            var swap = rotation is PageRotation.Clockwise90 or PageRotation.CounterClockwise90;
            var (outWidth, outHeight) = swap ? (renderer.PageHeight, renderer.PageWidth) : (renderer.PageWidth, renderer.PageHeight);
            var (pixelWidth, pixelHeight) = renderer.OutputSize(rotation);
            var size = (svg || pdf
                ? $"{(svg ? "SVG" : pdfDocument is not null ? $"PDF page {pdfDocument.PageCount}" : "PDF")} {outWidth:0.##}x{outHeight:0.##} pt"
                : $"{pixelWidth}x{pixelHeight} px ({outWidth:0.##}x{outHeight:0.##} pt at {options.Dpi:0.##} dpi)")
                + rotation switch
                {
                    PageRotation.Clockwise90 => " landscape",
                    PageRotation.CounterClockwise90 => " seascape",
                    PageRotation.Rotate180 => " upside-down",
                    _ => "",
                };
            stdout.WriteLine($"{path}: {size}" + (partial ? " [partial: PostScript error]" : ""));
        }

        // 出力するページの範囲（--first-page / --last-page）。範囲の外のページも解釈はする（Ghostscript の -dFirstPage / -dLastPage と同じ）
        bool InRange(int number) => number >= options.FirstPage && number <= options.LastPage;
        var outputNumber = 0;   // ファイル名の番号は出力した順に 1 から（Ghostscript と同じ）
        string PagePath(int number) => pattern.Format(number);

        // 1 枚に描き重ねる出力の回し方（文書の向き。setpagedevice で大きさが変わっていればその大きさで判定する）
        PageRotation OverlayRotation()
        {
            var final = Current();
            var rotation = final.Width == page.Width && final.Height == page.Height
                ? page.Rotation
                : PageRotationFor(options, pageOrientations, DscComments.FindOrientation(source) ?? pageOrientations.Default ?? pageOrientations.Pages.FirstOrDefault(), final, 0);
            return Combine(rotation, PsCore.Operators.DeviceOps.Orientation(interp));
        }

        // PDF は --orientation の指定が無ければ、ページごとに最も多い文字の向きが正立するように回す
        // （Ghostscript の pdfwrite の AutoRotatePages /PageByPage と同じ考え方。文字の無いページはいつもの回し方）
        var autoRotate = pdf && options.Orientation is null && !options.OrientationFromDsc;
        PageRotation OutputRotation(int number)
        {
            if (autoRotate)
            {
                var counts = interp.TextOrientationCounts;
                var best = 0;
                for (var k = 1; k < counts.Length; k++)
                {
                    if (counts[k] > counts[best])
                    {
                        best = k;
                    }
                }

                if (counts[best] > 0)
                {
                    return (PageRotation)best;
                }
            }

            return RotationForPage(number);
        }

        var overlaySaved = false;
        if (perPage)
        {
            // ページ単位の出力: showpage / copypage のたびに、範囲のページを 1 ファイルに保存する
            interp.PageCompleted += (_, e) =>
            {
                if (InRange(e.PageNumber))
                {
                    Save(PagePath(++outputNumber), partial: false, OutputRotation(e.PageNumber));
                }

                Array.Clear(interp.TextOrientationCounts);   // 文字の向きはページごとに数える
            };
        }
        else if (options.HasPageRange)
        {
            // 1 枚に描き重ねる出力: 範囲の手前のページは範囲の最初のページが始まるときに消し、範囲の最後のページで保存する
            interp.PageShown += number =>
            {
                if (number == options.FirstPage - 1)
                {
                    renderer.Erase();
                }

                if (number == options.LastPage && !overlaySaved)
                {
                    Save(PagePath(1), partial: false, OverlayRotation());
                    overlaySaved = true;
                }
            };
        }

        var exitCode = ExitOk;
        try
        {
            try
            {
                interp.Execute(source);
            }
            catch (PsException e)
            {
                // エラー時点までの描画結果は保存する（デバッグに役立つため）
                stderr.WriteLine($"error: {e.Message}");
                exitCode = ExitPostScriptError;
            }

            if (!perPage)
            {
                // 1 枚の画像: 全ページを描き重ねた結果を保存する（showpage は消去しない）。範囲があれば、範囲の最後のページで
                // 保存済みでなく、範囲の最初のページまで進んでいたとき（showpage の無い文書は全体を 1 ページ目とする）
                var reached = interp.PagesShown == 0 ? InRange(1) : options.FirstPage <= interp.PagesShown;
                if (!overlaySaved && reached)
                {
                    Save(PagePath(1), partial: exitCode != ExitOk, OverlayRotation());
                }
            }
            else if (exitCode != ExitOk)
            {
                // エラーで途中まで描いたページは、次の番号で保存する（そのページが範囲に入るとき）
                if (InRange(interp.PagesShown + 1))
                {
                    Save(PagePath(++outputNumber), partial: true, OutputRotation(interp.PagesShown + 1));
                }
            }
            else if (interp.PagesShown == 0 && InRange(1))
            {
                // showpage の無いファイル（EPS など）は、描いた内容を 1 ページ目として保存する。
                // 最後の showpage より後に描いたもの（出力されなかったページ）は PostScript と同じく捨てる
                Save(PagePath(++outputNumber), partial: false, OutputRotation(1));
            }

            if (pagesWritten == 0 && options.HasPageRange)
            {
                // Ghostscript と同じく、範囲にページが無くてもエラーにはしない
                stderr.WriteLine($"warning: no pages in the range {options.FirstPage}-{(options.LastPage == int.MaxValue ? "" : options.LastPage)} (the document has {Math.Max(interp.PagesShown, 1)} page(s))");
            }

            if (pdfDocument is not null)
            {
                pdfDocument.Close();
                stdout.WriteLine($"{PagePath(1)}: PDF {pdfDocument.PageCount} page(s)" + (exitCode != ExitOk ? " [partial: PostScript error]" : ""));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            pdfDocument?.Dispose();
            stderr.WriteLine($"error: cannot write output: {e.Message}");
            return ExitIoError;
        }

        return exitCode;
    }
}
