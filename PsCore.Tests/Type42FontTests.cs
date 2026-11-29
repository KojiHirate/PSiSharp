using PsCore.Engine;
using PsCore.Graphics;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>Type 42 フォント（TrueType を埋め込んだフォント）。ページは 100 × 100。</summary>
public class Type42FontTests
{
    private const int UnitsPerEm = 2048;

    // 0: .notdef（輪郭なし）, 1: 正方形（0..1024）, 2: 曲線上の点の無い輪郭（円に近い形）, 3: 複合（正方形 + 半分に縮めた正方形を右へ）,
    // 4: 短いベクトルの書き方（フラグ）を使った三角形
    private static readonly byte[][] Glyphs =
    [
        [],
        TrueTypeBuilder.SimpleGlyph([(0, 0, true), (1024, 0, true), (1024, 1024, true), (0, 1024, true)]),
        TrueTypeBuilder.SimpleGlyph([(1024, 0, false), (2048, 1024, false), (1024, 2048, false), (0, 1024, false)]),
        Composite(),
        ShortTriangle(),
    ];

    private static readonly int[] Advances = [1024, 1024, 2048, 2048, 512];

    private const string Encoding =
        "256 array 0 1 255 { 1 index exch /.notdef put } for dup 97 /square put dup 98 /circle put dup 99 /combo put dup 100 /tri put";

    private const string CharStrings = "<< /.notdef 0 /square 1 /circle 2 /combo 3 /tri 4 >>";

    private static byte[] Composite()
    {
        // フラグ 0x23 = 引数は 16 ビット・座標・続きあり、0x0B = 16 ビット・座標・一様な拡大縮小
        byte[] header = [0xFF, 0xFF, 0, 0, 0, 0, 0x06, 0x00, 0x04, 0x00];
        byte[] first = [0x00, 0x23, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00];
        byte[] second = [0x00, 0x0B, 0x00, 0x01, 0x04, 0x00, 0x00, 0x00, 0x20, 0x00];   // (1024, 0) へずらし 0.5 倍
        return [.. header, .. first, .. second];
    }

    private static byte[] ShortTriangle()
    {
        // (0,0) (200,0) (100,200): x / y を 1 バイトの差分（と「同じ」）で書く
        return
        [
            0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0xC8, 0x00, 0xC8,   // 輪郭 1 つ、外接矩形
            0x00, 0x02,                                                    // 最後の点の番号
            0x00, 0x00,                                                    // 命令なし
            0x37, 0x33, 0x27,                                              // フラグ
            0x00, 0xC8, 0x64,                                              // x: 0, +200, −100
            0x00, 0xC8,                                                    // y: 0,（同じ）, +200
        ];
    }

    private static string FontProgram(string name = "T42", bool glyphDirectory = false, int pieces = 2)
    {
        var font = TrueTypeBuilder.Font(UnitsPerEm, Glyphs, Advances, includeGlyf: !glyphDirectory);
        var directory = glyphDirectory
            ? "/GlyphDirectory << 1 <" + Convert.ToHexString(Glyphs[1]) + "> >> /MetricsCount 0"
            : "";
        return $"""
            /{name} << /FontType 42 /FontName /{name} /FontMatrix [1 0 0 1 0 0] /PaintType 0 /FontBBox [0 0 1 1]
              /Encoding {Encoding} /CharStrings {CharStrings} {directory}
              /sfnts {TrueTypeBuilder.Sfnts(font, pieces)} >> definefont pop
            """ + "\n";
    }

    private static SkiaRenderer Render(string program, string font = "") =>
        SkiaRenderer.Render((font.Length > 0 ? font : FontProgram()) + program, 100, 100);

    private static SKColor At(SkiaRenderer r, int x, int y) => r.Bitmap.GetPixel(x, 100 - y);

    private const string Use100 = "/T42 findfont 100 scalefont setfont ";

    [Fact]
    public void SimpleGlyphAndWidth()
    {
        // 正方形は 1024 / 2048 em = 0.5 em → 100 pt で 0..50
        using var r = Render(Use100 + "0 0 moveto (a) show");
        Assert.Equal(SKColors.Black, At(r, 25, 25));
        Assert.Equal(SKColors.White, At(r, 60, 25));
        Assert.Equal(SKColors.White, At(r, 25, 60));
        Assert.Equal("50.0 0.0", Ps.Eval(FontProgram() + Use100 + "(a) stringwidth"));
    }

    [Fact]
    public void OffCurvePointsMakeCurves()
    {
        // 曲線上の点が無い 4 点の輪郭は、間の中点を通る丸い形（中心は塗られ、四隅は塗られない）
        using var r = Render(Use100 + "0 0 moveto (b) show");
        Assert.Equal(SKColors.Black, At(r, 50, 50));
        Assert.Equal(SKColors.White, At(r, 5, 5));
        Assert.Equal(SKColors.White, At(r, 95, 95));
        Assert.Equal(SKColors.Black, At(r, 50, 20));    // 下の端は (50, 25) あたり
    }

    [Fact]
    public void CompositeGlyph()
    {
        // 正方形（0..50）と、その右に半分の大きさの正方形（50..75 × 0..25）
        using var r = Render(Use100 + "0 0 moveto (c) show");
        Assert.Equal(SKColors.Black, At(r, 25, 40));
        Assert.Equal(SKColors.Black, At(r, 62, 12));
        Assert.Equal(SKColors.White, At(r, 62, 40));
    }

    [Fact]
    public void ShortVectorFlags()
    {
        // 三角形 (0,0) (200,0) (100,200) フォントの単位 → 100 pt で (0,0) (9.8,0) (4.9,9.8)。400 pt で確かめる
        using var r = Render("/T42 findfont 400 scalefont setfont 0 0 moveto (d) show");
        Assert.Equal(SKColors.Black, At(r, 20, 10));
        Assert.Equal(SKColors.White, At(r, 5, 30));
        Assert.Equal(SKColors.White, At(r, 35, 30));
    }

    [Fact]
    public void GlyphDirectoryInsteadOfGlyf()
    {
        // glyf / loca の無いフォントでも /GlyphDirectory の字形で描ける（無い字形は描かない）
        using var r = Render(Use100 + "0 0 moveto (ab) show", FontProgram(glyphDirectory: true));
        Assert.Equal(SKColors.Black, At(r, 25, 25));
        Assert.Equal(SKColors.White, At(r, 75, 50));
    }

    [Fact]
    public void FontDictionaryAndReencoding()
    {
        Assert.Equal("42 [1.0 0.0 0.0 1.0 0.0 0.0] [100.0 0.0 0.0 100.0 0.0 0.0]",
            Ps.Eval(FontProgram() + "/T42 findfont dup /FontType get exch dup /FontMatrix get exch 100 scalefont /FontMatrix get"));
        Assert.Equal("50.0", Ps.Eval(FontProgram() + """
            /T42 findfont dup length dict begin
              { 1 index /FID ne { def } { pop pop } ifelse } forall
              /Encoding 256 array 0 1 255 { 1 index exch /.notdef put } for dup 120 /square put def
              currentdict
            end /Re exch definefont 100 scalefont setfont (x) stringwidth pop
            """));
        Assert.Equal("100.0", Ps.Eval(FontProgram() + Use100 + "0 0 moveto /circle glyphshow currentpoint pop"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void SfntsMayBeSplit(int pieces)
    {
        Assert.Equal("100.0", Ps.Eval(FontProgram(pieces: pieces) + Use100 + "(b) stringwidth pop"));
    }

    [Theory]
    [InlineData("/X << /FontType 42 /FontMatrix [1 0 0 1 0 0] /Encoding StandardEncoding /CharStrings << >> /sfnts [<0001>] >> definefont", "invalidfont")]
    [InlineData("/X << /FontType 42 /FontMatrix [1 0 0 1 0 0] /Encoding StandardEncoding /CharStrings << >> /sfnts [5] >> definefont", "invalidfont")]
    [InlineData("/X << /FontType 42 /Encoding StandardEncoding /CharStrings << >> /sfnts [<00010000000000000000000000>] >> definefont", "invalidfont")]
    public void Errors(string source, string error)
    {
        Ps.Error(source, error, "definefont");
    }

    /// <summary>
    /// 実在の TrueType（Windows の Arial）を Type 42 として埋め込み、字送りと描いた形が Skia で同じフォントを描いたものと一致すること。
    /// フォントが無い環境では省略する。
    /// </summary>
    [Fact]
    public void RealTrueTypeMatchesSkia()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf");
        if (!File.Exists(path))
        {
            return;
        }

        const string text = "Hamburgefonstiv ÇéñÅ";   // アクセント付きは複合字形
        var bytes = File.ReadAllBytes(path);
        using var typeface = SKTypeface.FromFile(path);
        using var skFont = new SKFont(typeface, 40) { LinearMetrics = true, Subpixel = true, Hinting = SKFontHinting.None };
        var glyphIds = skFont.GetGlyphs(text);
        var charStrings = string.Join(" ", text.Distinct().Select(c => $"/{c} {glyphIds[text.IndexOf(c)]}"));
        var encoding = "256 array 0 1 255 { 1 index exch /.notdef put } for " + string.Join(" ", text.Distinct().Select(c => $"dup {(int)c} /{c} put"));
        var font = $"/Arial42 << /FontType 42 /FontMatrix [1 0 0 1 0 0] /Encoding {encoding} /CharStrings << /.notdef 0 {charStrings} >> " +
                   $"/sfnts [ {string.Join(" ", bytes.Chunk(32000).Select(c => "<" + Convert.ToHexString(c) + ">"))} ] >> definefont pop ";

        // 字送り: hmtx の値（Skia の測り方と同じ）
        var width = Ps.EvalNumber(font + $"/Arial42 findfont 40 scalefont setfont ({text}) stringwidth pop");
        Assert.Equal(skFont.MeasureText(text), width, 1);

        // 形: Skia が同じフォントで描いたものとインクの量がほぼ同じ
        using var ours = SkiaRenderer.Render(font + $"/Arial42 findfont 40 scalefont setfont 2 30 moveto ({text}) show", 420, 80);
        using var reference = new SKBitmap(420, 80);
        using (var canvas = new SKCanvas(reference))
        {
            canvas.Clear(SKColors.White);
            // 同じフォントの輪郭（Skia が読んだもの）をパスとして塗る（文字の描画はアンチエイリアスに補正が入るので比べられない）
            using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            using var outline = skFont.GetTextPath(text, new SKPoint(2, 50));
            canvas.DrawPath(outline, paint);
        }

        // 濃さの合計で比べる
        static long Coverage(SKBitmap b) => Enumerable.Range(0, b.Height).Sum(y => Enumerable.Range(0, b.Width).Sum(x => 255L - b.GetPixel(x, y).Red));
        Assert.InRange(Coverage(ours.Bitmap), Coverage(reference) * 0.97, Coverage(reference) * 1.03);
    }
}
