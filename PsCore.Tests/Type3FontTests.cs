using System.Xml.Linq;
using PsCore.Engine;
using PsCore.Graphics;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>Type 3 フォント（BuildGlyph / BuildChar、setcharwidth / setcachedevice）。ページは 100 × 100。</summary>
public class Type3FontTests
{
    /// <summary>PLRM の例と同じ形: a = 正方形、b = 三角形（1000 単位のグリフ空間、字送り 1000）。</summary>
    private const string Squares = """
        /T3 10 dict def
        T3 begin
          /FontType 3 def
          /FontMatrix [0.001 0 0 0.001 0 0] def
          /FontBBox [0 0 1000 1000] def
          /Encoding 256 array def
          0 1 255 { Encoding exch /.notdef put } for
          Encoding 97 /square put
          Encoding 98 /triangle put
          /CharProcs 3 dict def
          CharProcs begin
            /.notdef { } def
            /square { 0 0 moveto 750 0 lineto 750 750 lineto 0 750 lineto closepath fill } def
            /triangle { 0 0 moveto 375 750 lineto 750 0 lineto closepath fill } def
          end
          /BuildGlyph {
            1000 0 0 0 750 750 setcachedevice
            exch /CharProcs get exch
            2 copy known not { pop /.notdef } if
            get exec
          } bind def
          /BuildChar { 1 index /Encoding get exch get 1 index /BuildGlyph get exec } bind def
        end
        /Squares T3 definefont pop
        """;

    private const string Use40 = Squares + " /Squares findfont 40 scalefont setfont ";

    private static SkiaRenderer Render(string source) => SkiaRenderer.Render(source, 100, 100);

    private static SKColor At(SkiaRenderer r, int x, int y) => r.Bitmap.GetPixel(x, 100 - y);

    [Fact]
    public void ShowDrawsGlyphsFromProcedures()
    {
        using var r = Render(Use40 + "10 10 moveto (ab) show");
        Assert.Equal(SKColors.Black, At(r, 20, 20));     // 正方形（10..40）
        Assert.Equal(SKColors.White, At(r, 45, 20));     // 字送りは 40（正方形は 30 まで）
        Assert.Equal(SKColors.Black, At(r, 65, 15));     // 三角形（50..80）の下の方
        Assert.Equal(SKColors.White, At(r, 52, 35));     // 三角形の外（左上）
        Assert.Equal("90.0 10.0", Ps.Eval(Use40 + "10 10 moveto (ab) show currentpoint"));
    }

    [Fact]
    public void StringWidthRunsProceduresWithoutDrawing()
    {
        Assert.Equal("80.0 0.0", Ps.Eval(Use40 + "(ab) stringwidth"));
        using var r = Render(Use40 + "10 10 moveto (ab) stringwidth pop pop");
        Assert.Equal(SKColors.White, At(r, 20, 20));
    }

    [Fact]
    public void BuildCharAndBuildGlyphArguments()
    {
        // BuildGlyph が無ければ BuildChar に文字コード、あれば BuildGlyph にグリフ名（Encoding で引く）
        const string common = """
            /seen [] def /arg 0 def /ok false def
            << /FontType 3 /FontMatrix [0.001 0 0 0.001 0 0] /FontBBox [0 0 1000 1000]
               /Encoding StandardEncoding
            """;
        // BuildChar: font code（font は FontType 3 の辞書）
        Assert.Equal("[65 66] true", Ps.Eval(common + """
                  /BuildChar { /arg exch store /FontType get 3 eq /ok exch store /seen [ seen aload pop arg ] store 500 0 setcharwidth } >>
            /C exch definefont 10 scalefont setfont 0 0 moveto (AB) show seen ok
            """));
        // BuildGlyph: font name
        Assert.Equal("[/A /B]", Ps.Eval(common + """
                  /BuildGlyph { /arg exch store pop /seen [ seen aload pop arg ] store 500 0 setcharwidth }
                  /BuildChar { pop pop 0 0 setcharwidth } >>
            /G exch definefont 10 scalefont setfont 0 0 moveto (AB) show seen
            """));
    }

    [Fact]
    public void SetCharWidthAllowsColorAndStateIsRestored()
    {
        const string font = """
            << /FontType 3 /FontMatrix [0.01 0 0 0.01 0 0] /FontBBox [0 0 100 100] /Encoding StandardEncoding
               /BuildChar { pop pop 100 0 setcharwidth 1 0 0 setrgbcolor 0 0 100 100 rectfill 5 setlinewidth } >>
            /Red exch definefont 20 scalefont setfont
            """ + " ";
        using var r = Render(font + "10 10 moveto (A) show");
        Assert.Equal(new SKColor(255, 0, 0), At(r, 20, 20));
        // BuildChar の中の色や線幅は外に漏れない
        Assert.Equal("0.0 0.0 0.0 1.0", Ps.Eval(font + "10 10 moveto (A) show currentrgbcolor currentlinewidth"));
    }

    [Fact]
    public void ImagemaskGlyphs()
    {
        // dvips のビットマップフォントと同じく BuildChar の中で imagemask を使う（上半分が黒の 2 × 2）
        using var r = Render("""
            << /FontType 3 /FontMatrix [1 0 0 1 0 0] /FontBBox [0 0 1 1] /Encoding StandardEncoding
               /BuildChar { pop pop 1 0 0 0 1 1 setcachedevice 2 2 true [2 0 0 -2 0 2] <C000> imagemask } >>
            /Bits exch definefont 40 scalefont setfont 10 10 moveto (AA) show
            """);
        Assert.Equal(SKColors.Black, At(r, 20, 40));     // 1 文字目の上半分
        Assert.Equal(SKColors.White, At(r, 20, 20));     // 下半分
        Assert.Equal(SKColors.Black, At(r, 60, 40));     // 2 文字目
    }

    [Theory]
    [InlineData("10 0 (ab) ashow", "110.0")]
    [InlineData("5 0 97 (ab) widthshow", "95.0")]
    [InlineData("5 0 97 1 0 (ab) awidthshow", "97.0")]
    [InlineData("(ab) [30 30] xshow", "70.0")]
    [InlineData("{ pop pop 7 0 rmoveto } (ab) kshow", "97.0")]
    [InlineData("(ab) true charpath", "90.0")]
    [InlineData("/triangle glyphshow", "50.0")]
    public void ShowVariants(string program, string x)
    {
        Assert.Equal(x, Ps.Eval(Use40 + "10 10 moveto " + program + " currentpoint pop"));
    }

    [Fact]
    public void CShowGivesWidthsFromProcedures()
    {
        Assert.Equal("[97 40.0 0.0 98 40.0 0.0]", Ps.Eval(Use40 + "10 10 moveto [ { } (ab) cshow ]"));
    }

    [Fact]
    public void ScaledAndRotatedType3Font()
    {
        // 90° 回したフォント: 字送りは上向き
        Assert.Equal("10.0 50.0", Ps.Eval(Squares + "/Squares findfont [0 40 -40 0 0 0] makefont setfont 10 10 moveto (a) show currentpoint"));
        Assert.Equal("3", Ps.Eval(Squares + "/Squares findfont /FontType get"));
        Assert.Equal("[0.04 0.0 0.0 0.04 0.0 0.0]", Ps.Eval(Squares + "/Squares findfont 40 scalefont /FontMatrix get"));
    }

    [Fact]
    public void Type3InSvg()
    {
        using var renderer = SkiaRenderer.CreateVector(100, 100);
        using (var interp = new PsInterpreter(renderer))
        {
            interp.Execute(Use40 + "10 10 moveto (ab) show");
        }

        var svg = XDocument.Load(new MemoryStream(renderer.EncodeSvg()));
        Assert.Contains(svg.Descendants(), e => e.Name.LocalName == "path");
        using var raster = SKBitmap.Decode(renderer.EncodePng());
        Assert.Equal(SKColors.Black, raster.GetPixel(20, 80));
    }

    [Fact]
    public void ErrorInsideBuildCharRestoresState()
    {
        using var renderer = new SkiaRenderer(100, 100);
        using var interp = new PsInterpreter(renderer);
        interp.Execute("""
            << /FontType 3 /FontMatrix [0.001 0 0 0.001 0 0] /FontBBox [0 0 1 1] /Encoding StandardEncoding
               /BuildChar { pop pop 1000 0 setcharwidth gsave 5 5 scale nosuchname } >>
            /Bad exch definefont 10 scalefont setfont
            { 10 10 moveto (A) show } stopped
            """);
        Assert.Equal("true", Tests.Ps.Format(interp));
        Assert.Equal(0, interp.GraphicsSaveDepth);
        Assert.Empty(interp.Type3Glyphs);
        Assert.Equal(renderer.DefaultMatrix, interp.Graphics.Ctm);
    }

    [Theory]
    [InlineData("/X << /FontType 3 /Encoding StandardEncoding /BuildChar { } >> definefont", "invalidfont", "definefont")]
    [InlineData("/X << /FontType 3 /FontMatrix [1 0 0 1 0 0] /BuildChar { } >> definefont", "invalidfont", "definefont")]
    [InlineData("/X << /FontType 3 /FontMatrix [1 0 0 1 0 0] /Encoding StandardEncoding >> definefont", "invalidfont", "definefont")]
    [InlineData("10 0 setcharwidth", "undefined", "setcharwidth")]
    [InlineData("1 2 3 4 5 6 setcachedevice", "undefined", "setcachedevice")]
    [InlineData("1 2 3 4 5 (x) setcachedevice", "typecheck", "setcachedevice")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }

    // charpath 用のフォント: a = 閉じた三角形を fill、b = 線幅 100 の線を stroke、c = 閉じていない 2 つのパスを fill、d = imagemask と fill
    private const string PathFont = """
        /P << /FontType 3 /FontMatrix [0.001 0 0 0.001 0 0] /FontBBox [0 0 1000 1000]
          /Encoding 256 array dup 0 1 255 { /.notdef put dup } for pop dup 97 /a put dup 98 /b put dup 99 /c put dup 100 /d put
          /BuildChar { exch begin Encoding exch get
             dup /a eq { 1000 0 setcharwidth 0 0 moveto 500 0 lineto 500 500 lineto closepath fill } if
             dup /b eq { 1000 0 setcharwidth 100 setlinewidth 0 0 moveto 500 0 lineto stroke } if
             dup /c eq { 1000 0 setcharwidth 0 0 moveto 200 0 lineto fill 300 0 moveto 500 0 lineto 500 200 lineto fill } if
             dup /d eq { 1000 0 setcharwidth 1 1 true [1 0 0 1 0 0] <80> imagemask 0 0 moveto 100 0 lineto 100 100 lineto fill } if
             pop end } >> definefont pop
        /P findfont 100 scalefont setfont
        /elements { { exch round cvi exch round cvi (m) } { exch round cvi exch round cvi (l) } { 6 { pop } repeat (c) } { (z) } pathforall } def

        """;

    /// <summary>Type 3 の charpath: BuildChar の中の塗り・線のパスを集める（Ghostscript 10.07 と同じパス）。</summary>
    [Theory]
    [InlineData("(a) false", "0 0 (m) 50 0 (l) 50 50 (l) (z) 100 0 (m)")]
    [InlineData("(b) false", "0 0 (m) 50 0 (l) 100 0 (m)")]                                // 線はパスそのまま
    [InlineData("(c) false", "0 0 (m) 20 0 (l) 30 0 (m) 50 0 (l) 50 20 (l) 100 0 (m)")]   // 閉じていないパスは閉じない
    [InlineData("(d) false", "0 0 (m) 10 0 (l) 10 10 (l) 100 0 (m)")]                     // imagemask は無視
    public void CharPathCollectsPaintedPaths(string args, string expected)
    {
        Assert.Equal(expected, Ps.Eval(PathFont + $"newpath 0 0 moveto {args} charpath elements"));
    }

    [Fact]
    public void CharPathStrokeOutlinesAndAdvance()
    {
        // true なら線を輪郭にする（線幅 100 × 0.1 = 10 → y は ±5）
        Assert.Equal("0 -5 50 5", Ps.Eval(PathFont + "newpath 0 0 moveto (b) true charpath pathbbox 4 array astore { round cvi } forall"));
        // 字送りは通常どおり。描いたものはページに残らない
        Assert.Equal("210.0 20.0", Ps.Eval(PathFont + "newpath 10 20 moveto (ab) false charpath currentpoint"));
        using var r = SkiaRenderer.Render(PathFont + "newpath 0 0 moveto (a) false charpath", 100, 100);
        Assert.Equal(SKColors.White, r.Bitmap.GetPixel(40, 95));
        // 集めたパスは塗れる
        using var filled = SkiaRenderer.Render(PathFont + "newpath 0 0 moveto (a) false charpath fill", 100, 100);
        Assert.Equal(SKColors.Black, filled.Bitmap.GetPixel(40, 95));
    }
}
