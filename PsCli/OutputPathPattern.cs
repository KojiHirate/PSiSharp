using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PsCli;

/// <summary>
/// 出力ファイル名のページ番号の書式。Ghostscript の <c>-sOutputFile</c> と同じ C の printf 風の書き方で、ページ番号（1 始まり）に置き換える:
/// <c>%d</c> → <c>1</c>、<c>%04d</c> → <c>0001</c>（0 で埋める）、<c>%4d</c> → 空白で埋める。<c>%</c> そのものは <c>%%</c>。
/// それ以外の <c>%</c> は引数エラー（書き間違いで全ページが同じファイルに上書きされないように。Ghostscript でも開けない）。
/// 書式が 1 つも無ければ 1 枚の画像として出力する。波かっこなどほかの文字はそのまま。
/// </summary>
public sealed partial class OutputPathPattern
{
    private const int MaxWidth = 20;

    // 文字列部分（Format = null）とページ番号の部分（Format）の並び
    private readonly IReadOnlyList<(string Text, PageFormat? Format)> parts;

    private OutputPathPattern(string pattern, IReadOnlyList<(string, PageFormat?)> parts)
    {
        Pattern = pattern;
        this.parts = parts;
    }

    /// <summary>コマンドラインに書かれたままの出力ファイル名（<c>%%</c> も 2 文字のまま）。</summary>
    public string Pattern { get; }

    /// <summary>ページ番号の書式を含むか（含むならページごとに 1 ファイル）。</summary>
    public bool HasPagePlaceholder => parts.Any(p => p.Format is not null);

    /// <exception cref="CliUsageException">ページ番号の書式でも <c>%%</c> でもない <c>%</c> がある。</exception>
    public static OutputPathPattern Parse(string pattern)
    {
        var parts = new List<(string, PageFormat?)>();
        var text = new StringBuilder();
        for (var k = 0; k < pattern.Length; k++)
        {
            if (pattern[k] != '%')
            {
                text.Append(pattern[k]);
            }
            else if (k + 1 < pattern.Length && pattern[k + 1] == '%')
            {
                text.Append('%');
                k++;
            }
            else
            {
                var match = PageNumberPattern().Match(pattern, k);
                if (!match.Success)
                {
                    throw new CliUsageException(
                        $"invalid output file name '{pattern}': '%' must start a page number format (%d, %04d) or be written as '%%'");
                }

                var width = match.Groups["width"].Value is { Length: > 0 } digits ? int.Parse(digits, CultureInfo.InvariantCulture) : 0;
                if (width > MaxWidth)
                {
                    throw new CliUsageException($"invalid output file name '{pattern}': the page number width must not exceed {MaxWidth}");
                }

                parts.Add((text.ToString(), null));
                parts.Add(("", new PageFormat(width, ZeroPad: match.Groups["zero"].Length > 0)));
                text.Clear();
                k += match.Length - 1;
            }
        }

        parts.Add((text.ToString(), null));
        return new OutputPathPattern(pattern, parts);
    }

    /// <summary>ページ番号を埋め込んだファイル名（書式が無ければ、どのページでも同じ）。</summary>
    public string Format(int pageNumber)
    {
        var result = new StringBuilder();
        foreach (var (text, format) in parts)
        {
            result.Append(format is null ? text : format.Apply(pageNumber));
        }

        return result.ToString();
    }

    private sealed record PageFormat(int Width, bool ZeroPad)
    {
        public string Apply(int pageNumber) =>
            pageNumber.ToString(CultureInfo.InvariantCulture).PadLeft(Width, ZeroPad ? '0' : ' ');
    }

    [GeneratedRegex(@"\G%(?<zero>0*)(?<width>[0-9]{0,9})d")]
    private static partial Regex PageNumberPattern();
}
