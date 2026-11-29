using System.Xml.Linq;
using PsCli;
using PsCore.Engine;
using PsCore.Graphics;
using PsCore.Lexer;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>DSC の用紙（%%DocumentMedia / %%DocumentPaperSizes / %%PaperSize）と向き（%%Orientation）、横向きの出力。</summary>
public sealed class DscPageTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "psisharp-dsc-" + Guid.NewGuid().ToString("N"));

    public DscPageTests() => Directory.CreateDirectory(directory);

    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Theory]
    [InlineData("%%DocumentPaperSizes: a4\n", 595, 842)]
    [InlineData("%%DocumentPaperSizes: Letter Legal\n", 612, 792)]          // 最初の用紙。大文字小文字は区別しない
    [InlineData("%%DocumentPaperSizes: jisb5\n", 516, 729)]
    [InlineData("%%DocumentPaperSizes: b5\n", 499, 709)]                    // b5 は ISO
    [InlineData("%%DocumentMedia: Plain 612 792 75 white ()\n%%+ Big 1224 792 75 white ()\n", 612, 792)]
    [InlineData("%%DocumentPaperSizes: letter\n%%DocumentMedia: A4 595.28 841.89 0 () ()\n", 595.28, 841.89)]   // DocumentMedia が優先
    [InlineData("%%DocumentPaperSizes: (atend)\n%%Trailer\n%%DocumentPaperSizes: a3\n", 842, 1191)]
    [InlineData("%%PaperSize: a5\n", 420, 595)]                              // DSC 2.1
    public void PaperSize(string source, double width, double height)
    {
        Assert.Equal((width, height), DscComments.FindPaperSize(source));
    }

    [Theory]
    [InlineData("%%DocumentPaperSizes: nosuchpaper\n")]
    [InlineData("%%DocumentMedia: X 0 0 0 () ()\n")]
    [InlineData("0 0 moveto\n")]
    public void UnknownPaperIsNull(string source)
    {
        Assert.Null(DscComments.FindPaperSize(source));
    }

    [Theory]
    [InlineData("%%Orientation: Landscape\n", DscOrientation.Landscape)]
    [InlineData("%%Orientation: Portrait\n", DscOrientation.Portrait)]
    [InlineData("%%Orientation: (atend)\n%%Trailer\n%%Orientation: Landscape\n", DscOrientation.Landscape)]
    [InlineData("%%Orientation: sideways\n", null)]
    public void Orientation(string source, DscOrientation? expected)
    {
        Assert.Equal(expected, DscComments.FindOrientation(source));
    }

    [Theory]
    [InlineData("%!PS-Adobe-3.0 EPSF-3.0\n", true)]
    [InlineData("%!PS-Adobe-3.0\n", false)]
    [InlineData("0 0 moveto %!PS EPSF\n", false)]
    public void Eps(string source, bool expected)
    {
        Assert.Equal(expected, DscComments.IsEps(source));
    }

    private static CliOptions Options(params string[] extra) => CliOptions.Parse(["in.ps", "out.png", .. extra]);

    [Fact]
    public void PageSizePriority()
    {
        const string document = "%!PS-Adobe-3.0\n%%BoundingBox: 72 72 540 720\n%%DocumentPaperSizes: a4\n";
        const string eps = "%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 10 20 110 220\n%%DocumentPaperSizes: a4\n";

        // 文書は用紙（原点は 0, 0）、EPS は BoundingBox、コマンドラインが最優先。EPS とコマンドラインの大きさは setpagedevice で変えない（Fixed）
        Assert.Equal(new Converter.PageSetup(595, 842, 0, 0), Converter.ResolvePage(Options(), document));
        Assert.Equal(new Converter.PageSetup(100, 200, 10, 20, Fixed: true), Converter.ResolvePage(Options(), eps));
        Assert.Equal(new Converter.PageSetup(300, 842, 0, 0, Fixed: true), Converter.ResolvePage(Options("--width", "300"), document));
        // 用紙が無ければ従来どおり BoundingBox、どちらも無ければ A4
        Assert.Equal(new Converter.PageSetup(468, 648, 72, 72), Converter.ResolvePage(Options(), "%%BoundingBox: 72 72 540 720\n"));
        Assert.Equal(new Converter.PageSetup(595, 842, 0, 0), Converter.ResolvePage(Options(), "1 2 add"));
    }

    [Fact]
    public void DocumentRotationDecision()
    {
        const string landscapeA4 = "%!PS-Adobe-3.0\n%%DocumentPaperSizes: a4\n%%Orientation: Landscape\n";
        // 既定では DSC の向きで回さない（Ghostscript と同じ）
        Assert.Equal(PageRotation.None, Converter.ResolvePage(Options(), landscapeA4).Rotation);
        Assert.Equal(PageRotation.None, Converter.ResolvePage(Options(), "%%Page: 1 1\n%%PageOrientation: Upside-Down\n").Rotation);

        // --orientation auto なら DSC に従う
        var auto = Options("--orientation", "auto");
        Assert.True(auto.OrientationFromDsc);
        Assert.Equal(PageRotation.Clockwise90, Converter.ResolvePage(auto, landscapeA4).Rotation);
        // 用紙がもう横長なら回さない
        Assert.Equal(PageRotation.None, Converter.ResolvePage(auto, "%%DocumentPaperSizes: ledger\n%%Orientation: Landscape\n").Rotation);
        Assert.Equal(PageRotation.None, Converter.ResolvePage(auto, "%%DocumentPaperSizes: a4\n%%Orientation: Portrait\n").Rotation);
        // 文書の向きが無ければ、既定の %%PageOrientation、それも無ければ 1 ページ目の %%PageOrientation
        Assert.Equal(PageRotation.CounterClockwise90, Converter.ResolvePage(auto, "%%BeginDefaults\n%%PageOrientation: Seascape\n%%EndDefaults\n").Rotation);
        Assert.Equal(PageRotation.Rotate180, Converter.ResolvePage(auto, "%%Page: 1 1\n%%PageOrientation: Upside-Down\n").Rotation);
        // --orientation で上書き（指定すると横長の用紙でも回す）
        Assert.Equal(PageRotation.None, Converter.ResolvePage(Options("--orientation", "portrait"), landscapeA4).Rotation);
        Assert.Equal(PageRotation.Clockwise90, Converter.ResolvePage(Options("--orientation=landscape"), "%%DocumentPaperSizes: ledger\n").Rotation);
        Assert.Equal(PageRotation.CounterClockwise90, Converter.ResolvePage(Options("--orientation", "Seascape"), "").Rotation);
        Assert.Throws<CliUsageException>(() => Options("--orientation", "upside"));
    }

    [Fact]
    public void PageOrientationsAreReadPerPage()
    {
        var pages = DscComments.FindPageOrientations("""
            %!PS-Adobe-3.0
            %%Pages: 4
            %%BeginDefaults
            %%PageOrientation: Portrait
            %%EndDefaults
            %%Page: 1 1
            %%PageOrientation: Landscape
            %%Page: 2 2
            %%BeginDocument: inner.eps
            %%Page: 1 1
            %%PageOrientation: Seascape
            %%EndDocument
            %%Page: 3 3
            %%PageOrientation: upside-down
            %%PageOrientation: Landscape
            %%Page: 4 4
            """);
        Assert.Equal(DscOrientation.Portrait, pages.Default);
        // 埋め込み文書の中の %%Page: と %%PageOrientation: は数えない。同じページの 2 つ目以降は無視
        Assert.Equal([DscOrientation.Landscape, null, DscOrientation.UpsideDown, null], pages.Pages);
    }

    [Fact]
    public void PageRotationPriority()
    {
        const string source = """
            %!PS-Adobe-3.0
            %%Orientation: Seascape
            %%Page: 1 1
            %%PageOrientation: Landscape
            %%Page: 2 2
            """;
        var a4 = new Converter.PageSetup(595, 842, 0, 0);
        var auto = Options("--orientation", "auto");
        Assert.Equal(PageRotation.Clockwise90, Converter.PageRotationFor(auto, source, a4, 1));         // そのページの指定
        Assert.Equal(PageRotation.CounterClockwise90, Converter.PageRotationFor(auto, source, a4, 2));  // 無ければ文書の向き
        Assert.Equal(PageRotation.CounterClockwise90, Converter.PageRotationFor(auto, source, a4, 9));  // %%Page: より多いページも
        Assert.Equal(PageRotation.None, Converter.PageRotationFor(Options(), source, a4, 1));           // 指定が無ければ回さない
        Assert.Equal(PageRotation.Rotate180, Converter.PageRotationFor(Options("--orientation", "upside-down"), source, a4, 1));
        Assert.Equal(PageRotation.None, Converter.PageRotationFor(Options("--orientation", "portrait"), source, a4, 1));
    }

    [Fact]
    public void RotatedOutputKeepsInterpretation()
    {
        // PostScript から見たページは回さない（defaultmatrix は縦向きのまま）。出力するときに画像を回す
        using var renderer = new SkiaRenderer(100, 200);
        using (var interp = new PsInterpreter(renderer))
        {
            // 横向きの定番: ページを 90° 回して描く。描いた内容の左下 (0, 0) は、時計回りに回した出力の左下に来る
            interp.Execute("100 0 translate 90 rotate 0 0 20 10 rectfill 150 80 20 10 rectfill");
            interp.Execute("matrix defaultmatrix");
            Assert.Equal("[1.0 0.0 0.0 -1.0 0.0 200.0]", Ps.Format(interp));
        }

        Assert.Equal((200, 100), renderer.OutputSize(PageRotation.Clockwise90));
        using var clockwise = SKBitmap.Decode(renderer.EncodePng(PageRotation.Clockwise90));
        Assert.Equal((200, 100), (clockwise.Width, clockwise.Height));
        Assert.Equal(SKColors.Black, clockwise.GetPixel(10, 95));     // 左下
        Assert.Equal(SKColors.Black, clockwise.GetPixel(160, 15));    // 右上 (150..170, 80..90)
        Assert.Equal(SKColors.White, clockwise.GetPixel(190, 95));
        Assert.Equal(SKColors.White, clockwise.GetPixel(10, 5));

        // 縦向きのページでは矩形は右下。反時計回りに回すと右上、180° 回すと左上に来る
        Assert.Equal(SKColors.Black, renderer.Bitmap.GetPixel(95, 190));
        using var counter = SKBitmap.Decode(renderer.EncodePng(PageRotation.CounterClockwise90));
        Assert.Equal(SKColors.Black, counter.GetPixel(190, 5));
        using var upside = SKBitmap.Decode(renderer.EncodePng(PageRotation.Rotate180));
        Assert.Equal((100, 200), (upside.Width, upside.Height));
        Assert.Equal(SKColors.Black, upside.GetPixel(5, 10));
    }

    [Fact]
    public void CliRotatesEachPage()
    {
        var input = Path.Combine(directory, "mixed.ps");
        File.WriteAllText(input, """
            %!PS-Adobe-3.0
            %%DocumentPaperSizes: a4
            %%Pages: 3
            %%EndComments
            %%Page: 1 1
            save 0 0 100 50 rectfill showpage restore
            %%Page: 2 2
            %%PageOrientation: Landscape
            save 595 0 translate 90 rotate 0 0 100 50 rectfill showpage restore
            %%Page: 3 3
            %%PageOrientation: Seascape
            save 0 842 translate -90 rotate 0 0 100 50 rectfill showpage restore
            %%EOF
            """);

        // 指定が無ければ DSC の向きでは回さない
        var plain = new StringWriter();
        Assert.Equal(Converter.ExitOk, Converter.Run([input, Path.Combine(directory, "n{D}.png")], plain, new StringWriter()));
        Assert.Contains("n2.png: 595x842 px (595x842 pt at 72 dpi)\n", plain.ToString().Replace("\r\n", "\n"));

        var stdout = new StringWriter();
        Assert.Equal(Converter.ExitOk, Converter.Run([input, Path.Combine(directory, "p{D}.png"), "--orientation", "auto"], stdout, new StringWriter()));
        Assert.Contains("p1.png: 595x842 px", stdout.ToString());
        Assert.Contains("p2.png: 842x595 px (842x595 pt at 72 dpi) landscape", stdout.ToString());
        Assert.Contains("p3.png: 842x595 px (842x595 pt at 72 dpi) seascape", stdout.ToString());

        // どのページも、描いた 100 × 50 の矩形が出力の左下に正立して来る
        foreach (var (name, width, height) in new[] { ("p1.png", 595, 842), ("p2.png", 842, 595), ("p3.png", 842, 595) })
        {
            using var bitmap = SKBitmap.Decode(Path.Combine(directory, name));
            Assert.Equal((width, height), (bitmap.Width, bitmap.Height));
            Assert.Equal(SKColors.Black, bitmap.GetPixel(90, height - 5));
            Assert.Equal(SKColors.White, bitmap.GetPixel(90, height - 60));
            Assert.Equal(SKColors.White, bitmap.GetPixel(110, height - 5));
        }

        // SVG もページごとに回す
        Assert.Equal(Converter.ExitOk, Converter.Run([input, Path.Combine(directory, "s{D}.svg"), "--orientation", "auto"], new StringWriter(), new StringWriter()));
        Assert.Equal("595pt", (string?)XDocument.Load(Path.Combine(directory, "s1.svg")).Root!.Attribute("width"));
        Assert.Equal("842pt", (string?)XDocument.Load(Path.Combine(directory, "s2.svg")).Root!.Attribute("width"));
        Assert.Equal("842pt", (string?)XDocument.Load(Path.Combine(directory, "s3.svg")).Root!.Attribute("width"));
    }

    [Fact]
    public void CliWritesLandscapePngAndSvg()
    {
        var input = Path.Combine(directory, "landscape.ps");
        File.WriteAllText(input, """
            %!PS-Adobe-3.0
            %%DocumentPaperSizes: a4
            %%Orientation: Landscape
            %%EndComments
            595 0 translate 90 rotate
            0 0 100 50 rectfill
            showpage
            """);

        var png = Path.Combine(directory, "out.png");
        var stdout = new StringWriter();
        Assert.Equal(Converter.ExitOk, Converter.Run([input, png, "--orientation", "landscape"], stdout, new StringWriter()));
        Assert.Contains("842x595 px", stdout.ToString());
        Assert.Contains("landscape", stdout.ToString());
        using (var bitmap = SKBitmap.Decode(png))
        {
            Assert.Equal((842, 595), (bitmap.Width, bitmap.Height));
            Assert.Equal(SKColors.Black, bitmap.GetPixel(50, 570));    // 左下の 100 × 50
            Assert.Equal(SKColors.White, bitmap.GetPixel(50, 500));
        }

        var svg = Path.Combine(directory, "out.svg");
        Assert.Equal(Converter.ExitOk, Converter.Run([input, svg, "--orientation", "landscape"], new StringWriter(), new StringWriter()));
        var root = XDocument.Load(svg).Root!;
        Assert.Equal(("842pt", "595pt", "0 0 842 595"), ((string?)root.Attribute("width"), (string?)root.Attribute("height"), (string?)root.Attribute("viewBox")));

        // 指定が無いときと --orientation portrait は、%%Orientation: Landscape でも回さない
        foreach (var options in new[] { Array.Empty<string>(), ["--orientation", "portrait"] })
        {
            var stdout2 = new StringWriter();
            Assert.Equal(Converter.ExitOk, Converter.Run([input, png, .. options], stdout2, new StringWriter()));
            Assert.Contains("595x842 px", stdout2.ToString());
            Assert.DoesNotContain("landscape", stdout2.ToString());
        }
    }
}
