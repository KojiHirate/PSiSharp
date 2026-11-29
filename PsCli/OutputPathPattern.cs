using System.Globalization;
using System.Text;

namespace PsCli;

/// <summary>
/// 出力ファイル名のページ番号プレースホルダー。<c>{書式}</c> をページ番号（1 始まり）に置き換える。
/// 書式は .NET の数値書式文字列: <c>{D4}</c> / <c>{0000}</c> → <c>0001</c>、<c>{}</c> / <c>{D}</c> → <c>1</c>、<c>{D2}</c> → <c>01</c>。
/// 波かっこ自体は <c>{{</c> / <c>}}</c> で書く。プレースホルダーが 1 つも無ければ 1 枚の画像として出力する（従来どおり）。
/// </summary>
public sealed class OutputPathPattern
{
    // 文字列部分（Format = null）とプレースホルダー部分（Format = 書式）の並び
    private readonly IReadOnlyList<(string Text, string? Format)> parts;

    private OutputPathPattern(string pattern, IReadOnlyList<(string, string?)> parts)
    {
        Pattern = pattern;
        this.parts = parts;
    }

    public string Pattern { get; }

    /// <summary>ページ番号のプレースホルダーを含むか（含むならページごとに 1 ファイル）。</summary>
    public bool HasPagePlaceholder => parts.Any(p => p.Format is not null);

    /// <exception cref="CliUsageException">波かっこの対応が取れていない、または書式が不正。</exception>
    public static OutputPathPattern Parse(string pattern)
    {
        var parts = new List<(string, string?)>();
        var text = new StringBuilder();
        for (var k = 0; k < pattern.Length; k++)
        {
            var c = pattern[k];
            if (c == '{' && k + 1 < pattern.Length && pattern[k + 1] == '{')
            {
                text.Append('{');
                k++;
            }
            else if (c == '}' && k + 1 < pattern.Length && pattern[k + 1] == '}')
            {
                text.Append('}');
                k++;
            }
            else if (c == '{')
            {
                var end = pattern.IndexOf('}', k + 1);
                if (end < 0)
                {
                    throw new CliUsageException($"invalid output file name '{pattern}': missing '}}' (write '{{{{' for a literal '{{')");
                }

                var format = pattern[(k + 1)..end];
                ValidateFormat(pattern, format);
                parts.Add((text.ToString(), null));
                parts.Add(("", format));
                text.Clear();
                k = end;
            }
            else if (c == '}')
            {
                throw new CliUsageException($"invalid output file name '{pattern}': unmatched '}}' (write '}}}}' for a literal '}}')");
            }
            else
            {
                text.Append(c);
            }
        }

        parts.Add((text.ToString(), null));
        return new OutputPathPattern(pattern, parts);
    }

    /// <summary>ページ番号を埋め込んだファイル名。</summary>
    public string Format(int pageNumber)
    {
        var result = new StringBuilder();
        foreach (var (text, format) in parts)
        {
            result.Append(format is null ? text : pageNumber.ToString(format, CultureInfo.InvariantCulture));
        }

        return result.ToString();
    }

    private static void ValidateFormat(string pattern, string format)
    {
        string sample;
        try
        {
            sample = 1.ToString(format, CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            throw new CliUsageException($"invalid page number format '{{{format}}}' in '{pattern}' (examples: {{D4}}, {{0000}}, {{}})");
        }

        // ページ番号がファイル名として使えない文字になる書式（例: {C} の通貨記号は可、パス区切りや ':' は不可）を弾く
        if (sample.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || sample.Contains(':'))
        {
            throw new CliUsageException($"page number format '{{{format}}}' produces characters not allowed in file names");
        }
    }
}
