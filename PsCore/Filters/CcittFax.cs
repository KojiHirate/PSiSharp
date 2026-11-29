using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Filters;

/// <summary>CCITTFaxDecode / CCITTFaxEncode のパラメータ（PLRM 3.13.3 表 3.21）。</summary>
public sealed record CcittFaxParameters(
    int K = 0,
    bool EndOfLine = false,
    bool EncodedByteAlign = false,
    int Columns = 1728,
    int Rows = 0,
    bool EndOfBlock = true,
    bool BlackIs1 = false)
{
    public static CcittFaxParameters From(PsDict? dict)
    {
        if (dict is null)
        {
            return new CcittFaxParameters();
        }

        var p = new CcittFaxParameters(
            Int(dict, "K", 0),
            Bool(dict, "EndOfLine", false),
            Bool(dict, "EncodedByteAlign", false),
            Int(dict, "Columns", 1728),
            Int(dict, "Rows", 0),
            Bool(dict, "EndOfBlock", true),
            Bool(dict, "BlackIs1", false));
        if (p.Columns <= 0 || p.Rows < 0)
        {
            throw PsException.RangeCheck("CCITTFax /Columns must be positive and /Rows must not be negative");
        }

        return p;
    }

    private static int Int(PsDict dict, string key, int defaultValue) =>
        dict.TryGet(key, out var v) ? (v as PsInt ?? throw PsException.TypeCheck($"/{key} must be an integer")).Value : defaultValue;

    private static bool Bool(PsDict dict, string key, bool defaultValue) =>
        dict.TryGet(key, out var v) ? (v as PsBool ?? throw PsException.TypeCheck($"/{key} must be a boolean")).Value : defaultValue;
}

/// <summary>ITU-T T.4 / T.6 の符号表（白・黒のランレングスとモード符号）。</summary>
internal static class CcittCodes
{
    public const int White = 0;
    public const int Black = 1;

    // (ランレングス, 符号)。終端符号 0〜63 と補助符号 64〜1728
    private static readonly (int Run, string Code)[] WhiteCodes =
    [
        (0, "00110101"), (1, "000111"), (2, "0111"), (3, "1000"), (4, "1011"), (5, "1100"), (6, "1110"), (7, "1111"),
        (8, "10011"), (9, "10100"), (10, "00111"), (11, "01000"), (12, "001000"), (13, "000011"), (14, "110100"), (15, "110101"),
        (16, "101010"), (17, "101011"), (18, "0100111"), (19, "0001100"), (20, "0001000"), (21, "0010111"), (22, "0000011"), (23, "0000100"),
        (24, "0101000"), (25, "0101011"), (26, "0010011"), (27, "0100100"), (28, "0011000"), (29, "00000010"), (30, "00000011"), (31, "00011010"),
        (32, "00011011"), (33, "00010010"), (34, "00010011"), (35, "00010100"), (36, "00010101"), (37, "00010110"), (38, "00010111"), (39, "00101000"),
        (40, "00101001"), (41, "00101010"), (42, "00101011"), (43, "00101100"), (44, "00101101"), (45, "00000100"), (46, "00000101"), (47, "00001010"),
        (48, "00001011"), (49, "01010010"), (50, "01010011"), (51, "01010100"), (52, "01010101"), (53, "00100100"), (54, "00100101"), (55, "01011000"),
        (56, "01011001"), (57, "01011010"), (58, "01011011"), (59, "01001010"), (60, "01001011"), (61, "00110010"), (62, "00110011"), (63, "00110100"),
        (64, "11011"), (128, "10010"), (192, "010111"), (256, "0110111"), (320, "00110110"), (384, "00110111"), (448, "01100100"), (512, "01100101"),
        (576, "01101000"), (640, "01100111"), (704, "011001100"), (768, "011001101"), (832, "011010010"), (896, "011010011"), (960, "011010100"),
        (1024, "011010101"), (1088, "011010110"), (1152, "011010111"), (1216, "011011000"), (1280, "011011001"), (1344, "011011010"),
        (1408, "011011011"), (1472, "010011000"), (1536, "010011001"), (1600, "010011010"), (1664, "011000"), (1728, "010011011"),
    ];

    private static readonly (int Run, string Code)[] BlackCodes =
    [
        (0, "0000110111"), (1, "010"), (2, "11"), (3, "10"), (4, "011"), (5, "0011"), (6, "0010"), (7, "00011"),
        (8, "000101"), (9, "000100"), (10, "0000100"), (11, "0000101"), (12, "0000111"), (13, "00000100"), (14, "00000111"), (15, "000011000"),
        (16, "0000010111"), (17, "0000011000"), (18, "0000001000"), (19, "00001100111"), (20, "00001101000"), (21, "00001101100"), (22, "00000110111"), (23, "00000101000"),
        (24, "00000010111"), (25, "00000011000"), (26, "000011001010"), (27, "000011001011"), (28, "000011001100"), (29, "000011001101"), (30, "000001101000"), (31, "000001101001"),
        (32, "000001101010"), (33, "000001101011"), (34, "000011010010"), (35, "000011010011"), (36, "000011010100"), (37, "000011010101"), (38, "000011010110"), (39, "000011010111"),
        (40, "000001101100"), (41, "000001101101"), (42, "000011011010"), (43, "000011011011"), (44, "000001010100"), (45, "000001010101"), (46, "000001010110"), (47, "000001010111"),
        (48, "000001100100"), (49, "000001100101"), (50, "000001010010"), (51, "000001010011"), (52, "000000100100"), (53, "000000110111"), (54, "000000111000"), (55, "000000100111"),
        (56, "000000101000"), (57, "000001011000"), (58, "000001011001"), (59, "000000101011"), (60, "000000101100"), (61, "000001011010"), (62, "000001100110"), (63, "000001100111"),
        (64, "0000001111"), (128, "000011001000"), (192, "000011001001"), (256, "000001011011"), (320, "000000110011"), (384, "000000110100"), (448, "000000110101"),
        (512, "0000001101100"), (576, "0000001101101"), (640, "0000001001010"), (704, "0000001001011"), (768, "0000001001100"), (832, "0000001001101"),
        (896, "0000001110010"), (960, "0000001110011"), (1024, "0000001110100"), (1088, "0000001110101"), (1152, "0000001110110"), (1216, "0000001110111"),
        (1280, "0000001010010"), (1344, "0000001010011"), (1408, "0000001010100"), (1472, "0000001010101"), (1536, "0000001011010"), (1600, "0000001011011"),
        (1664, "0000001100100"), (1728, "0000001100101"),
    ];

    // 白黒共通の拡張補助符号（1792〜2560）
    private static readonly (int Run, string Code)[] ExtendedCodes =
    [
        (1792, "00000001000"), (1856, "00000001100"), (1920, "00000001101"), (1984, "000000010010"), (2048, "000000010011"),
        (2112, "000000010100"), (2176, "000000010101"), (2240, "000000010110"), (2304, "000000010111"), (2368, "000000011100"),
        (2432, "000000011101"), (2496, "000000011110"), (2560, "000000011111"),
    ];

    /// <summary>復号表: (符号の長さ, 符号の値) → ランレングス。</summary>
    public static readonly Dictionary<(int Length, int Value), int>[] Decode = [BuildDecode(WhiteCodes), BuildDecode(BlackCodes)];

    /// <summary>符号化表: ランレングス → (長さ, 値)。</summary>
    public static readonly Dictionary<int, (int Length, int Value)>[] Encode = [BuildEncode(WhiteCodes), BuildEncode(BlackCodes)];

    private static Dictionary<(int, int), int> BuildDecode((int Run, string Code)[] codes) =>
        codes.Concat(ExtendedCodes).ToDictionary(c => (c.Code.Length, Convert.ToInt32(c.Code, 2)), c => c.Run);

    private static Dictionary<int, (int, int)> BuildEncode((int Run, string Code)[] codes) =>
        codes.Concat(ExtendedCodes).ToDictionary(c => c.Run, c => (c.Code.Length, Convert.ToInt32(c.Code, 2)));
}

/// <summary>
/// <c>CCITTFaxDecode</c>: ファクシミリ符号（ITU-T T.4 / T.6）を 1 ビットの画像データに展開する。
/// K = 0 は 1 次元（MH）、K &gt; 0 は 1 次元と 2 次元の混在（各行の前の 1 ビットで区別）、K &lt; 0 は 2 次元のみ（G4）。
/// 行は <c>/Columns</c> ビット（バイト境界まで 0 で埋める）。既定（<c>/BlackIs1 false</c>）では黒が 0、白が 1。
/// EOL（<c>/EndOfLine</c>）・行ごとのバイト境界（<c>/EncodedByteAlign</c>）・ブロックの終わり（G4 は EOFB = EOL 2 つ、
/// G3 は RTC = EOL 6 つ）・行数（<c>/Rows</c>）に従う。最初の読み取りで終わりまで展開する（EOFB などを読み残さないため）。
/// </summary>
public sealed class CcittFaxDecode(PsInputStream source, CcittFaxParameters parameters) : DecodeFilter(source)
{
    private readonly CcittFaxParameters p = parameters;
    private ulong bits;
    private int bitCount;
    private bool sourceEnded;
    private bool done;

    protected override bool Decode(Queue<byte> destination)
    {
        if (done)
        {
            return false;
        }

        done = true;
        var columns = p.Columns;
        int[] reference = [columns, columns];   // 最初の参照行はすべて白
        var rows = 0;
        while (p.Rows == 0 || rows < p.Rows)
        {
            if (p.EncodedByteAlign && (p.K < 0 || !p.EndOfLine))
            {
                AlignToByte();
            }

            // 行の前の EOL（2 つ以上続けばブロックの終わり）
            var eols = SkipEols();
            if (eols >= 2 || (p.K < 0 && eols >= 1) || AtEnd())
            {
                break;
            }

            bool twoDimensional;
            if (p.K > 0)
            {
                var tag = ReadBit();
                if (tag < 0)
                {
                    break;
                }

                twoDimensional = tag == 0;
            }
            else
            {
                twoDimensional = p.K < 0;
            }

            var changes = twoDimensional ? DecodeRow2D(reference, columns) : DecodeRow1D(columns);
            if (changes is null)
            {
                break;   // データが途中で終わった
            }

            Emit(changes, columns, destination);
            reference = [.. changes, columns, columns];
            rows++;
        }

        if (p.EndOfBlock && p.Rows > 0)
        {
            SkipEols();   // 行数で終えた場合も、後ろの EOFB / RTC を読み残さない
        }

        return destination.Count > 0;
    }

    /// <summary>1 次元（MH）の 1 行: 白から始めて白黒のランを交互に読む。変化点の位置の並びを返す。</summary>
    private List<int>? DecodeRow1D(int columns)
    {
        var changes = new List<int>();
        var position = 0;
        var color = CcittCodes.White;
        while (position < columns)
        {
            var run = ReadRun(color);
            if (run < 0)
            {
                return changes.Count == 0 && position == 0 ? null : changes;
            }

            position = Math.Min(columns, position + run);
            changes.Add(position);
            color ^= 1;
        }

        return changes;
    }

    /// <summary>2 次元の 1 行（参照行 <paramref name="reference"/> の変化点との差で符号化されている）。</summary>
    private List<int>? DecodeRow2D(int[] reference, int columns)
    {
        var changes = new List<int>();
        var a0 = -1;
        var color = CcittCodes.White;
        while (a0 < columns)
        {
            // b1: a0 より右の、a0 の色と逆の色に変わる参照行の変化点。b2: その次の変化点
            var k = 0;
            while (k < reference.Length && (reference[k] <= a0 || k % 2 != color))
            {
                k++;
            }

            var b1 = k < reference.Length ? reference[k] : columns;
            var b2 = k + 1 < reference.Length ? reference[k + 1] : columns;

            var mode = ReadMode();
            if (mode == Mode.End)
            {
                return changes.Count == 0 && a0 < 0 ? null : changes;
            }

            switch (mode)
            {
                case Mode.Pass:
                    a0 = b2;
                    break;
                case Mode.Horizontal:
                {
                    var start = Math.Max(a0, 0);
                    var run1 = ReadRun(color);
                    var run2 = run1 < 0 ? -1 : ReadRun(color ^ 1);
                    if (run2 < 0)
                    {
                        throw IoError("CCITTFaxDecode: data ended inside a horizontal mode");
                    }

                    var a1 = Math.Min(columns, start + run1);
                    var a2 = Math.Min(columns, a1 + run2);
                    changes.Add(a1);
                    changes.Add(a2);
                    a0 = a2;
                    break;
                }

                default:
                {
                    var a1 = b1 + (int)mode;   // 垂直モード: b1 からのずれ −3〜+3
                    if (a1 < Math.Max(a0, 0) || a1 > columns)
                    {
                        throw IoError("CCITTFaxDecode: invalid vertical mode");
                    }

                    changes.Add(a1);
                    a0 = a1;
                    color ^= 1;
                    break;
                }
            }
        }

        return changes;
    }

    private enum Mode
    {
        VL3 = -3, VL2 = -2, VL1 = -1, V0 = 0, VR1 = 1, VR2 = 2, VR3 = 3,
        Pass = 100,
        Horizontal = 101,
        End = 102,
    }

    private Mode ReadMode()
    {
        // 1 = V0, 011 = VR1, 010 = VL1, 001 = H, 0001 = P, 000011 = VR2, 000010 = VL2, 0000011 = VR3, 0000010 = VL3
        var zeros = 0;
        int bit;
        while ((bit = ReadBit()) == 0)
        {
            zeros++;
            if (zeros > 7)
            {
                // EOL（000000000001）など: 行の途中ではデータの終わりとして扱う
                return Mode.End;
            }
        }

        if (bit < 0)
        {
            return Mode.End;
        }

        switch (zeros)
        {
            case 0:
                return Mode.V0;
            case 1:
                return ReadBit() == 1 ? Mode.VR1 : Mode.VL1;
            case 2:
                return Mode.Horizontal;
            case 3:
                return Mode.Pass;
            case 4:
                return ReadBit() == 1 ? Mode.VR2 : Mode.VL2;
            case 5:
                return ReadBit() == 1 ? Mode.VR3 : Mode.VL3;
            default:
                throw IoError("CCITTFaxDecode: uncompressed mode (extension) is not supported");
        }
    }

    /// <summary>補助符号と終端符号を足したランレングス。データの終わりなら -1。</summary>
    private int ReadRun(int color)
    {
        var total = 0;
        while (true)
        {
            var run = ReadCode(color);
            if (run < 0)
            {
                return -1;
            }

            total += run;
            if (run < 64)
            {
                return total;
            }
        }
    }

    private int ReadCode(int color)
    {
        var table = CcittCodes.Decode[color];
        var value = 0;
        for (var length = 1; length <= 13; length++)
        {
            var bit = ReadBit();
            if (bit < 0)
            {
                return -1;
            }

            value = (value << 1) | bit;
            if (length >= 2 && table.TryGetValue((length, value), out var run))
            {
                return run;
            }
        }

        throw IoError($"CCITTFaxDecode: invalid {(color == CcittCodes.White ? "white" : "black")} run code");
    }

    /// <summary>続く EOL（0 が 11 個以上と 1）をすべて読み飛ばし、その数を返す。</summary>
    private int SkipEols()
    {
        var count = 0;
        while (PeekZeros(11))
        {
            int bit;
            while ((bit = ReadBit()) == 0)
            {
            }

            if (bit < 0)
            {
                break;
            }

            count++;

            // K > 0 の RTC は「EOL + 1 次元を示すビット 1」の繰り返し
            if (p.K > 0 && PeekOneThenZeros(11))
            {
                ReadBit();
            }
        }

        return count;
    }

    private bool PeekOneThenZeros(int zeros)
    {
        if (!Fill(zeros + 1))
        {
            return false;
        }

        return ((bits >> (bitCount - zeros - 1)) & ((1UL << (zeros + 1)) - 1)) == 1UL << zeros;
    }

    private void Emit(List<int> changes, int columns, Queue<byte> destination)
    {
        var rowBytes = (columns + 7) / 8;
        var row = new byte[rowBytes];
        var black = p.BlackIs1 ? (byte)0xFF : (byte)0;
        Array.Fill(row, p.BlackIs1 ? (byte)0 : (byte)0xFF);   // 白で埋める
        for (var k = 0; k < changes.Count; k += 2)
        {
            var start = changes[k];
            var end = k + 1 < changes.Count ? changes[k + 1] : columns;
            for (var x = start; x < Math.Min(end, columns); x++)
            {
                var mask = (byte)(0x80 >> (x % 8));
                row[x / 8] = (byte)(black != 0 ? row[x / 8] | mask : row[x / 8] & ~mask);
            }
        }

        // 行の最後のバイトの余りのビットは 0
        if (columns % 8 != 0)
        {
            row[^1] &= (byte)(0xFF << (8 - columns % 8));
        }

        foreach (var b in row)
        {
            destination.Enqueue(b);
        }
    }

    // ---- ビットの読み取り ----

    private bool Fill(int needed)
    {
        while (bitCount < needed && !sourceEnded)
        {
            var b = Source.ReadByte();
            if (b < 0)
            {
                sourceEnded = true;
                break;
            }

            bits = (bits << 8) | (uint)b;
            bitCount += 8;
        }

        return bitCount >= needed;
    }

    private int ReadBit()
    {
        if (!Fill(1))
        {
            return -1;
        }

        bitCount--;
        return (int)((bits >> bitCount) & 1);
    }

    private bool PeekZeros(int count)
    {
        if (!Fill(count))
        {
            return false;
        }

        return ((bits >> (bitCount - count)) & ((1UL << count) - 1)) == 0;
    }

    private bool AtEnd() => !Fill(1);

    private void AlignToByte() => bitCount -= bitCount % 8;
}

/// <summary>
/// <c>CCITTFaxEncode</c>: 1 ビットの画像データ（<c>/Columns</c> ビットの行、<c>/BlackIs1</c> に従う）をファクシミリ符号にする。
/// K &lt; 0 は G4（2 次元）、K ≥ 0 は 1 次元（K &gt; 0 では各行の前に 1 次元を示すビット 1 を付ける）。
/// <c>/EndOfLine</c> なら各行の前に EOL、<c>/EncodedByteAlign</c> なら各行をバイト境界から、<c>/EndOfBlock</c>（既定 true）なら
/// 最後に EOFB（G4）か RTC（G3）を書く。
/// </summary>
public sealed class CcittFaxEncode(PsOutputStream target, bool closeTarget, CcittFaxParameters parameters) : BufferedEncodeFilter(target, closeTarget)
{
    private readonly CcittFaxParameters p = parameters;
    private readonly List<byte> output = [];
    private ulong bits;
    private int bitCount;

    protected override byte[] Encode(byte[] data)
    {
        var columns = p.Columns;
        var rowBytes = (columns + 7) / 8;
        var rowCount = data.Length / rowBytes;
        int[] reference = [columns, columns];
        for (var r = 0; r < rowCount; r++)
        {
            var changes = Changes(data.AsSpan(r * rowBytes, rowBytes), columns);
            if (p.EncodedByteAlign && (p.K < 0 || !p.EndOfLine))
            {
                Align();
            }

            if (p.EndOfLine)
            {
                if (p.EncodedByteAlign)
                {
                    // EOL の最後のビットがバイトの終わりに来るよう 0 で埋める
                    while ((bitCount + 12) % 8 != 0)
                    {
                        Put(0, 1);
                    }
                }

                Put(1, 12);
            }

            if (p.K < 0)
            {
                EncodeRow2D(changes, reference, columns);
            }
            else
            {
                if (p.K > 0)
                {
                    Put(1, 1);   // 1 次元の行
                }

                EncodeRow1D(changes, columns);
            }

            reference = [.. changes, columns, columns];
        }

        if (p.EndOfBlock)
        {
            for (var k = 0; k < (p.K < 0 ? 2 : 6); k++)
            {
                Put(1, 12);
                if (p.K > 0)
                {
                    Put(1, 1);
                }
            }
        }

        Align();
        return [.. output];
    }

    /// <summary>行の変化点（白から始めて色が変わる位置）。</summary>
    private List<int> Changes(ReadOnlySpan<byte> row, int columns)
    {
        var changes = new List<int>();
        var color = CcittCodes.White;
        for (var x = 0; x < columns; x++)
        {
            var bit = (row[x / 8] >> (7 - x % 8)) & 1;
            var pixel = (bit == 1) == p.BlackIs1 ? CcittCodes.Black : CcittCodes.White;
            if (pixel != color)
            {
                changes.Add(x);
                color = pixel;
            }
        }

        return changes;
    }

    private void EncodeRow1D(List<int> changes, int columns)
    {
        var position = 0;
        var color = CcittCodes.White;
        foreach (var change in changes.Append(columns))
        {
            PutRun(change - position, color);
            position = change;
            color ^= 1;
            if (position >= columns)
            {
                break;
            }
        }
    }

    private void EncodeRow2D(List<int> changes, int[] reference, int columns)
    {
        var coding = changes.ToArray();
        var a0 = -1;
        var color = CcittCodes.White;
        while (a0 < columns)
        {
            var a1 = Next(coding, a0, color, columns, out var a1Index);
            var a2 = a1Index + 1 < coding.Length ? coding[a1Index + 1] : columns;
            var b1 = Next(reference, a0, color, columns, out var b1Index);
            var b2 = b1Index + 1 < reference.Length ? reference[b1Index + 1] : columns;

            if (b2 < a1)
            {
                Put(0b0001, 4);   // パスモード
                a0 = b2;
            }
            else if (Math.Abs(a1 - b1) <= 3)
            {
                switch (a1 - b1)
                {
                    case 0: Put(0b1, 1); break;
                    case 1: Put(0b011, 3); break;
                    case 2: Put(0b000011, 6); break;
                    case 3: Put(0b0000011, 7); break;
                    case -1: Put(0b010, 3); break;
                    case -2: Put(0b000010, 6); break;
                    default: Put(0b0000010, 7); break;
                }

                a0 = a1;
                color ^= 1;
            }
            else
            {
                Put(0b001, 3);   // 水平モード
                PutRun(a1 - Math.Max(a0, 0), color);
                PutRun(a2 - a1, color ^ 1);
                a0 = a2;
            }
        }
    }

    // a0 より右の、色 color と逆の色に変わる変化点（偶数番目は白→黒、奇数番目は黒→白）
    private static int Next(int[] changes, int a0, int color, int columns, out int index)
    {
        for (index = 0; index < changes.Length; index++)
        {
            if (changes[index] > a0 && index % 2 == color)
            {
                return Math.Min(changes[index], columns);
            }
        }

        return columns;
    }

    private void PutRun(int run, int color)
    {
        var table = CcittCodes.Encode[color];
        while (run >= 2560)
        {
            Put(table[2560]);
            run -= 2560;
        }

        if (run >= 64)
        {
            Put(table[run / 64 * 64]);
            run %= 64;
        }

        Put(table[run]);
    }

    private void Put((int Length, int Value) code) => Put(code.Value, code.Length);

    private void Put(int value, int length)
    {
        bits = (bits << length) | (uint)value;
        bitCount += length;
        while (bitCount >= 8)
        {
            output.Add((byte)(bits >> (bitCount - 8)));
            bitCount -= 8;
        }

        bits &= (1UL << bitCount) - 1;
    }

    private void Align()
    {
        if (bitCount > 0)
        {
            Put(0, 8 - bitCount);
        }
    }
}
