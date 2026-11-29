using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace PsCore.Graphics;

/// <summary>
/// Skia が書いた PDF の埋め込みフォントを、使ったグリフだけに絞る（文字を文字のまま書く PDF 用）。
/// <para>
/// Skia（SkiaSharp）は TrueType のフォントを Type0 + CIDFontType2（グリフ番号で字を指定する Identity）として、フォント本体を丸ごと埋め込む
/// （日本語のフォントでは 1 つで数 MB）。書き終えた PDF に次の後処理をする:
/// </para>
/// <list type="number">
/// <item>ページと Form XObject の中身（content stream）を読み、Tf で選んだフォントごとに Tj / TJ / ' / " の文字列のグリフ番号を集める。</item>
/// <item>フォント本体（FontFile2）を <see cref="FontSubsetter"/> で使ったグリフだけに絞る（グリフ番号は変えない）。</item>
/// <item>文字を取り出すための ToUnicode を作り直す。同じ字形に割り当てられた文字のうち普通の文字を選ぶ（Skia は「田」を部首の「⽥」にすることがある）。</item>
/// <item>オブジェクトの位置の表（xref）を作り直す。</item>
/// </list>
/// PDF の形が想定と違えば（Skia 以外が書いたものなど）、何もしないで元のまま返す。
/// </summary>
internal static partial class PdfFontOptimizer
{
    private sealed class PdfObject(int number, string head, byte[]? data)
    {
        public int Number { get; } = number;
        public string Head { get; set; } = head;      // 辞書（stream の前まで）
        public byte[]? Data { get; set; } = data;     // stream の中身（圧縮されたまま）
    }

    public static byte[] Optimize(byte[] pdf)
    {
        try
        {
            return OptimizeCore(pdf) ?? pdf;
        }
        catch (Exception e) when (e is FormatException or ArgumentException or IndexOutOfRangeException or InvalidDataException or OverflowException)
        {
            return pdf;   // 読めない形なら絞らない
        }
    }

    private static byte[]? OptimizeCore(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        var startXref = StartXrefPattern().Match(text);
        if (!startXref.Success)
        {
            return null;
        }

        var xrefAt = int.Parse(startXref.Groups[1].Value);
        var xref = XrefPattern().Match(text, xrefAt);
        if (!xref.Success || xref.Index != xrefAt || xref.Groups[1].Value != "0")
        {
            return null;
        }

        var count = int.Parse(xref.Groups[2].Value);
        var entriesAt = xref.Index + xref.Length;
        var offsets = new int[count];
        for (var k = 1; k < count; k++)
        {
            var entry = text.Substring(entriesAt + 20 * k, 18);
            offsets[k] = entry[17] == 'n' ? int.Parse(entry[..10]) : -1;
        }

        // オブジェクトを読む（位置の順に並べ、次のオブジェクトか xref の手前まで）
        var ordered = Enumerable.Range(1, count - 1).Where(k => offsets[k] > 0).OrderBy(k => offsets[k]).ToList();
        var objects = new Dictionary<int, PdfObject>();
        for (var i = 0; i < ordered.Count; i++)
        {
            var number = ordered[i];
            var start = offsets[number];
            var end = i + 1 < ordered.Count ? offsets[ordered[i + 1]] : xrefAt;
            objects[number] = ParseObject(pdf, text, number, start, end);
        }

        int? Ref(string head, string key)
        {
            var m = Regex.Match(head, $@"/{key}\s+(\d+)\s+0\s+R");
            return m.Success ? int.Parse(m.Groups[1].Value) : null;
        }

        // フォントの資源名 → Type0 フォントのオブジェクト（/Font << /F4 4 0 R ... >>）
        var fontNames = new Dictionary<string, HashSet<int>>();
        foreach (var obj in objects.Values)
        {
            foreach (Match fontDict in FontDictPattern().Matches(obj.Head))
            {
                foreach (Match entry in NameRefPattern().Matches(fontDict.Groups[1].Value))
                {
                    if (!fontNames.TryGetValue(entry.Groups[1].Value, out var set))
                    {
                        fontNames[entry.Groups[1].Value] = set = [];
                    }

                    set.Add(int.Parse(entry.Groups[2].Value));
                }
            }
        }

        // 中身を読むストリーム: ページの /Contents と Form XObject
        var contentStreams = new HashSet<int>();
        foreach (var obj in objects.Values)
        {
            if (obj.Head.Contains("/Type /Page") && Ref(obj.Head, "Contents") is { } contents)
            {
                contentStreams.Add(contents);
            }

            if (obj.Data is not null && obj.Head.Contains("/Subtype /Form"))
            {
                contentStreams.Add(obj.Number);
            }
        }

        var glyphsOfFont = new Dictionary<int, HashSet<int>>();
        foreach (var number in contentStreams)
        {
            if (objects.TryGetValue(number, out var obj) && obj.Data is { } data)
            {
                CollectGlyphs(Decode(obj), fontNames, glyphsOfFont);
            }
        }

        var changed = false;
        foreach (var (fontNumber, glyphs) in glyphsOfFont)
        {
            if (!objects.TryGetValue(fontNumber, out var type0) || !type0.Head.Contains("/Subtype /Type0")
                || DescendantPattern().Match(type0.Head) is not { Success: true } descendant
                || !objects.TryGetValue(int.Parse(descendant.Groups[1].Value), out var cidFont) || !cidFont.Head.Contains("/CIDFontType2")
                || Ref(cidFont.Head, "FontDescriptor") is not { } descriptorNumber || !objects.TryGetValue(descriptorNumber, out var descriptor)
                || Ref(descriptor.Head, "FontFile2") is not { } fileNumber || !objects.TryGetValue(fileNumber, out var fontFile) || fontFile.Data is null)
            {
                continue;
            }

            var font = Decode(fontFile);
            var unicodes = FontSubsetter.UnicodesOfGlyphs(font);
            var used = glyphs.Where(g => g != 0).ToList();
            var subset = FontSubsetter.Subset(font, used, used.SelectMany(g => unicodes.TryGetValue(g, out var list) ? list : []));
            if (subset is null || subset.Length >= font.Length)
            {
                continue;
            }

            fontFile.Data = Compress(subset);
            fontFile.Head = $"<</Length1 {subset.Length} /Filter /FlateDecode /Length {fontFile.Data.Length}>>";
            changed = true;

            // ToUnicode を作り直す（普通の文字を選ぶ）
            if (Ref(type0.Head, "ToUnicode") is { } toUnicodeNumber && objects.TryGetValue(toUnicodeNumber, out var toUnicode))
            {
                var cmap = ToUnicodeCMap(used.Where(unicodes.ContainsKey).OrderBy(g => g).Select(g => (g, FontSubsetter.PreferredUnicode(unicodes[g]))));
                toUnicode.Data = Compress(Encoding.ASCII.GetBytes(cmap));
                toUnicode.Head = $"<</Filter /FlateDecode /Length {toUnicode.Data.Length}>>";
            }
        }

        if (!changed)
        {
            return null;
        }

        // 書き直す: 先頭（最初のオブジェクトの前まで）・オブジェクト（元の順）・xref・trailer
        using var output = new MemoryStream();
        output.Write(pdf, 0, offsets[ordered[0]]);
        var newOffsets = new long[count];
        foreach (var number in ordered)
        {
            newOffsets[number] = output.Position;
            var obj = objects[number];
            Write(output, $"{number} 0 obj\n{obj.Head}");
            if (obj.Data is { } data)
            {
                Write(output, "\nstream\n");
                output.Write(data);
                Write(output, "\nendstream");
            }

            Write(output, "\nendobj\n");
        }

        var newXref = output.Position;
        var table = new StringBuilder($"xref\n0 {count}\n0000000000 65535 f \n");
        for (var k = 1; k < count; k++)
        {
            table.Append(offsets[k] > 0 ? $"{newOffsets[k]:D10} 00000 n \n" : "0000000000 65535 f \n");
        }

        var trailerAt = text.IndexOf("trailer", entriesAt, StringComparison.Ordinal);
        var trailerEnd = text.IndexOf("startxref", trailerAt, StringComparison.Ordinal);
        table.Append(text[trailerAt..trailerEnd]);
        table.Append($"startxref\n{newXref}\n%%EOF\n");
        Write(output, table.ToString());
        return output.ToArray();
    }

    private static PdfObject ParseObject(byte[] pdf, string text, int number, int start, int end)
    {
        var headStart = text.IndexOf("obj", start, StringComparison.Ordinal) + 3;
        var streamAt = text.IndexOf("stream", headStart, StringComparison.Ordinal);
        var endobjAt = text.IndexOf("endobj", headStart, StringComparison.Ordinal);
        if (streamAt < 0 || streamAt > endobjAt || streamAt >= end)
        {
            return new PdfObject(number, text[headStart..endobjAt].Trim(), null);
        }

        var head = text[headStart..streamAt].Trim();
        var dataStart = streamAt + 6;
        dataStart += text[dataStart] == '\r' ? 2 : 1;
        var length = LengthPattern().Match(head);
        if (!length.Success)
        {
            throw new FormatException("a stream without a direct /Length");
        }

        return new PdfObject(number, head, pdf[dataStart..(dataStart + int.Parse(length.Groups[1].Value))]);
    }

    private static byte[] Decode(PdfObject obj)
    {
        if (!obj.Head.Contains("/FlateDecode"))
        {
            return obj.Data!;
        }

        using var input = new ZLibStream(new MemoryStream(obj.Data!), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    private static byte[] Compress(byte[] data)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            z.Write(data);
        }

        return output.ToArray();
    }

    private static void Write(Stream output, string text) => output.Write(Encoding.Latin1.GetBytes(text));

    /// <summary>content stream の文字列（2 バイトのグリフ番号）を、Tf で選んだフォントごとに集める。</summary>
    private static void CollectGlyphs(byte[] content, Dictionary<string, HashSet<int>> fontNames, Dictionary<int, HashSet<int>> glyphsOfFont)
    {
        var operands = new List<object>();
        HashSet<int>[] current = [];
        var p = 0;

        void AddString(byte[] s)
        {
            foreach (var set in current)
            {
                for (var k = 0; k + 1 < s.Length; k += 2)
                {
                    set.Add((s[k] << 8) | s[k + 1]);
                }
            }
        }

        while (p < content.Length)
        {
            var c = (char)content[p];
            if (char.IsWhiteSpace(c))
            {
                p++;
            }
            else if (c == '%')
            {
                while (p < content.Length && content[p] is not (10 or 13))
                {
                    p++;
                }
            }
            else if (c == '(')
            {
                operands.Add(LiteralString(content, ref p));
            }
            else if (c == '<' && p + 1 < content.Length && content[p + 1] == '<')
            {
                p += 2;
            }
            else if (c == '>' && p + 1 < content.Length && content[p + 1] == '>')
            {
                p += 2;
            }
            else if (c == '<')
            {
                var end = Array.IndexOf(content, (byte)'>', p);
                var hex = new string(Encoding.Latin1.GetString(content, p + 1, end - p - 1).Where(char.IsAsciiHexDigit).ToArray());
                operands.Add(Convert.FromHexString(hex.Length % 2 == 0 ? hex : hex + "0"));
                p = end + 1;
            }
            else if (c == '[')
            {
                operands.Add('[');
                p++;
            }
            else if (c == ']')
            {
                // 配列にまとめる
                var open = operands.LastIndexOf('[');
                var items = open >= 0 ? operands.GetRange(open + 1, operands.Count - open - 1) : [];
                if (open >= 0)
                {
                    operands.RemoveRange(open, operands.Count - open);
                }

                operands.Add(items);
                p++;
            }
            else
            {
                var start = p;
                p++;
                while (p < content.Length && !char.IsWhiteSpace((char)content[p]) && content[p] is not ((byte)'/' or (byte)'(' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'%'))
                {
                    p++;
                }

                var word = Encoding.Latin1.GetString(content, start, p - start);
                if (word[0] == '/')
                {
                    operands.Add(word);
                    continue;
                }

                if (char.IsAsciiDigit(word[0]) || word[0] is '-' or '+' or '.')
                {
                    operands.Add(word);
                    continue;
                }

                switch (word)
                {
                    case "Tf" when operands.Count >= 2 && operands[^2] is string name && name.StartsWith('/'):
                        current = fontNames.TryGetValue(name[1..], out var numbers)
                            ? numbers.Select(n => glyphsOfFont.TryGetValue(n, out var set) ? set : glyphsOfFont[n] = []).ToArray()
                            : [];
                        break;
                    case "Tj" or "'" or "\"" when operands.Count >= 1 && operands[^1] is byte[] s:
                        AddString(s);
                        break;
                    case "TJ" when operands.Count >= 1 && operands[^1] is List<object> array:
                        foreach (var item in array.OfType<byte[]>())
                        {
                            AddString(item);
                        }

                        break;
                    case "BI":
                        // インライン画像は ID から EI まで読み飛ばす
                        var ei = Encoding.Latin1.GetString(content).IndexOf("EI", p, StringComparison.Ordinal);
                        p = ei < 0 ? content.Length : ei + 2;
                        break;
                }

                operands.Clear();
            }
        }
    }

    private static byte[] LiteralString(byte[] content, ref int p)
    {
        var bytes = new List<byte>();
        var depth = 1;
        p++;
        while (p < content.Length && depth > 0)
        {
            var b = content[p++];
            if (b == '\\' && p < content.Length)
            {
                var e = content[p++];
                if (e is >= (byte)'0' and <= (byte)'7')
                {
                    var value = e - '0';
                    for (var k = 0; k < 2 && p < content.Length && content[p] is >= (byte)'0' and <= (byte)'7'; k++)
                    {
                        value = value * 8 + (content[p++] - '0');
                    }

                    bytes.Add((byte)value);
                }
                else
                {
                    bytes.Add(e switch { (byte)'n' => 10, (byte)'r' => 13, (byte)'t' => 9, (byte)'b' => 8, (byte)'f' => 12, _ => e });
                }

                continue;
            }

            depth += b == '(' ? 1 : b == ')' ? -1 : 0;
            if (depth > 0)
            {
                bytes.Add(b);
            }
        }

        return [.. bytes];
    }

    /// <summary>グリフ番号（2 バイト）→ 文字（UTF-16BE）の ToUnicode CMap。</summary>
    private static string ToUnicodeCMap(IEnumerable<(int Glyph, int Unicode)> mappings)
    {
        var list = mappings.ToList();
        var cmap = new StringBuilder("""
            /CIDInit /ProcSet findresource begin
            12 dict begin
            begincmap
            /CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def
            /CMapName /Adobe-Identity-UCS def
            /CMapType 2 def
            1 begincodespacerange
            <0000> <FFFF>
            endcodespacerange

            """);
        foreach (var chunk in list.Chunk(100))
        {
            cmap.Append($"{chunk.Length} beginbfchar\n");
            foreach (var (glyph, unicode) in chunk)
            {
                var utf16 = Encoding.BigEndianUnicode.GetBytes(char.ConvertFromUtf32(unicode));
                cmap.Append($"<{glyph:X4}> <{Convert.ToHexString(utf16)}>\n");
            }

            cmap.Append("endbfchar\n");
        }

        cmap.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        return cmap.ToString();
    }

    [GeneratedRegex(@"startxref\s+(\d+)\s+%%EOF\s*$")]
    private static partial Regex StartXrefPattern();

    [GeneratedRegex(@"xref\s+(\d+)\s+(\d+)\s*\r?\n")]
    private static partial Regex XrefPattern();

    [GeneratedRegex(@"/Font\s*<<(.*?)>>", RegexOptions.Singleline)]
    private static partial Regex FontDictPattern();

    [GeneratedRegex(@"/([^\s/<>\[\]()]+)\s+(\d+)\s+0\s+R")]
    private static partial Regex NameRefPattern();

    [GeneratedRegex(@"/DescendantFonts\s*\[\s*(\d+)\s+0\s+R")]
    private static partial Regex DescendantPattern();

    [GeneratedRegex(@"/Length\s+(\d+)(?!\s+0\s+R)")]
    private static partial Regex LengthPattern();
}
