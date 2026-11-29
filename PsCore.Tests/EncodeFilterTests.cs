using System.IO.Compression;
using System.Text;
using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Tests;

/// <summary>エンコードフィルタ（出力先: 文字列・ファイル・プロシージャ）と CCITTFaxDecode / CCITTFaxEncode。</summary>
public class EncodeFilterTests
{
    // 出力先の文字列に書いてから、書けた部分を取り出す
    private static byte[] Encode(string data, string filter, int capacity = 4096)
    {
        var interp = Ps.Run($"/buf {capacity} string def /f buf {filter} filter def f {data} writestring f closefile");
        var buf = (PsString)interp.Dictionaries.Lookup(PsName.Literal("buf"));
        var bytes = buf.ToArray();
        var end = Array.FindLastIndex(bytes, b => b != 0);
        return bytes[..(end + 1)];
    }

    private static string Text(byte[] bytes) => Encoding.Latin1.GetString(bytes);

    // エンコードしてから同じ種類のデコードで戻す（PostScript だけで）
    private static string RoundTrip(string data, string encode, string decode) => Ps.Eval($"""
        /buf 100000 string def
        /f buf {encode} filter def f {data} writestring f closefile
        /n buf length def
        buf {decode} filter n string readstring pop
        """);

    [Theory]
    [InlineData("(Hello)", "/ASCIIHexEncode", "48656C6C6F>")]
    [InlineData("(Man )", "/ASCII85Encode", "9jqo^~>")]
    [InlineData("<00000000>", "/ASCII85Encode", "z~>")]
    [InlineData("(Man sure.)", "/ASCII85Encode", "9jqo^F*2M7/c~>")]
    [InlineData("(abc)", "/NullEncode", "abc")]
    public void TextEncoders(string data, string filter, string expected)
    {
        Assert.Equal(expected, Text(Encode(data, filter)));
    }

    [Fact]
    public void RunLengthEncode()
    {
        // 「aaaa」は 257 − 4 = 253 と a、「bc」は 1 と bc、最後に 128（EOD）
        Assert.Equal(new byte[] { 253, (byte)'a', 1, (byte)'b', (byte)'c', 128 }, Encode("(aaaabc)", "0 /RunLengthEncode"));
        // recordsize 2: 並びがレコードの境目をまたがない
        Assert.Equal(new byte[] { 255, (byte)'a', 255, (byte)'a', 128 }, Encode("(aaaa)", "2 /RunLengthEncode"));
    }

    [Theory]
    [InlineData("/ASCIIHexEncode", "/ASCIIHexDecode")]
    [InlineData("/ASCII85Encode", "/ASCII85Decode")]
    [InlineData("0 /RunLengthEncode", "/RunLengthDecode")]
    [InlineData("/LZWEncode", "/LZWDecode")]
    [InlineData("<< /EarlyChange 0 >> /LZWEncode", "<< /EarlyChange 0 >> /LZWDecode")]
    [InlineData("/FlateEncode", "/FlateDecode")]
    public void RoundTrips(string encode, string decode)
    {
        var text = string.Concat(Enumerable.Range(0, 300).Select(k => $"line {k % 37} abcabcabc "));
        Assert.Equal($"({text})", RoundTrip($"({text})", encode, decode));
    }

    [Fact]
    public void LzwRoundTripPastTableReset()
    {
        // 表（4096）を何度も作り直すほど長く、繰り返しの少ないデータ
        var random = new Random(1);
        var bytes = new byte[60000];
        random.NextBytes(bytes);
        for (var k = 0; k < bytes.Length; k++)
        {
            bytes[k] = (byte)('a' + bytes[k] % 20);
        }

        var hex = Convert.ToHexString(bytes);
        var interp = Ps.Run($"""
            /buf 200000 string def
            /f buf /LZWEncode filter def f <{hex}> writestring f closefile
            /out {bytes.Length} string def
            buf /LZWDecode filter out readstring pop
            """);
        Assert.Equal(bytes, interp.Operands.Pop<PsString>().ToArray());
    }

    [Fact]
    public void FlateEncodeIsZlib()
    {
        var encoded = Encode("(hello hello hello)", "/FlateEncode");
        using var zlib = new ZLibStream(new MemoryStream(encoded), CompressionMode.Decompress);
        using var reader = new StreamReader(zlib);
        Assert.Equal("hello hello hello", reader.ReadToEnd());
    }

    [Fact]
    public void ChainedEncodersAndCloseTarget()
    {
        // ASCII85Encode の出力先を FlateEncode にし、閉じるときに一緒に閉じる
        Assert.Equal("(chained data)", Ps.Eval("""
            /buf 1000 string def
            /a85 buf /ASCII85Encode filter def
            /fl a85 << /CloseTarget true >> /FlateEncode filter def
            fl (chained data) writestring fl closefile
            buf /ASCII85Decode filter /FlateDecode filter 12 string readstring pop
            """));
    }

    [Fact]
    public void ProcedureTarget()
    {
        // 出力先のプロシージャは文字列を受け取る（閉じるときは最後に空の文字列でも呼ばれる）
        Assert.Equal("(414243>) ()", Ps.Eval("""
            /parts 10 array def /n 0 def
            /f { dup length string copy parts exch n exch put /n n 1 add def } /ASCIIHexEncode filter def
            f (ABC) writestring f closefile
            parts 0 n getinterval aload pop
            """));
    }

    [Fact]
    public void StringTargetOverflowIsIoError()
    {
        Ps.Error("/f 3 string /ASCIIHexEncode filter def f (AB) writestring f closefile", "ioerror", "writestring");   // 書いた時点で溢れる
        Ps.Error("/f 2 string /FlateEncode filter def f (AB) writestring f closefile", "ioerror", "closefile");          // 閉じるときに書く
        Ps.Error("/f 3 string /NullEncode filter def f (ABCD) writestring", "ioerror", "writestring");
    }

    [Fact]
    public void DctEncodeProducesJpeg()
    {
        var gray = string.Concat(Enumerable.Range(0, 16 * 16).Select(k => (k % 16 * 16).ToString("X2")));
        var jpeg = Encode($"<{gray}>", "<< /Columns 16 /Rows 16 /Colors 1 >> /DCTEncode");
        Assert.Equal(new byte[] { 0xFF, 0xD8 }, jpeg[..2]);
        // DCTDecode で戻すと左から右へ明るくなる
        var interp = Ps.Run($"/j <{Convert.ToHexString(jpeg)}> def j /DCTDecode filter 768 string readstring pop");
        var decoded = interp.Operands.Pop<PsString>().ToArray();
        Assert.True(decoded[3 * 15] > decoded[0] + 150, $"{decoded[0]} {decoded[3 * 15]}");
    }

    [Theory]
    [InlineData("/f (x) /NoSuchEncode filter", "undefined")]
    [InlineData("/f 5 /ASCIIHexEncode filter", "typecheck")]
    [InlineData("/f (x) -1 /RunLengthEncode filter", "rangecheck")]
    [InlineData("/f (x) << /Columns 0 >> /DCTEncode filter", "rangecheck")]
    public void Errors(string source, string error)
    {
        Ps.Error(source, error, "filter");
    }

    // ---- CCITTFax ----

    private static string ExpectedRows(bool blackIs1)
    {
        var rowBytes = (CcittVectors.Columns + 7) / 8;
        var bytes = new byte[rowBytes * CcittVectors.Rows];
        for (var y = 0; y < CcittVectors.Rows; y++)
        {
            for (var x = 0; x < CcittVectors.Columns; x++)
            {
                var black = CcittVectors.Pixels[y * CcittVectors.Columns + x] == '1';
                if (black == blackIs1)
                {
                    bytes[y * rowBytes + x / 8] |= (byte)(0x80 >> (x % 8));
                }
            }
        }

        return Convert.ToHexString(bytes);
    }

    private static string Decode(string hex, string parameters)
    {
        var size = (CcittVectors.Columns + 7) / 8 * CcittVectors.Rows;
        var interp = Ps.Run($"<{hex}> << {parameters} >> /CCITTFaxDecode filter {size} string readstring pop");
        return Convert.ToHexString(interp.Operands.Pop<PsString>().ToArray());
    }

    [Fact]
    public void DecodesG4FromGdiPlus()
    {
        Assert.Equal(ExpectedRows(blackIs1: false), Decode(CcittVectors.G4, $"/K -1 /Columns {CcittVectors.Columns} /Rows {CcittVectors.Rows}"));
        Assert.Equal(ExpectedRows(blackIs1: true), Decode(CcittVectors.G4, $"/K -1 /Columns {CcittVectors.Columns} /Rows {CcittVectors.Rows} /BlackIs1 true"));
    }

    [Fact]
    public void DecodesG3FromGdiPlus()
    {
        Assert.Equal(ExpectedRows(blackIs1: false), Decode(CcittVectors.G3, $"/K 0 /EndOfLine true /Columns {CcittVectors.Columns} /Rows {CcittVectors.Rows}"));
    }

    [Theory]
    [InlineData("/K -1")]
    [InlineData("/K -1 /EncodedByteAlign true")]
    [InlineData("/K 0")]
    [InlineData("/K 0 /EndOfLine true")]
    [InlineData("/K 0 /EndOfLine true /EncodedByteAlign true")]
    [InlineData("/K 0 /EncodedByteAlign true")]
    [InlineData("/K 2")]
    [InlineData("/K 2 /EndOfLine true")]
    [InlineData("/K -1 /BlackIs1 true")]
    public void EncodeDecodeRoundTrip(string options)
    {
        var blackIs1 = options.Contains("BlackIs1 true");
        var image = ExpectedRows(blackIs1);
        var parameters = $"{options} /Columns {CcittVectors.Columns}";
        var size = image.Length / 2;
        // 行数を指定しない（EOFB / RTC で終わる）
        var interp = Ps.Run($"""
            /buf 4000 string def
            /f buf << {parameters} >> /CCITTFaxEncode filter def f <{image}> writestring f closefile
            buf << {parameters} >> /CCITTFaxDecode filter {size} string readstring
            """);
        Assert.True(interp.Operands.Pop<PsBool>().Value);
        Assert.Equal(image, Convert.ToHexString(interp.Operands.Pop<PsString>().ToArray()));
    }

    [Fact]
    public void G4EncodingMatchesGdiPlus()
    {
        // 同じ画像を G4 にすると GDI+ と同じバイト列（最後の EOFB と詰め物を除く本体）になる
        var image = ExpectedRows(blackIs1: false);
        var interp = Ps.Run($"""
            /buf 4000 string def
            /f buf << /K -1 /Columns {CcittVectors.Columns} >> /CCITTFaxEncode filter def f <{image}> writestring f closefile buf
            """);
        var ours = Convert.ToHexString(interp.Operands.Pop<PsString>().ToArray());
        var reference = CcittVectors.G4;
        var common = reference.Length - 8;   // EOFB（3 バイト）の分の差は許す
        Assert.Equal(reference[..common], ours[..common]);
    }

    [Fact]
    public void ImagemaskWithCcittData()
    {
        // currentfile から CCITTFax の画像を読み、imagemask で描く
        using var r = Graphics.SkiaRenderer.Render($"""
            0 0 1 setrgbcolor
            {CcittVectors.Columns} {CcittVectors.Rows} scale
            {CcittVectors.Columns} {CcittVectors.Rows} false [{CcittVectors.Columns} 0 0 -{CcittVectors.Rows} 0 {CcittVectors.Rows}]
            currentfile /ASCIIHexDecode filter << /K -1 /Columns {CcittVectors.Columns} >> /CCITTFaxDecode filter
            imagemask
            {CcittVectors.G4}>
            """, CcittVectors.Columns, CcittVectors.Rows);
        for (var y = 0; y < CcittVectors.Rows; y += 3)
        {
            for (var x = 0; x < CcittVectors.Columns; x += 3)
            {
                var black = CcittVectors.Pixels[y * CcittVectors.Columns + x] == '1';
                var pixel = r.Bitmap.GetPixel(x, y);
                Assert.Equal(black, pixel.Blue > 200 && pixel.Red < 50);
            }
        }
    }
}
