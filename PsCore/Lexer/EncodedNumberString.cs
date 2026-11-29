using System.Buffers.Binary;
using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Lexer;

/// <summary>
/// 符号化数値文字列（PLRM 3.14.5 / 3.14.6「Encoded Number Strings」、二進トークンの同種数値配列と同じ形式）。
/// <c>rectfill</c> / <c>rectstroke</c> / <c>rectclip</c> が数値の並びの代わりに受け取る。
/// <para>
/// 形式: 1 バイト目 149、2 バイト目が表現 r、3〜4 バイト目が数の個数（16 ビット）、その後に数が続く。
/// r = 0〜31: 32 ビット固定小数点（上位バイトが先、小数部 r ビット）、32〜47: 16 ビット固定小数点（小数部 r − 32 ビット）、
/// 48: 32 ビット IEEE 実数（上位バイトが先）、49: 処理系の実数（IEEE、下位バイトが先として扱う）。
/// 128 を足した値（128〜177）は同じ表現で下位バイトが先（個数も下位バイトが先）。固定小数点は符号付き。
/// </para>
/// </summary>
public static class EncodedNumberString
{
    public const byte HomogeneousArrayToken = 149;

    /// <summary>符号化数値文字列を数の配列にする。形式が正しくなければ typecheck、長さが足りなければ rangecheck。</summary>
    public static double[] Decode(PsString s)
    {
        var bytes = s.AsSpan();
        if (bytes.Length < 4 || bytes[0] != HomogeneousArrayToken)
        {
            throw PsException.TypeCheck("not an encoded number string (must start with 149)");
        }

        var r = bytes[1];
        var lowFirst = r >= 128;
        var representation = lowFirst ? r - 128 : r;
        if (representation > 49)
        {
            throw PsException.TypeCheck($"invalid number representation {r} in an encoded number string");
        }

        var count = lowFirst ? BinaryPrimitives.ReadUInt16LittleEndian(bytes[2..]) : BinaryPrimitives.ReadUInt16BigEndian(bytes[2..]);
        var size = representation is >= 32 and <= 47 ? 2 : 4;
        if (bytes.Length < 4 + count * size)
        {
            throw PsException.RangeCheck("the encoded number string is shorter than its count");
        }

        var values = new double[count];
        for (var k = 0; k < count; k++)
        {
            var data = bytes.Slice(4 + k * size, size);
            values[k] = representation switch
            {
                < 32 => (lowFirst ? BinaryPrimitives.ReadInt32LittleEndian(data) : BinaryPrimitives.ReadInt32BigEndian(data)) / Math.Pow(2, representation),
                < 48 => (lowFirst ? BinaryPrimitives.ReadInt16LittleEndian(data) : BinaryPrimitives.ReadInt16BigEndian(data)) / Math.Pow(2, representation - 32),
                48 => lowFirst ? BinaryPrimitives.ReadSingleLittleEndian(data) : BinaryPrimitives.ReadSingleBigEndian(data),
                _ => BinaryPrimitives.ReadSingleLittleEndian(data),   // 49 / 177: 処理系の実数（x86 / ARM はリトルエンディアン）
            };
        }

        return values;
    }
}
