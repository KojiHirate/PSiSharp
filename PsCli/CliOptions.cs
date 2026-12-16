using PsCore.Lexer;
using SkiaSharp;
using System.Globalization;
using System.Text;

namespace PsCli;

public sealed class CliUsageException(string message) : Exception(message);

/// <summary>コマンドライン引数: <c>input.ps output.png [--width W] [--height H] [--dpi D] [--cidfmap FILE] [--output-encoding NAME]</c></summary>
public sealed record CliOptions(string InputPath, string OutputPath, double? Width, double? Height, double Dpi)
{
    public const string Usage = """
        Usage: psicli <input.ps> <output.png|output.svg|output.pdf> [--width <pt>] [--height <pt>] [--dpi <dpi>] [--cidfmap <file>] [--cmap-dir <dir>]...
                     [--orientation portrait|landscape|seascape|upside-down|auto] [--first-page <n>] [--last-page <n>]
                     [--pdf-text] [--png-filter <filters>] [--png-zlib-level <0-9>] [--output-encoding <name>]
                     [--allow-file-read <dir>]... [--allow-file-write <dir>]...
               psicli --help | --license | --license-text

          出力ファイルの拡張子が .svg なら SVG、.pdf なら PDF（どちらもベクター。文字はグリフの輪郭として出力）、それ以外は PNG。
          PDF は全ページを 1 つのファイルに 1 ページずつ書く（showpage ごとに 1 ページ）。

          <output.png> に %d / %04d などページ番号の書式を書くと、1 ページごとに 1 ファイルを出力する（Ghostscript と同じ書き方。
          例: page%04d.png → page0001.png, page0002.png, ...。%d は桁揃えなし）。% そのものは %% と書く
          （バッチファイルの中では、どの % も 2 つ重ねて書く: page%%04d.png）。
          書式が無ければ全ページを 1 枚に描き重ねて出力する（PDF は全ページを 1 つのファイルに）。

          値を取るオプションは「--dpi 300」でも「--dpi=300」でもよい（= の前後に空白は入れない）。オプションはファイル名の前にも後にも書ける。

          --width, --height  ページサイズ（pt, 1pt = 1/72 inch）。省略時は DSC コメントから決める（EPS は %%BoundingBox、
                             それ以外は %%DocumentMedia / %%DocumentPaperSizes / %%PaperSize の用紙、無ければ %%BoundingBox）。
                             どれも無ければ A4 (595x842)。EPS 以外は、プログラムの setpagedevice の /PageSize（statusdict の
                             a4 / letter なども）があればその大きさになる（ページごとに違ってよい）。--width / --height と
                             EPS の %%BoundingBox で決めた大きさは変えない。
          --orientation      出力を回す。省略時と portrait は回さない（Ghostscript と同じく DSC の %%Orientation は使わない）。
                             landscape（時計回りに 90°）/ seascape（反時計回りに 90°）/ upside-down（180°）は全ページを回す。
                             auto はページごとの %%PageOrientation、無ければ %%Orientation に従い、縦長のページだけを回す。
                             プログラムの setpagedevice の /Orientation（1〜3）でも回し、--orientation と両方あれば合わせて回す。
                             PDF は指定が無ければ、ページごとに最も多い文字の向きが正立するように回す（Ghostscript の pdfwrite
                             と同じ自動回転。文字の無いページは回さない）。--orientation を指定すると自動では回さない。
          --first-page,      出力するページの範囲（1 始まり。どちらかだけでもよい）。範囲の外のページも解釈はする（print の
          --last-page        出力などもそのまま）。ページ単位の出力のファイル名の番号は、出力した順に 1 から（Ghostscript の
                             -dFirstPage / -dLastPage と同じ）。1 枚に描き重ねる出力では範囲のページだけを重ねる。
                             範囲にページが無ければ何も出力しない。
          --pdf-text         PDF の文字を輪郭ではなく文字のまま書く（フォントは使った字だけを埋め込む）。ファイルは小さく
                             なり、文字を検索・コピーできる。ただし字形は出力した環境のフォントのもの、PostScript に埋め込まれた
                             フォント（Type 1 / Type 3 / CFF など）の文字は輪郭のまま。文字の取り出しは完全ではない（同じ字形の別の
                             文字になることがある）。PDF 以外の出力では使わない。
          --dpi              PNG の出力解像度（既定 72 = 1pt あたり 1px）。SVG では使わない。
          --png-filter       PNG の行のフィルター。none（フィルターなし。速い）/ sub / up / avg / paeth /
                             all。「sub,up」のようにコンマで区切って複数を指定すると、その中から行ごとに選ぶ。
                             省略時は SkiaSharp の既定（all）。PNG 以外の出力では使わない。
          --png-zlib-level   PNG の zlib の圧縮レベル 0〜9（1 は速いが大きい、9 は遅いが小さい、0 は圧縮しない）。
                             省略時は SkiaSharp の既定（6）。PNG 以外の出力では使わない。
          --cidfmap          日本語 CIDFont 名と実体フォントの対応表（既定は環境変数 PSISHARP_CIDFMAP か実行ファイルの隣の cidfmap）。
          --cmap-dir         CMap リソースのファイル（ファイル名 = CMap 名）を探すディレクトリ（複数指定可）。埋め込みの CID フォントを
                             90ms-RKSJ-H などの標準の CMap で使う PostScript に要る（Adobe の cmap-resources・Ghostscript の
                             Resource/CMap など）。環境変数 PSISHARP_CMAPDIR と実行ファイルの隣の CMap ディレクトリも探す。
          --output-encoding  print / = / == などが標準出力に書く文字列（バイト列）の文字コード。
                             shift_jis（sjis, cp932）, euc-jp, utf-8, utf-16be, latin1 など（既定 latin1 = 1 バイト 1 文字）。
          --allow-file-read  PostScript の file / run / status などで読めるディレクトリ（その下も含む。複数指定可）。
          --allow-file-write 書き込み・deletefile・renamefile もできるディレクトリ（読み取りも許可。複数指定可）。
                             既定ではディスク上のファイルは読み書きできない（invalidfileaccess）。%stdout などは常に使える。
          --license          PSiSharp のライセンス（Apache License 2.0）と、使っている NuGet パッケージのライセンスの一覧を表示する。
          --license-text     ライセンスの全文（Apache License 2.0・MIT・ネイティブライブラリの第三者の告知）を表示する。
        """;

    public bool ShowHelp { get; init; }

    /// <summary>--license（ライセンスの一覧）。</summary>
    public bool ShowLicense { get; init; }

    /// <summary>--license-text（ライセンスの全文）。</summary>
    public bool ShowLicenseText { get; init; }

    /// <summary>出力ファイル名（ページ番号の書式 <c>%04d</c> などを含められる）。</summary>
    public OutputPathPattern OutputPattern { get; init; } = OutputPathPattern.Parse("out.png");

    /// <summary>--first-page（出力する最初のページ。1 始まり。既定 1）。</summary>
    public int FirstPage { get; init; } = 1;

    /// <summary>--last-page（出力する最後のページ。既定は最後まで = int.MaxValue）。</summary>
    public int LastPage { get; init; } = int.MaxValue;

    /// <summary>ページの範囲を指定したか。</summary>
    public bool HasPageRange => FirstPage != 1 || LastPage != int.MaxValue;

    /// <summary>--orientation の向き（null = 指定なしか auto）。指定すると全ページをその向きで出力する。</summary>
    public DscOrientation? Orientation { get; init; }

    /// <summary>--orientation auto: DSC の %%PageOrientation / %%Orientation に従って回す（指定しなければ DSC では回さない）。</summary>
    public bool OrientationFromDsc { get; init; }

    /// <summary>--pdf-text: PDF の文字を輪郭ではなく文字のまま書く（使った字だけのフォントを埋め込む）。</summary>
    public bool PdfText { get; init; }

    /// <summary>--png-filter: PNG の行のフィルター（null = SkiaSharp の既定）。</summary>
    public SKPngEncoderFilterFlags? PngFilter { get; init; }

    /// <summary>--png-zlib-level: PNG の zlib の圧縮レベル 0〜9（null = SkiaSharp の既定）。</summary>
    public int? PngZLibLevel { get; init; }

    /// <summary>--cidfmap で指定された cidfmap のパス（省略時は null）。</summary>
    public string? CidFontMapPath { get; init; }

    /// <summary>--output-encoding で指定された、PostScript の出力（print など）の文字コード（省略時は null = Latin-1）。</summary>
    public Encoding? OutputEncoding { get; init; }

    /// <summary>--cmap-dir で指定した CMap のディレクトリ。</summary>
    public IReadOnlyList<string> CMapDirectories { get; init; } = [];

    /// <summary>--allow-file-read で読み取りを許可したディレクトリ。</summary>
    public IReadOnlyList<string> FileReadDirectories { get; init; } = [];

    /// <summary>--allow-file-write で読み書きを許可したディレクトリ。</summary>
    public IReadOnlyList<string> FileWriteDirectories { get; init; } = [];

    public static CliOptions Parse(IReadOnlyList<string> args)
    {
        var positional = new List<string>();
        double? width = null;
        double? height = null;
        double dpi = 72;
        string? cidfmap = null;
        Encoding? outputEncoding = null;
        DscOrientation? forcedOrientation = null;
        var orientationFromDsc = false;
        var firstPage = 1;
        var lastPage = int.MaxValue;
        var readDirectories = new List<string>();
        var writeDirectories = new List<string>();
        var cmapDirectories = new List<string>();
        var help = false;
        var pdfText = false;
        SKPngEncoderFilterFlags? pngFilter = null;
        int? pngZLibLevel = null;
        var license = false;
        var licenseText = false;

        for (var k = 0; k < args.Count; k++)
        {
            var arg = args[k];
            var (name, inlineValue) = SplitOption(arg);
            switch (name)
            {
                case "-h" or "--help" or "/?":
                    help = true;
                    break;
                case "--width" or "-w":
                    width = ParsePositive(name, inlineValue ?? NextValue(args, ref k, name));
                    break;
                case "--height":
                    height = ParsePositive(name, inlineValue ?? NextValue(args, ref k, name));
                    break;
                case "--dpi":
                    dpi = ParsePositive(name, inlineValue ?? NextValue(args, ref k, name));
                    break;
                case "--cidfmap":
                    cidfmap = inlineValue ?? NextValue(args, ref k, name);
                    break;
                case "--output-encoding":
                    outputEncoding = ParseEncoding(name, inlineValue ?? NextValue(args, ref k, name));
                    break;
                case "--orientation":
                    var orientation = inlineValue ?? NextValue(args, ref k, name);
                    orientationFromDsc = orientation.Equals("auto", StringComparison.OrdinalIgnoreCase);
                    forcedOrientation = orientationFromDsc
                        ? null
                        : DscComments.ParseOrientation(orientation)
                            ?? throw new CliUsageException($"invalid value for {name}: '{orientation}' (portrait, landscape, seascape, upside-down or auto)");
                    break;
                case "--first-page":
                    firstPage = ParsePage(name, inlineValue ?? NextValue(args, ref k, name));
                    break;
                case "--last-page":
                    lastPage = ParsePage(name, inlineValue ?? NextValue(args, ref k, name));
                    break;
                case "--license":
                    license = inlineValue is null ? true : throw new CliUsageException($"{name} takes no value");
                    break;
                case "--license-text":
                    licenseText = inlineValue is null ? true : throw new CliUsageException($"{name} takes no value");
                    break;
                case "--pdf-text":
                    pdfText = inlineValue is null ? true : throw new CliUsageException($"{name} takes no value");
                    break;
                case "--png-filter":
                    pngFilter = ParsePngFilter(name, inlineValue ?? NextValue(args, ref k, name));
                    break;
                case "--png-zlib-level":
                    pngZLibLevel = ParseZLibLevel(name, inlineValue ?? NextValue(args, ref k, name));
                    break;
                case "--cmap-dir":
                    cmapDirectories.Add(ParseDirectory(name, inlineValue ?? NextValue(args, ref k, name)));
                    break;
                case "--allow-file-read":
                    readDirectories.Add(ParseDirectory(name, inlineValue ?? NextValue(args, ref k, name)));
                    break;
                case "--allow-file-write":
                    writeDirectories.Add(ParseDirectory(name, inlineValue ?? NextValue(args, ref k, name)));
                    break;
                default:
                    if (arg.StartsWith("--", StringComparison.Ordinal))
                    {
                        throw new CliUsageException($"unknown option: {arg}");
                    }

                    positional.Add(arg);
                    break;
            }
        }

        if (help)
        {
            return new CliOptions("", "", width, height, dpi) { ShowHelp = true, CidFontMapPath = cidfmap, OutputEncoding = outputEncoding };
        }

        if (license || licenseText)
        {
            return new CliOptions("", "", width, height, dpi) { ShowLicense = license, ShowLicenseText = licenseText };
        }

        if (firstPage > lastPage)
        {
            throw new CliUsageException($"--first-page ({firstPage}) must not be after --last-page ({lastPage})");
        }

        if (positional.Count != 2)
        {
            throw new CliUsageException("expected exactly two arguments: <input.ps> <output.png>");
        }

        return new CliOptions(positional[0], positional[1], width, height, dpi)
        {
            CidFontMapPath = cidfmap,
            OutputEncoding = outputEncoding,
            Orientation = forcedOrientation,
            OrientationFromDsc = orientationFromDsc,
            PdfText = pdfText,
            PngFilter = pngFilter,
            PngZLibLevel = pngZLibLevel,
            FirstPage = firstPage,
            LastPage = lastPage,
            OutputPattern = OutputPathPattern.Parse(positional[1]),
            FileReadDirectories = readDirectories,
            FileWriteDirectories = writeDirectories,
            CMapDirectories = cmapDirectories,
        };
    }

    /// <summary>ページ番号（1 以上の整数）。</summary>
    private static int ParsePage(string name, string value) =>
        int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var page) && page >= 1
            ? page
            : throw new CliUsageException($"invalid value for {name}: '{value}' (a page number, 1 or more)");

    /// <summary>--png-filter の値: none / sub / up / avg / paeth / all をコンマで区切って並べたもの（大文字小文字は区別しない）。</summary>
    public static SKPngEncoderFilterFlags ParsePngFilter(string name, string value)
    {
        var flags = SKPngEncoderFilterFlags.NoFilters;
        var parts = value.Split(',');
        foreach (var part in parts)
        {
            flags |= part.Trim().ToLowerInvariant() switch
            {
                "none" => SKPngEncoderFilterFlags.None,
                "sub" => SKPngEncoderFilterFlags.Sub,
                "up" => SKPngEncoderFilterFlags.Up,
                "avg" or "average" => SKPngEncoderFilterFlags.Avg,
                "paeth" => SKPngEncoderFilterFlags.Paeth,
                "all" => SKPngEncoderFilterFlags.AllFilters,
                _ => throw new CliUsageException($"invalid value for {name}: '{value}' (none, sub, up, avg, paeth or all; several separated by commas)"),
            };
        }

        return flags;
    }

    /// <summary>--png-zlib-level の値（0〜9 の整数）。</summary>
    private static int ParseZLibLevel(string name, string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var level) && level <= 9
            ? level
            : throw new CliUsageException($"invalid value for {name}: '{value}' (an integer from 0 to 9)");

    /// <summary>許可するディレクトリ（存在すること。絶対パスにする）。</summary>
    private static string ParseDirectory(string name, string value)
    {
        string full;
        try
        {
            full = Path.GetFullPath(value);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new CliUsageException($"invalid value for {name}: '{value}'");
        }

        return Directory.Exists(full) ? full : throw new CliUsageException($"invalid value for {name}: directory '{value}' does not exist");
    }

    private static (string Name, string? Value) SplitOption(string arg)
    {
        var eq = arg.IndexOf('=');
        return arg.StartsWith("--", StringComparison.Ordinal) && eq > 0 ? (arg[..eq], arg[(eq + 1)..]) : (arg, null);
    }

    private static string NextValue(IReadOnlyList<string> args, ref int k, string name) =>
        ++k < args.Count ? args[k] : throw new CliUsageException($"missing value for {name}");

    /// <summary>
    /// 文字コード名（.NET の名前・コードページ番号。大文字小文字は区別しない）を解決する。
    /// Shift_JIS は PostScript の RKSJ と同じく Windows 拡張を含む CP932 にする。
    /// </summary>
    public static Encoding ParseEncoding(string name, string value)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var key = value.Trim().ToLowerInvariant();
        try
        {
            return key switch
            {
                "sjis" or "shift_jis" or "shift-jis" or "cp932" or "windows-31j" or "ms932" => Encoding.GetEncoding(932),
                "eucjp" or "euc_jp" => Encoding.GetEncoding("euc-jp"),
                "utf8" => Encoding.UTF8,
                "utf16be" or "ucs2" => Encoding.BigEndianUnicode,
                "latin1" or "latin-1" => Encoding.Latin1,
                _ when int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var codePage) => Encoding.GetEncoding(codePage),
                _ => Encoding.GetEncoding(key),
            };
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            throw new CliUsageException($"invalid value for {name}: unknown encoding '{value}'");
        }
    }

    private static double ParsePositive(string name, string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0
            ? v
            : throw new CliUsageException($"invalid value for {name}: '{value}' (must be a positive number)");
}
