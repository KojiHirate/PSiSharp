using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace PsCore.Graphics;

/// <summary>
/// TrueType / OpenType のフォントを、使ったグリフだけに絞る（HarfBuzz の hb_subset。HarfBuzzSharp に同梱のネイティブライブラリを直接呼ぶ。
/// C# の API が無いため）。グリフ番号は変えない（RETAIN_GIDS）ので、グリフ番号で字を指定した PDF の中身はそのまま使える。
/// ヒントは捨てる（PDF の表示では使わない）。.notdef（0 番）は常に残る。
/// </summary>
internal static class FontSubsetter
{
    private const string Library = "libHarfBuzzSharp";

    // hb_subset_flags_t
    private const uint NoHinting = 0x1;
    private const uint RetainGids = 0x2;
    private const uint NotdefOutline = 0x40;

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr hb_blob_create(IntPtr data, uint length, int mode, IntPtr userData, IntPtr destroy);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void hb_blob_destroy(IntPtr blob);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr hb_blob_get_data(IntPtr blob, out uint length);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr hb_face_create(IntPtr blob, uint index);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void hb_face_destroy(IntPtr face);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr hb_face_reference_blob(IntPtr face);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr hb_subset_input_create_or_fail();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void hb_subset_input_destroy(IntPtr input);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr hb_subset_input_glyph_set(IntPtr input);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr hb_subset_input_unicode_set(IntPtr input);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void hb_subset_input_set_flags(IntPtr input, uint flags);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void hb_set_add(IntPtr set, uint codepoint);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr hb_subset_or_fail(IntPtr face, IntPtr input);

    /// <summary>
    /// <paramref name="font"/>（1 つのフォントのデータ）を <paramref name="glyphs"/> だけに絞ったフォントのデータ。
    /// <paramref name="unicodes"/> は cmap に残す文字（その字形の文字）。絞れなければ null。
    /// </summary>
    public static byte[]? Subset(byte[] font, IEnumerable<int> glyphs, IEnumerable<int> unicodes)
    {
        // フォントのデータは GC が動かさないメモリに置く（HarfBuzz はポインタを持ち続けるため。VerticalShaper と同じ理由）
        var memory = Marshal.AllocHGlobal(font.Length);
        IntPtr blob = 0, face = 0, input = 0, subset = 0, result = 0;
        try
        {
            Marshal.Copy(font, 0, memory, font.Length);
            blob = hb_blob_create(memory, (uint)font.Length, mode: 1 /* READONLY */, 0, 0);
            face = hb_face_create(blob, 0);
            input = hb_subset_input_create_or_fail();
            if (input == 0)
            {
                return null;
            }

            hb_subset_input_set_flags(input, NoHinting | RetainGids | NotdefOutline);
            var glyphSet = hb_subset_input_glyph_set(input);
            hb_set_add(glyphSet, 0);
            foreach (var g in glyphs)
            {
                hb_set_add(glyphSet, (uint)g);
            }

            var unicodeSet = hb_subset_input_unicode_set(input);
            foreach (var u in unicodes)
            {
                hb_set_add(unicodeSet, (uint)u);
            }

            subset = hb_subset_or_fail(face, input);
            if (subset == 0)
            {
                return null;
            }

            result = hb_face_reference_blob(subset);
            var data = hb_blob_get_data(result, out var length);
            if (data == 0 || length == 0)
            {
                return null;
            }

            var bytes = new byte[length];
            Marshal.Copy(data, bytes, 0, (int)length);
            return bytes;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;   // HarfBuzz の subset が無い環境では絞らない
        }
        finally
        {
            if (result != 0) hb_blob_destroy(result);
            if (subset != 0) hb_face_destroy(subset);
            if (input != 0) hb_subset_input_destroy(input);
            if (face != 0) hb_face_destroy(face);
            if (blob != 0) hb_blob_destroy(blob);
            Marshal.FreeHGlobal(memory);
        }
    }

    /// <summary>
    /// cmap（Windows の Unicode: 形式 4 と 12）からグリフ番号 → 文字（複数あれば全部）。読めなければ空。
    /// </summary>
    public static Dictionary<int, List<int>> UnicodesOfGlyphs(byte[] font)
    {
        var result = new Dictionary<int, List<int>>();
        try
        {
            var cmap = Table(font, "cmap");
            if (cmap < 0)
            {
                return result;
            }

            int count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(cmap + 2));
            int best = -1, bestFormat = 0;
            for (var k = 0; k < count; k++)
            {
                var record = cmap + 4 + 8 * k;
                int platform = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(record));
                int encoding = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(record + 2));
                var offset = cmap + (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(record + 4));
                int format = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(offset));
                var unicode = (platform == 3 && encoding is 1 or 10) || platform == 0;
                if (unicode && (format == 12 || (format == 4 && bestFormat != 12)))
                {
                    (best, bestFormat) = (offset, format);
                }
            }

            void Add(int code, int glyph)
            {
                if (glyph == 0)
                {
                    return;
                }

                if (!result.TryGetValue(glyph, out var list))
                {
                    result[glyph] = list = [];
                }

                list.Add(code);
            }

            if (bestFormat == 12)
            {
                var groups = BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(best + 12));
                for (var g = 0; g < groups; g++)
                {
                    var at = best + 16 + 12 * g;
                    var start = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(at));
                    var end = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(at + 4));
                    var glyph = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(at + 8));
                    for (var c = start; c <= end && c - start < 0x110000; c++)
                    {
                        Add(c, glyph + (c - start));
                    }
                }
            }
            else if (bestFormat == 4)
            {
                int segments = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(best + 6)) / 2;
                var ends = best + 14;
                var starts = ends + 2 * segments + 2;
                var deltas = starts + 2 * segments;
                var rangeOffsets = deltas + 2 * segments;
                for (var s = 0; s < segments; s++)
                {
                    int end = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(ends + 2 * s));
                    int start = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(starts + 2 * s));
                    int delta = BinaryPrimitives.ReadInt16BigEndian(font.AsSpan(deltas + 2 * s));
                    int rangeOffset = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(rangeOffsets + 2 * s));
                    for (var c = start; c <= end && c != 0xFFFF; c++)
                    {
                        int glyph;
                        if (rangeOffset == 0)
                        {
                            glyph = (c + delta) & 0xFFFF;
                        }
                        else
                        {
                            var at = rangeOffsets + 2 * s + rangeOffset + 2 * (c - start);
                            glyph = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(at));
                            glyph = glyph == 0 ? 0 : (glyph + delta) & 0xFFFF;
                        }

                        Add(c, glyph);
                    }
                }
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            // 壊れた cmap は読めたところまで
        }

        return result;
    }

    /// <summary>
    /// 同じ字形の文字のうち、文字を取り出すときに使う 1 つ（康熙部首・CJK 部首補助・CJK 互換漢字などより、普通の文字を選ぶ。
    /// 日本語のフォントは「田」と部首の「⽥」を同じ字形にしているため）。
    /// </summary>
    public static int PreferredUnicode(IReadOnlyList<int> codes)
    {
        static int Rank(int c) => c switch
        {
            >= 0x2E80 and <= 0x2FDF => 2,     // CJK 部首補助・康熙部首
            >= 0xF900 and <= 0xFAFF => 1,     // CJK 互換漢字
            >= 0x2F800 and <= 0x2FA1F => 1,   // CJK 互換漢字補助
            >= 0xE000 and <= 0xF8FF => 3,     // 私用領域
            _ => 0,
        };

        return codes.OrderBy(Rank).ThenBy(c => c).First();
    }

    private static int Table(byte[] font, string tag)
    {
        int count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        for (var k = 0; k < count; k++)
        {
            var record = 12 + 16 * k;
            if (font[record] == tag[0] && font[record + 1] == tag[1] && font[record + 2] == tag[2] && font[record + 3] == tag[3])
            {
                return (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(record + 8));
            }
        }

        return -1;
    }
}
