using PsCore.Engine;
using PsCore.Graphics;
using PsCli;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>setpagedevice の /PageSize（と statusdict の a4 / letter など）で出力のページの大きさが変わること。</summary>
public class PageDeviceTests
{
    private static (PsInterpreter Interp, SkiaRenderer Renderer) Run(string source, bool fixedSize = false, List<(int Width, int Height)>? pages = null)
    {
        var renderer = new SkiaRenderer(100, 100);
        var interp = new PsInterpreter(renderer) { FixedPageSize = fixedSize };
        if (pages is not null)
        {
            interp.PageCompleted += (_, e) => pages.Add((e.Renderer.PixelWidth, e.Renderer.PixelHeight));
        }

        interp.Execute(source);
        return (interp, renderer);
    }

    [Fact]
    public void PageSizeChangesTheOutput()
    {
        var (interp, r) = Run("<< /PageSize [200 300] >> setpagedevice matrix defaultmatrix currentpagedevice /PageSize get");
        using (interp)
        using (r)
        {
            Assert.Equal((200, 300), (r.Bitmap.Width, r.Bitmap.Height));
            Assert.Equal("[1.0 0.0 0.0 -1.0 0.0 300.0] [200 300]", Ps.Format(interp));
        }
    }

    [Fact]
    public void NewSizeStartsABlankPageAndUsesNewCoordinates()
    {
        var (interp, r) = Run("0 0 100 100 rectfill << /PageSize [200 300] >> setpagedevice 1 0 0 setrgbcolor 10 10 20 20 rectfill");
        using (interp)
        using (r)
        {
            Assert.Equal(SKColors.Red, r.Bitmap.GetPixel(20, 300 - 20));   // 新しいページの左下
            Assert.Equal(SKColors.White, r.Bitmap.GetPixel(50, 300 - 50));  // それまでの描画は消える
        }
    }

    [Fact]
    public void SameSizeKeepsTheDrawing()
    {
        // ドライバの出力は途中で両面印刷などを指定し直す。大きさが同じならページを消さない（initgraphics はする）
        var (interp, r) = Run("0 0 50 50 rectfill 2 2 scale << /PageSize [100 100] /Duplex true >> setpagedevice matrix currentmatrix 0 get");
        using (interp)
        using (r)
        {
            Assert.Equal(SKColors.Black, r.Bitmap.GetPixel(25, 100 - 25));
            Assert.Equal("1.0", Ps.Format(interp));
        }
    }

    [Theory]
    [InlineData("statusdict begin a4 end", 595, 842)]
    [InlineData("statusdict begin letter end", 612, 792)]
    [InlineData("statusdict begin a3 end", 842, 1191)]
    public void StatusDictPaperOperators(string source, int width, int height)
    {
        var (interp, r) = Run(source);
        using (interp)
        using (r)
        {
            Assert.Equal((width, height), (r.Bitmap.Width, r.Bitmap.Height));
        }
    }

    [Fact]
    public void FixedSizeOnlyRecords()
    {
        var (interp, r) = Run("<< /PageSize [200 300] >> setpagedevice currentpagedevice /PageSize get", fixedSize: true);
        using (interp)
        using (r)
        {
            Assert.Equal((100, 100), (r.Bitmap.Width, r.Bitmap.Height));
            Assert.Equal("[200 300]", Ps.Format(interp));
        }
    }

    [Fact]
    public void EachPageHasItsOwnSize()
    {
        var pages = new List<(int, int)>();
        var (interp, r) = Run("""
            showpage
            << /PageSize [200 300] >> setpagedevice showpage
            << /PageSize [300 200] >> setpagedevice showpage
            """, pages: pages);
        using (interp)
        using (r)
        {
            Assert.Equal([(100, 100), (200, 300), (300, 200)], pages);
        }
    }

    [Fact]
    public void SingleImageOutputKeepsTheSizeAfterTheFirstPage()
    {
        // 1 枚に描き重ねる出力: 最初の showpage より前なら変える、後では変えない（それまでのページを消さないため）
        var (interp, r) = Run("<< /PageSize [200 300] >> setpagedevice 0 0 10 10 rectfill showpage << /PageSize [400 400] >> setpagedevice");
        using (interp)
        using (r)
        {
            Assert.Equal((200, 300), (r.Bitmap.Width, r.Bitmap.Height));
            Assert.Equal(SKColors.Black, r.Bitmap.GetPixel(5, 300 - 5));
        }
    }

    [Theory]
    [InlineData("<< /PageSize [0 100] >> setpagedevice")]
    [InlineData("<< /PageSize [-10 100] >> setpagedevice")]
    [InlineData("<< /PageSize [100] >> setpagedevice")]
    [InlineData("<< /PageSize [100 (a)] >> setpagedevice")]
    public void InvalidPageSize(string source)
    {
        Ps.Error(source, "rangecheck", "setpagedevice");
    }

    [Fact]
    public void PageOffsetAndMarginsShiftTheImage()
    {
        // /PageOffset は pt、/Margins は装置のピクセル。どちらも右・下へずらす（Ghostscript と同じ）
        var renderer = new SkiaRenderer(100, 100, pixelsPerPoint: 2);
        using (renderer)
        using (var interp = new PsInterpreter(renderer))
        {
            interp.Execute("<< /PageOffset [10 5] /Margins [4 6] >> setpagedevice matrix defaultmatrix 1 0 0 setrgbcolor 0 90 10 10 rectfill");
            Assert.Equal("[2.0 0.0 0.0 -2.0 24.0 216.0]", Ps.Format(interp));
            Assert.Equal(SKColors.Red, renderer.Bitmap.GetPixel(24 + 5, 16 + 5));   // 左上の 10 × 10（20 × 20 ピクセル）が (24, 16) から
            Assert.Equal(SKColors.White, renderer.Bitmap.GetPixel(10, 10));
        }

        Assert.Equal("[10 5] [4 6]", Ps.Eval("<< /PageOffset [10 5] /Margins [4 6] >> setpagedevice currentpagedevice dup /PageOffset get exch /Margins get"));
    }

    [Theory]
    [InlineData("<< /Orientation 4 >> setpagedevice")]
    [InlineData("<< /Orientation (a) >> setpagedevice")]
    [InlineData("<< /PageOffset [1] >> setpagedevice")]
    [InlineData("<< /Margins [1 (a)] >> setpagedevice")]
    public void InvalidDeviceGeometry(string source)
    {
        Ps.Error(source, "rangecheck", "setpagedevice");
    }

    // ---- PsCli ----

    [Theory]
    // /Orientation: 1 = 反時計回りに 90°、2 = 180°、3 = 時計回りに 90°（Ghostscript の画像出力と同じ）。左下に 20 × 10 の黒、左上に 10 × 10 の赤
    [InlineData(0, new string[0], 200, 100, 0, 99, 0, 0)]
    [InlineData(1, new string[0], 100, 200, 99, 199, 0, 199)]
    [InlineData(2, new string[0], 200, 100, 199, 0, 199, 99)]
    [InlineData(3, new string[0], 100, 200, 0, 0, 99, 0)]
    [InlineData(1, new[] { "--orientation", "landscape" }, 200, 100, 0, 99, 0, 0)]   // --orientation と合わせて回す（反時計回り + 時計回り）
    public void CliRotatesByDeviceOrientation(int orientation, string[] options, int width, int height, int blackX, int blackY, int redX, int redY)
    {
        var input = WriteInput($"%!PS\n<< /PageSize [200 100] /Orientation {orientation} >> setpagedevice\n0 0 20 10 rectfill 1 0 0 setrgbcolor 0 90 10 10 rectfill showpage\n");
        var output = Path.Combine(Path.GetDirectoryName(input)!, "out.png");
        Assert.Equal(0, Converter.Run([input, output, .. options], TextWriter.Null, TextWriter.Null));
        using var bitmap = SKBitmap.Decode(output);
        Assert.Equal((width, height), (bitmap.Width, bitmap.Height));
        Assert.Equal(SKColors.Black, bitmap.GetPixel(blackX, blackY));
        Assert.Equal(SKColors.Red, bitmap.GetPixel(redX, redY));
    }


    private static string WriteInput(string text)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("psisharp-pagedevice").FullName, "in.ps");
        File.WriteAllText(path, text, System.Text.Encoding.Latin1);
        return path;
    }

    private static (int Width, int Height) PngSize(string path)
    {
        using var bitmap = SKBitmap.Decode(path);
        return (bitmap.Width, bitmap.Height);
    }

    [Fact]
    public void CliWritesEachPageInItsSize()
    {
        var input = WriteInput("""
            %!PS-Adobe-3.0
            %%DocumentPaperSizes: a4
            %%Pages: 2
            %%Page: 1 1
            0 0 1 setrgbcolor 10 10 100 100 rectfill showpage
            %%Page: 2 2
            %%PageOrientation: Landscape
            << /PageSize [842 595] >> setpagedevice
            1 0 0 setrgbcolor 10 10 100 100 rectfill showpage
            """);
        var directory = Path.GetDirectoryName(input)!;
        using var stdout = new StringWriter();
        Assert.Equal(0, Converter.Run([input, Path.Combine(directory, "p{D}.png")], stdout, TextWriter.Null));
        Assert.Equal((595, 842), PngSize(Path.Combine(directory, "p1.png")));
        // 2 ページ目は横長の用紙。もう横長なので Landscape でも回さない
        Assert.Equal((842, 595), PngSize(Path.Combine(directory, "p2.png")));
        Assert.Contains("p2.png: 842x595 px (842x595 pt at 72 dpi)", stdout.ToString());

        Assert.Equal(0, Converter.Run([input, Path.Combine(directory, "s{D}.svg")], TextWriter.Null, TextWriter.Null));
        Assert.Contains("width=\"842pt\"", File.ReadAllText(Path.Combine(directory, "s2.svg")));
    }

    [Fact]
    public void CliUsesTheProgramsPageSizeOverDsc()
    {
        // DSC は A4 だが、プログラムが Letter を指定している
        var input = WriteInput("%!PS-Adobe-3.0\n%%DocumentPaperSizes: a4\n<< /PageSize [612 792] >> setpagedevice 0 0 10 10 rectfill showpage\n");
        var output = Path.Combine(Path.GetDirectoryName(input)!, "out.png");
        Assert.Equal(0, Converter.Run([input, output], TextWriter.Null, TextWriter.Null));
        Assert.Equal((612, 792), PngSize(output));
    }

    [Theory]
    [InlineData("%!PS-Adobe-3.0\n<< /PageSize [612 792] >> setpagedevice showpage\n", new[] { "--width", "300", "--height", "200" }, 300, 200)]
    [InlineData("%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 0 0 150 100\n<< /PageSize [612 792] >> setpagedevice\n", new string[0], 150, 100)]
    public void CliKeepsSizesFromTheCommandLineAndEps(string source, string[] options, int width, int height)
    {
        var input = WriteInput(source);
        var output = Path.Combine(Path.GetDirectoryName(input)!, "out.png");
        Assert.Equal(0, Converter.Run([input, output, .. options], TextWriter.Null, TextWriter.Null));
        Assert.Equal((width, height), PngSize(output));
    }
}
