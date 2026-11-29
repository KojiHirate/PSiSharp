using System.Buffers.Binary;
using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Lexer;

/// <summary>
/// 二進トークン（PLRM 3.14、バイト 128〜159 で始まるトークン）。
/// <list type="bullet">
/// <item>128〜131: バイナリオブジェクト列（128 / 130 は上位バイトが先、129 / 131 は下位バイトが先。130 / 131 の「処理系の実数」も IEEE として読む）。
/// 見出し（4 バイト: 種類・最上位の数・全体の長さ 16 ビット、最上位の数が 0 なら 8 バイト: 種類・0・最上位の数 16 ビット・全体の長さ 32 ビット）の後に
/// 8 バイトのオブジェクト（種類 | 0x80 が実行可能、1 バイト目は付け札、長さ 16 ビット、値 32 ビット）が並ぶ。位置は最上位の並びの先頭から数える。
/// 種類: 0 null、1 整数、2 実数（長さ 0 は IEEE、それ以外は値 ÷ 2^長さ の固定小数点）、3 名前・6 即時評価の名前（長さ 0xFFFF は
/// システム名の番号、0 はユーザー名の番号、それ以外は文字列の長さと位置）、4 真偽値、5 文字列、9 配列（長さ = 要素の数、値 = 要素の位置）、10 mark。</item>
/// <item>132 / 133: 32 ビット整数、134 / 135: 16 ビット整数（それぞれ上位 / 下位バイトが先）、136: 8 ビット整数。</item>
/// <item>137: 固定小数点（次のバイトが表し方。符号化数値文字列と同じ）、138 / 139 / 140: IEEE の 32 ビット実数（上位が先 / 下位が先 / 処理系 = 下位が先）。</item>
/// <item>141: 真偽値、142: 文字列（長さ 8 ビット）、143 / 144: 文字列（長さ 16 ビット、上位 / 下位が先）。</item>
/// <item>145 / 146: システム名の番号（リテラル / 実行可能）、147 / 148: ユーザー名の番号、149: 数値の配列（符号化数値文字列と同じ形）。</item>
/// <item>150〜159: 未定義（syntaxerror）。</item>
/// </list>
/// ユーザー名（<c>defineusername</c>、Display PostScript の機能）は Ghostscript と同じく持たないので、参照すると undefined。
/// </summary>
internal static class BinaryToken
{
    private const int MaxDepth = 100;

    public static bool IsStart(int b) => b is >= 128 and <= 159;

    /// <summary>トークン全体のバイト列を読む（<paramref name="first"/> は 1 バイト目、<paramref name="next"/> は次の 1 バイト。終わりなら −1）。</summary>
    public static byte[] ReadBytes(int first, Func<int> next)
    {
        var bytes = new List<byte> { (byte)first };
        void Read(int count)
        {
            for (var k = 0; k < count; k++)
            {
                var b = next();
                if (b < 0)
                {
                    throw PsException.SyntaxError("the binary token is truncated");
                }

                bytes.Add((byte)b);
            }
        }

        int U16(int at, bool low) => low ? bytes[at] | (bytes[at + 1] << 8) : (bytes[at] << 8) | bytes[at + 1];

        switch (first)
        {
            case >= 128 and <= 131:
            {
                var low = first is 129 or 131;
                Read(3);
                long total;
                int header;
                if (bytes[1] != 0)
                {
                    (total, header) = (U16(2, low), 4);
                }
                else
                {
                    Read(4);
                    total = low
                        ? BinaryPrimitives.ReadUInt32LittleEndian(bytes.ToArray().AsSpan(4))
                        : BinaryPrimitives.ReadUInt32BigEndian(bytes.ToArray().AsSpan(4));
                    header = 8;
                }

                if (total < header || total > 64 * 1024 * 1024)
                {
                    throw PsException.SyntaxError("invalid binary object sequence length");
                }

                Read((int)total - header);
                break;
            }

            case 132 or 133 or 138 or 139 or 140:
                Read(4);
                break;
            case 134 or 135:
                Read(2);
                break;
            case 136 or 141 or 145 or 146 or 147 or 148:
                Read(1);
                break;
            case 137:
                Read(1);
                Read(NumberSize(bytes[1]));
                break;
            case 142:
                Read(1);
                Read(bytes[1]);
                break;
            case 143 or 144:
                Read(2);
                Read(U16(1, first == 144));
                break;
            case 149:
                Read(3);
                Read(NumberSize(bytes[1]) * U16(2, bytes[1] >= 128));
                break;
            default:
                throw PsException.SyntaxError($"undefined binary token type {first}");
        }

        return [.. bytes];
    }

    /// <summary>数の表し方 r（0〜31: 32 ビット固定小数点、32〜47: 16 ビット固定小数点、48 / 49: 32 ビット IEEE。+128 は下位バイトが先）の 1 個のバイト数。</summary>
    private static int NumberSize(int representation) => (representation & 0x7F) switch
    {
        < 32 => 4,
        < 48 => 2,
        48 or 49 => 4,
        _ => throw PsException.SyntaxError($"invalid number representation {representation}"),
    };

    /// <summary>表し方 r で 1 個の数を読む（固定小数点で桁が 0 なら整数、それ以外は実数）。</summary>
    private static PsObject Number(ReadOnlySpan<byte> data, int representation)
    {
        var low = representation >= 128;
        var r = representation & 0x7F;
        switch (r)
        {
            case < 32:
            {
                var value = low ? BinaryPrimitives.ReadInt32LittleEndian(data) : BinaryPrimitives.ReadInt32BigEndian(data);
                return r == 0 ? new PsInt(value) : new PsReal(value / Math.Pow(2, r));
            }

            case < 48:
            {
                var value = low ? BinaryPrimitives.ReadInt16LittleEndian(data) : BinaryPrimitives.ReadInt16BigEndian(data);
                return r == 32 ? new PsInt(value) : new PsReal(value / Math.Pow(2, r - 32));
            }

            default:
                return new PsReal(low ? BinaryPrimitives.ReadSingleLittleEndian(data) : BinaryPrimitives.ReadSingleBigEndian(data));
        }
    }

    /// <summary>
    /// トークンを読み取ったオブジェクトにする。バイナリオブジェクト列なら最上位の並びの実行可能配列と true
    /// （ファイルから読んだときはその場で実行する）。<paramref name="immediate"/> は即時評価の名前を解決する（null なら syntaxerror）。
    /// </summary>
    public static (PsObject Value, bool IsSequence) Decode(byte[] bytes, Func<PsName, PsObject>? immediate)
    {
        var data = bytes.AsSpan(1);
        switch (bytes[0])
        {
            case >= 128 and <= 131:
                return (Sequence(bytes, immediate), true);
            case 132: return (new PsInt(BinaryPrimitives.ReadInt32BigEndian(data)), false);
            case 133: return (new PsInt(BinaryPrimitives.ReadInt32LittleEndian(data)), false);
            case 134: return (new PsInt(BinaryPrimitives.ReadInt16BigEndian(data)), false);
            case 135: return (new PsInt(BinaryPrimitives.ReadInt16LittleEndian(data)), false);
            case 136: return (new PsInt((sbyte)data[0]), false);
            case 137: return (Number(data[1..], data[0]), false);
            case 138: return (new PsReal(BinaryPrimitives.ReadSingleBigEndian(data)), false);
            case 139 or 140: return (new PsReal(BinaryPrimitives.ReadSingleLittleEndian(data)), false);
            case 141: return (PsBool.Of(data[0] != 0), false);
            case 142: return (new PsString(data[1..].ToArray()), false);
            case 143 or 144: return (new PsString(data[2..].ToArray()), false);
            case 145 or 146: return (SystemName(data[0], executable: bytes[0] == 146), false);
            case 147 or 148: throw UserName(data[0]);
            case 149:
            {
                var r = data[0];
                var size = NumberSize(r);
                var count = r >= 128 ? data[1] | (data[2] << 8) : (data[1] << 8) | data[2];
                var items = new PsObject[count];
                for (var k = 0; k < count; k++)
                {
                    items[k] = Number(data[(3 + k * size)..], r);
                }

                return (new PsArray(items), false);
            }

            default:
                throw PsException.SyntaxError($"undefined binary token type {bytes[0]}");
        }
    }

    private static PsName SystemName(long index, bool executable)
    {
        var name = index >= 0 && index < SystemNames.Names.Length ? SystemNames.Names[index] : null;
        if (name is null)
        {
            throw new PsException("undefined", detail: $"system name index {index} is not defined");
        }

        return executable ? PsName.Executable(name) : PsName.Literal(name);
    }

    private static PsException UserName(long index) =>
        new("undefined", detail: $"user name index {index} is not defined (defineusername is not supported)");

    /// <summary>バイナリオブジェクト列。</summary>
    private static PsArray Sequence(byte[] bytes, Func<PsName, PsObject>? immediate)
    {
        var low = bytes[0] is 129 or 131;
        int top, header;
        if (bytes[1] != 0)
        {
            (top, header) = (bytes[1], 4);
        }
        else
        {
            top = low ? bytes[2] | (bytes[3] << 8) : (bytes[2] << 8) | bytes[3];
            header = 8;
        }

        var data = bytes.AsMemory(header);
        if ((long)top * 8 > data.Length)
        {
            throw PsException.SyntaxError("the binary object sequence is shorter than its top-level array");
        }

        var items = new PsObject[top];
        for (var k = 0; k < top; k++)
        {
            items[k] = Entry(data.Span, k * 8, low, immediate, 0);
        }

        return new PsArray(items) { IsExecutable = true };
    }

    private static PsObject Entry(ReadOnlySpan<byte> data, int at, bool low, Func<PsName, PsObject>? immediate, int depth)
    {
        if (at < 0 || at + 8 > data.Length)
        {
            throw PsException.SyntaxError("a binary object is outside the sequence");
        }

        if (depth > MaxDepth)
        {
            throw PsException.SyntaxError("binary object arrays are nested too deeply");
        }

        var type = data[at] & 0x7F;
        var executable = (data[at] & 0x80) != 0;
        var length = low ? BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 2)..]) : BinaryPrimitives.ReadUInt16BigEndian(data[(at + 2)..]);
        var value = low ? BinaryPrimitives.ReadInt32LittleEndian(data[(at + 4)..]) : BinaryPrimitives.ReadInt32BigEndian(data[(at + 4)..]);

        ReadOnlySpan<byte> Text(ReadOnlySpan<byte> all)
        {
            if (value < 0 || (long)value + length > all.Length)
            {
                throw PsException.SyntaxError("a binary object's text is outside the sequence");
            }

            return all.Slice(value, length);
        }

        PsObject result;
        switch (type)
        {
            case 0:
                result = PsNull.Instance;
                break;
            case 1:
                result = new PsInt(value);
                break;
            case 2:
                result = length == 0
                    ? new PsReal(BitConverter.Int32BitsToSingle(value))
                    : new PsReal(value / Math.Pow(2, length));
                break;
            case 3 or 6:
            {
                var name = length switch
                {
                    0xFFFF => SystemName(value, executable),
                    0 => throw UserName(value),
                    _ => PsName.Literal(System.Text.Encoding.Latin1.GetString(Text(data))),
                };
                if (type == 6)
                {
                    return immediate is null
                        ? throw PsException.SyntaxError($"immediately evaluated name '//{name.Name}' requires a resolver")
                        : immediate(PsName.Literal(name.Name));
                }

                result = executable ? PsName.Executable(name.Name) : PsName.Literal(name.Name);
                return result;
            }

            case 4:
                result = PsBool.Of(value != 0);
                break;
            case 5:
                result = new PsString(Text(data).ToArray());
                break;
            case 9:
            {
                var items = new PsObject[length];
                for (var k = 0; k < length; k++)
                {
                    items[k] = Entry(data, value + k * 8, low, immediate, depth + 1);
                }

                result = new PsArray(items);
                break;
            }

            case 10:
                return PsMark.Instance;
            default:
                throw PsException.SyntaxError($"undefined binary object type {type}");
        }

        return executable ? result.AsExecutable() : result;
    }
}
