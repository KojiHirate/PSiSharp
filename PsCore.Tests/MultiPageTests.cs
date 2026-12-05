using PsCli;
using PsCore.Engine;
using PsCore.Graphics;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>ページ単位の出力（PageCompleted イベント・showpage / copypage の PLRM どおりの動作）。</summary>
public class PageOutputTests
{
    private static readonly SKColor Red = new(255, 0, 0);
    private static readonly SKColor Blue = new(0, 0, 255);

    /// <summary>各ページが出来上がった時点の (10,10) と (40,10)（PS 座標）の色を記録しながら実行する。</summary>
    private static (List<(int Page, bool IsCopy, SKColor Left, SKColor Right)> Pages, PsInterpreter Interp) Run(string source)
    {
        var renderer = new SkiaRenderer(50, 50);
        var interp = new PsInterpreter(renderer);
        var pages = new List<(int, bool, SKColor, SKColor)>();
        interp.PageCompleted += (_, e) =>
            pages.Add((e.PageNumber, e.IsCopy, e.Renderer.Bitmap.GetPixel(10, 40), e.Renderer.Bitmap.GetPixel(40, 40)));
        interp.Execute(source);
        return (pages, interp);
    }

    [Fact]
    public void ShowpageEmitsEachPageThenErasesIt()
    {
        var (pages, interp) = Run("""
            1 0 0 setrgbcolor 0 0 20 20 rectfill showpage
            0 0 1 setrgbcolor 30 0 20 20 rectfill showpage
            """);

        Assert.Equal(
            [(1, false, Red, SKColors.White), (2, false, SKColors.White, Blue)],
            pages);
        Assert.Equal(2, interp.PagesShown);
        // showpage の後はページが消去されている
        Assert.Equal(SKColors.White, interp.Renderer.Bitmap.GetPixel(40, 40));
    }

    [Fact]
    public void ShowpageResetsGraphicsState()
    {
        // PLRM: showpage は initgraphics も行う（色・CTM が初期状態に戻る）
        var (_, interp) = Run("1 0 0 setrgbcolor 10 10 translate 5 setlinewidth showpage");
        Assert.Equal(SKColors.Black, interp.Graphics.Color);
        Assert.Equal(1.0, interp.Graphics.LineWidth, precision: 4);
        Assert.Equal(interp.Renderer.DefaultMatrix, interp.Graphics.Ctm);
    }

    [Fact]
    public void CopypageEmitsWithoutErasing()
    {
        var (pages, _) = Run("""
            1 0 0 setrgbcolor 0 0 20 20 rectfill copypage
            0 0 1 setrgbcolor 30 0 20 20 rectfill showpage
            """);

        // 2 ページ目には 1 ページ目の内容も残っている。copypage は色などの状態も変えない
        Assert.Equal(
            [(1, true, Red, SKColors.White), (2, false, Red, Blue)],
            pages);
    }

    [Fact]
    public void WithoutSubscriberShowpageKeepsDrawingForSingleImage()
    {
        // ページ単位の出力をしない場合は従来どおり 1 枚に描き重ねる
        using var renderer = new SkiaRenderer(50, 50);
        using var interp = new PsInterpreter(renderer);
        interp.Execute("1 0 0 setrgbcolor 0 0 20 20 rectfill showpage 0 0 1 setrgbcolor 30 0 20 20 rectfill showpage copypage");

        Assert.Equal(3, interp.PagesShown);
        Assert.Equal(Red, renderer.Bitmap.GetPixel(10, 40));
        Assert.Equal(Blue, renderer.Bitmap.GetPixel(40, 40));
    }
}

public class OutputPathPatternTests
{
    [Theory]
    [InlineData("out%04d.png", 1, "out0001.png")]
    [InlineData("out%04d.png", 12345, "out12345.png")]   // 桁数を超えたらそのまま
    [InlineData("p%d.png", 3, "p3.png")]
    [InlineData("p-%02d.png", 7, "p-07.png")]
    [InlineData("p%4d.png", 7, "p   7.png")]             // 0 を付けなければ空白で埋める（C の printf・Ghostscript と同じ）
    [InlineData("p%00d.png", 7, "p7.png")]
    [InlineData("p%012d.png", 1, "p000000000001.png")]
    [InlineData("%02d/page%03d.png", 5, "05/page005.png")]
    [InlineData("a%%b%d.png", 3, "a%b3.png")]
    [InlineData("%%%d.png", 3, "%3.png")]
    [InlineData("{D4}%02d.png", 3, "{D4}03.png")]        // 波かっこは普通の文字
    public void PageNumberFormatsBecomePageNumbers(string pattern, int page, string expected)
    {
        var p = OutputPathPattern.Parse(pattern);
        Assert.True(p.HasPagePlaceholder);
        Assert.Equal(expected, p.Format(page));
    }

    [Theory]
    [InlineData("out.png", "out.png")]
    [InlineData("a%%b.png", "a%b.png")]
    [InlineData("out%%d.png", "out%d.png")]
    [InlineData("out{D4}.png", "out{D4}.png")]
    [InlineData("a}b{c.png", "a}b{c.png")]
    public void WithoutPageNumberOutputIsSingleFile(string pattern, string fileName)
    {
        var p = OutputPathPattern.Parse(pattern);
        Assert.False(p.HasPagePlaceholder);
        Assert.Equal(fileName, p.Format(1));
    }

    [Theory]
    [InlineData("out%.png")]
    [InlineData("out%04.png")]      // d を忘れた
    [InlineData("out%s.png")]
    [InlineData("out%-4d.png")]
    [InlineData("50% off.png")]
    [InlineData("out%D.png")]
    [InlineData("out%０4d.png")]     // 全角の数字
    [InlineData("out%")]
    [InlineData("out%%%")]
    [InlineData("out%099d.png")]    // 桁数が大きすぎる
    public void InvalidPatternsAreUsageErrors(string pattern)
    {
        var ex = Assert.Throws<CliUsageException>(() => OutputPathPattern.Parse(pattern));
        Assert.Contains("invalid output file name", ex.Message);
        Assert.Equal(Converter.ExitUsage, Converter.Run(["in.ps", pattern], new StringWriter(), new StringWriter()));
    }
}
public class MultiPageCliTests : IDisposable
{
    private static readonly SKColor Red = new(255, 0, 0);
    private static readonly SKColor Green = new(0, 255, 0);
    private static readonly SKColor Blue = new(0, 0, 255);

    private readonly string directory = Directory.CreateTempSubdirectory("psisharp-pages-").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private string Input(string body)
    {
        var path = Path.Combine(directory, "in.ps");
        File.WriteAllText(path, "%!PS\n%%BoundingBox: 0 0 50 50\n" + body);
        return path;
    }

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        return (Converter.Run(args, stdout, stderr), stdout.ToString(), stderr.ToString());
    }

    private string[] OutputFiles() =>
        Directory.GetFiles(directory, "*.png", SearchOption.AllDirectories).Select(Path.GetFileName).Order().ToArray()!;

    private SKColor CenterOf(string fileName)
    {
        using var png = SKBitmap.Decode(Path.Combine(directory, fileName));
        return png.GetPixel(25, 25);
    }

    private const string ThreePages = """
        1 0 0 setrgbcolor 0 0 50 50 rectfill showpage
        0 1 0 setrgbcolor 0 0 50 50 rectfill showpage
        0 0 1 setrgbcolor 0 0 50 50 rectfill showpage
        """;

    [Theory]
    [InlineData("page%04d.png", new[] { "page0001.png", "page0002.png", "page0003.png" })]
    [InlineData("p%d.png", new[] { "p1.png", "p2.png", "p3.png" })]
    public void WritesOneFilePerPage(string pattern, string[] expectedFiles)
    {
        var (code, stdout, stderr) = Run(Input(ThreePages), Path.Combine(directory, pattern));

        Assert.Equal(Converter.ExitOk, code);
        Assert.Equal("", stderr);
        Assert.Equal(expectedFiles, OutputFiles());
        Assert.Equal([Red, Green, Blue], expectedFiles.Select(CenterOf));
        Assert.Equal(3, stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);   // ファイルごとに 1 行
    }

    [Fact]
    public void FileWithoutShowpageIsWrittenAsPageOne()
    {
        // EPS など showpage の無いファイル
        var (code, _, _) = Run(Input("1 0 0 setrgbcolor 0 0 50 50 rectfill"), Path.Combine(directory, "page%04d.png"));
        Assert.Equal(Converter.ExitOk, code);
        Assert.Equal(["page0001.png"], OutputFiles());
        Assert.Equal(Red, CenterOf("page0001.png"));
    }

    [Fact]
    public void DrawingAfterLastShowpageIsDiscarded()
    {
        var (code, _, _) = Run(Input("1 0 0 setrgbcolor 0 0 50 50 rectfill showpage 0 0 1 setrgbcolor 0 0 50 50 rectfill"),
            Path.Combine(directory, "page%04d.png"));
        Assert.Equal(Converter.ExitOk, code);
        Assert.Equal(["page0001.png"], OutputFiles());
    }

    [Fact]
    public void CopypageWritesPageWithoutErasing()
    {
        var (code, _, _) = Run(Input("""
            1 0 0 setrgbcolor 0 0 25 50 rectfill copypage
            0 0 1 setrgbcolor 25 0 25 50 rectfill showpage
            """), Path.Combine(directory, "page%02d.png"));

        Assert.Equal(Converter.ExitOk, code);
        Assert.Equal(["page01.png", "page02.png"], OutputFiles());
        using var second = SKBitmap.Decode(Path.Combine(directory, "page02.png"));
        Assert.Equal(Red, second.GetPixel(10, 25));
        Assert.Equal(Blue, second.GetPixel(40, 25));
    }

    [Fact]
    public void ErrorMidDocumentKeepsFinishedPagesAndPartialPage()
    {
        var (code, stdout, stderr) = Run(Input("""
            1 0 0 setrgbcolor 0 0 50 50 rectfill showpage
            0 1 0 setrgbcolor 0 0 50 50 rectfill nosuchoperator
            """), Path.Combine(directory, "page%04d.png"));

        Assert.Equal(Converter.ExitPostScriptError, code);
        Assert.Contains("nosuchoperator", stderr);
        Assert.Equal(["page0001.png", "page0002.png"], OutputFiles());
        Assert.Equal(Green, CenterOf("page0002.png"));
        Assert.Contains("page0002.png", stdout.Split('\n').Single(l => l.Contains("partial")));
    }

    [Fact]
    public void PlaceholderCanCreateDirectories()
    {
        var (code, _, _) = Run(Input(ThreePages), Path.Combine(directory, "pages%02d", "out.png"));
        Assert.Equal(Converter.ExitOk, code);
        Assert.True(File.Exists(Path.Combine(directory, "pages03", "out.png")));
    }

    [Theory]
    [InlineData("100%%.png", "100%.png")]
    [InlineData("a{D4}.png", "a{D4}.png")]
    [InlineData("100%%.svg", "100%.svg")]
    [InlineData("100%%.pdf", "100%.pdf")]
    public void EscapedPercentIsWrittenAsOnePercent(string pattern, string fileName)
    {
        var (code, stdout, _) = Run(Input(ThreePages), Path.Combine(directory, pattern));
        Assert.Equal(Converter.ExitOk, code);
        Assert.True(File.Exists(Path.Combine(directory, fileName)));
        Assert.Contains(fileName + ":", stdout);
        Assert.DoesNotContain("%%", stdout);
        Assert.Equal(2, Directory.GetFiles(directory).Length);   // 入力と出力 1 つ
    }

    [Fact]
    public void WithoutPlaceholderAllPagesOverlayInOneFile()
    {
        // 従来どおり: 書式が無ければ 1 ファイル（showpage は消去しないので最後に描いた青が残る）
        var (code, _, _) = Run(Input(ThreePages), Path.Combine(directory, "single.png"));
        Assert.Equal(Converter.ExitOk, code);
        Assert.Equal(["single.png"], OutputFiles());
        Assert.Equal(Blue, CenterOf("single.png"));
    }
}
