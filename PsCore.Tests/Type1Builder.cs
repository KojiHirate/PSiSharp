using System.Text;
using PsCore.Filters;

namespace PsCore.Tests;

/// <summary>テスト用に Type 1 フォントのプログラム（平文の部分 + eexec で暗号化した部分 + 0 の後書き + cleartomark）を作る。</summary>
internal static class Type1Builder
{
    private static readonly Dictionary<string, byte[]> Commands = new()
    {
        ["hstem"] = [1],
        ["vstem"] = [3],
        ["vmoveto"] = [4],
        ["rlineto"] = [5],
        ["hlineto"] = [6],
        ["vlineto"] = [7],
        ["rrcurveto"] = [8],
        ["closepath"] = [9],
        ["callsubr"] = [10],
        ["return"] = [11],
        ["hsbw"] = [13],
        ["endchar"] = [14],
        ["rmoveto"] = [21],
        ["hmoveto"] = [22],
        ["vhcurveto"] = [30],
        ["hvcurveto"] = [31],
        ["dotsection"] = [12, 0],
        ["vstem3"] = [12, 1],
        ["hstem3"] = [12, 2],
        ["seac"] = [12, 6],
        ["sbw"] = [12, 7],
        ["div"] = [12, 12],
        ["callothersubr"] = [12, 16],
        ["pop"] = [12, 17],
        ["setcurrentpoint"] = [12, 33],
        ["bogus"] = [2],
    };

    /// <summary>命令列（数と命令名を空白で区切ったもの）をバイト列にする。</summary>
    public static byte[] CharString(string program)
    {
        var output = new List<byte>();
        foreach (var token in program.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (Commands.TryGetValue(token, out var command))
            {
                output.AddRange(command);
                continue;
            }

            var v = int.Parse(token, System.Globalization.CultureInfo.InvariantCulture);
            switch (v)
            {
                case >= -107 and <= 107:
                    output.Add((byte)(v + 139));
                    break;
                case >= 108 and <= 1131:
                    output.Add((byte)((v - 108) / 256 + 247));
                    output.Add((byte)((v - 108) % 256));
                    break;
                case >= -1131 and <= -108:
                    output.Add((byte)((-v - 108) / 256 + 251));
                    output.Add((byte)((-v - 108) % 256));
                    break;
                default:
                    output.Add(255);
                    output.AddRange(BitConverter.GetBytes(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(v)));
                    break;
            }
        }

        return [.. output];
    }

    /// <summary>
    /// フォントのプログラムを作る。glyphs と subrs は命令列のテキスト。hex なら eexec の部分を 16 進で書く。
    /// trailer はフォントの後に続けるプログラム（cleartomark の後）。
    /// </summary>
    public static string Font(
        string name,
        IReadOnlyDictionary<string, string> glyphs,
        IReadOnlyList<string>? subrs = null,
        bool hex = false,
        int lenIV = 4,
        string encoding = "StandardEncoding",
        string fontMatrix = "[0.001 0 0 0.001 0 0]")
    {
        subrs ??= ["return"];
        var latin1 = Encoding.Latin1;

        byte[] Charstring(string program)
        {
            var plain = CharString(program);
            return lenIV < 0 ? plain : Type1Crypt.Encrypt(plain, Type1Crypt.CharStringKey, new byte[lenIV]);
        }

        var priv = new StringBuilder();
        priv.Append("dup /Private 8 dict dup begin\n");
        priv.Append("/RD{string currentfile exch readstring pop}executeonly def\n");
        priv.Append("/ND{noaccess def}executeonly def\n");
        priv.Append("/NP{noaccess put}executeonly def\n");
        if (lenIV != 4)
        {
            priv.Append($"/lenIV {lenIV} def\n");
        }

        priv.Append($"/Subrs {subrs.Count} array\n");
        for (var k = 0; k < subrs.Count; k++)
        {
            var data = Charstring(subrs[k]);
            priv.Append($"dup {k} {data.Length} RD ").Append(latin1.GetString(data)).Append(" NP\n");
        }

        priv.Append("ND\n");
        priv.Append($"2 index /CharStrings {glyphs.Count + 1} dict dup begin\n");
        foreach (var (glyph, program) in glyphs)
        {
            var data = Charstring(program);
            priv.Append($"/{glyph} {data.Length} RD ").Append(latin1.GetString(data)).Append(" ND\n");
        }

        priv.Append("end\nend\nreadonly put\nnoaccess put\ndup /FontName get exch definefont pop\nmark currentfile closefile\n");

        // 先頭 4 バイトは、暗号文の最初の 4 文字がすべて 16 進数にならないものを選ぶ（バイナリ形式と判別されるように）
        var plainBytes = latin1.GetBytes(priv.ToString());
        byte[] cipher = [];
        for (byte seed = 0; seed < 255; seed++)
        {
            cipher = Type1Crypt.Encrypt(plainBytes, Type1Crypt.EexecKey, [seed, (byte)(seed + 1), (byte)(seed + 2), (byte)(seed + 3)]);
            if (hex || !cipher.Take(4).All(b => char.IsAsciiHexDigit((char)b)))
            {
                break;
            }
        }

        string encrypted = hex
            ? string.Join("\n", Convert.ToHexString(cipher).Chunk(64).Select(c => new string(c)))
            : latin1.GetString(cipher);

        var zeros = string.Join("\n", Enumerable.Repeat(new string('0', 64), 8));
        return $"""
            %!PS-AdobeFont-1.0: {name}
            12 dict begin
            /FontName /{name} def
            /FontType 1 def
            /PaintType 0 def
            /FontMatrix {fontMatrix} readonly def
            /FontBBox [0 0 1000 1000] readonly def
            /Encoding {encoding} def
            currentdict end
            currentfile eexec
            """ + "\n" + encrypted + "\n" + zeros + "\ncleartomark\n";
    }
}
