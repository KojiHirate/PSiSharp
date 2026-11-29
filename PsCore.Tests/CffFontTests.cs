using System.Buffers.Binary;
using PsCore.Graphics;
using PsCore.Graphics.Cff;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>
/// CFF のフォント（FontType 2。FontSetInit の StartData で埋め込む）と Type 2 の命令列。フォントは <see cref="CffBuilder"/> で作る。
/// 字形の座標は 1000 単位で、1000 scalefont にしてユーザー空間の座標をそのまま比べる。
/// </summary>
public class CffFontTests
{
    // 字送り 600（rmoveto の 3 つ目の引数）、(100, 0)〜(600, 500) の正方形
    private const string Square = "600 100 0 rmoveto 500 500 -500 hlineto endchar";

    private static string Font(params (string Name, string Program)[] glyphs) =>
        CffBuilder.FontSet("T", CffBuilder.NameKeyed("T", glyphs, defaultWidth: 333));

    /// <summary>a の字形の外接矩形（制御点を含む。四捨五入した整数）。</summary>
    private static string BBox(string program, string font = "") =>
        Ps.Eval((font.Length > 0 ? font : Font(("a", program))) +
                "/T findfont 1000 scalefont setfont newpath 0 0 moveto (a) true charpath pathbbox 4 array astore { round cvi } forall");

    [Fact]
    public void StandardStringsTable()
    {
        Assert.Equal(391, CffStandardStrings.Names.Length);
        Assert.Equal("A", CffStandardStrings.Names[34]);
        Assert.Equal("zcaron", CffStandardStrings.Names[228]);
        Assert.Equal("Semibold", CffStandardStrings.Names[390]);
    }

    [Fact]
    public void FontSetDefinesTheFont()
    {
        var font = Font(("a", Square), ("b", "100 0 rmoveto 200 vlineto endchar"));
        Assert.Equal("2 true 3", Ps.Eval(font + "/T findfont dup /FontType get exch /CharStrings get /a known countdictstack"));
        // 字送り: 引数が 1 つ多ければ nominalWidthX + その値、無ければ defaultWidthX
        Assert.Equal("600.0 0.0 333.0 0.0", Ps.Eval(font + "/T findfont 1000 scalefont setfont (a) stringwidth (b) stringwidth"));
        using var r = SkiaRenderer.Render(font + "/T findfont 100 scalefont setfont 0 0 moveto (a) show", 100, 100);
        Assert.Equal(SKColors.Black, r.Bitmap.GetPixel(30, 100 - 25));
        Assert.Equal(SKColors.White, r.Bitmap.GetPixel(5, 100 - 25));
    }

    [Theory]
    [InlineData("0 0 rmoveto 100 0 100 100 0 100 rrcurveto endchar", "0 0 200 200")]
    [InlineData("0 0 rmoveto 10 100 50 50 100 hhcurveto endchar", "0 0 250 60")]
    [InlineData("0 0 rmoveto 10 100 50 50 100 vvcurveto endchar", "0 0 60 250")]
    [InlineData("0 0 rmoveto 100 50 50 100 hvcurveto endchar", "0 0 150 150")]
    [InlineData("0 0 rmoveto 100 50 50 100 30 vhcurveto endchar", "0 0 150 180")]
    [InlineData("0 0 rmoveto 100 50 50 100 100 50 50 100 hvcurveto endchar", "0 0 300 300")]
    [InlineData("0 0 rmoveto 0 100 100 100 100 0 0 -100 rcurveline endchar", "0 0 200 200")]
    [InlineData("0 0 rmoveto 100 0 0 100 100 0 0 100 rlinecurve endchar", "0 0 200 200")]
    [InlineData("0 0 rmoveto 50 50 50 0 50 -50 50 -50 50 0 50 50 50 flex endchar", "0 -50 300 50")]
    [InlineData("0 0 rmoveto 50 50 50 50 50 50 50 hflex endchar", "0 0 300 50")]
    [InlineData("0 0 rmoveto 50 10 50 20 50 50 50 -20 50 hflex1 endchar", "0 0 300 30")]
    [InlineData("0 0 rmoveto 50 10 50 20 50 0 50 -20 50 -10 50 flex1 endchar", "0 0 300 30")]
    [InlineData("0 0 rmoveto 100 hlineto 100 vlineto 50 vlineto endchar", "0 0 100 150")]
    [InlineData("0 0 rmoveto 100 100 200 hlineto endchar", "0 0 300 100")]
    [InlineData("0 0 rmoveto 1.5 2.25 rlineto endchar", "0 0 2 2")]
    public void PathCommands(string program, string bbox)
    {
        Assert.Equal(bbox, BBox(program));
    }

    [Theory]
    // ヒントの数でマスクの長さが変わる（9 本なら 2 バイト）。hintmask の前の引数は vstem
    [InlineData("1 1 2 2 3 3 4 4 5 5 6 6 7 7 8 8 9 9 hstemhm hintmask:FF80 0 0 rmoveto 100 100 rlineto endchar")]
    [InlineData("10 20 hstemhm 30 40 hintmask:C0 0 0 rmoveto 100 100 rlineto cntrmask:C0 endchar")]
    [InlineData("10 20 vstem 0 0 rmoveto 100 100 rlineto endchar")]
    public void HintsAreSkipped(string program)
    {
        Assert.Equal("0 0 100 100", BBox(program));
    }

    [Fact]
    public void WidthFromTheFirstStackClearingCommand()
    {
        Assert.Equal("500.0 0.0", Ps.Eval(Font(("a", "500 10 20 hstem 0 0 rmoveto 100 100 rlineto endchar")) + "/T findfont 1000 scalefont setfont (a) stringwidth"));
        Assert.Equal("250.0 0.0", Ps.Eval(Font(("a", "250 10 20 30 40 hintmask:C0 0 0 rmoveto endchar")) + "/T findfont 1000 scalefont setfont (a) stringwidth"));
        Assert.Equal("700.0 0.0", Ps.Eval(Font(("a", "700 endchar")) + "/T findfont 1000 scalefont setfont (a) stringwidth"));
    }

    [Fact]
    public void SubroutinesAndArithmetic()
    {
        var font = CffBuilder.FontSet("T", CffBuilder.NameKeyed("T", [("a", "0 0 rmoveto -107 callsubr -107 callgsubr endchar")],
            localSubrs: ["100 0 rlineto return"], globalSubrs: ["0 100 rlineto return"]));
        Assert.Equal("0 0 100 100", BBox("", font));

        Assert.Equal("0 0 100 200", BBox("0 0 rmoveto 7 0 put 0 get 7 eq 100 mul 200 100 1 2 ifelse 4 sqrt mul 2 div exch neg neg exch rlineto endchar"));
        Assert.Equal("0 0 30 40", BBox("0 0 rmoveto 10 20 30 3 1 roll drop 0 index add 2 mul rlineto endchar"));
        Assert.Equal("0 0 50 1", BBox("0 0 rmoveto -50 abs 1 0 and 1 or 0 not and rlineto endchar"));
    }

    [Fact]
    public void SeacInEndchar()
    {
        // endchar の 5 つの引数: 字送り adx ady bchar achar（StandardEncoding の A = 65、acute = 194）
        var font = Font(("A", "0 0 rmoveto 100 0 rlineto 0 100 rlineto endchar"), ("acute", "0 0 rmoveto 10 10 rlineto endchar"),
            ("a", "500 200 300 65 194 endchar"));
        Assert.Equal("0 0 210 310", BBox("", font));
        Assert.Equal("500.0", Ps.Eval(font + "/T findfont 1000 scalefont setfont (a) stringwidth pop"));
    }

    [Fact]
    public void CustomEncodingAndStrings()
    {
        // 独自の符号化（形式 0 と補足）と、標準文字列に無い名前
        var cff = CffBuilder.NameKeyed("T", [("mysquare", Square)], encoding: new Dictionary<int, string> { [65] = "mysquare", [66] = "mysquare" });
        var font = CffBuilder.FontSet("T", cff);
        Assert.Equal("600.0 600.0 0.0 /mysquare /mysquare",
            Ps.Eval(font + "/T findfont 1000 scalefont setfont (A) stringwidth pop (B) stringwidth pop (a) stringwidth pop /T findfont /Encoding get dup 65 get exch 66 get"));
    }

    [Fact]
    public void FontMatrixAndReencoding()
    {
        var cff = CffBuilder.NameKeyed("T", [("a", Square)], fontMatrix: [0.002, 0, 0, 0.002, 0, 0]);
        Assert.Equal("1.2 [0.002 0.0 0.0 0.002 0.0 0.0]", Ps.Eval(CffBuilder.FontSet("T", cff) + "/T findfont dup setfont (a) stringwidth pop exch /FontMatrix get"));

        // 再エンコード: 複製した辞書でも字形を引ける
        Assert.Equal("600.0", Ps.Eval(Font(("a", Square)) + """
            /T findfont dup length dict begin
              { 1 index /FID ne { def } { pop pop } ifelse } forall
              /Encoding 256 array 0 1 255 { 1 index exch /.notdef put } for dup 120 /a put def
              currentdict
            end /Re exch definefont 1000 scalefont setfont (x) stringwidth pop
            """));
        Assert.Equal("600.0", Ps.Eval(Font(("a", Square)) + "/T findfont 1000 scalefont setfont 0 0 moveto /a glyphshow currentpoint pop"));
    }

    [Theory]
    [InlineData(new byte[] { 2, 0, 4, 4 }, "invalidfont")]
    [InlineData(new byte[] { 1, 0, 4, 4, 0, 1, 4, 0, 0, 0, 1 }, "invalidfont")]
    public void BrokenCff(byte[] data, string error)
    {
        Ps.Error(CffBuilder.FontSet("T", data), error, "StartData");
    }

    [Fact]
    public void Errors()
    {
        Ps.Error(Font(("a", "0 0 rmoveto bogus endchar")) + "/T findfont 10 scalefont setfont 0 0 moveto (a) show", "invalidfont", "show");
        Ps.Error("/FontSetInit /ProcSet findresource begin /T 100 StartData abc", "ioerror", "StartData");
        Ps.Error("/FontSetInit /ProcSet findresource begin /T -1 StartData", "rangecheck", "StartData");
        Ps.Error("/FontSetInit /ProcSet findresource begin 5 1 StartData", "typecheck", "StartData");
    }

    /// <summary>OTF の CFF テーブル（無ければ null）。</summary>
    internal static byte[]? CffTable(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var otf = File.ReadAllBytes(path);
        var count = BinaryPrimitives.ReadUInt16BigEndian(otf.AsSpan(4));
        for (var k = 0; k < count; k++)
        {
            if (System.Text.Encoding.ASCII.GetString(otf, 12 + 16 * k, 4) == "CFF ")
            {
                var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(otf.AsSpan(12 + 16 * k + 8));
                var length = (int)BinaryPrimitives.ReadUInt32BigEndian(otf.AsSpan(12 + 16 * k + 12));
                return otf[offset..(offset + length)];
            }
        }

        return null;
    }

    /// <summary>
    /// 実在の CFF（Adobe Acrobat に同梱の Myriad Pro）を FontSet として埋め込み、全字形の字送りと輪郭の外接矩形が Skia の読んだものと一致すること、
    /// stringwidth が Skia の幅と一致すること。フォントが無い環境では省略する。
    /// </summary>
    [Fact]
    public void RealCffMatchesSkia()
    {
        const string path = @"C:\Program Files\Adobe\Acrobat DC\Acrobat\WebResources\Resource2\app1\fonts\MyriadPro-Regular.otf";
        if (CffTable(path) is not { } cff)
        {
            return;
        }

        using var typeface = SKTypeface.FromFile(path);
        using var skFont = new SKFont(typeface, 1000) { LinearMetrics = true, Subpixel = true, Hinting = SKFontHinting.None };
        var data = CffParser.Parse(cff)[0];
        for (var gid = 0; gid < data.CharStrings.Length; gid++)
        {
            var glyph = Type2Charstring.Run(data.CharStrings[gid], data.GlobalSubrs, data.Private!);
            Assert.Equal(skFont.GetGlyphWidths([(ushort)gid], null)[0], glyph.Width, 1);
            using var skPath = skFont.GetGlyphPath((ushort)gid);
            var expected = skPath?.TightBounds ?? SKRect.Empty;
            var actual = glyph.Path.TightBounds;
            Assert.Equal(expected.Left, actual.Left, 0);
            Assert.Equal(-expected.Bottom, actual.Top, 0);
            Assert.Equal(expected.Right, actual.Right, 0);
        }

        const string text = "Hamburgefonstiv AVW";
        var width = Ps.EvalNumber(CffBuilder.FontSet("MyriadPro-Regular", cff) + $"/MyriadPro-Regular findfont 40 scalefont setfont ({text}) stringwidth pop");
        using var font40 = new SKFont(typeface, 40) { LinearMetrics = true, Subpixel = true, Hinting = SKFontHinting.None };
        Assert.Equal(font40.MeasureText(text), width, 1);
    }
}
