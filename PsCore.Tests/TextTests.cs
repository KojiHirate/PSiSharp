using PsCore.Engine;
using PsCore.Graphics;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>
/// テキストの計測と描画。グリフ形状はフォント依存なので、ピクセル検証は「インクの外接矩形」
/// （PostScript 座標）で向き・位置・大きさを確認する。
/// </summary>
public class TextTests
{
    private const string Helvetica40 = "/Helvetica findfont 40 scalefont setfont ";

    /// <summary>描画されたピクセル（ほぼ白でないもの）の外接矩形を PostScript 座標で返す。</summary>
    private static (double MinX, double MaxX, double MinY, double MaxY) InkBounds(SkiaRenderer r)
    {
        int minPx = int.MaxValue, maxPx = int.MinValue, minPy = int.MaxValue, maxPy = int.MinValue;
        for (var py = 0; py < r.Bitmap.Height; py++)
        {
            for (var px = 0; px < r.Bitmap.Width; px++)
            {
                var c = r.Bitmap.GetPixel(px, py);
                if ((c.Red + c.Green + c.Blue) / 3 < 200)
                {
                    minPx = Math.Min(minPx, px);
                    maxPx = Math.Max(maxPx, px);
                    minPy = Math.Min(minPy, py);
                    maxPy = Math.Max(maxPy, py);
                }
            }
        }

        Assert.True(minPx != int.MaxValue, "nothing was drawn");
        var s = r.PixelsPerPoint;
        return (minPx / s, (maxPx + 1) / s, r.PageHeight - (maxPy + 1) / s, r.PageHeight - minPy / s);
    }

    private static double[] Numbers(PsInterpreter interp) =>
        interp.Operands.Select(o => o switch
        {
            PsInt i => (double)i.Value,
            PsReal r => r.Value,
            _ => throw new InvalidOperationException($"not a number: {o}"),
        }).ToArray();

    private static double StringWidth(string fontSetup, string text) =>
        Numbers(Ps.Run(fontSetup + $"({text}) stringwidth"))[0];

    // ---- 描画（向き・位置） ----

    [Fact]
    public void ShowDrawsUprightTextAboveBaseline()
    {
        var width = StringWidth(Helvetica40, "HHH");
        using var r = SkiaRenderer.Render(Helvetica40 + "20 50 moveto (HHH) show", 300, 200);
        var ink = InkBounds(r);

        // 上下逆さまならベースライン（y = 50）より下にインクが出る
        Assert.InRange(ink.MinY, 49, 52);
        Assert.InRange(ink.MaxY, 70, 85);   // H の高さは 40pt フォントで約 28pt
        // 左右反転していれば x = 20 より左に出る
        Assert.InRange(ink.MinX, 19, 30);
        Assert.InRange(ink.MaxX, 20 + width * 0.8, 20 + width + 1);
    }

    [Fact]
    public void ShowRespectsRotation()
    {
        var width = StringWidth(Helvetica40, "HHH");
        using var r = SkiaRenderer.Render(Helvetica40 + "150 50 translate 90 rotate 0 0 moveto (HHH) show", 300, 300);
        var ink = InkBounds(r);

        // 90° 回転: 文字列は上方向へ進み、文字の「上」は −X 方向を向く
        Assert.InRange(ink.MinY, 49, 60);
        Assert.InRange(ink.MaxY, 50 + width * 0.8, 50 + width + 1);
        Assert.InRange(ink.MaxX, 148, 152);
        Assert.InRange(ink.MinX, 115, 130);
    }

    [Fact]
    public void ShowRespectsScaleAndMakefont()
    {
        const string text = "0 0 0 setrgbcolor 10 50 moveto (HHH) show";
        using var normal = SkiaRenderer.Render("/Helvetica findfont 20 scalefont setfont " + text, 400, 200);
        using var wide = SkiaRenderer.Render("/Helvetica findfont 20 scalefont setfont 2 1 scale " + text.Replace("10 50", "5 50"), 400, 200);
        using var tall = SkiaRenderer.Render("/Helvetica findfont [20 0 0 40 0 0] makefont setfont " + text, 400, 200);

        var n = InkBounds(normal);
        var w = InkBounds(wide);
        var t = InkBounds(tall);
        var (nw, nh) = (n.MaxX - n.MinX, n.MaxY - n.MinY);

        // インクの外接矩形はアンチエイリアスのため各辺 ±1px 程度ぶれるので、2px の許容誤差で比較する
        const double tolerance = 2;
        Assert.InRange(w.MaxX - w.MinX, 2 * nw - tolerance, 2 * nw + tolerance);
        Assert.InRange(w.MaxY - w.MinY, nh - tolerance, nh + tolerance);
        Assert.InRange(t.MaxX - t.MinX, nw - tolerance, nw + tolerance);
        Assert.InRange(t.MaxY - t.MinY, 2 * nh - tolerance, 2 * nh + tolerance);
    }

    [Fact]
    public void ShowUsesCurrentColor()
    {
        using var r = SkiaRenderer.Render(Helvetica40 + "1 0 0 setrgbcolor 20 50 moveto (HHH) show", 300, 200);
        var reddest = Enumerable.Range(0, r.Bitmap.Height)
            .SelectMany(y => Enumerable.Range(0, r.Bitmap.Width).Select(x => r.Bitmap.GetPixel(x, y)))
            .Where(c => c != SKColors.White)
            .MinBy(c => c.Green);
        Assert.True(reddest.Red > 240 && reddest.Green < 20 && reddest.Blue < 20, $"unexpected ink color {reddest}");
    }

    [Fact]
    public void TextIsClipped()
    {
        using var r = SkiaRenderer.Render(
            Helvetica40 +
            "newpath 0 0 moveto 60 0 lineto 60 200 lineto 0 200 lineto closepath clip " +
            "newpath 20 50 moveto (HHHHHH) show",
            300, 200);
        var ink = InkBounds(r);
        Assert.InRange(ink.MaxX, 50, 61);
    }

    // ---- stringwidth / カレントポイント ----

    [Fact]
    public void StringWidthScalesWithFontSize()
    {
        var w10 = Numbers(Ps.Run("/Helvetica findfont 10 scalefont setfont (Hello) stringwidth"));
        var w20 = Numbers(Ps.Run("/Helvetica findfont 20 scalefont setfont (Hello) stringwidth"));

        Assert.InRange(w10[0], 15, 35);   // Helvetica 10pt の "Hello" は約 23pt
        Assert.Equal(0, w10[1], precision: 4);
        Assert.Equal(2 * w10[0], w20[0], precision: 3);
        Assert.Equal("0.0 0.0", Ps.Eval("/Helvetica findfont 10 scalefont setfont () stringwidth"));
    }

    [Fact]
    public void StringWidthFollowsFontMatrixRotation()
    {
        var plain = Numbers(Ps.Run("/Helvetica findfont 10 scalefont setfont (Hello) stringwidth"));
        var rotated = Numbers(Ps.Run("/Helvetica findfont [0 10 -10 0 0 0] makefont setfont (Hello) stringwidth"));
        Assert.Equal(0, rotated[0], precision: 3);
        Assert.Equal(plain[0], rotated[1], precision: 3);
    }

    [Fact]
    public void CourierIsMonospaced()
    {
        if (!FontResolver.Resolve("Courier").IsFixedPitch)
        {
            return; // 等幅フォントが見つからない環境では検証しない
        }

        const string courier = "/Courier findfont 10 scalefont setfont ";
        Assert.Equal(StringWidth(courier, "iiii"), StringWidth(courier, "MMMM"), precision: 3);
        Assert.Equal(24.0, StringWidth(courier, "MMMM"), precision: 1); // Courier の送り幅は 0.6em
    }

    [Theory]
    [InlineData("")]
    [InlineData("2 2 scale ")]
    [InlineData("30 rotate ")]
    public void ShowAdvancesCurrentPointByStringWidth(string transform)
    {
        var interp = Ps.Run($"{transform}/Helvetica findfont 12 scalefont setfont " +
                            "10 20 moveto (Hello) stringwidth (Hello) show currentpoint");
        var v = Numbers(interp);
        Assert.Equal(10 + v[0], v[2], precision: 3);
        Assert.Equal(20 + v[1], v[3], precision: 3);
    }

    [Fact]
    public void ConsecutiveShowsContinueFromPreviousEnd()
    {
        var both = Numbers(Ps.Run("/Helvetica findfont 12 scalefont setfont 0 0 moveto (ab) show (cd) show currentpoint"));
        var once = Numbers(Ps.Run("/Helvetica findfont 12 scalefont setfont 0 0 moveto (abcd) show currentpoint"));
        Assert.Equal(once[0], both[0], precision: 2);
    }

    // ---- フォントオブジェクト ----

    [Fact]
    public void FindfontScalefontMakefontProduceNewFonts()
    {
        var interp = Ps.Run("/Helvetica findfont dup 10 scalefont dup [2 0 0 1 0 0] makefont");
        var made = interp.Operands.Pop<PsFont>();
        var scaled = interp.Operands.Pop<PsFont>();
        var found = interp.Operands.Pop<PsFont>();

        Assert.Equal("Helvetica", found.Name);
        Assert.Equal(SKMatrix.Identity, found.FontMatrix);
        Assert.Equal(SKMatrix.CreateScale(10, 10), scaled.FontMatrix);
        Assert.Equal(SKMatrix.CreateScale(20, 10), made.FontMatrix);
        Assert.Same(found.Typeface, made.Typeface);
        Assert.Equal("fonttype", found.TypeName);
    }

    [Fact]
    public void FindfontAcceptsStringsAndUnknownNames()
    {
        Assert.Equal("Times-Roman", Ps.Run("(Times-Roman) findfont").Operands.Pop<PsFont>().Name);
        var unknown = Ps.Run("/NoSuchFont-Bold findfont").Operands.Pop<PsFont>();
        Assert.NotNull(unknown.Typeface);
    }

    [Fact]
    public void CurrentFontIsSavedByGsave()
    {
        Assert.Equal("null", Ps.Eval("currentfont"));

        var interp = Ps.Run("""
            /Helvetica findfont 10 scalefont setfont
            gsave /Courier findfont 20 scalefont setfont grestore
            currentfont
            """);
        var font = interp.Operands.Pop<PsFont>();
        Assert.Equal("Helvetica", font.Name);
        Assert.Equal(SKMatrix.CreateScale(10, 10), font.FontMatrix);
    }

    [Theory]
    [InlineData("Times-Roman", "Times", false, false)]
    [InlineData("Times-BoldItalic", "Times", true, true)]
    [InlineData("Helvetica", "Helvetica", false, false)]
    [InlineData("Helvetica-Oblique", "Helvetica", false, true)]
    [InlineData("Helvetica-Narrow-Bold", "Helvetica-Narrow", true, false)]
    [InlineData("Courier-BoldOblique", "Courier", true, true)]
    [InlineData("MyFont-Bold", "MyFont", true, false)]
    [InlineData("Plain", "Plain", false, false)]
    public void FontNamesAreParsed(string name, string family, bool bold, bool italic)
    {
        Assert.Equal((family, bold, italic), FontResolver.Parse(name));
    }

    [Fact]
    public void BoldVariantsResolveToHeavierTypefaces()
    {
        Assert.True(FontResolver.Resolve("Helvetica-Bold").FontStyle.Weight > FontResolver.Resolve("Helvetica").FontStyle.Weight);
        Assert.Same(FontResolver.Resolve("Times-Roman"), FontResolver.Resolve("Times-Roman"));
    }

    [Theory]
    [InlineData("0 0 moveto (a) show", "invalidfont", "show")]
    [InlineData("(a) stringwidth", "invalidfont", "stringwidth")]
    [InlineData("/Helvetica findfont setfont (a) show", "nocurrentpoint", "show")]
    [InlineData("1 setfont", "typecheck", "setfont")]
    [InlineData("1 findfont", "typecheck", "findfont")]
    [InlineData("/Helvetica findfont (x) scalefont", "typecheck", "scalefont")]
    [InlineData("/Helvetica findfont [1 0 0] makefont", "rangecheck", "makefont")]
    [InlineData("/Helvetica findfont 10 scalefont setfont 0 0 moveto 5 show", "typecheck", "show")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }
}
