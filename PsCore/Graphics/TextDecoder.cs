using System.Text;
using PsCore.Types;

namespace PsCore.Graphics;

/// <summary>PostScript 文字列のバイト列を、フォントの <see cref="PsTextEncoding"/> に従って Unicode 文字列に変換する。</summary>
public static class TextDecoder
{
    static TextDecoder()
    {
        // Shift_JIS / EUC-JP は .NET 標準では未登録なのでコードページプロバイダを登録する
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    // RKSJ（Shift_JIS）は Windows の拡張（NEC 特殊文字・IBM 拡張）を含む CP932 で読む（90ms-RKSJ と互換）
    private static readonly Lazy<Encoding> ShiftJis = new(() => Encoding.GetEncoding(932));
    private static readonly Lazy<Encoding> EucJp = new(() => GetFirstAvailable("euc-jp", 51932, 20932));
    private static readonly Encoding Utf32BigEndian = new UTF32Encoding(bigEndian: true, byteOrderMark: false);

    public static string Decode(ReadOnlySpan<byte> bytes, PsTextEncoding encoding) => encoding switch
    {
        PsTextEncoding.Latin1 => Encoding.Latin1.GetString(bytes),
        PsTextEncoding.ShiftJis => ShiftJis.Value.GetString(bytes),
        PsTextEncoding.EucJp => EucJp.Value.GetString(bytes),
        PsTextEncoding.Jis => DecodeJis(bytes),
        PsTextEncoding.Utf8 => Encoding.UTF8.GetString(bytes),
        PsTextEncoding.Utf16BE => Encoding.BigEndianUnicode.GetString(bytes),
        PsTextEncoding.Utf32BE => Utf32BigEndian.GetString(bytes),
        _ => throw new ArgumentOutOfRangeException(nameof(encoding)),
    };

    /// <summary>
    /// バイト列を文字（文字コード）の単位に分ける（<c>ashow</c> / <c>widthshow</c> / <c>kshow</c> / <c>xshow</c> などが 1 文字ずつ扱うため）。
    /// 欧文フォントは 1 バイトずつ、Shift_JIS・EUC-JP・UTF-8 は先頭のバイトで長さを決め、JIS・UTF-16 は 2 バイト（サロゲートは 4）、UTF-32 は 4 バイト。
    /// 途中で終わる半端な文字は残りのバイトを 1 つの単位にする。
    /// </summary>
    public static List<(int Start, int Length)> SplitCharacters(ReadOnlySpan<byte> bytes, PsTextEncoding encoding)
    {
        var units = new List<(int, int)>();
        var k = 0;
        while (k < bytes.Length)
        {
            var b = bytes[k];
            var length = encoding switch
            {
                PsTextEncoding.ShiftJis => b is (>= 0x81 and <= 0x9F) or (>= 0xE0 and <= 0xFC) ? 2 : 1,
                PsTextEncoding.EucJp => b == 0x8F ? 3 : b >= 0x80 ? 2 : 1,
                PsTextEncoding.Jis => 2,
                PsTextEncoding.Utf8 => b switch { >= 0xF0 => 4, >= 0xE0 => 3, >= 0xC0 => 2, _ => 1 },
                PsTextEncoding.Utf16BE => b is >= 0xD8 and <= 0xDB ? 4 : 2,
                PsTextEncoding.Utf32BE => 4,
                _ => 1,
            };
            length = Math.Min(length, bytes.Length - k);
            units.Add((k, length));
            k += length;
        }

        return units;
    }

    /// <summary>
    /// <c>H</c> CMap: すべて 2 バイト（区点の各バイトに 0x20 を足した JIS X 0208 コード、0x21..0x7E）。
    /// 各バイトに 0x80 を足すと EUC-JP になるので、それを EUC-JP として読む。範囲外のコードは U+FFFD。
    /// </summary>
    private static string DecodeJis(ReadOnlySpan<byte> bytes)
    {
        var result = new StringBuilder(bytes.Length / 2 + 1);
        Span<byte> euc = stackalloc byte[2];
        for (var k = 0; k < bytes.Length; k += 2)
        {
            if (k + 1 >= bytes.Length || !IsJisByte(bytes[k]) || !IsJisByte(bytes[k + 1]))
            {
                result.Append('�');
                continue;
            }

            euc[0] = (byte)(bytes[k] | 0x80);
            euc[1] = (byte)(bytes[k + 1] | 0x80);
            result.Append(EucJp.Value.GetString(euc));
        }

        return result.ToString();
    }

    private static bool IsJisByte(byte b) => b is >= 0x21 and <= 0x7E;

    private static Encoding GetFirstAvailable(string name, params int[] codePages)
    {
        try
        {
            return Encoding.GetEncoding(name);
        }
        catch (ArgumentException)
        {
        }

        foreach (var codePage in codePages)
        {
            try
            {
                return Encoding.GetEncoding(codePage);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException)
            {
            }
        }

        throw new NotSupportedException($"encoding '{name}' is not available");
    }
}
