using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using PsCli;
using PsCore.Engine;
using PsCore.Graphics;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>SVG 出力（ベクターモードの SkiaRenderer と PsCli の .svg 出力）。</summary>
public partial class SvgOutputTests : IDisposable
{
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";

    private readonly string directory = Directory.CreateTempSubdirectory("psisharp-svg-").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private static XDocument RenderSvg(string source, double width = 200, double height = 100)
    {
        using var renderer = SkiaRenderer.CreateVector(width, height);
        using (var interp = new PsInterpreter(renderer))
        {
            interp.Execute(source);
        }

        return XDocument.Load(new MemoryStream(renderer.EncodeSvg()));
    }

    private static IEnumerable<XElement> Paths(XDocument svg) => svg.Descendants(Svg + "path");

    /// <summary>パスデータ中の座標（x, y の組）。</summary>
    private static IEnumerable<(double X, double Y)> Points(XElement path)
    {
        var numbers = NumberPattern().Matches(path.Attribute("d")!.Value)
            .Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture)).ToArray();
        for (var k = 0; k + 1 < numbers.Length; k += 2)
        {
            yield return (numbers[k], numbers[k + 1]);
        }
    }

    [GeneratedRegex(@"-?\d+(\.\d+)?")]
    private static partial Regex NumberPattern();

    // ---- 文書の形式 ----

    [Fact]
    public void SvgHasPointSizeAndViewBox()
    {
        var svg = RenderSvg("1 0 0 setrgbcolor 0 0 10 10 rectfill", 200, 100);
        var root = svg.Root!;
        Assert.Equal(Svg + "svg", root.Name);
        Assert.Equal("200pt", root.Attribute("width")!.Value);
        Assert.Equal("100pt", root.Attribute("height")!.Value);
        Assert.Equal("0 0 200 100", root.Attribute("viewBox")!.Value);
    }

    [Fact]
    public void ShapesUseBottomLeftOriginInPoints()
    {
        // PostScript の (0..10, 0..10) は SVG の y = 90..100（左上原点・下向き）
        var svg = RenderSvg("1 0 0 setrgbcolor 0 0 10 10 rectfill");
        var red = Assert.Single(Paths(svg), p => (string?)p.Attribute("fill") == "red");
        Assert.Null(red.Attribute("transform"));
        Assert.All(Points(red), p =>
        {
            Assert.InRange(p.X, 0, 10);
            Assert.InRange(p.Y, 90, 100);
        });
    }

    [Fact]
    public void TextIsWrittenAsGlyphOutlines()
    {
        // フォントの無い環境でも同じ見た目になるよう、<text> ではなくグリフの輪郭のパスで出力する
        var svg = RenderSvg("/Helvetica findfont 20 scalefont setfont 10 30 moveto (Hello) show");
        Assert.Empty(svg.Descendants(Svg + "text"));
        Assert.Contains(Paths(svg), p => p.Attribute("d")!.Value.Length > 100);
    }

    [Fact]
    public void JapaneseAndVerticalTextAreOutlines()
    {
        if (!FontResolver.SupportsJapanese(FontResolver.Resolve("Ryumin-Light-UniJIS-UTF8-V")))
        {
            return;
        }

        var svg = RenderSvg("""
            /Ryumin-Light-UniJIS-UTF8-H findfont 20 scalefont setfont 10 60 moveto (日本語) show
            /Ryumin-Light-UniJIS-UTF8-V findfont 20 scalefont setfont 150 95 moveto (「縦」) show
            """);
        Assert.Empty(svg.Descendants(Svg + "text"));
        Assert.True(Paths(svg).Count() >= 2);
    }

    [Fact]
    public void ClipAndDashAreRepresented()
    {
        var clipped = RenderSvg("newpath 20 20 moveto 80 20 lineto 80 80 lineto closepath clip newpath 0 0 200 100 rectfill");
        Assert.NotEmpty(clipped.Descendants(Svg + "clipPath"));

        // 破線は線分ごとの輪郭になる（実線より多くのサブパスを持つ）
        static int Subpaths(XDocument d) => Paths(d).Sum(p => p.Attribute("d")!.Value.Count(c => c == 'M'));
        var solid = RenderSvg("4 setlinewidth newpath 10 50 moveto 190 50 lineto stroke");
        var dashed = RenderSvg("4 setlinewidth [10 5] 0 setdash newpath 10 50 moveto 190 50 lineto stroke");
        Assert.True(Subpaths(dashed) > Subpaths(solid) + 5, $"solid {Subpaths(solid)}, dashed {Subpaths(dashed)}");
    }

    // ---- ベクターモードの描画先 ----

    [Fact]
    public void VectorRendererMatchesRasterRendering()
    {
        // 同じ描画を、ラスターと「ベクターで記録して後からラスタライズ」で描いて比べる
        const string scene = """
            0.9 0.9 1 setrgbcolor 0 0 200 100 rectfill
            gsave 30 20 translate 30 rotate 1 0 0 setrgbcolor 0 0 40 30 rectfill grestore
            0 0 1 setrgbcolor 6 setlinewidth [12 6] 0 setdash newpath 100 20 moveto 190 80 lineto stroke [] 0 setdash
            newpath 150 50 30 0 360 arc closepath clip newpath 0 0.6 0 setrgbcolor 120 30 60 40 rectfill
            """;
        using var raster = SkiaRenderer.Render(scene, 200, 100);
        using var vector = SkiaRenderer.CreateVector(200, 100);
        using (var interp = new PsInterpreter(vector))
        {
            interp.Execute(scene);
        }

        using var rasterized = SKBitmap.Decode(vector.EncodePng());
        var maxDiff = 0;
        for (var y = 0; y < 100; y++)
        {
            for (var x = 0; x < 200; x++)
            {
                var a = raster.Bitmap.GetPixel(x, y);
                var b = rasterized.GetPixel(x, y);
                maxDiff = Math.Max(maxDiff, Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue))));
            }
        }

        Assert.True(maxDiff <= 2, $"max channel difference {maxDiff}");
    }

    [Fact]
    public void ErasepageDiscardsRecordedDrawing()
    {
        var svg = RenderSvg("1 0 0 setrgbcolor 0 0 10 10 rectfill erasepage 0 0 1 setrgbcolor 0 0 10 10 rectfill");
        Assert.DoesNotContain(Paths(svg), p => (string?)p.Attribute("fill") == "red");
        Assert.Contains(Paths(svg), p => (string?)p.Attribute("fill") == "blue");
    }

    [Fact]
    public void SavingKeepsDrawingForLaterOutput()
    {
        // 保存（copypage 相当）の後も、それまでの内容を残したまま描画を続けられる
        using var renderer = SkiaRenderer.CreateVector(100, 100);
        using var interp = new PsInterpreter(renderer);
        interp.Execute("1 0 0 setrgbcolor 0 0 10 10 rectfill");
        var first = XDocument.Load(new MemoryStream(renderer.EncodeSvg()));
        interp.Execute("0 0 1 setrgbcolor 50 50 10 10 rectfill");
        var second = XDocument.Load(new MemoryStream(renderer.EncodeSvg()));

        Assert.DoesNotContain(Paths(first), p => (string?)p.Attribute("fill") == "blue");
        Assert.Contains(Paths(second), p => (string?)p.Attribute("fill") == "red");
        Assert.Contains(Paths(second), p => (string?)p.Attribute("fill") == "blue");
    }

    [Fact]
    public void ModeSpecificOperationsAreRejected()
    {
        using var vector = SkiaRenderer.CreateVector(10, 10);
        Assert.True(vector.IsVector && vector.TextAsPaths);
        Assert.Throws<InvalidOperationException>(() => vector.Bitmap);

        using var raster = new SkiaRenderer(10, 10);
        Assert.False(raster.IsVector || raster.TextAsPaths);
        Assert.Throws<InvalidOperationException>(() => raster.EncodeSvg());
    }

    [Fact]
    public void RenderToSvgWritesFile()
    {
        var path = Path.Combine(directory, "out.svg");
        SkiaRenderer.RenderToSvg("0 0 1 setrgbcolor 0 0 50 50 rectfill", path, 100, 100);
        Assert.Contains(Paths(XDocument.Load(path)), p => (string?)p.Attribute("fill") == "blue");
    }

    // ---- PsCli ----

    private string Input(string body)
    {
        var path = Path.Combine(directory, "in.ps");
        File.WriteAllText(path, "%!PS\n%%BoundingBox: 0 0 60 40\n" + body);
        return path;
    }

    private static (int Code, string Out, string Err) Run(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        return (Converter.Run(args, stdout, stderr), stdout.ToString(), stderr.ToString());
    }

    private static bool HasFill(string file, string color) =>
        Paths(XDocument.Load(file)).Any(p => (string?)p.Attribute("fill") == color);

    [Theory]
    [InlineData("out.svg", true)]
    [InlineData("OUT.SVG", true)]
    [InlineData("page{D4}.svg", true)]
    [InlineData("out.png", false)]
    [InlineData("out.svg.png", false)]
    public void SvgIsChosenByExtension(string output, bool expected)
    {
        Assert.Equal(expected, Converter.IsSvg(output));
    }

    [Fact]
    public void CliWritesSingleSvg()
    {
        var output = Path.Combine(directory, "single.svg");
        var (code, stdout, stderr) = Run(Input("1 0 0 setrgbcolor 0 0 30 40 rectfill showpage"), output);

        Assert.Equal(Converter.ExitOk, code);
        Assert.Equal("", stderr);
        Assert.Contains("SVG 60x40 pt", stdout);
        var root = XDocument.Load(output).Root!;
        Assert.Equal("60pt", root.Attribute("width")!.Value);
        Assert.True(HasFill(output, "red"));
    }

    [Fact]
    public void CliWritesOneSvgPerPage()
    {
        var (code, _, _) = Run(Input("""
            1 0 0 setrgbcolor 0 0 30 40 rectfill showpage
            0 0 1 setrgbcolor 30 0 30 40 rectfill copypage
            0 0 0 setrgbcolor 0 0 10 10 rectfill showpage
            """), Path.Combine(directory, "page{D4}.svg"));

        Assert.Equal(Converter.ExitOk, code);
        var page1 = Path.Combine(directory, "page0001.svg");
        var page2 = Path.Combine(directory, "page0002.svg");
        var page3 = Path.Combine(directory, "page0003.svg");

        Assert.True(HasFill(page1, "red") && !HasFill(page1, "blue"));     // showpage で消去される
        Assert.True(HasFill(page2, "blue") && !HasFill(page2, "red"));
        Assert.True(HasFill(page3, "blue"));                                 // copypage は消去しない
        Assert.False(File.Exists(Path.Combine(directory, "page0004.svg")));
    }

    [Fact]
    public void CliSavesPartialSvgOnError()
    {
        var output = Path.Combine(directory, "partial.svg");
        var (code, stdout, _) = Run(Input("1 0 0 setrgbcolor 0 0 30 40 rectfill nosuchoperator"), output);
        Assert.Equal(Converter.ExitPostScriptError, code);
        Assert.Contains("partial", stdout);
        Assert.True(HasFill(output, "red"));
    }

    /// <summary>
    /// 1 単位（1 pt）より細い線（帳票の .05 scale した罫線や線幅 0）は、表示の倍率にかかわらず 1 ピクセルの線
    /// （vector-effect="non-scaling-stroke"）として書く。ブラウザで細さに応じて薄くならないように（PNG の 72 dpi と同じ規則）。
    /// </summary>
    [Fact]
    public void ThinLinesAreNonScalingHairlines()
    {
        var svg = RenderSvg(".05 dup scale 200 400 moveto 2000 0 rlineto stroke 0 setlinewidth 10 50 moveto 100 0 rlineto stroke");
        var strokes = Paths(svg).Where(p => (string?)p.Attribute("stroke") is not null and not "none").ToList();
        Assert.Equal(2, strokes.Count);
        Assert.All(strokes, p => Assert.Equal("non-scaling-stroke", (string?)p.Attribute("vector-effect")));

        // 1 pt 以上の線は太さのまま（拡大すれば太くなる）
        var thick = Paths(RenderSvg("2 setlinewidth 10 50 moveto 100 0 rlineto stroke")).Single(p => (string?)p.Attribute("stroke") is not null and not "none");
        Assert.Null(thick.Attribute("vector-effect"));
        Assert.Equal("2", (string?)thick.Attribute("stroke-width"));
    }
}
