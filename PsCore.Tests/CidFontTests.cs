using PsCore.Engine;
using PsCore.Filters;
using PsCore.Graphics;
using PsCore.Graphics.Cff;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>
/// CID フォントの埋め込みと合成フォント: CFF の CID フォント（FontSetInit）、CIDFontType 0 の Type 1 形式（CIDInit の StartData）、
/// CIDFontType 2（TrueType）、CMap（CIDInit の演算子・ファイル・Identity）、composefont、findfont の「CIDFont 名-CMap 名」、Type 0 の辞書。
/// </summary>
public class CidFontTests
{
    // CID 1: 字送り 1000、(0, 0)〜(500, 500) の正方形。CID 2: 字送り 500。CID 3: 字送り 250
    private static readonly string CffCid = CffBuilder.FontSet("CidTest", CffBuilder.CidKeyed("CidTest",
    [
        (1, "1000 0 0 rmoveto 500 500 -500 hlineto endchar"),
        (2, "500 0 0 rmoveto 250 250 -250 hlineto endchar"),
        (3, "250 0 0 rmoveto 100 100 -100 hlineto endchar"),
    ]));

    private static SKColor At(SkiaRenderer r, int x, int y) => r.Bitmap.GetPixel(x, r.Bitmap.Height - y);

    [Fact]
    public void CffCidFontWithIdentityCMap()
    {
        Assert.Equal("true 3", Ps.Eval(CffCid + "/CidTest /CIDFont resourcestatus exch pop exch pop countdictstack"));
        Assert.Equal("0 200.0 0.0",
            Ps.Eval(CffCid + "/F /Identity-H [/CidTest] composefont dup /FontType get exch 100 scalefont setfont <00010001> stringwidth"));
        // findfont の「CIDFont 名-CMap 名」でも合成フォントになる
        Assert.Equal("150.0 0.0", Ps.Eval(CffCid + "/CidTest-Identity-H findfont 100 scalefont setfont <00010002> stringwidth"));

        using var r = SkiaRenderer.Render(CffCid + "/CidTest-Identity-H findfont 100 scalefont setfont 0 10 moveto <00010002> show", 200, 100);
        Assert.Equal(SKColors.Black, At(r, 25, 30));    // CID 1: x 0〜50
        Assert.Equal(SKColors.White, At(r, 75, 30));    // 字送り 100 の残り
        Assert.Equal(SKColors.Black, At(r, 110, 20));   // CID 2: x 100〜125、y 10〜35
        Assert.Equal(SKColors.White, At(r, 110, 50));
    }

    [Fact]
    public void VerticalWritingUsesDefaultMetrics()
    {
        // Identity-V: 字送り (0, −1000)、字形の原点 v = (字幅 / 2, 880) → CID 1 の正方形は (−500, −880)〜(0, −380)
        Assert.Equal("0.0 -100.0", Ps.Eval(CffCid + "/CidTest-Identity-V findfont 100 scalefont setfont <0001> stringwidth"));
        Assert.Equal("0 12 50 62",
            Ps.Eval(CffCid + "/CidTest-Identity-V findfont 100 scalefont setfont newpath 50 100 moveto <0001> true charpath pathbbox 4 array astore { round cvi } forall"));
        Assert.Equal("50.0 -100.0", Ps.Eval(CffCid + "/CidTest-Identity-V findfont 100 scalefont setfont 50 100 moveto <00010001> show currentpoint"));
    }

    [Fact]
    public void ShowVariantsWithCompositeFonts()
    {
        // cshow の文字コードは CMap の 1 文字（2 バイト）
        Assert.Equal("[1 2 65535]", Ps.Eval(CffCid + "/CidTest-Identity-H findfont 100 scalefont setfont [ { pop pop } <00010002FFFF> cshow ]"));
        Assert.Equal("30.0 0.0", Ps.Eval(CffCid + "/CidTest-Identity-H findfont 10 scalefont setfont 0 0 moveto <00010002> [10 20] xshow currentpoint"));
        Ps.Error(CffCid + "/CidTest-Identity-H findfont 10 scalefont setfont 0 0 moveto {} <0001> kshow", "invalidfont", "kshow");
        Ps.Error(CffCid + "/CidTest-Identity-H findfont 10 scalefont setfont 0 0 moveto /a glyphshow", "invalidfont", "glyphshow");
    }

    private const string EmbeddedCMap = """
        /CIDInit /ProcSet findresource begin
        12 dict begin
        begincmap
        /CIDSystemInfo 3 dict dup begin /Registry (Adobe) def /Ordering (Test) def /Supplement 0 def end def
        /CMapName /Test-H def
        /CMapType 1 def
        /WMode 0 def
        2 begincodespacerange <00> <7F> <8000> <FFFF> endcodespacerange
        1 begincidrange <41> <43> 1 endcidrange
        1 begincidchar <8001> 2 endcidchar
        1 beginnotdefrange <00> <1F> 2 endnotdefrange
        1 beginbfchar <41> <0041> endbfchar
        endcmap
        CMapName currentdict /CMap defineresource pop
        end
        end

        """;

    [Fact]
    public void CMapWrittenWithCIDInit()
    {
        var setup = CffCid + EmbeddedCMap + "/CidTest-Test-H findfont 100 scalefont setfont ";
        Assert.Equal("3 /Test-H 0", Ps.Eval(CffCid + EmbeddedCMap + "countdictstack /Test-H /CMap findresource dup /CMapName get exch /WMode get"));
        // A B C → CID 1 2 3（字送り 100 50 25）、<8001> → CID 2、<01> → notdefrange の CID 2、<20> は対応なし → CID 0（このフォントの CID 0 は字送り 0）
        Assert.Equal("175.0 50.0 50.0 0.0", Ps.Eval(setup + "(ABC) stringwidth pop <8001> stringwidth pop <01> stringwidth pop <20> stringwidth pop"));
        // codespace に無い 1 バイト（<90>）は 1 バイトを CID 0 にする
        Assert.Equal("[65 32769 144]", Ps.Eval(setup + "[ { pop pop } <41800190> cshow ]"));
    }

    [Fact]
    public void UseCMapAndWMode()
    {
        const string derived = """
            /CIDInit /ProcSet findresource begin
            12 dict begin
            begincmap
            /CMapName /Test-V def
            /WMode 1 def
            /Test-H usecmap
            1 begincidchar <41> 3 endcidchar
            endcmap
            CMapName currentdict /CMap defineresource pop
            end
            end

            """;
        Assert.Equal("0.0 -100.0 1", Ps.Eval(CffCid + EmbeddedCMap + derived + "/CidTest-Test-V findfont dup 100 scalefont setfont (A) stringwidth 3 -1 roll /WMode get"));
        // 横書きで使うと、上書きした A → CID 3（字送り 25）、B は元の CMap のまま CID 2
        Assert.Equal("25.0 50.0", Ps.Eval(CffCid + EmbeddedCMap + derived + "/F /Test-V [/CidTest] composefont 100 scalefont setfont (A) stringwidth exch pop neg 4 div (B) stringwidth exch pop neg 2 div"));
    }

    [Fact]
    public void CMapFilesFromDirectory()
    {
        var directory = Directory.CreateTempSubdirectory("psisharp-cmap").FullName;
        try
        {
            File.WriteAllText(Path.Combine(directory, "Test-H"), "%!PS-Adobe-3.0 Resource-CMap\n" + EmbeddedCMap);
            File.WriteAllText(Path.Combine(directory, "Test-V"), """
                %!PS-Adobe-3.0 Resource-CMap
                /CIDInit /ProcSet findresource begin 12 dict begin begincmap
                /Test-H usecmap
                /CMapName /Test-V def /WMode 1 def
                endcmap CMapName currentdict /CMap defineresource pop end end
                """);
            using var interp = new PsInterpreter();
            interp.CMapDirectories.Add(directory);
            interp.Execute(CffCid + "/CidTest-Test-V findfont 100 scalefont setfont (AB) stringwidth /Test-H /CMap findresource /CMapName get");
            Assert.Equal("0.0 -200.0 /Test-H", Ps.Format(interp));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void CliCMapDirectoryOption()
    {
        var directory = Directory.CreateTempSubdirectory("psisharp-cmap").FullName;
        try
        {
            File.WriteAllText(Path.Combine(directory, "Test-H"), EmbeddedCMap);
            var input = Path.Combine(directory, "in.ps");
            File.WriteAllText(input, CffCid + "/CidTest-Test-H findfont 10 scalefont setfont (ABC) stringwidth pop =\n", System.Text.Encoding.Latin1);
            using var stdout = new StringWriter();
            var code = PsCli.Converter.Run([input, Path.Combine(directory, "out.png"), "--cmap-dir", directory], stdout, TextWriter.Null);
            Assert.Equal(0, code);
            Assert.StartsWith("17.5", stdout.ToString().Trim());   // 続けて出力したファイルの報告
            Assert.Throws<PsCli.CliUsageException>(() => PsCli.CliOptions.Parse(["a.ps", "b.png", "--cmap-dir", Path.Combine(directory, "missing")]));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ParseAndDecodeCMap()
    {
        var cmap = CMap.Parse(EmbeddedCMap, "X", _ => null);
        Assert.Equal("Test-H", cmap.Name);
        Assert.Equal(("Adobe", "Test", 0), cmap.SystemInfo);
        var decoded = cmap.Decode([0x41, 0x80, 0x01, 0x05, 0x20, 0x90]);
        Assert.Equal([(0, 1, 0x41, 1), (1, 2, 0x8001, 2), (3, 1, 5, 2), (4, 1, 0x20, 0), (5, 1, 0x90, 0)],
            decoded.Select(c => (c.Start, c.Length, c.Code, c.Cid)));

        var identity = CMap.Identity(vertical: true);
        Assert.Equal(1, identity.WMode);
        Assert.Equal([0x1234, 0xFFFF], identity.Decode([0x12, 0x34, 0xFF, 0xFF]).Select(c => c.Cid));
    }

    /// <summary>Ghostscript の CMap（Adobe の CMap）があれば、それで Shift_JIS が Adobe-Japan1 の CID になること（あ = 843、半角の A = 264、縦書きの長音 = 7891）。</summary>
    [Fact]
    public void RealCMapFile()
    {
        const string directory = @"C:\Program Files\gs\gs10.07.1\Resource\CMap";
        if (!File.Exists(Path.Combine(directory, "90ms-RKSJ-V")))
        {
            return;
        }

        using var interp = new PsInterpreter();
        interp.CMapDirectories.Add(directory);
        var cmap = Operators.CidOps.CMapOf(interp, Types.PsName.Literal("90ms-RKSJ-V"))!;
        Assert.Equal(1, cmap.WMode);
        Assert.Equal([843, 264, 7891], cmap.Decode([0x82, 0xA0, 0x41, 0x81, 0x5B]).Select(c => c.Cid));
    }

    // ---- CIDFontType 0（Type 1 の命令列を GlyphData に並べた形式） ----

    internal static string Type9Font(bool hex, string extra = "", string name = "T9")
    {
        byte[] Encrypt(string program) => Type1Crypt.Encrypt(Type1Builder.CharString(program), Type1Crypt.CharStringKey, new byte[4]);
        var subr = Encrypt("250 0 rlineto 0 250 rlineto return");
        var glyph1 = Encrypt("0 1000 hsbw 0 0 rmoveto 500 0 rlineto 0 500 rlineto -500 0 rlineto closepath endchar");
        var glyph2 = Encrypt("0 500 hsbw 0 0 rmoveto 0 callsubr closepath endchar");

        // CID の表（CIDCount + 1 = 4 個 × (FD 1 バイト + 位置 2 バイト)）・サブルーチンの表（2 個 × 2 バイト）・データ
        const int dataStart = 12 + 4;
        var subrStart = dataStart;
        var glyph1Start = subrStart + subr.Length;
        var glyph2Start = glyph1Start + glyph1.Length;
        var end = glyph2Start + glyph2.Length;
        var data = new List<byte>();
        foreach (var offset in new[] { glyph1Start, glyph1Start, glyph2Start, end })
        {
            data.AddRange([0, (byte)(offset >> 8), (byte)offset]);
        }

        data.AddRange([(byte)(subrStart >> 8), (byte)subrStart, (byte)(glyph1Start >> 8), (byte)glyph1Start]);
        data.AddRange(subr);
        data.AddRange(glyph1);
        data.AddRange(glyph2);

        var body = hex ? Convert.ToHexString([.. data]) : System.Text.Encoding.Latin1.GetString([.. data]);
        return $"""
            /CIDInit /ProcSet findresource begin
            20 dict begin
            /CIDFontName /{name} def
            /CIDFontType 0 def
            /CIDSystemInfo 3 dict dup begin /Registry (Adobe) def /Ordering (Identity) def /Supplement 0 def end def
            /FontBBox [0 0 1000 1000] def
            /FontMatrix [1 0 0 1 0 0] def
            /CIDMapOffset 0 def /FDBytes 1 def /GDBytes 2 def /CIDCount 3 def
            /FDArray 1 array dup 0 << /FontMatrix [0.001 0 0 0.001 0 0] /Private << /SubrMapOffset 12 /SDBytes 2 /SubrCount 1 >> >> put def
            {extra}
            ({(hex ? "Hex" : "Binary")}) {data.Count} StartData {body}

            """;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Type9CidFontFromGlyphData(bool hex)
    {
        var font = Type9Font(hex);
        Assert.Equal("3 true 100.0 50.0", Ps.Eval(font + "countdictstack /T9 /CIDFont resourcestatus exch pop exch pop /T9-Identity-H findfont 100 scalefont setfont <0001> stringwidth pop <0002> stringwidth pop"));
        Assert.Equal("0 0 25 25", Ps.Eval(font + "/T9-Identity-H findfont 100 scalefont setfont newpath 0 0 moveto <0002> true charpath pathbbox 4 array astore { round cvi } forall"));
        using var r = SkiaRenderer.Render(font + "/T9-Identity-H findfont 100 scalefont setfont 0 0 moveto <0001> show", 100, 100);
        Assert.Equal(SKColors.Black, At(r, 25, 25));
        Assert.Equal(SKColors.White, At(r, 75, 25));
    }

    // ---- CIDFontType 2（TrueType） ----

    internal static string Type11Font(string cidMap, string extra = "", string name = "T11")
    {
        byte[][] glyphs =
        [
            [],
            TrueTypeBuilder.SimpleGlyph([(0, 0, true), (1024, 0, true), (1024, 1024, true), (0, 1024, true)]),
            TrueTypeBuilder.SimpleGlyph([(0, 0, true), (512, 0, true), (512, 512, true), (0, 512, true)]),
        ];
        var font = TrueTypeBuilder.Font(2048, glyphs, [1024, 1024, 2048]);
        return $"""
            /{name} << /CIDFontName /{name} /CIDFontType 2 /FontType 11
              /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >>
              /FontMatrix [1 0 0 1 0 0] /FontBBox [0 0 1 1] /CIDCount 3 /GDBytes 2 /CIDMap {cidMap}
              /CharStrings << /.notdef 0 >> {extra} /sfnts {TrueTypeBuilder.Sfnts(font)} >> /CIDFont defineresource pop

            """;
    }

    [Theory]
    [InlineData("<000000010002>", "50.0 100.0")]       // CID 1 → グリフ 1、CID 2 → グリフ 2
    [InlineData("[<00000002> <0001>]", "100.0 50.0")]  // 文字列の配列（CID 1 → 2、CID 2 → 1）
    [InlineData("<< 1 2 2 1 >>", "100.0 50.0")]
    [InlineData("0", "50.0 100.0")]                    // 整数: グリフ番号 = CID + 0
    public void Type11CidFont(string cidMap, string widths)
    {
        Assert.Equal(widths, Ps.Eval(Type11Font(cidMap) + "/F /Identity-H [/T11] composefont 100 scalefont setfont <0001> stringwidth pop <0002> stringwidth pop"));
    }

    [Fact]
    public void Type11CidFontDraws()
    {
        using var r = SkiaRenderer.Render(Type11Font("<000000010002>") + "/T11-Identity-H findfont 100 scalefont setfont 0 0 moveto <00010002> show", 200, 100);
        Assert.Equal(SKColors.Black, At(r, 25, 25));   // CID 1: 0〜50
        Assert.Equal(SKColors.Black, At(r, 60, 10));   // CID 2: 50〜75 × 0〜25
        Assert.Equal(SKColors.White, At(r, 60, 40));
    }

    // ---- Type 0 の辞書・composefont のその他 ----

    [Fact]
    public void Type0DictionaryWithDefinefont()
    {
        Assert.Equal("100.0 0 9",
            Ps.Eval(CffCid + """
                /F << /FontType 0 /FMapType 9 /CMap /Identity-H /CMap findresource
                      /FDepVector [ /CidTest /CIDFont findresource ] /Encoding [0] /FontMatrix [1 0 0 1 0 0] >> definefont
                dup 100 scalefont setfont <0001> stringwidth pop exch dup /FontType get exch /FMapType get
                """));
        Ps.Error(CffCid + "/F << /FontType 0 /FMapType 9 /FDepVector [ /CidTest /CIDFont findresource ] >> definefont", "invalidfont", "definefont");
        Ps.Error("/F << /FontType 0 /FMapType 9 /CMap /Identity-H /FDepVector [ 1 ] >> definefont", "invalidfont", "definefont");
    }

    [Fact]
    public void ComposeFontFallsBackToOsFontsWhenNotEmbedded()
    {
        // 埋め込まれていない CIDFont は、従来どおり名前から OS のフォントに対応付ける
        Assert.Equal("/Mincho", Ps.Eval("/Mincho /90ms-RKSJ-H [/Ryumin-Light] composefont /FontName get"));
    }

    [Theory]
    [InlineData("/F /NoSuchCMap [ << /CIDFontType 0 >> ] composefont", "undefinedresource", "composefont")]
    [InlineData("/F /Identity-H [] composefont", "rangecheck", "composefont")]
    [InlineData("/F /Identity-H [ 5 ] composefont", "typecheck", "composefont")]
    [InlineData("/X << /CIDFontType 7 >> /CIDFont defineresource", "invalidfont", "defineresource")]
    [InlineData("/X << /CIDFontType 2 >> /CIDFont defineresource", "invalidfont", "defineresource")]
    [InlineData("/X << /CIDFontType 0 /FDArray [] /GlyphData () >> /CIDFont defineresource", "invalidfont", "defineresource")]
    [InlineData("/X 5 /CIDFont defineresource", "typecheck", "defineresource")]
    [InlineData("/CIDInit /ProcSet findresource begin 1 begincidrange <00> <01> endcidrange", "rangecheck", "endcidrange")]
    [InlineData("/CIDInit /ProcSet findresource begin 1 begincidrange <00> <01> (x) endcidrange", "typecheck", "endcidrange")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }

    /// <summary>
    /// 実在の CID フォント（Adobe Acrobat に同梱の小塚明朝 Pr6N、CFF の CID フォント）を埋め込み、CID ごとの字送りと形が Skia の読んだものと一致すること。
    /// フォントが無い環境では省略する。
    /// </summary>
    [Fact]
    public void RealCidFontMatchesSkia()
    {
        const string path = @"C:\Program Files\Adobe\Acrobat DC\Resource\CIDFont\KozMinPr6N-Regular.otf";
        if (CffFontTests.CffTable(path) is not { } cff)
        {
            return;
        }

        var data = CffParser.Parse(cff)[0];
        Assert.True(data.IsCid);
        using var typeface = SKTypeface.FromFile(path);
        using var skFont = new SKFont(typeface, 1000) { LinearMetrics = true, Subpixel = true, Hinting = SKFontHinting.None };
        var font = new CffCidFont(new Types.PsDict(), data);
        for (var gid = 0; gid < data.CharStrings.Length; gid += 7)
        {
            var glyph = font.GetGlyph(data.Charset[gid])!;
            Assert.Equal(skFont.GetGlyphWidths([(ushort)gid], null)[0], glyph.AdvanceX, 1);
            using var skPath = skFont.GetGlyphPath((ushort)gid);
            var expected = skPath?.TightBounds ?? SKRect.Empty;
            Assert.Equal(expected.Left, glyph.Path.TightBounds.Left, 0);
            Assert.Equal(-expected.Top, glyph.Path.TightBounds.Bottom, 0);
        }

        // PostScript から: あいう（CID 843 845 847）の字送りはどれも 1 em
        var width = Ps.EvalNumber(CffBuilder.FontSet("KozMinPr6N-Regular", cff) + "/KozMinPr6N-Regular-Identity-H findfont 10 scalefont setfont <034B034D034F> stringwidth pop");
        Assert.Equal(30, width, 3);
    }
}
