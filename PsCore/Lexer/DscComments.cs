using System.Globalization;
using System.Text.RegularExpressions;

namespace PsCore.Lexer;

/// <summary>ページサイズの指定（pt）。</summary>
public readonly record struct PsBoundingBox(double Llx, double Lly, double Urx, double Ury)
{
    public double Width => Urx - Llx;
    public double Height => Ury - Lly;
}

/// <summary>
/// DSC の <c>%%Orientation:</c> / <c>%%PageOrientation:</c>。ページの内容を正しい向きで見るための回し方:
/// Landscape は時計回りに 90°、Seascape は反時計回りに 90°、UpsideDown は 180°。
/// </summary>
public enum DscOrientation
{
    Portrait,
    Landscape,
    Seascape,
    UpsideDown,
}

/// <summary>ページごとの向き（<see cref="DscComments.FindPageOrientations"/>）。</summary>
/// <param name="Default">最初の <c>%%Page:</c> より前（<c>%%BeginDefaults</c> など）の <c>%%PageOrientation:</c>。</param>
/// <param name="Pages"><c>%%Page:</c> の順に、そのページの <c>%%PageOrientation:</c>（無ければ null）。</param>
public sealed record DscPageOrientations(DscOrientation? Default, IReadOnlyList<DscOrientation?> Pages);

/// <summary>
/// DSC（Document Structuring Conventions）コメントの読み取り。
/// DSC コメントは PostScript としては単なる <c>%</c> コメントで、実行時は字句解析器が読み飛ばす。
/// ここではレンダリング前のページサイズ決定などに使う情報だけを取り出す。
/// </summary>
public static partial class DscComments
{
    /// <summary>
    /// <c>%%HiResBoundingBox:</c> があればそれを、なければ <c>%%BoundingBox:</c> を返す。
    /// <c>(atend)</c> の場合は後方（トレーラ）に現れる値を使う。幅・高さが 0 以下のものは無視する。
    /// </summary>
    public static PsBoundingBox? FindBoundingBox(string source) =>
        FindFirstValid(source, HiResBoundingBoxPattern()) ?? FindFirstValid(source, BoundingBoxPattern());

    private static PsBoundingBox? FindFirstValid(string source, Regex pattern)
    {
        // 数値として解釈できる最初の値を採用する（(atend) のヘッダは読み飛ばされ、トレーラの値が使われる）
        foreach (Match m in pattern.Matches(source))
        {
            var parts = m.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 4)
            {
                continue;
            }

            var values = new double[4];
            var ok = true;
            for (var k = 0; k < 4 && ok; k++)
            {
                ok = double.TryParse(parts[k], NumberStyles.Float, CultureInfo.InvariantCulture, out values[k]);
            }

            if (ok)
            {
                var box = new PsBoundingBox(values[0], values[1], values[2], values[3]);
                if (box.Width > 0 && box.Height > 0)
                {
                    return box;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// 文書の用紙の大きさ（pt、縦長の向き＝幅 ≤ 高さとは限らず書かれたとおり）。次の順に探す:
    /// <c>%%DocumentMedia:</c>（名前 幅 高さ … の最初の用紙。大きさが数値で書かれている）、
    /// <c>%%DocumentPaperSizes:</c>（用紙名。最初のもの）、<c>%%PaperSize:</c>（DSC 2.1 の用紙名）。
    /// 用紙名は <see cref="PaperSizes"/>（大文字小文字は区別しない）。わからなければ null。
    /// </summary>
    public static (double Width, double Height)? FindPaperSize(string source)
    {
        foreach (Match m in DocumentMediaPattern().Matches(source))
        {
            var parts = m.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 3
                && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var w)
                && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var h)
                && w > 0 && h > 0)
            {
                return (w, h);
            }
        }

        foreach (var pattern in new[] { DocumentPaperSizesPattern(), PaperSizePattern() })
        {
            foreach (Match m in pattern.Matches(source))
            {
                var name = m.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (name is not null && PaperSizes.TryGetValue(name, out var size))
                {
                    return size;
                }
            }
        }

        return null;
    }

    /// <summary><c>%%Orientation:</c>（<c>(atend)</c> ならトレーラの値）。無ければ null。</summary>
    public static DscOrientation? FindOrientation(string source)
    {
        foreach (Match m in OrientationPattern().Matches(source))
        {
            if (ParseOrientation(m.Groups[1].Value) is { } orientation)
            {
                return orientation;
            }
        }

        return null;
    }

    /// <summary>向きの値（Portrait / Landscape / Seascape / Upside-Down。大文字小文字は区別しない）。</summary>
    public static DscOrientation? ParseOrientation(string value) => value.Trim().ToLowerInvariant() switch
    {
        "portrait" => DscOrientation.Portrait,
        "landscape" => DscOrientation.Landscape,
        "seascape" => DscOrientation.Seascape,
        "upside-down" or "upsidedown" => DscOrientation.UpsideDown,
        _ => null,
    };

    /// <summary>
    /// ページごとの <c>%%PageOrientation:</c>。<c>%%Page:</c> で区切った各ページの最初の値と、最初のページより前の値（既定）。
    /// 埋め込まれた文書（<c>%%BeginDocument</c> 〜 <c>%%EndDocument</c>）の中のコメントは見ない。
    /// </summary>
    public static DscPageOrientations FindPageOrientations(string source)
    {
        DscOrientation? defaultOrientation = null;
        var pages = new List<DscOrientation?>();
        var embedded = 0;
        foreach (var rawLine in source.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (!line.StartsWith("%%", StringComparison.Ordinal))
            {
                continue;
            }

            if (line.StartsWith("%%BeginDocument", StringComparison.Ordinal))
            {
                embedded++;
            }
            else if (line.StartsWith("%%EndDocument", StringComparison.Ordinal))
            {
                embedded = Math.Max(0, embedded - 1);
            }
            else if (embedded > 0)
            {
                continue;
            }
            else if (line.StartsWith("%%Page:", StringComparison.Ordinal))
            {
                pages.Add(null);
            }
            else if (line.StartsWith("%%PageOrientation:", StringComparison.Ordinal)
                && ParseOrientation(line["%%PageOrientation:".Length..]) is { } orientation)
            {
                if (pages.Count == 0)
                {
                    defaultOrientation ??= orientation;
                }
                else
                {
                    pages[^1] ??= orientation;
                }
            }
        }

        return new DscPageOrientations(defaultOrientation, pages);
    }

    /// <summary>EPS（1 行目が <c>%!PS-Adobe-x.x EPSF-x.x</c>）か。EPS は %%BoundingBox がページの大きさになる。</summary>
    public static bool IsEps(string source)
    {
        var end = source.IndexOfAny(['\r', '\n']);
        var first = end < 0 ? source : source[..end];
        return first.StartsWith("%!", StringComparison.Ordinal) && first.Contains("EPSF", StringComparison.Ordinal);
    }

    /// <summary>
    /// 用紙名 → 大きさ（pt、幅 × 高さ。Ghostscript の用紙名に合わせる）。b0〜b6 は ISO B 列、jisb0〜jisb6 は JIS B 列。
    /// </summary>
    public static IReadOnlyDictionary<string, (double Width, double Height)> PaperSizes { get; } =
        new Dictionary<string, (double, double)>(StringComparer.OrdinalIgnoreCase)
        {
            ["letter"] = (612, 792), ["lettersmall"] = (612, 792), ["legal"] = (612, 1008), ["ledger"] = (1224, 792),
            ["tabloid"] = (792, 1224), ["11x17"] = (792, 1224), ["executive"] = (522, 756), ["statement"] = (396, 612),
            ["halfletter"] = (396, 612), ["folio"] = (612, 936), ["quarto"] = (610, 780), ["10x14"] = (720, 1008), ["note"] = (540, 720),
            ["a0"] = (2384, 3370), ["a1"] = (1684, 2384), ["a2"] = (1191, 1684), ["a3"] = (842, 1191), ["a4"] = (595, 842),
            ["a4small"] = (595, 842), ["a5"] = (420, 595), ["a6"] = (298, 420), ["a7"] = (210, 298), ["a8"] = (147, 210),
            ["a9"] = (105, 147), ["a10"] = (74, 105),
            ["b0"] = (2835, 4008), ["b1"] = (2004, 2835), ["b2"] = (1417, 2004), ["b3"] = (1001, 1417), ["b4"] = (709, 1001),
            ["b5"] = (499, 709), ["b6"] = (354, 499),
            ["jisb0"] = (2920, 4127), ["jisb1"] = (2064, 2920), ["jisb2"] = (1460, 2064), ["jisb3"] = (1032, 1460),
            ["jisb4"] = (729, 1032), ["jisb5"] = (516, 729), ["jisb6"] = (363, 516),
            ["c5"] = (459, 649), ["dl"] = (312, 624), ["com10"] = (297, 684), ["monarch"] = (279, 540), ["hagaki"] = (283, 420),
        };

    [GeneratedRegex(@"^%%DocumentMedia:[ \t]*(.*?)[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex DocumentMediaPattern();

    [GeneratedRegex(@"^%%DocumentPaperSizes:[ \t]*(.*?)[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex DocumentPaperSizesPattern();

    [GeneratedRegex(@"^%%PaperSize:[ \t]*(.*?)[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex PaperSizePattern();

    [GeneratedRegex(@"^%%Orientation:[ \t]*(.*?)[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex OrientationPattern();

    [GeneratedRegex(@"^%%BoundingBox:[ \t]*(.*?)[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex BoundingBoxPattern();

    [GeneratedRegex(@"^%%HiResBoundingBox:[ \t]*(.*?)[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex HiResBoundingBoxPattern();
}
