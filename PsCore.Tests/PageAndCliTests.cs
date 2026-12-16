using PsCli;
using PsCore.Engine;
using PsCore.Graphics;
using PsCore.Lexer;
using SkiaSharp;

namespace PsCore.Tests;

public class PageOpsTests
{
    private const string EpsHeader = """
        %!PS-Adobe-3.0 EPSF-3.0
        %%BoundingBox: 0 0 100 100
        %%HiResBoundingBox: 0 0 100.0 100.0
        %%Title: (test) with % and { unbalanced
        %%Creator: PsCore.Tests
        %%EndComments
        %%BeginProlog
        %%EndProlog
        %%Page: 1 1

        """;

    [Fact]
    public void DscCommentsAreIgnoredAndShowpagePasses()
    {
        using var renderer = new SkiaRenderer(100, 100);
        using var interp = new PsInterpreter(renderer);
        interp.Execute(EpsHeader + "1 0 0 setrgbcolor 10 10 30 30 rectfill showpage\n%%Trailer\n%%EOF\n");

        Assert.Equal(0, interp.Operands.Count);
        Assert.Equal(1, interp.PagesShown);
        // showpage はページを消去しない
        Assert.Equal(new SKColor(255, 0, 0), renderer.Bitmap.GetPixel(20, 80));
    }

    [Fact]
    public void CopypageIsNoOpAndErasepageClears()
    {
        using var renderer = new SkiaRenderer(100, 100);
        using var interp = new PsInterpreter(renderer);

        interp.Execute("0 0 1 setrgbcolor 0 0 100 100 rectfill copypage");
        Assert.Equal(new SKColor(0, 0, 255), renderer.Bitmap.GetPixel(50, 50));

        interp.Execute("erasepage");
        Assert.Equal(SKColors.White, renderer.Bitmap.GetPixel(50, 50));
    }

    [Theory]
    [InlineData("%!PS\n%%BoundingBox: 10 20 110 220\n", 10, 20, 110, 220)]
    [InlineData("%!PS\r\n%%BoundingBox:   0 0 612 792  \r\n", 0, 0, 612, 792)]
    [InlineData("%%BoundingBox: 0 0 100 100\n%%HiResBoundingBox: 0.5 0.5 99.5 99.5\n", 0.5, 0.5, 99.5, 99.5)]
    [InlineData("%%BoundingBox: (atend)\n0 0 moveto\n%%Trailer\n%%BoundingBox: 5 5 55 65\n", 5, 5, 55, 65)]
    [InlineData("%%BoundingBox: 0 0 0 0\n%%BoundingBox: 1 2 3 4\n", 1, 2, 3, 4)]
    public void BoundingBoxIsParsed(string source, double llx, double lly, double urx, double ury)
    {
        Assert.Equal(new PsBoundingBox(llx, lly, urx, ury), DscComments.FindBoundingBox(source));
    }

    [Theory]
    [InlineData("%!PS\n1 2 add\n")]
    [InlineData("%%BoundingBox: (atend)\n")]
    [InlineData("%%BoundingBox: a b c d\n")]
    [InlineData("  %%BoundingBox: 0 0 10 10\n")]
    public void MissingOrInvalidBoundingBoxIsNull(string source)
    {
        Assert.Null(DscComments.FindBoundingBox(source));
    }

    [Fact]
    public void RendererOriginShiftsDefaultMatrix()
    {
        using var renderer = new SkiaRenderer(50, 50, originX: 100, originY: 200);
        using var interp = new PsInterpreter(renderer);
        interp.Execute("1 0 0 setrgbcolor 110 210 10 10 rectfill");

        // ユーザー空間 (115, 215) → ページ左下から (15, 15) → ピクセル (15, 35)
        Assert.Equal(new SKColor(255, 0, 0), renderer.Bitmap.GetPixel(15, 35));
        Assert.Equal(SKColors.White, renderer.Bitmap.GetPixel(30, 35));
    }
}

public class CliTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("psisharp-cli-").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private string WriteInput(string source)
    {
        var path = Path.Combine(directory, "input.ps");
        File.WriteAllText(path, source);
        return path;
    }

    private static (int ExitCode, string Out, string Err) RunCli(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = Converter.Run(args, stdout, stderr);
        return (code, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void ParsesPositionalArgumentsAndOptions()
    {
        var o = CliOptions.Parse(["in.ps", "out.png", "--width", "800", "--height=600", "--dpi", "144"]);
        Assert.Equal(("in.ps", "out.png", 800.0, 600.0, 144.0), (o.InputPath, o.OutputPath, o.Width, o.Height, o.Dpi));

        var defaults = CliOptions.Parse(["in.ps", "out.png"]);
        Assert.Null(defaults.Width);
        Assert.Null(defaults.Height);
        Assert.Equal(72, defaults.Dpi);

        Assert.True(CliOptions.Parse(["--help"]).ShowHelp);
    }

    /// <summary>値を取るオプションはすべて「--名前 値」でも「--名前=値」でも書ける（GUI などは 1 つの引数で渡せる）。</summary>
    [Fact]
    public void EveryOptionValueCanBeWrittenWithEquals()
    {
        var parent = Directory.CreateTempSubdirectory("psisharp-cli-").FullName;
        try
        {
            // 空白・日本語・= を含む値（最初の = だけで分ける）
            var dir = Directory.CreateDirectory(Path.Combine(parent, "a=b 日本語")).FullName;
            (string Name, string Value)[] values =
            [
                ("--width", "300.5"), ("--height", "400"), ("--dpi", "300"), ("--cidfmap", Path.Combine(dir, "cidfmap")), ("--cmap-dir", dir),
                ("--orientation", "seascape"), ("--first-page", "2"), ("--last-page", "5"), ("--output-encoding", "euc-jp"),
                ("--allow-file-read", dir), ("--allow-file-write", dir), ("--png-filter", "sub,up"), ("--png-zlib-level", "1"),
            ];
            var separate = CliOptions.Parse(["in.ps", "out.png", .. values.SelectMany(v => new[] { v.Name, v.Value })]);
            var joined = CliOptions.Parse([.. values.Select(v => $"{v.Name}={v.Value}"), "in.ps", "out.png"]);
            foreach (var o in new[] { separate, joined })
            {
                Assert.Equal(("in.ps", "out.png", 300.5, 400.0, 300.0), (o.InputPath, o.OutputPath, o.Width, o.Height, o.Dpi));
                Assert.Equal((2, 5, PsCore.Lexer.DscOrientation.Seascape), (o.FirstPage, o.LastPage, o.Orientation));
                Assert.Equal(Path.Combine(dir, "cidfmap"), o.CidFontMapPath);
                Assert.Equal(51932, o.OutputEncoding!.CodePage);
                Assert.Equal([dir], o.CMapDirectories);
                Assert.Equal([dir], o.FileReadDirectories);
                Assert.Equal([dir], o.FileWriteDirectories);
                Assert.Equal((SkiaSharp.SKPngEncoderFilterFlags.Sub | SkiaSharp.SKPngEncoderFilterFlags.Up, 1), (o.PngFilter, o.PngZLibLevel));
            }
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    [Theory]
    [InlineData("in.ps", "out.png", "--dpi=")]
    [InlineData("in.ps", "out.png", "--dpi=abc")]
    [InlineData("in.ps", "out.png", "--bogus=1")]
    [InlineData("in.ps")]
    [InlineData("in.ps", "out.png", "extra")]
    [InlineData("in.ps", "out.png", "--width")]
    [InlineData("in.ps", "out.png", "--width", "abc")]
    [InlineData("in.ps", "out.png", "--height", "-5")]
    [InlineData("in.ps", "out.png", "--bogus")]
    public void InvalidArgumentsAreRejected(params string[] args)
    {
        Assert.Throws<CliUsageException>(() => CliOptions.Parse(args));
        Assert.Equal(Converter.ExitUsage, RunCli(args).ExitCode);
    }

    [Fact]
    public void PageSizePriorityIsOptionsThenBoundingBoxThenA4()
    {
        var none = CliOptions.Parse(["a", "b"]);
        var width = CliOptions.Parse(["a", "b", "--width", "300"]);
        const string eps = "%%BoundingBox: 10 20 210 120\n";

        Assert.Equal(new Converter.PageSetup(595, 842, 0, 0), Converter.ResolvePage(none, "1 2 add"));
        Assert.Equal(new Converter.PageSetup(200, 100, 10, 20), Converter.ResolvePage(none, eps));
        Assert.Equal(new Converter.PageSetup(300, 100, 10, 20, Fixed: true), Converter.ResolvePage(width, eps));   // コマンドラインの大きさは setpagedevice で変えない
    }

    [Fact]
    public void ConvertsPostScriptFileToPng()
    {
        var input = WriteInput("""
            %!PS-Adobe-3.0 EPSF-3.0
            %%BoundingBox: 0 0 200 100
            %%EndComments
            0 0 1 setrgbcolor 0 0 100 100 rectfill
            /Helvetica findfont 20 scalefont setfont
            1 0 0 setrgbcolor 110 40 moveto (PS) show
            showpage
            %%EOF
            """);
        var output = Path.Combine(directory, "nested", "out.png");

        var (code, stdout, stderr) = RunCli(input, output);

        Assert.Equal(Converter.ExitOk, code);
        Assert.Equal("", stderr);
        Assert.Contains("200x100 px", stdout);
        using var png = SKBitmap.Decode(output);
        Assert.Equal((200, 100), (png.Width, png.Height));
        Assert.Equal(new SKColor(0, 0, 255), png.GetPixel(50, 50));
        Assert.Equal(SKColors.White, png.GetPixel(190, 10));
    }

    [Fact]
    public void DpiAndExplicitSizeControlOutputDimensions()
    {
        var input = WriteInput("%%BoundingBox: 0 0 50 50\n0 0 10 10 rectfill");
        var output = Path.Combine(directory, "out.png");

        Assert.Equal(Converter.ExitOk, RunCli(input, output, "--dpi", "144").ExitCode);
        using (var png = SKBitmap.Decode(output))
        {
            Assert.Equal((100, 100), (png.Width, png.Height));
        }

        Assert.Equal(Converter.ExitOk, RunCli(input, output, "--width", "80", "--height", "60").ExitCode);
        using (var png = SKBitmap.Decode(output))
        {
            Assert.Equal((80, 60), (png.Width, png.Height));
        }
    }

    [Fact]
    public void PostScriptErrorIsReportedAndPartialImageSaved()
    {
        var input = WriteInput("%%BoundingBox: 0 0 50 50\n0 0 0 setrgbcolor 0 0 20 20 rectfill nosuchoperator");
        var output = Path.Combine(directory, "partial.png");

        var (code, _, stderr) = RunCli(input, output);

        Assert.Equal(Converter.ExitPostScriptError, code);
        Assert.Contains("undefined", stderr);
        Assert.Contains("nosuchoperator", stderr);
        using var png = SKBitmap.Decode(output);
        Assert.Equal(new SKColor(0, 0, 0), png.GetPixel(10, 40));
    }

    [Fact]
    public void MissingInputIsIoError()
    {
        var (code, _, stderr) = RunCli(Path.Combine(directory, "missing.ps"), Path.Combine(directory, "x.png"));
        Assert.Equal(Converter.ExitIoError, code);
        Assert.Contains("cannot read", stderr);
    }
}
