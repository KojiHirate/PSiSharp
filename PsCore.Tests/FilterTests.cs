using System.IO.Compression;
using System.Text;
using PsCore.Graphics;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>filter（デコードフィルタ）と read / closefile。</summary>
public class FilterTests
{
    // ---- テスト用のデータ生成 ----

    private static string Hex(byte[] data) => "<" + Convert.ToHexString(data) + ">";

    private static byte[] Zlib(byte[] data)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.Optimal))
        {
            z.Write(data);
        }

        return output.ToArray();
    }

    /// <summary>ASCII85 符号化（<c>~&gt;</c> 付き）。</summary>
    private static string Ascii85(byte[] data)
    {
        var sb = new StringBuilder();
        for (var k = 0; k < data.Length; k += 4)
        {
            var n = Math.Min(4, data.Length - k);
            uint value = 0;
            for (var j = 0; j < 4; j++)
            {
                value = (value << 8) | (j < n ? data[k + j] : 0u);
            }

            if (value == 0 && n == 4)
            {
                sb.Append('z');
                continue;
            }

            var chars = new char[5];
            for (var j = 4; j >= 0; j--)
            {
                chars[j] = (char)('!' + value % 85);
                value /= 85;
            }

            sb.Append(chars, 0, n + 1);
        }

        return sb.Append("~>").ToString();
    }

    /// <summary>16 進表記の文字列から、指定したフィルタで読み出した結果（Latin-1 の文字列）。</summary>
    private static string DecodeString(string sourceLiteral, string filterOperands)
    {
        var interp = Ps.Run($"{sourceLiteral} {filterOperands} filter 1000 string readstring pop");
        return interp.Operands.Pop<PsCore.Types.PsString>().Text;
    }

    // ---- 各フィルタ ----

    [Theory]
    [InlineData("(48656C6C6F>)", "Hello")]
    [InlineData("(48 65 6c\n6C 6f >)", "Hello")]       // 空白・小文字
    [InlineData("(48656C6C6)", "Hell`")]                // 奇数個: 最後の桁の下位は 0（EOD はソースの終わり）
    [InlineData("(41>4243)", "A")]                       // > の後は読まない
    public void AsciiHexDecode(string source, string expected)
    {
        Assert.Equal(expected, DecodeString(source, "/ASCIIHexDecode"));
    }

    [Theory]
    [InlineData("Hello, world!")]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("ab")]
    [InlineData("abc")]
    [InlineData("\0\0\0\0zero group\0\0\0\0")]
    public void Ascii85DecodeRoundTrips(string text)
    {
        var encoded = Ascii85(Encoding.Latin1.GetBytes(text));
        Assert.Equal(text, DecodeString($"({encoded.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)")})", "/ASCII85Decode"));
    }

    [Fact]
    public void RunLengthDecode()
    {
        // 02: 続く 3 バイトをそのまま、FE: 次の 1 バイトを 3 回、80: EOD
        Assert.Equal("ABCDDD", DecodeString("<02 41 42 43 FE 44 80 45>", "/RunLengthDecode"));
    }

    [Fact]
    public void LzwDecodePlrmExample()
    {
        // PLRM の LZWEncode の例: 2D 2D 2D 2D 2D 41 2D 2D 2D 42 → 80 0B 60 50 22 0C 0C 85 01
        Assert.Equal("-----A---B", DecodeString("<80 0B 60 50 22 0C 0C 85 01>", "/LZWDecode"));
    }

    [Fact]
    public void FlateDecode()
    {
        var text = string.Concat(Enumerable.Repeat("PostScript filter test. ", 20));
        Assert.Equal(text, DecodeString(Hex(Zlib(Encoding.Latin1.GetBytes(text))), "/FlateDecode"));
    }

    [Fact]
    public void FlateDecodeWithPngPredictor()
    {
        // 3 列 × 2 行の 8 ビット 1 成分。行頭の種類: 1 (Sub) と 2 (Up)
        byte[] predicted = [1, 10, 5, 5, 2, 1, 1, 1];
        var decoded = DecodeString(Hex(Zlib(predicted)), "<< /Predictor 12 /Columns 3 >> /FlateDecode");
        Assert.Equal([10, 15, 20, 11, 16, 21], Encoding.Latin1.GetBytes(decoded));
    }

    [Fact]
    public void FlateDecodeWithTiffPredictor()
    {
        byte[] predicted = [10, 5, 5];
        var decoded = DecodeString(Hex(Zlib(predicted)), "<< /Predictor 2 /Columns 3 >> /FlateDecode");
        Assert.Equal([10, 15, 20], Encoding.Latin1.GetBytes(decoded));
    }

    [Theory]
    [InlineData("(abcXYZdef) 0 (XYZ) /SubFileDecode", "abc")]          // 最初の EOD 文字列で終わる
    [InlineData("(aXbXc) 1 (X) /SubFileDecode", "aXb")]                 // 2 回目の EOD 文字列で終わる
    [InlineData("(abXXXcd) 0 (XXY) /SubFileDecode", "abXXXcd")]         // 部分一致は通す
    [InlineData("(abcdef) 3 () /SubFileDecode", "abc")]                 // EOD 文字列が空: バイト数
    [InlineData("(abcdef) << /EODCount 0 /EODString (d) >> /SubFileDecode", "abc")]
    public void SubFileDecode(string operands, string expected)
    {
        var interp = Ps.Run($"{operands} filter 100 string readstring pop");
        Assert.Equal(expected, interp.Operands.Pop<PsCore.Types.PsString>().Text);
    }

    [Fact]
    public void FiltersCanBeChained()
    {
        var text = "chained ASCII85 + Flate";
        var encoded = Ascii85(Zlib(Encoding.Latin1.GetBytes(text)));
        Assert.Equal(text, DecodeString($"({encoded.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)")})", "/ASCII85Decode filter /FlateDecode"));
    }

    [Fact]
    public void DctDecodeProducesRgbSamples()
    {
        // 16×8 の JPEG（左半分が赤、右半分が青）を作り、DCTDecode で読んだサンプルを確かめる
        using var bitmap = new SKBitmap(16, 8);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Blue);
            using var red = new SKPaint { Color = SKColors.Red };
            canvas.DrawRect(0, 0, 8, 8, red);
        }

        using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, 100);
        var interp = Ps.Run($"{Hex(jpeg.ToArray())} /DCTDecode filter 384 string readstring");
        Assert.Equal("true", interp.Operands.Pop().ToString());
        var samples = interp.Operands.Pop<PsCore.Types.PsString>().ToArray();
        Assert.Equal(16 * 8 * 3, samples.Length);
        Assert.InRange(samples[0], 230, 255);          // (0,0) 赤
        Assert.InRange(samples[2], 0, 30);
        Assert.InRange(samples[15 * 3 + 2], 230, 255); // (15,0) 青
        Assert.InRange(samples[15 * 3 + 0], 0, 30);
    }

    // ---- currentfile と組み合わせる（実際の EPS の書き方） ----

    [Theory]
    [InlineData("currentfile /ASCIIHexDecode filter 2 string readstring\n4142>\n9", "(AB) true 9")]
    [InlineData("currentfile /ASCIIHexDecode filter 2 string readstring\n41 42  >  9", "(AB) true 9")]
    [InlineData("currentfile /ASCII85Decode filter 4 string readstring\n<+U,m~>\n9", "(Hell) true 9")]
    [InlineData("currentfile /RunLengthDecode filter 3 string readstring\n\u0002ABC\u0080 9", "(ABC) true 9")]
    [InlineData("currentfile /ASCIIHexDecode filter /LZWDecode filter 10 string readstring\n800B6050220C0C8501>\n9", "(-----A---B) true 9")]
    public void EodMarkerIsConsumedSoProgramContinues(string source, string expected)
    {
        // 必要なバイト数ちょうどを読んだ後も、EOD 記号（> や ~>）が読まれていて、続くプログラムが実行される
        Assert.Equal(expected, Ps.Eval(source.Replace("<+U,m~>", Ascii85(Encoding.Latin1.GetBytes("Hell")))));
    }

    [Fact]
    public void ImageFromAscii85FlateEncodedData()
    {
        // 現在よく使われる EPS の画像: /DataSource currentfile /ASCII85Decode filter /FlateDecode filter
        byte[] pixels = [0xFF, 0x00, 0x00, 0x00, 0x00, 0xFF, 0x00, 0xFF, 0x00, 0xFF, 0xFF, 0xFF];   // 赤 青 / 緑 白
        var data = Ascii85(Zlib(pixels));
        using var r = SkiaRenderer.Render($"""
            100 100 scale
            << /ImageType 1 /Width 2 /Height 2 /BitsPerComponent 8 /Decode [0 1 0 1 0 1]
               /ImageMatrix [2 0 0 -2 0 2]
               /DataSource currentfile /ASCII85Decode filter /FlateDecode filter >> image
            {data}
            0.01 0.01 scale 0 0 0 setrgbcolor 45 45 10 10 rectfill
            """, 100, 100);

        Assert.Equal(new SKColor(255, 0, 0), r.Bitmap.GetPixel(25, 25));
        Assert.Equal(new SKColor(0, 0, 255), r.Bitmap.GetPixel(75, 25));
        Assert.Equal(new SKColor(0, 255, 0), r.Bitmap.GetPixel(25, 75));
        Assert.Equal(new SKColor(0, 0, 0), r.Bitmap.GetPixel(50, 50));   // データの後のプログラムも実行された
    }

    // ---- 実行可能なファイル（圧縮したプログラム）の実行 ----

    [Fact]
    public void ExecutesCompressedProgram()
    {
        // Ghostscript の ps2write などの出力: プログラム本体を圧縮し、currentfile /ASCII85Decode filter /FlateDecode filter cvx exec で実行する
        var program = Ascii85(Zlib(Encoding.Latin1.GetBytes("0 0 1 setrgbcolor 0 0 50 100 rectfill /inner true def\n")));
        using var r = SkiaRenderer.Render($"""
            currentfile /ASCII85Decode filter /FlateDecode filter cvx exec
            {program}
            1 0 0 setrgbcolor 50 0 50 100 rectfill
            """, 100, 100);

        Assert.Equal(new SKColor(0, 0, 255), r.Bitmap.GetPixel(25, 50));   // 圧縮したプログラムで描いた
        Assert.Equal(new SKColor(255, 0, 0), r.Bitmap.GetPixel(75, 50));   // その後ろのプログラムも続けて実行された
    }

    [Fact]
    public void CompressedProgramReadsItsOwnImageData()
    {
        // 圧縮したプログラムの中の currentfile は、展開した内容（画像のデータもその中にある）
        var program = Ascii85(Zlib(Encoding.Latin1.GetBytes(
            "100 100 scale 2 1 8 [2 0 0 -1 0 1] currentfile /ASCIIHexDecode filter image\n00FF>\n0.01 0.01 scale 1 0 0 setrgbcolor 0 0 10 10 rectfill\n")));
        using var r = SkiaRenderer.Render($"""
            currentfile /ASCII85Decode filter /FlateDecode filter cvx exec
            {program}
            """, 100, 100);

        Assert.Equal(new SKColor(0, 0, 0), r.Bitmap.GetPixel(25, 40));
        Assert.Equal(new SKColor(255, 255, 255), r.Bitmap.GetPixel(75, 40));
        Assert.Equal(new SKColor(255, 0, 0), r.Bitmap.GetPixel(5, 95));   // 画像のデータの後のプログラム
    }

    [Theory]
    [InlineData("(3 4 add) /SubFileDecode", "0 () ")]   // 文字列のデータソース
    [InlineData("(3320342061646420>) /ASCIIHexDecode", "")]   // 16 進で書いたプログラム
    public void ExecutesFilteredStrings(string source, string operands)
    {
        var filter = source.Split(' ')[^1];
        var data = source[..^(filter.Length + 1)];
        Assert.Equal("7", Ps.Eval($"{data} {operands}{filter} filter cvx exec"));
    }

    [Fact]
    public void ExecutedFileIsClosedAndLiteralFileIsNotExecuted()
    {
        // 実行し終えたファイルは閉じる（もう読めない）。リテラルのファイルは exec してもそのまま積むだけ
        Assert.Equal("true 7 false", Ps.Eval("/f (3 4 add) 0 () /SubFileDecode filter def f status f cvx exec f status"));
        Assert.Equal("filetype", Ps.Eval("(3 4 add) 0 () /SubFileDecode filter exec type"));
    }

    [Fact]
    public void ErrorsInsideCompressedProgramAreReported()
    {
        Ps.Error("(1 nosuchoperator) 0 () /SubFileDecode filter cvx exec", "undefined", "nosuchoperator");
        Ps.Error("(%stdout) (w) file cvx exec", "invalidaccess", "exec");   // 書き込み専用のファイル
    }

    [Fact]
    public void ImageFromHexFilteredCurrentfileWithProcedureIdiom()
    {
        using var r = SkiaRenderer.Render("""
            /src currentfile /ASCIIHexDecode filter def
            /buf 2 string def
            100 100 scale
            2 2 8 [2 0 0 -2 0 2] { src buf readstring pop } image
            00FF FF00>
            """, 100, 100);
        Assert.Equal(new SKColor(0, 0, 0), r.Bitmap.GetPixel(25, 25));
        Assert.Equal(new SKColor(255, 255, 255), r.Bitmap.GetPixel(75, 25));
    }

    // ---- read / closefile ----

    [Theory]
    [InlineData("/f (4142>) /ASCIIHexDecode filter def f read f read f read", "65 true 66 true false")]
    [InlineData("(A) /ASCIIHexDecode filter read", "160 true")]              // 奇数個の最後の桁は下位を 0 で補う（A → A0）
    [InlineData("currentfile read\nZ", "90 true")]
    public void Read(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Fact]
    public void ClosefileSkipsRestOfFilteredData()
    {
        // 1 バイトだけ読んで閉じると、残りのデータ（と EOD 記号）は読み飛ばされ、その後のプログラムが続く。
        // データは読み取るトークンの直後に置く必要があるので、読み取りと closefile はプロシージャにまとめる（PostScript でも同じ）
        Assert.Equal("(A) 7", Ps.Eval("""
            { currentfile /ASCIIHexDecode filter dup 1 string readstring pop exch closefile } exec
            41 42 43>
            7
            """));
    }

    [Fact]
    public void ClosedFileCannotBeRead()
    {
        Ps.Error("/f (41>) /ASCIIHexDecode filter def f closefile f read", "ioerror", "read");
    }

    // ---- エラー ----

    [Theory]
    [InlineData("(4G>) /ASCIIHexDecode filter read", "ioerror", "read")]
    [InlineData("(ab~x) /ASCII85Decode filter read", "ioerror", "read")]
    [InlineData("(notzlib) /FlateDecode filter read", "ioerror", "read")]
    [InlineData("(x) /NoSuchDecode filter", "undefined", "filter")]
    [InlineData("(x) /NoSuchEncode filter", "undefined", "filter")]
    [InlineData("(x) 5 filter", "typecheck", "filter")]
    [InlineData("5 /ASCIIHexDecode filter", "typecheck", "filter")]
    [InlineData("(x) << /Predictor 7 >> /FlateDecode filter", "rangecheck", "filter")]
    [InlineData("(x) -1 () /SubFileDecode filter", "rangecheck", "filter")]
    [InlineData("(x) () /SubFileDecode filter", "stackunderflow", "filter")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }

    [Fact]
    public void FilterIsAFile()
    {
        Assert.Equal("filetype", Ps.Eval("(41>) /ASCIIHexDecode filter type"));
    }
}
