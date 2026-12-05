using PsCli;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>
/// --first-page / --last-page（出力するページの範囲）。Ghostscript の -dFirstPage / -dLastPage と同じく、範囲の外のページも解釈し、
/// ページ単位の出力のファイル名の番号は出力した順に 1 から。
/// 文書は 5 ページで、n ページ目は x = 20n − 15 から幅 10 の黒い四角を描く（ページ 100 × 100）。
/// </summary>
public sealed class PageRangeTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("psisharp-range").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private const string FivePages = "%!PS\n1 1 5 { dup 20 mul 15 sub 40 10 20 rectfill (page ) print == showpage } for (done) =\n";

    private (int Code, string Stdout, string Stderr) Run(string source, params string[] args)
    {
        var input = Path.Combine(directory, "in.ps");
        File.WriteAllText(input, source, System.Text.Encoding.Latin1);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = Converter.Run([input, .. args.Select(a => a.Replace("{dir}", directory))], stdout, stderr);
        return (code, stdout.ToString(), stderr.ToString());
    }

    /// <summary>画像に描かれているページの番号（四角がある位置から）。</summary>
    private int[] PagesIn(string file)
    {
        using var bitmap = SKBitmap.Decode(Path.Combine(directory, file));
        return Enumerable.Range(1, 5).Where(n => bitmap.GetPixel(20 * n - 10, 100 - 50) == SKColors.Black).ToArray();
    }

    private string[] PngFiles() =>
        Directory.GetFiles(directory, "*.png").Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;

    [Fact]
    public void PerPageOutputNumbersFromOne()
    {
        var (code, stdout, _) = Run(FivePages, "{dir}/p%d.png", "--width", "100", "--height", "100", "--first-page", "2", "--last-page", "4");
        Assert.Equal(0, code);
        Assert.Equal(["p1.png", "p2.png", "p3.png"], PngFiles());
        Assert.Equal([2], PagesIn("p1.png"));
        Assert.Equal([4], PagesIn("p3.png"));
        // 範囲の外のページも解釈する（print の出力も出る）
        Assert.Contains("page 1", stdout);
        Assert.Contains("page 5", stdout);
        Assert.Contains("done", stdout);
    }

    [Theory]
    [InlineData(new[] { "--last-page", "2" }, new[] { 1, 2 })]
    [InlineData(new[] { "--first-page", "2", "--last-page", "3" }, new[] { 2, 3 })]
    [InlineData(new[] { "--first-page", "4" }, new[] { 4, 5 })]
    [InlineData(new string[0], new[] { 1, 2, 3, 4, 5 })]
    public void SingleImageOverlaysOnlyTheRange(string[] range, int[] expected)
    {
        var (code, _, _) = Run(FivePages, ["{dir}/all.png", "--width", "100", "--height", "100", .. range]);
        Assert.Equal(0, code);
        Assert.Equal(expected, PagesIn("all.png"));
    }

    [Fact]
    public void NoPagesInRangeIsNotAnError()
    {
        // Ghostscript と同じく何も出力せずに正常終了する（警告は出す）
        var (code, _, stderr) = Run(FivePages, "{dir}/p%d.png", "--width", "100", "--height", "100", "--first-page", "9");
        Assert.Equal(0, code);
        Assert.Empty(PngFiles());
        Assert.Contains("no pages in the range", stderr);

        Run(FivePages, "{dir}/one.png", "--width", "100", "--height", "100", "--first-page", "6");
        Assert.Empty(PngFiles());
    }

    [Fact]
    public void DocumentWithoutShowpageIsPageOne()
    {
        const string eps = "%!PS\n10 40 10 20 rectfill\n";
        Assert.Equal(0, Run(eps, "{dir}/e%d.png", "--width", "100", "--height", "100", "--first-page", "1", "--last-page", "1").Code);
        Assert.Equal(["e1.png"], PngFiles());
        Run(eps, "{dir}/f%d.png", "--width", "100", "--height", "100", "--first-page", "2");
        Assert.Equal(["e1.png"], PngFiles());
    }

    [Fact]
    public void PartialPageOnErrorUsesTheNextNumber()
    {
        // 3 ページ目の途中でエラー: 範囲が 2〜3 なら 2 ページ目（p1）と途中までの 3 ページ目（p2）
        const string source = "%!PS\n1 1 2 { dup 20 mul 15 sub 40 10 20 rectfill pop showpage } for 45 40 10 20 rectfill nosuchoperator\n";
        var (code, stdout, _) = Run(source, "{dir}/p%d.png", "--width", "100", "--height", "100", "--first-page", "2", "--last-page", "3");
        Assert.Equal(Converter.ExitPostScriptError, code);
        Assert.Equal(["p1.png", "p2.png"], PngFiles());
        Assert.Contains("p2.png: 100x100 px (100x100 pt at 72 dpi) [partial", stdout);
    }

    [Theory]
    [InlineData("--first-page", "0")]
    [InlineData("--last-page", "-1")]
    [InlineData("--first-page", "abc")]
    [InlineData("--first-page", "1.5")]
    public void InvalidPageNumbers(string option, string value)
    {
        Assert.Throws<CliUsageException>(() => CliOptions.Parse(["a.ps", "b.png", option, value]));
    }

    [Fact]
    public void FirstAfterLastIsUsageError()
    {
        var (code, _, stderr) = Run(FivePages, "{dir}/x.png", "--first-page", "3", "--last-page", "2");
        Assert.Equal(Converter.ExitUsage, code);
        Assert.Contains("must not be after", stderr);
        var options = CliOptions.Parse(["a.ps", "b.png", "--first-page=2", "--last-page=2"]);
        Assert.Equal((2, 2, true), (options.FirstPage, options.LastPage, options.HasPageRange));
        Assert.False(CliOptions.Parse(["a.ps", "b.png"]).HasPageRange);
    }
}
