using System.IO.Compression;
using PsCore.Engine;
using SkiaSharp;

namespace PsCore.Filters;

/// <summary>
/// エンコードフィルタの基底: 書かれたデータを変換して出力先（<see cref="Target"/>）に書く。
/// 閉じるとき（<c>closefile</c>）に残りのデータと EOD の印を書く。出力先は <c>/CloseTarget true</c> のときだけ一緒に閉じる。
/// </summary>
public abstract class EncodeFilter(PsOutputStream target, bool closeTarget) : PsOutputStream
{
    protected PsOutputStream Target { get; } = target;

    /// <summary>残りのデータと EOD の印を書く。</summary>
    protected abstract void Finish();

    protected override void FlushCore() => Target.Flush();

    protected override void OnClose()
    {
        Finish();

        // プロシージャの出力先は（/CloseTarget にかかわらず）閉じて、最後に空の文字列で呼ぶ（データの終わりの合図）
        if (closeTarget || Target is ProcedureOutputStream)
        {
            Target.Close();
        }
        else
        {
            Target.Flush();
        }
    }

    protected void Emit(ReadOnlySpan<byte> bytes) => Target.Write(bytes);
}

/// <summary>
/// 全体を溜めてから閉じるときに変換するエンコードフィルタ（Flate / LZW / RunLength / DCT / CCITTFax）。
/// </summary>
public abstract class BufferedEncodeFilter(PsOutputStream target, bool closeTarget) : EncodeFilter(target, closeTarget)
{
    private readonly MemoryStream data = new();

    protected override void WriteCore(byte b) => data.WriteByte(b);

    protected override void Finish() => Emit(Encode(data.ToArray()));

    protected abstract byte[] Encode(byte[] data);
}

/// <summary><c>NullEncode</c>: そのまま書く。</summary>
public sealed class NullEncode(PsOutputStream target, bool closeTarget) : EncodeFilter(target, closeTarget)
{
    protected override void WriteCore(byte b) => Target.WriteByte(b);

    protected override void Finish()
    {
    }
}

/// <summary><c>ASCIIHexEncode</c>: 1 バイトを 16 進数 2 文字（大文字）にする。64 文字ごとに改行し、最後に <c>&gt;</c>。</summary>
public sealed class AsciiHexEncode(PsOutputStream target, bool closeTarget) : EncodeFilter(target, closeTarget)
{
    private const string Digits = "0123456789ABCDEF";
    private int column;

    protected override void WriteCore(byte b)
    {
        Target.WriteByte((byte)Digits[b >> 4]);
        Target.WriteByte((byte)Digits[b & 0xF]);
        column += 2;
        if (column >= 64)
        {
            Target.WriteByte((byte)'\n');
            column = 0;
        }
    }

    protected override void Finish() => Target.WriteByte((byte)'>');
}

/// <summary>
/// <c>ASCII85Encode</c>: 4 バイトを 5 文字（<c>!</c>〜<c>u</c>）にする。0 が 4 つなら <c>z</c>。最後の半端な組は n + 1 文字。
/// 約 64 文字ごとに改行し、最後に <c>~&gt;</c>。
/// </summary>
public sealed class Ascii85Encode(PsOutputStream target, bool closeTarget) : EncodeFilter(target, closeTarget)
{
    private readonly byte[] group = new byte[4];
    private int count;
    private int column;

    protected override void WriteCore(byte b)
    {
        group[count++] = b;
        if (count == 4)
        {
            EncodeGroup(4);
            count = 0;
        }
    }

    protected override void Finish()
    {
        if (count > 0)
        {
            Array.Clear(group, count, 4 - count);
            EncodeGroup(count);
        }

        Put((byte)'~');
        Put((byte)'>');
    }

    private void EncodeGroup(int n)
    {
        var value = (uint)(group[0] << 24 | group[1] << 16 | group[2] << 8 | group[3]);
        if (n == 4 && value == 0)
        {
            Put((byte)'z');
            return;
        }

        Span<byte> chars = stackalloc byte[5];
        for (var k = 4; k >= 0; k--)
        {
            chars[k] = (byte)('!' + value % 85);
            value /= 85;
        }

        foreach (var c in chars[..(n + 1)])
        {
            Put(c);
        }
    }

    private void Put(byte c)
    {
        Target.WriteByte(c);
        if (++column >= 64 && c != '~')
        {
            Target.WriteByte((byte)'\n');
            column = 0;
        }
    }
}

/// <summary>
/// <c>RunLengthEncode</c>: 同じバイトの並び（2〜128 個）は「257 − n, バイト」、それ以外は「n − 1, n バイト」（n ≤ 128）。最後に 128（EOD）。
/// recordsize が正なら、並びはレコード（recordsize バイト）の境目をまたがない。
/// </summary>
public sealed class RunLengthEncode(PsOutputStream target, bool closeTarget, int recordSize) : BufferedEncodeFilter(target, closeTarget)
{
    protected override byte[] Encode(byte[] data)
    {
        var output = new List<byte>(data.Length + data.Length / 64 + 2);
        var start = 0;
        while (start < data.Length)
        {
            var end = recordSize > 0 ? Math.Min(data.Length, start + recordSize) : data.Length;
            EncodeRange(data.AsSpan(start, end - start), output);
            start = end;
        }

        output.Add(128);
        return [.. output];
    }

    private static void EncodeRange(ReadOnlySpan<byte> data, List<byte> output)
    {
        var k = 0;
        while (k < data.Length)
        {
            var run = 1;
            while (k + run < data.Length && run < 128 && data[k + run] == data[k])
            {
                run++;
            }

            if (run >= 2)
            {
                output.Add((byte)(257 - run));
                output.Add(data[k]);
                k += run;
                continue;
            }

            // 繰り返しでない並び: 次の 2 つ以上の繰り返しの手前まで（最大 128）
            var literal = 1;
            while (k + literal < data.Length && literal < 128
                && !(k + literal + 1 < data.Length && data[k + literal] == data[k + literal + 1]))
            {
                literal++;
            }

            output.Add((byte)(literal - 1));
            for (var j = 0; j < literal; j++)
            {
                output.Add(data[k + j]);
            }

            k += literal;
        }
    }
}

/// <summary><c>FlateEncode</c>: zlib（RFC 1950）形式で圧縮する。</summary>
public sealed class FlateEncode(PsOutputStream target, bool closeTarget) : BufferedEncodeFilter(target, closeTarget)
{
    protected override byte[] Encode(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return output.ToArray();
    }
}

/// <summary>
/// <c>LZWEncode</c>: 9〜12 ビットの可変長コード（上位ビットから）。最初に 256（テーブルの初期化）、最後に 257（EOD）。
/// コード長の増やし方は復号側（<see cref="LzwDecode"/>）と同じ規則（<c>EarlyChange</c>、既定 1）。表が一杯になる前に 256 を出して作り直す。
/// </summary>
public sealed class LzwEncode(PsOutputStream target, bool closeTarget, int earlyChange) : BufferedEncodeFilter(target, closeTarget)
{
    private const int Clear = 256;
    private const int EndOfData = 257;
    private const int MaxDictionary = 4093;   // 復号側の表（4096）に余裕を残して作り直す

    private readonly List<byte> output = [];
    private ulong bitBuffer;
    private int bitCount;

    // 復号側の状態を真似る: 表の大きさとコード長（復号側はコードを 1 つ読むたびに 1 つ遅れて表に加える）
    private int decoderCount;
    private int width;
    private bool firstAfterClear;

    protected override byte[] Encode(byte[] data)
    {
        var dictionary = new Dictionary<(int Prefix, byte Next), int>();
        ResetTable(dictionary);
        WriteCode(Clear);
        var prefix = -1;
        foreach (var b in data)
        {
            if (prefix < 0)
            {
                prefix = b;
                continue;
            }

            if (dictionary.TryGetValue((prefix, b), out var code))
            {
                prefix = code;
                continue;
            }

            WriteCode(prefix);
            if (258 + dictionary.Count >= MaxDictionary)
            {
                WriteCode(Clear);
                ResetTable(dictionary);
            }
            else
            {
                dictionary[(prefix, b)] = 258 + dictionary.Count;
            }

            prefix = b;
        }

        if (prefix >= 0)
        {
            WriteCode(prefix);
        }

        WriteCode(EndOfData);
        if (bitCount > 0)
        {
            output.Add((byte)(bitBuffer << (8 - bitCount)));
        }

        return [.. output];
    }

    private void ResetTable(Dictionary<(int, byte), int> dictionary)
    {
        dictionary.Clear();
        decoderCount = 258;
        width = 9;
        firstAfterClear = true;
    }

    private void WriteCode(int code)
    {
        bitBuffer = (bitBuffer << width) | (uint)code;
        bitCount += width;
        while (bitCount >= 8)
        {
            output.Add((byte)(bitBuffer >> (bitCount - 8)));
            bitCount -= 8;
        }

        bitBuffer &= (1UL << bitCount) - 1;
        if (code is Clear or EndOfData)
        {
            return;
        }

        // 復号側はこのコードを読むと（初期化直後の最初のコードを除き）表に 1 つ加え、必要ならコード長を増やす
        if (!firstAfterClear && decoderCount < 4096)
        {
            decoderCount++;
            if (decoderCount + earlyChange >= 1 << width && width < 12)
            {
                width++;
            }
        }

        firstAfterClear = false;
    }
}

/// <summary>
/// <c>DCTEncode</c>: JPEG に圧縮する（Skia）。<c>/Columns</c> <c>/Rows</c> <c>/Colors</c>（1 = グレー、3 = RGB）が必須。
/// 画質は <c>/QFactor</c>（PostScript の量子化の倍率。小さいほど高画質）から近似する（既定 75 相当）。
/// </summary>
public sealed class DctEncode(PsOutputStream target, bool closeTarget, int columns, int rows, int colors, int quality) : BufferedEncodeFilter(target, closeTarget)
{
    protected override byte[] Encode(byte[] data)
    {
        if ((long)columns * rows * colors > data.Length)
        {
            throw new PsException("ioerror", detail: "DCTEncode received less data than Columns x Rows x Colors");
        }

        using var bitmap = new SKBitmap(columns, rows, SKColorType.Rgba8888, SKAlphaType.Opaque);
        var pixels = new SKColor[columns * rows];
        for (var k = 0; k < pixels.Length; k++)
        {
            pixels[k] = colors == 1
                ? new SKColor(data[k], data[k], data[k])
                : new SKColor(data[3 * k], data[3 * k + 1], data[3 * k + 2]);
        }

        bitmap.Pixels = pixels;
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, quality);
        return encoded.ToArray();
    }
}
