namespace PsCore.Filters;

/// <summary>
/// Type 1 フォントの暗号（Adobe Type 1 Font Format 7 章）。eexec の部分は鍵 55665、字形の命令列（charstring）は鍵 4330。
/// 復号: 平文 = 暗号 ^ (r &gt;&gt; 8)、r = (暗号 + r) × 52845 + 22719（16 ビット）。復号した先頭の n バイト（eexec は 4、charstring は lenIV）は捨てる。
/// </summary>
public static class Type1Crypt
{
    public const ushort EexecKey = 55665;
    public const ushort CharStringKey = 4330;
    private const ushort C1 = 52845;
    private const ushort C2 = 22719;

    /// <summary>復号して、先頭の <paramref name="skip"/> バイトを除いたものを返す。</summary>
    public static byte[] Decrypt(ReadOnlySpan<byte> cipher, ushort key, int skip)
    {
        var plain = new byte[Math.Max(0, cipher.Length - skip)];
        var r = key;
        for (var k = 0; k < cipher.Length; k++)
        {
            var c = cipher[k];
            var p = (byte)(c ^ (r >> 8));
            r = unchecked((ushort)((c + r) * C1 + C2));
            if (k >= skip)
            {
                plain[k - skip] = p;
            }
        }

        return plain;
    }

    /// <summary>暗号化する（テストやフォントを作る用途）。<paramref name="prefix"/> を平文の先頭に付けてから暗号化する。</summary>
    public static byte[] Encrypt(ReadOnlySpan<byte> plain, ushort key, ReadOnlySpan<byte> prefix)
    {
        var cipher = new byte[prefix.Length + plain.Length];
        var r = key;
        for (var k = 0; k < cipher.Length; k++)
        {
            var p = k < prefix.Length ? prefix[k] : plain[k - prefix.Length];
            var c = (byte)(p ^ (r >> 8));
            r = unchecked((ushort)((c + r) * C1 + C2));
            cipher[k] = c;
        }

        return cipher;
    }
}
