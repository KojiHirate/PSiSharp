using System.Text;
using PsCore.Engine;
using PsCore.Graphics;
using PsCore.Lexer;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>
/// 日本語テキスト: 8 進・16 進表記で書いた多バイト文字コードがバイト列（内部形式）になり、
/// 日本語フォントの CMap（RKSJ / EUC / H / UniJIS-UTF8 / UniJIS-UCS2）に従って文字として描画・計測されること。
/// </summary>
public class JapaneseTextTests
{
    // 「あい」の各エンコーディングでのバイト列
    private static readonly byte[] SjisAi = [0x82, 0xA0, 0x82, 0xA2];
    private static readonly byte[] EucAi = [0xA4, 0xA2, 0xA4, 0xA4];
    private static readonly byte[] JisAi = [0x24, 0x22, 0x24, 0x24];
    private static readonly byte[] Utf8Ai = [0xE3, 0x81, 0x82, 0xE3, 0x81, 0x84];
    private static readonly byte[] Ucs2Ai = [0x30, 0x42, 0x30, 0x44];

    private static bool JapaneseFontAvailable => FontResolver.SupportsJapanese(FontResolver.Resolve("Ryumin-Light-RKSJ-H"));

    private static byte[] Bytes(string psStringLiteral) =>
        Assert.IsType<PsString>(Assert.Single(PsLexer.ParseAll(psStringLiteral))).ToArray();

    // ---- 8 進・16 進表記 → 内部形式（バイト列） ----

    [Theory]
    [InlineData(@"(\202\240\202\242)")]          // 8 進エスケープ（Shift_JIS）
    [InlineData("<82A082A2>")]                    // 16 進文字列
    [InlineData("<82 A0\n82 a2>")]                // 空白・改行・小文字を含む 16 進
    [InlineData(@"(\202\240\202)<A2>")]           // 複数リテラルの組み合わせ（下で連結して検証）
    public void OctalAndHexNotationsProduceShiftJisBytes(string source)
    {
        var bytes = PsLexer.ParseAll(source).SelectMany(o => Assert.IsType<PsString>(o).ToArray()).ToArray();
        Assert.Equal(SjisAi, bytes);
    }

    [Fact]
    public void OctalEscapesMixWithAscii()
    {
        // 「Aあ」= 41 82 A0。8 進は最大 3 桁なので直後の数字は通常の文字として扱われる
        Assert.Equal([0x41, 0x82, 0xA0], Bytes(@"(A\202\240)"));
        Assert.Equal([0x82, 0xA0, 0x31], Bytes(@"(\202\2401)"));
        Assert.Equal([0x0A, 0x01, 0x32], Bytes(@"(\12\0012)"));
    }

    [Fact]
    public void HexStringsOfEveryEncodingAreKeptAsBytes()
    {
        Assert.Equal(EucAi, Bytes("<A4A2A4A4>"));
        Assert.Equal(JisAi, Bytes("<24222424>"));
        Assert.Equal(Utf8Ai, Bytes("<E38182E38184>"));
        Assert.Equal(Ucs2Ai, Bytes("<30423044>"));
    }

    [Fact]
    public void JapaneseCharactersInSourceBecomeUtf8()
    {
        // C# の文字列に直接書いた日本語は UTF-8 のバイト列になる（以前は '?' になっていた）
        Assert.Equal(Utf8Ai, Bytes("(あい)"));
        Assert.Equal([0xF0, 0xA0, 0xAE, 0xB7], Bytes("(𠮷)"));     // サロゲートペア
        Assert.Equal([0xE9], Bytes("(é)"));                        // U+00FF 以下は従来どおり 1 バイト
        Assert.Equal(Utf8Ai, PsString.FromText("あい").ToArray());
    }

    [Fact]
    public void LatinOneSourceKeepsRawMultibyteBytes()
    {
        // PsCli は .ps を Latin-1 で読むので、ファイル内の生の Shift_JIS バイトはそのまま保たれる
        var source = Encoding.Latin1.GetString([(byte)'(', .. SjisAi, (byte)')']);
        Assert.Equal(SjisAi, Bytes(source));
    }

    [Fact]
    public void StringOperatorsWorkOnBytes()
    {
        // 文字列は内部ではバイト列なので、length / get は PostScript どおりバイト単位
        Assert.Equal("4 130", Ps.Eval("<82A082A2> dup length exch 0 get"));
    }

    // ---- バイト列 → 文字（CMap ごとの解釈） ----

    [Theory]
    [InlineData(PsTextEncoding.ShiftJis, new byte[] { 0x82, 0xA0, 0x82, 0xA2 }, "あい")]
    [InlineData(PsTextEncoding.ShiftJis, new byte[] { 0x41, 0xB1, 0x88, 0x9F }, "Aｱ亜")]   // ASCII・半角カナ・漢字
    [InlineData(PsTextEncoding.EucJp, new byte[] { 0xA4, 0xA2, 0xA4, 0xA4 }, "あい")]
    [InlineData(PsTextEncoding.EucJp, new byte[] { 0xB0, 0xA1 }, "亜")]
    [InlineData(PsTextEncoding.Jis, new byte[] { 0x24, 0x22, 0x24, 0x24 }, "あい")]
    [InlineData(PsTextEncoding.Jis, new byte[] { 0x30, 0x21 }, "亜")]
    [InlineData(PsTextEncoding.Jis, new byte[] { 0x24, 0x22, 0x80 }, "あ�")]           // 範囲外・端数は U+FFFD
    [InlineData(PsTextEncoding.Utf8, new byte[] { 0xE3, 0x81, 0x82, 0xE3, 0x81, 0x84 }, "あい")]
    [InlineData(PsTextEncoding.Utf16BE, new byte[] { 0x30, 0x42, 0x30, 0x44 }, "あい")]
    [InlineData(PsTextEncoding.Utf32BE, new byte[] { 0, 0, 0x30, 0x42 }, "あ")]
    [InlineData(PsTextEncoding.Latin1, new byte[] { 0x82, 0xA0 }, "\u0082 ")]
    public void BytesAreDecodedPerEncoding(PsTextEncoding encoding, byte[] bytes, string expected)
    {
        Assert.Equal(expected, TextDecoder.Decode(bytes, encoding));
    }

    [Theory]
    [InlineData("Ryumin-Light-RKSJ-H", "Ryumin-Light", "RKSJ-H", PsTextEncoding.ShiftJis)]
    [InlineData("Ryumin-Light-90ms-RKSJ-H", "Ryumin-Light", "90ms-RKSJ-H", PsTextEncoding.ShiftJis)]
    [InlineData("GothicBBB-Medium-RKSJ-V", "GothicBBB-Medium", "RKSJ-V", PsTextEncoding.ShiftJis)]
    [InlineData("GothicBBB-Medium-EUC-H", "GothicBBB-Medium", "EUC-H", PsTextEncoding.EucJp)]
    [InlineData("HeiseiMin-W3-UniJIS-UTF8-H", "HeiseiMin-W3", "UniJIS-UTF8-H", PsTextEncoding.Utf8)]
    [InlineData("HeiseiKakuGo-W5-UniJIS-UCS2-H", "HeiseiKakuGo-W5", "UniJIS-UCS2-H", PsTextEncoding.Utf16BE)]
    [InlineData("KozMinPro-Regular-UniJIS-UTF16-H", "KozMinPro-Regular", "UniJIS-UTF16-H", PsTextEncoding.Utf16BE)]
    [InlineData("KozGoPro-Bold-UniJIS-UTF32-H", "KozGoPro-Bold", "UniJIS-UTF32-H", PsTextEncoding.Utf32BE)]
    [InlineData("Ryumin-Light-H", "Ryumin-Light", "H", PsTextEncoding.Jis)]
    [InlineData("GothicBBB-Medium-V", "GothicBBB-Medium", "V", PsTextEncoding.Jis)]
    [InlineData("Helvetica", "Helvetica", null, PsTextEncoding.Latin1)]
    [InlineData("Times-Roman", "Times-Roman", null, PsTextEncoding.Latin1)]
    [InlineData("MyFont-H", "MyFont-H", null, PsTextEncoding.Latin1)]          // 日本語フォント名でなければ -H は CMap ではない
    public void CompositeFontNamesAreSplitIntoCidFontAndCMap(string name, string baseFont, string? cmap, PsTextEncoding encoding)
    {
        Assert.Equal((baseFont, cmap), FontResolver.SplitCMap(name));
        Assert.Equal(encoding, FontResolver.ResolveEncoding(name));
    }

    [Fact]
    public void FindfontKeepsEncodingThroughScalefontAndMakefont()
    {
        var font = Ps.Run("/Ryumin-Light-RKSJ-H findfont 10 scalefont [1 0 0.2 1 0 0] makefont").Operands.Pop<PsFont>();
        Assert.Equal(PsTextEncoding.ShiftJis, font.TextEncoding);
        Assert.Equal(PsTextEncoding.Latin1, Ps.Run("/Helvetica findfont").Operands.Pop<PsFont>().TextEncoding);
    }

    // ---- 計測・描画（日本語フォントが必要） ----

    private static double Width(string fontName, string stringLiteral) =>
        Ps.Run($"/{fontName} findfont 10 scalefont setfont {stringLiteral} stringwidth pop").Operands.PopNumber();

    [Fact]
    public void SameTextMeasuresTheSameInEveryEncoding()
    {
        if (!JapaneseFontAvailable)
        {
            return; // 日本語フォントの無い環境では検証しない
        }

        var sjisHex = Width("Ryumin-Light-RKSJ-H", "<82A082A2>");
        Assert.InRange(sjisHex, 15, 21);    // 全角 2 文字 × 10pt ≒ 20pt

        Assert.Equal(sjisHex, Width("Ryumin-Light-RKSJ-H", @"(\202\240\202\242)"), precision: 3);
        Assert.Equal(sjisHex, Width("Ryumin-Light-EUC-H", "<A4A2A4A4>"), precision: 3);
        Assert.Equal(sjisHex, Width("Ryumin-Light-H", "<24222424>"), precision: 3);
        Assert.Equal(sjisHex, Width("Ryumin-Light-UniJIS-UTF8-H", "<E38182E38184>"), precision: 3);
        Assert.Equal(sjisHex, Width("Ryumin-Light-UniJIS-UTF8-H", "(あい)"), precision: 3);
        Assert.Equal(sjisHex, Width("Ryumin-Light-UniJIS-UCS2-H", "<30423044>"), precision: 3);

        // 欧文フォントでは同じバイト列が Latin-1 の 4 文字として計測される（＝文字として解釈されていない）
        Assert.NotEqual(sjisHex, Width("Helvetica", "<82A082A2>"), precision: 1);
    }

    [Fact]
    public void ShowAdvancesByDecodedTextWidth()
    {
        if (!JapaneseFontAvailable)
        {
            return;
        }

        var v = Ps.Run("/GothicBBB-Medium-RKSJ-H findfont 12 scalefont setfont 10 20 moveto " +
                       "<82A082A2> stringwidth <82A082A2> show currentpoint")
            .Operands.Select(o => o is PsReal r ? r.Value : ((PsInt)o).Value).ToArray();
        Assert.Equal(10 + v[0], v[2], precision: 3);
        Assert.Equal(20 + v[1], v[3], precision: 3);
    }

    [Fact]
    public void RenderingIsIdenticalAcrossEncodingsAndUpright()
    {
        if (!JapaneseFontAvailable)
        {
            return;
        }

        static SkiaRenderer Draw(string font, string text) =>
            SkiaRenderer.Render($"/{font} findfont 40 scalefont setfont 10 30 moveto {text} show", 120, 80);

        using var sjis = Draw("Ryumin-Light-RKSJ-H", @"(\202\240\202\242)");
        using var utf8 = Draw("Ryumin-Light-UniJIS-UTF8-H", "(あい)");
        using var latin = Draw("Helvetica", @"(\202\240\202\242)");

        Assert.Equal(sjis.Bitmap.Pixels, utf8.Bitmap.Pixels);
        Assert.NotEqual(sjis.Bitmap.Pixels, latin.Bitmap.Pixels);

        // 正立していれば、インクはほぼベースライン（y = 30）より上にある
        var inkRows = Enumerable.Range(0, sjis.Bitmap.Height)
            .Where(py => Enumerable.Range(0, sjis.Bitmap.Width).Any(px => sjis.Bitmap.GetPixel(px, py).Red < 128))
            .ToArray();
        Assert.NotEmpty(inkRows);
        var topPs = 80 - inkRows.Min();
        var bottomPs = 80 - inkRows.Max() - 1;
        Assert.InRange(topPs, 55, 75);       // 40pt の かな の上端
        Assert.InRange(bottomPs, 20, 34);    // ベースライン付近（かなは少しベースラインより下まで描かれる）
    }

    [Fact]
    public void GothicAndMinchoNamesResolveToJapaneseFonts()
    {
        if (!JapaneseFontAvailable)
        {
            return;
        }

        Assert.True(FontResolver.SupportsJapanese(FontResolver.Resolve("GothicBBB-Medium-RKSJ-H")));
        Assert.True(FontResolver.SupportsJapanese(FontResolver.Resolve("HeiseiMin-W3-UniJIS-UTF8-H")));
        Assert.True(
            FontResolver.Resolve("HeiseiKakuGo-W9-EUC-H").FontStyle.Weight >= FontResolver.Resolve("HeiseiKakuGo-W3-EUC-H").FontStyle.Weight);
    }
}
