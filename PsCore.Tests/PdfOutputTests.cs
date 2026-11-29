using System.Text.RegularExpressions;
using PsCli;
using PsCore.Graphics;

namespace PsCore.Tests;

/// <summary>
/// PDF 出力（出力ファイル名の拡張子が .pdf）。番号の書式が無ければ全ページを 1 つの PDF に、あれば 1 ページずつ別の PDF にする。
/// 中身は SVG と同じくベクターの記録（文字はグリフの輪郭）。PDF の構造（ページ数・ページの大きさ）を中身の文字列で確かめる。
/// </summary>
public sealed class PdfOutputTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("psisharp-pdf").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private const string ThreePages = "%!PS\n%%Title: (Test Document)\n1 1 3 { 20 mul 100 20 20 rectfill showpage } for\n";

    private (int Code, string Stdout) Run(string source, params string[] args)
    {
        var input = Path.Combine(directory, "in.ps");
        File.WriteAllText(input, source, System.Text.Encoding.Latin1);
        using var stdout = new StringWriter();
        var code = Converter.Run([input, .. args.Select(a => a.Replace("{dir}", directory))], stdout, TextWriter.Null);
        return (code, stdout.ToString());
    }

    private string Pdf(string name) => System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(directory, name)));

    /// <summary>ページの大きさ（/MediaBox）の並び。</summary>
    private static string[] MediaBoxes(string pdf) =>
        Regex.Matches(pdf, @"/MediaBox\s*\[\s*0\s+0\s+([\d.]+)\s+([\d.]+)\s*\]").Select(m => $"{m.Groups[1].Value}x{m.Groups[2].Value}").ToArray();

    [Fact]
    public void AllPagesInOnePdf()
    {
        var (code, stdout) = Run(ThreePages, "{dir}/out.pdf");
        Assert.Equal(0, code);
        var pdf = Pdf("out.pdf");
        Assert.StartsWith("%PDF-", pdf);
        Assert.Contains("%%EOF", pdf);
        Assert.Equal(["595x842", "595x842", "595x842"], MediaBoxes(pdf));
        Assert.Contains("out.pdf: PDF 3 page(s)", stdout);
        // 文書の情報: DSC の %%Title、作成ソフト、作成日時（時差は正しく ±HH'mm'）
        Assert.Contains("/Title (Test Document)", pdf);
        Assert.Contains("/Creator (PSiSharp)", pdf);
        var offset = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
        Assert.Matches($@"/CreationDate \(D:\d{{14}}{Regex.Escape($"{(offset < TimeSpan.Zero ? '-' : '+')}{offset.Duration().Hours:00}'{offset.Duration().Minutes:00}'")}\)", pdf);
    }

    [Fact]
    public void OnePdfPerPageWithPlaceholder()
    {
        Assert.Equal(0, Run(ThreePages, "{dir}/p{D2}.pdf").Code);
        Assert.Equal(["p01.pdf", "p02.pdf", "p03.pdf"], Directory.GetFiles(directory, "*.pdf").Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Single(MediaBoxes(Pdf("p02.pdf")));
    }

    [Fact]
    public void PageRangeSizesAndRotation()
    {
        // 範囲（2〜3 ページ）
        Run(ThreePages, "{dir}/range.pdf", "--first-page", "2");
        Assert.Equal(2, MediaBoxes(Pdf("range.pdf")).Length);

        // ページごとの大きさ（setpagedevice）と --orientation の回転
        const string sizes = "%!PS\n<< /PageSize [200 100] >> setpagedevice showpage << /PageSize [300 400] >> setpagedevice showpage\n";
        Run(sizes, "{dir}/sizes.pdf");
        Assert.Equal(["200x100", "300x400"], MediaBoxes(Pdf("sizes.pdf")));
        Run(sizes, "{dir}/rotated.pdf", "--orientation", "landscape");
        Assert.Equal(["100x200", "400x300"], MediaBoxes(Pdf("rotated.pdf")));

        // 範囲にページが無ければファイルを作らない
        Run(ThreePages, "{dir}/none.pdf", "--first-page", "9");
        Assert.False(File.Exists(Path.Combine(directory, "none.pdf")));
    }

    [Fact]
    public void DocumentWithoutShowpageAndPartialPage()
    {
        // showpage の無い文書は 1 ページ、エラーで止まった途中のページも入れる
        Run("%!PS\n0 0 10 10 rectfill\n", "{dir}/eps.pdf");
        Assert.Single(MediaBoxes(Pdf("eps.pdf")));
        var (code, stdout) = Run("%!PS\nshowpage 0 0 10 10 rectfill nosuchoperator\n", "{dir}/partial.pdf");
        Assert.Equal(Converter.ExitPostScriptError, code);
        Assert.Equal(2, MediaBoxes(Pdf("partial.pdf")).Length);
        Assert.Contains("partial.pdf: PDF 2 page(s) [partial: PostScript error]", stdout);
    }

    [Fact]
    public void RendererApi()
    {
        using var vector = SkiaRenderer.CreateVector(100, 50);
        using (var interp = new Engine.PsInterpreter(vector))
        {
            interp.Execute("0 0 50 50 rectfill");
        }

        var bytes = vector.EncodePdf();
        Assert.Equal(["100x50"], MediaBoxes(System.Text.Encoding.Latin1.GetString(bytes)));
        using var raster = new SkiaRenderer(100, 50);
        Assert.Throws<InvalidOperationException>(() => raster.EncodePdf());
    }

    /// <summary>
    /// PDF（ThinLinesAsHairlines = false）は 1 pt より細い線も線幅のまま書き、線幅 0 だけを最も細い線にする
    /// （Ghostscript の pdfwrite と同じ。細い線を太く見せるのはビューアやプリンタの役目）。同じ記録を SVG にして確かめる。
    /// </summary>
    [Fact]
    public void PdfKeepsThinLineWidths()
    {
        using var renderer = SkiaRenderer.CreateVector(100, 100);
        renderer.ThinLinesAsHairlines = false;
        using (var interp = new Engine.PsInterpreter(renderer))
        {
            interp.Execute("0.5 setlinewidth 10 10 moveto 90 10 lineto stroke 0 setlinewidth 10 50 moveto 90 50 lineto stroke");
        }

        var svg = System.Xml.Linq.XDocument.Load(new MemoryStream(renderer.EncodeSvg()));
        var strokes = svg.Descendants().Where(e => e.Name.LocalName == "path" && (string?)e.Attribute("stroke") is not null and not "none").ToList();
        Assert.Equal(2, strokes.Count);
        Assert.Equal("0.5", (string?)strokes[0].Attribute("stroke-width"));
        Assert.Null(strokes[0].Attribute("vector-effect"));
        Assert.Equal("non-scaling-stroke", (string?)strokes[1].Attribute("vector-effect"));   // 線幅 0 は最も細い線
    }

    // ---- --pdf-text: 文字を文字のまま書き、フォントは使った字だけを埋め込む ----

    /// <summary>PDF の FlateDecode のストリームを展開したもの（辞書の文字列, 中身）の並び。</summary>
    private static List<(string Head, byte[] Data)> Streams(byte[] pdf)
    {
        var text = System.Text.Encoding.Latin1.GetString(pdf);
        var result = new List<(string, byte[])>();
        foreach (Match m in Regex.Matches(text, @"<<([^<>]*(?:<<[^<>]*>>[^<>]*)*)>>\s*stream\r?\n"))
        {
            var length = int.Parse(Regex.Match(m.Groups[1].Value, @"/Length (\d+)").Groups[1].Value);
            var data = pdf.AsSpan(m.Index + m.Length, length).ToArray();
            if (m.Groups[1].Value.Contains("/FlateDecode"))
            {
                using var z = new System.IO.Compression.ZLibStream(new MemoryStream(data), System.IO.Compression.CompressionMode.Decompress);
                using var output = new MemoryStream();
                z.CopyTo(output);
                data = output.ToArray();
            }

            result.Add((m.Groups[1].Value, data));
        }

        return result;
    }

    [Fact]
    public void PdfTextEmbedsSubsetFonts()
    {
        const string source = "%!PS\n/Helvetica findfont 20 scalefont setfont 50 700 moveto (Hello World) show showpage\n";
        Run(source, "{dir}/paths.pdf");
        var (code, _) = Run(source, "{dir}/text.pdf", "--pdf-text");
        Assert.Equal(0, code);
        var bytes = File.ReadAllBytes(Path.Combine(directory, "text.pdf"));
        var pdf = System.Text.Encoding.Latin1.GetString(bytes);

        // 文字は Type0 フォントの文字列で書かれ、輪郭のパスではない
        Assert.Contains("/Subtype /Type0", pdf);
        Assert.DoesNotContain("/Subtype /Type0", Pdf("paths.pdf"));

        // 埋め込んだフォントは使った字だけ（OS の欧文フォントは数十 KB 以上）
        var fontFile = Streams(bytes).Single(s => s.Head.Contains("/Length1"));
        Assert.True(fontFile.Data.Length < 20000, $"subset font is {fontFile.Data.Length} bytes");
        using (var typeface = SkiaSharp.SKTypeface.FromStream(new MemoryStream(fontFile.Data)))
        {
            Assert.NotNull(typeface);   // 絞ったフォントも読める
        }

        // 文字を取り出すための表（ToUnicode）に使った字が入っている
        var toUnicode = Streams(bytes).Select(s => System.Text.Encoding.ASCII.GetString(s.Data)).Single(s => s.Contains("beginbfchar"));
        foreach (var c in "HeloWrd")
        {
            Assert.Contains($"<{(int)c:X4}>", toUnicode);
        }

        // 位置の表（xref）が正しい: 各オブジェクトの位置に「n 0 obj」がある
        var xref = Regex.Match(pdf, @"startxref\s+(\d+)");
        var table = pdf[int.Parse(xref.Groups[1].Value)..];
        var entries = Regex.Matches(table, @"(\d{10}) 00000 n");
        Assert.NotEmpty(entries);
        for (var k = 0; k < entries.Count; k++)
        {
            Assert.Matches($@"^{k + 1} 0 obj", pdf[int.Parse(entries[k].Groups[1].Value)..]);
        }
    }

    [Fact]
    public void PdfTextOptionParsing()
    {
        Assert.True(CliOptions.Parse(["in.ps", "out.pdf", "--pdf-text"]).PdfText);
        Assert.False(CliOptions.Parse(["in.ps", "out.pdf"]).PdfText);
        Assert.Throws<CliUsageException>(() => CliOptions.Parse(["in.ps", "out.pdf", "--pdf-text=yes"]));
        Assert.Contains("--pdf-text", CliOptions.Usage);
    }

    [Fact]
    public void OptimizerLeavesOtherPdfsAlone()
    {
        // 輪郭だけの PDF（フォントなし）と、読めない形のものはそのまま
        using var renderer = SkiaRenderer.CreateVector(100, 100);
        using (var interp = new Engine.PsInterpreter(renderer))
        {
            interp.Execute("/Helvetica findfont 10 scalefont setfont 10 10 moveto (abc) show");
        }

        var paths = renderer.EncodePdf();
        Assert.Equal(paths, PdfFontOptimizer.Optimize(paths));
        var garbage = System.Text.Encoding.ASCII.GetBytes("%PDF-1.4\nnot really a pdf\n%%EOF\n");
        Assert.Equal(garbage, PdfFontOptimizer.Optimize(garbage));
    }

    [Theory]
    [InlineData(new[] { 0x2F65, 0x7530 }, 0x7530)]   // 康熙部首の ⽥ より 田
    [InlineData(new[] { 0xF900, 0x8C48 }, 0x8C48)]   // 互換漢字より普通の漢字
    [InlineData(new[] { 0x0041 }, 0x0041)]
    public void PrefersOrdinaryCharacters(int[] codes, int expected) =>
        Assert.Equal(expected, FontSubsetter.PreferredUnicode(codes));

    // ---- 自動回転（Ghostscript の pdfwrite の AutoRotatePages と同じ考え方） ----

    [Theory]
    [InlineData("", new[] { 3, 0, 0, 0 })]
    [InlineData("90 rotate", new[] { 0, 3, 0, 0 })]      // 下から上へ書いた文字 → 時計回りに回すと正立
    [InlineData("180 rotate", new[] { 0, 0, 3, 0 })]
    [InlineData("-90 rotate", new[] { 0, 0, 0, 3 })]
    [InlineData("1 -1 scale", new[] { 3, 0, 0, 0 })]    // 裏返しは向きを変えない
    public void CountsTextOrientation(string transform, int[] expected)
    {
        using var interp = new Engine.PsInterpreter(SkiaRenderer.CreateVector(100, 100));
        interp.Execute($"/Helvetica findfont 10 scalefont setfont 50 50 moveto {transform} (abc) show");
        Assert.Equal(expected, interp.TextOrientationCounts);
    }

    [Fact]
    public void VerticalJapaneseTextIsUpright()
    {
        // 縦書きは送りが下向きでも字形は正立なので回さない
        using var interp = new Engine.PsInterpreter(SkiaRenderer.CreateVector(100, 100));
        interp.Execute("/Ryumin-Light-UniJIS-UTF8-V findfont 10 scalefont setfont 50 90 moveto (あいう) show 0 0 moveto 90 rotate /Helvetica findfont 10 scalefont setfont (x) show");
        Assert.Equal([3, 1, 0, 0], interp.TextOrientationCounts);   // 縦書きの 3 文字（正立）と横向きの x
    }

    [Fact]
    public void PdfPagesAreRotatedByTextDirection()
    {
        // 1 ページ目: 横向き（90 rotate）の文字 → 横長、2 ページ目: 普通の文字 → 縦長、3 ページ目: 文字なし → 縦長
        const string source = """
            %!PS
            /Helvetica findfont 20 scalefont setfont
            gsave 595 0 translate 90 rotate 50 50 moveto (Landscape page) show grestore showpage
            50 50 moveto (Portrait page) show showpage
            0 0 100 100 rectfill showpage
            """;
        var (_, stdout) = Run(source, "{dir}/auto.pdf");
        Assert.Equal(["842x595", "595x842", "595x842"], MediaBoxes(Pdf("auto.pdf")));
        Assert.Contains("PDF page 1 842x595 pt landscape", stdout);

        // --orientation を指定すれば自動では回さない（portrait は回さない）
        Run(source, "{dir}/fixed.pdf", "--orientation", "portrait");
        Assert.Equal(["595x842", "595x842", "595x842"], MediaBoxes(Pdf("fixed.pdf")));

        // PNG は自動では回さない（Ghostscript の画像出力と同じ）
        Run(source, "{dir}/p{}.png");
        using var png = SkiaSharp.SKBitmap.Decode(Path.Combine(directory, "p1.png"));
        Assert.Equal((595, 842), (png.Width, png.Height));
    }

    [Fact]
    public void Type3TextIsCounted()
    {
        const string font = """
            /T3 << /FontType 3 /FontMatrix [0.001 0 0 0.001 0 0] /FontBBox [0 0 1000 1000]
              /Encoding 256 array dup 0 1 255 { /.notdef put dup } for pop dup 97 /a put
              /BuildChar { pop pop 1000 0 setcharwidth 0 0 500 500 rectfill } >> definefont pop
            """;
        using var interp = new Engine.PsInterpreter(SkiaRenderer.CreateVector(100, 100));
        interp.Execute(font + "/T3 findfont 10 scalefont setfont 50 50 moveto -90 rotate (aa) show (aa) stringwidth pop pop");
        Assert.Equal([0, 0, 0, 2], interp.TextOrientationCounts);   // stringwidth は数えない
    }

    [Theory]
    [InlineData("+09:00", "+09'00'")]
    [InlineData("-05:30", "-05'30'")]
    [InlineData("00:00", "+00'00'")]
    public void FixesDateOffsets(string offset, string expected)
    {
        var pdf = System.Text.Encoding.ASCII.GetBytes("/CreationDate (D:20261125054250-15'00')\n/ModDate (D:20261125054250-15'00')");
        PdfWriter.FixDateOffsets(pdf, TimeSpan.Parse(offset.TrimStart('+'), System.Globalization.CultureInfo.InvariantCulture));
        var text = System.Text.Encoding.ASCII.GetString(pdf);
        Assert.Equal(2, Regex.Matches(text, Regex.Escape(expected)).Count);
    }
}
