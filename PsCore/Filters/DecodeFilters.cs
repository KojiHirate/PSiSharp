using System.IO.Compression;
using PsCore.Engine;
using SkiaSharp;

namespace PsCore.Filters;

/// <summary>
/// <c>ASCIIHexDecode</c>: 16 進数 2 文字を 1 バイトに。空白は無視、<c>&gt;</c> が EOD（奇数個なら最後の桁の下位を 0 とする）。
/// 最後のバイトの直後に EOD が来ていればその場で読み取る（後ろに続くプログラムが EOD 記号を読まないように）。
/// </summary>
public sealed class AsciiHexDecode(PsInputStream source) : DecodeFilter(source)
{
    private bool eod;

    protected override bool Decode(Queue<byte> destination)
    {
        if (eod)
        {
            return false;
        }

        int? high = null;
        while (true)
        {
            var c = Source.ReadByte();
            if (c < 0 || c == '>')
            {
                eod = true;
                if (high is { } h)
                {
                    destination.Enqueue((byte)(h << 4));
                    return true;
                }

                return false;
            }

            if (IsWhitespace(c))
            {
                continue;
            }

            var nibble = HexValue(c) ?? throw IoError($"invalid character '{(char)c}' in ASCIIHexDecode data");
            if (high is null)
            {
                high = nibble;
                continue;
            }

            destination.Enqueue((byte)((high.Value << 4) | nibble));
            eod = SkipToEod(Source, '>');
            return true;
        }
    }

    private static int? HexValue(int c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => null,
    };

    /// <summary>空白を読み飛ばし、次が EOD 記号ならそれも読んで true。</summary>
    internal static bool SkipToEod(PsInputStream source, char marker)
    {
        while (IsWhitespace(source.PeekByte()))
        {
            source.ReadByte();
        }

        if (source.PeekByte() == marker)
        {
            source.ReadByte();
            return true;
        }

        return false;
    }
}

/// <summary>
/// <c>ASCII85Decode</c>: 5 文字（<c>!</c>〜<c>u</c>）を 4 バイトに。<c>z</c> は 4 つの 0、空白は無視、<c>~&gt;</c> が EOD。
/// 最後の不完全な組（2〜4 文字）は n − 1 バイトになる。
/// </summary>
public sealed class Ascii85Decode(PsInputStream source) : DecodeFilter(source)
{
    private bool eod;

    protected override bool Decode(Queue<byte> destination)
    {
        if (eod)
        {
            return false;
        }

        Span<int> digits = stackalloc int[5];
        var count = 0;
        while (count < 5)
        {
            var c = Source.ReadByte();
            if (c < 0 || c == '~')
            {
                if (c == '~' && Source.ReadByte() != '>')
                {
                    throw IoError("'~' must be followed by '>' in ASCII85Decode data");
                }

                eod = true;
                break;
            }

            if (IsWhitespace(c))
            {
                continue;
            }

            if (c == 'z' && count == 0)
            {
                for (var k = 0; k < 4; k++)
                {
                    destination.Enqueue(0);
                }

                eod = CheckEod();
                return true;
            }

            if (c is < '!' or > 'u')
            {
                throw IoError($"invalid character '{(char)c}' in ASCII85Decode data");
            }

            digits[count++] = c - '!';
        }

        if (count == 0)
        {
            return false;
        }

        if (count == 1)
        {
            throw IoError("a final ASCII85 group must have at least 2 characters");
        }

        // 不完全な組は 'u'（84）で埋めて計算し、n − 1 バイトだけ使う
        for (var k = count; k < 5; k++)
        {
            digits[k] = 84;
        }

        long value = 0;
        foreach (var d in digits)
        {
            value = value * 85 + d;
        }

        if (value > uint.MaxValue)
        {
            throw IoError("ASCII85 group value out of range");
        }

        for (var k = 0; k < count - 1; k++)
        {
            destination.Enqueue((byte)(value >> (24 - 8 * k)));
        }

        if (!eod)
        {
            eod = CheckEod();
        }

        return true;
    }

    private bool CheckEod()
    {
        while (IsWhitespace(Source.PeekByte()))
        {
            Source.ReadByte();
        }

        if (Source.PeekByte() != '~')
        {
            return false;
        }

        Source.ReadByte();
        if (Source.ReadByte() != '>')
        {
            throw IoError("'~' must be followed by '>' in ASCII85Decode data");
        }

        return true;
    }
}

/// <summary>
/// <c>RunLengthDecode</c>: 長さバイト n が 0〜127 なら続く n + 1 バイトをそのまま、129〜255 なら次の 1 バイトを 257 − n 回、128 は EOD。
/// </summary>
public sealed class RunLengthDecode(PsInputStream source) : DecodeFilter(source)
{
    private bool eod;

    protected override bool Decode(Queue<byte> destination)
    {
        if (eod)
        {
            return false;
        }

        var produced = DecodeRun(destination);
        // 次が EOD（128）ならその場で読む（後ろに続くプログラムが EOD のバイトを読まないように）
        if (Source.PeekByte() == 128)
        {
            Source.ReadByte();
            eod = true;
        }

        return produced;
    }

    private bool DecodeRun(Queue<byte> destination)
    {
        var length = Source.ReadByte();
        if (length is < 0 or 128)
        {
            eod = true;
            return false;
        }

        if (length < 128)
        {
            for (var k = 0; k <= length; k++)
            {
                var b = Source.ReadByte();
                if (b < 0)
                {
                    return k > 0;
                }

                destination.Enqueue((byte)b);
            }

            return true;
        }

        var value = Source.ReadByte();
        if (value < 0)
        {
            return false;
        }

        for (var k = 0; k < 257 - length; k++)
        {
            destination.Enqueue((byte)value);
        }

        return true;
    }
}

/// <summary>
/// <c>LZWDecode</c>: 9〜12 ビットの可変長コード（上位ビットから）。256 = テーブルの初期化、257 = EOD。
/// <c>EarlyChange</c>（既定 1）はコード長を 1 コード早く増やすかどうか。
/// </summary>
public sealed class LzwDecode(PsInputStream source, int earlyChange) : DecodeFilter(source)
{
    private const int Clear = 256;
    private const int EndOfData = 257;

    private readonly List<byte[]> table = InitialTable();
    private byte[]? previous;
    private int width = 9;
    private ulong bitBuffer;
    private int bitCount;
    private bool eod;

    /// <summary>
    /// 最初の呼び出しで EOD コードまで展開する（Flate と同じ理由: 残りのコードや前段の EOD 記号を読み残さないため）。
    /// </summary>
    protected override bool Decode(Queue<byte> destination)
    {
        var any = false;
        while (DecodeOne(destination))
        {
            any = true;
        }

        return any;
    }

    private bool DecodeOne(Queue<byte> destination)
    {
        while (!eod)
        {
            var code = ReadCode();
            if (code is < 0 or EndOfData)
            {
                eod = true;
                return false;
            }

            if (code == Clear)
            {
                table.RemoveRange(258, table.Count - 258);
                width = 9;
                previous = null;
                continue;
            }

            byte[] entry;
            if (code < table.Count)
            {
                entry = table[code];
                if (previous is not null)
                {
                    Add([.. previous, entry[0]]);
                }
            }
            else if (code == table.Count && previous is not null)
            {
                entry = [.. previous, previous[0]];
                Add(entry);
            }
            else
            {
                throw IoError($"invalid LZW code {code}");
            }

            foreach (var b in entry)
            {
                destination.Enqueue(b);
            }

            previous = entry;
            return true;
        }

        return false;
    }

    private void Add(byte[] entry)
    {
        if (table.Count >= 4096)
        {
            return;
        }

        table.Add(entry);
        if (table.Count + earlyChange >= 1 << width && width < 12)
        {
            width++;
        }
    }

    private int ReadCode()
    {
        while (bitCount < width)
        {
            var b = Source.ReadByte();
            if (b < 0)
            {
                return -1;
            }

            bitBuffer = (bitBuffer << 8) | (uint)b;
            bitCount += 8;
        }

        var code = (int)((bitBuffer >> (bitCount - width)) & ((1UL << width) - 1));
        bitCount -= width;
        return code;
    }

    private static List<byte[]> InitialTable()
    {
        var initial = new List<byte[]>(4096);
        for (var k = 0; k < 256; k++)
        {
            initial.Add([(byte)k]);
        }

        initial.Add([]);   // 256: clear
        initial.Add([]);   // 257: EOD
        return initial;
    }
}

/// <summary>
/// <c>FlateDecode</c>: zlib（RFC 1950）形式の圧縮データを展開する。
/// 入力は前の流れから 1 バイトずつ渡すので、圧縮データの後ろに続くプログラムを読み過ぎない。
/// </summary>
public sealed class FlateDecode : DecodeFilter
{
    private readonly ZLibStream zlib;
    private readonly byte[] buffer = new byte[4096];

    public FlateDecode(PsInputStream source)
        : base(source)
    {
        zlib = new ZLibStream(new OneByteStream(source), CompressionMode.Decompress);
    }

    /// <summary>
    /// 最初の呼び出しで圧縮データを最後（zlib の終わりとチェックサム）まで展開する。
    /// 必要な分だけ展開して止めると、残りの圧縮データや前段の EOD 記号（<c>~&gt;</c> など）が読まれずに残り、
    /// 後ろに続くプログラムとして解釈されてしまうため。
    /// </summary>
    protected override bool Decode(Queue<byte> destination)
    {
        var any = false;
        try
        {
            int count;
            while ((count = zlib.Read(buffer, 0, buffer.Length)) > 0)
            {
                for (var k = 0; k < count; k++)
                {
                    destination.Enqueue(buffer[k]);
                }

                any = true;
            }
        }
        catch (InvalidDataException e)
        {
            throw IoError($"invalid FlateDecode data: {e.Message}");
        }

        return any;
    }

    /// <summary>PostScript の流れを .NET の Stream として 1 バイトずつ渡す。</summary>
    private sealed class OneByteStream(PsInputStream source) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count == 0)
            {
                return 0;
            }

            var b = source.ReadByte();
            if (b < 0)
            {
                return 0;
            }

            buffer[offset] = (byte)b;
            return 1;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>
/// 予測（Predictor）の復元。<c>FlateDecode</c> / <c>LZWDecode</c> のパラメータ辞書の
/// <c>/Predictor</c>（2 = TIFF、10〜15 = PNG）、<c>/Colors</c>、<c>/BitsPerComponent</c>、<c>/Columns</c> に従う。
/// </summary>
public sealed class PredictorDecode : DecodeFilter
{
    private readonly int predictor;
    private readonly int colors;
    private readonly int bitsPerComponent;
    private readonly int rowBytes;
    private readonly int bytesPerPixel;
    private byte[] previousRow;

    public PredictorDecode(PsInputStream source, int predictor, int colors, int bitsPerComponent, int columns)
        : base(source)
    {
        if (predictor is not (2 or >= 10 and <= 15))
        {
            throw new PsException("rangecheck", detail: $"unsupported Predictor {predictor}");
        }

        if (predictor == 2 && bitsPerComponent != 8)
        {
            throw new PsException("rangecheck", detail: "the TIFF predictor is supported only for 8 bits per component");
        }

        this.predictor = predictor;
        this.colors = colors;
        this.bitsPerComponent = bitsPerComponent;
        rowBytes = (colors * bitsPerComponent * columns + 7) / 8;
        bytesPerPixel = Math.Max(1, (colors * bitsPerComponent + 7) / 8);
        previousRow = new byte[rowBytes];
    }

    protected override bool Decode(Queue<byte> destination)
    {
        // PNG: 各行の先頭に予測の種類のバイトがある
        var type = predictor >= 10 ? Source.ReadByte() : 0;
        if (type < 0)
        {
            return false;
        }

        var row = new byte[rowBytes];
        var count = Source.Read(row);
        if (count == 0)
        {
            return false;
        }

        if (predictor == 2)
        {
            for (var k = colors; k < count; k++)
            {
                row[k] += row[k - colors];
            }
        }
        else
        {
            UndoPng(type, row);
        }

        for (var k = 0; k < count; k++)
        {
            destination.Enqueue(row[k]);
        }

        previousRow = row;
        return true;
    }

    private void UndoPng(int type, byte[] row)
    {
        for (var k = 0; k < row.Length; k++)
        {
            var left = k >= bytesPerPixel ? row[k - bytesPerPixel] : 0;
            var up = previousRow[k];
            var upLeft = k >= bytesPerPixel ? previousRow[k - bytesPerPixel] : 0;
            row[k] += type switch
            {
                0 => 0,
                1 => (byte)left,
                2 => up,
                3 => (byte)((left + up) / 2),
                4 => Paeth(left, up, upLeft),
                _ => throw IoError($"invalid PNG predictor type {type}"),
            };
        }
    }

    private static byte Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        var (pa, pb, pc) = (Math.Abs(p - a), Math.Abs(p - b), Math.Abs(p - c));
        return (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
    }
}

/// <summary>
/// <c>SubFileDecode</c>: 前の流れの一部だけを通す。EOD 文字列が空なら <c>EODCount</c> バイト（0 なら最後まで）、
/// そうでなければ EOD 文字列が <c>EODCount + 1</c> 回目に現れたところで終わる（その EOD 文字列は通さない）。
/// </summary>
public sealed class SubFileDecode(PsInputStream source, int eodCount, byte[] eodString) : DecodeFilter(source)
{
    private readonly List<byte> pending = [];
    private int occurrences;
    private long passed;
    private bool eod;

    protected override bool Decode(Queue<byte> destination)
    {
        if (eod)
        {
            return false;
        }

        if (eodString.Length == 0)
        {
            if (eodCount > 0 && passed >= eodCount)
            {
                return false;
            }

            var b = Source.ReadByte();
            if (b < 0)
            {
                return false;
            }

            passed++;
            destination.Enqueue((byte)b);
            return true;
        }

        while (true)
        {
            var b = Source.ReadByte();
            if (b < 0)
            {
                eod = true;
                Flush(destination, pending.Count);
                return destination.Count > 0;
            }

            pending.Add((byte)b);
            if (IsPrefixOfEod())
            {
                if (pending.Count < eodString.Length)
                {
                    continue;
                }

                // EOD 文字列が揃った
                occurrences++;
                if (occurrences > eodCount)
                {
                    eod = true;
                    pending.Clear();
                    return destination.Count > 0;
                }

                Flush(destination, pending.Count);
                return true;
            }

            // 一致しなくなった: 先頭から、残りが EOD 文字列の先頭部分になるまで送り出す
            while (pending.Count > 0 && !IsPrefixOfEod())
            {
                Flush(destination, 1);
            }

            if (destination.Count > 0)
            {
                return true;
            }
        }
    }

    private bool IsPrefixOfEod()
    {
        for (var k = 0; k < pending.Count; k++)
        {
            if (pending[k] != eodString[k])
            {
                return false;
            }
        }

        return true;
    }

    private void Flush(Queue<byte> destination, int count)
    {
        for (var k = 0; k < count; k++)
        {
            destination.Enqueue(pending[k]);
        }

        pending.RemoveRange(0, count);
    }
}

/// <summary>
/// <c>DCTDecode</c>: JPEG を展開してサンプル列（グレーは 1 成分、カラーは RGB の 3 成分、CMYK の JPEG は 4 成分）にする。
/// JPEG の構造（マーカー）をたどって EOI までを前の流れから読むので、後ろに続くプログラムを読み過ぎない。
/// </summary>
public sealed class DctDecode(PsInputStream source) : DecodeFilter(source)
{
    private bool done;

    protected override bool Decode(Queue<byte> destination)
    {
        if (done)
        {
            return false;
        }

        done = true;
        var (jpeg, components) = ReadJpeg();
        using var bitmap = SKBitmap.Decode(jpeg) ?? throw IoError("invalid DCTDecode (JPEG) data");
        foreach (var pixel in bitmap.Pixels)
        {
            switch (components)
            {
                case 1:
                    destination.Enqueue(pixel.Red);
                    break;
                case 4:
                    // Skia は CMYK の JPEG を RGB にして返すので、単純な変換で CMYK に戻す
                    var k = 255 - Math.Max(pixel.Red, Math.Max(pixel.Green, pixel.Blue));
                    destination.Enqueue((byte)(255 - pixel.Red - k));
                    destination.Enqueue((byte)(255 - pixel.Green - k));
                    destination.Enqueue((byte)(255 - pixel.Blue - k));
                    destination.Enqueue((byte)k);
                    break;
                default:
                    destination.Enqueue(pixel.Red);
                    destination.Enqueue(pixel.Green);
                    destination.Enqueue(pixel.Blue);
                    break;
            }
        }

        return destination.Count > 0;
    }

    private (byte[] Jpeg, int Components) ReadJpeg()
    {
        var data = new List<byte>();
        var components = 3;
        if (Next(data) != 0xFF || Next(data) != 0xD8)
        {
            throw IoError("DCTDecode data does not start with a JPEG SOI marker");
        }

        var marker = ReadMarker(data);
        while (true)
        {
            if (marker == 0xD9)
            {
                return ([.. data], components);   // EOI
            }

            if (marker is 0x01 or >= 0xD0 and <= 0xD7)
            {
                marker = ReadMarker(data);
                continue;
            }

            var length = (Next(data) << 8) | Next(data);
            var segmentStart = data.Count;
            for (var k = 2; k < length; k++)
            {
                Next(data);
            }

            // SOF（C4・C8・CC 以外の C0〜CF）: 成分の数
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC) && data.Count >= segmentStart + 6)
            {
                components = data[segmentStart + 5];
            }

            marker = marker == 0xDA ? SkipEntropyData(data) : ReadMarker(data);
        }
    }

    /// <summary>圧縮データ（FF 00 はデータ、FF D0〜D7 はリスタート）を読み進め、次のマーカーを返す。</summary>
    private int SkipEntropyData(List<byte> data)
    {
        while (true)
        {
            if (Next(data) != 0xFF)
            {
                continue;
            }

            var b = Next(data);
            while (b == 0xFF)
            {
                b = Next(data);
            }

            if (b != 0x00 && b is not (>= 0xD0 and <= 0xD7))
            {
                return b;
            }
        }
    }

    private int ReadMarker(List<byte> data)
    {
        if (Next(data) != 0xFF)
        {
            throw IoError("invalid JPEG marker in DCTDecode data");
        }

        var b = Next(data);
        while (b == 0xFF)
        {
            b = Next(data);
        }

        return b;
    }

    private int Next(List<byte> data)
    {
        var b = Source.ReadByte();
        if (b < 0)
        {
            throw IoError("unexpected end of DCTDecode (JPEG) data");
        }

        data.Add((byte)b);
        return b;
    }
}
