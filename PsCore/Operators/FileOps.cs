using PsCore.Engine;
using PsCore.Filters;
using PsCore.Types;

namespace PsCore.Operators;

/// <summary>
/// ファイル（入力のみ）: currentfile read readhexstring readstring closefile filter。
/// 実行中のソースの続きをデータとして読む用途（画像データの <c>{ currentfile picstr readhexstring pop } image</c> や
/// <c>/DataSource currentfile /ASCII85Decode filter /FlateDecode filter</c>）に対応する。
/// ディスク上のファイルを開く <c>file</c> と、エンコードフィルタ（書き込み用）は未対応。
/// </summary>
public static class FileOps
{
    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("currentfile", 0, CurrentFile);
        interp.RegisterOperator("read", 1, Read);
        interp.RegisterOperator("readhexstring", 2, i => ReadString(i, hex: true));
        interp.RegisterOperator("readstring", 2, i => ReadString(i, hex: false));
        interp.RegisterOperator("closefile", 1, CloseFile);
        interp.RegisterOperator("filter", 2, Filter);
        interp.RegisterOperator("readline", 2, ReadLine);
        interp.RegisterOperator("write", 2, Write);
        interp.RegisterOperator("writestring", 2, WriteString);
        interp.RegisterOperator("writehexstring", 2, WriteHexString);
        interp.RegisterOperator("flushfile", 1, FlushFile);
        interp.RegisterOperator("bytesavailable", 1, BytesAvailable);
        interp.RegisterOperator("fileposition", 1, FilePosition);
        interp.RegisterOperator("setfileposition", 2, SetFilePosition);
        interp.RegisterOperator("resetfile", 1, i => i.Operands.Pop<PsFile>());
        interp.RegisterOperator("eexec", 1, Eexec);
    }

    /// <summary>
    /// <c>file|string eexec</c>: Type 1 フォントの暗号化部分を復号して実行する（Adobe Type 1 Font Format 7.2）。
    /// 先頭の 4 文字が 16 進数なら 16 進形式（空白は読み飛ばす）、そうでなければバイナリ。鍵 55665 で復号し、先頭 4 バイトを捨てる。
    /// 実行中は systemdict を辞書スタックに積み、復号したプログラムが <c>currentfile</c> になる。
    /// currentfile から読んだ場合は、終わったところ（中の <c>currentfile closefile</c>）に対応する元のソースの位置から実行を続ける（<see cref="EexecFrame"/>）。
    /// </summary>
    private static void Eexec(PsInterpreter i)
    {
        var stream = i.Operands.Peek() switch
        {
            PsFile f => f.Stream,
            PsString s => new ByteArrayInputStream(s.ToArray()),
            _ => throw PsException.TypeCheck("eexec needs a file or a string"),
        };

        Lexer.PsLexer? outer = null;
        string text;
        int start;
        if (stream is LexerInputStream source)
        {
            outer = source.Lexer;
            outer.ConsumeTokenTerminator();
            text = outer.Source;
            start = outer.Position;
        }
        else
        {
            var buffer = new MemoryStream();
            int b;
            while ((b = stream.ReadByte()) >= 0)
            {
                buffer.WriteByte((byte)b);
            }

            text = System.Text.Encoding.Latin1.GetString(buffer.ToArray());
            start = 0;
        }

        var (cipher, offsets, end) = CollectEexecData(text, start);
        var plain = Type1Crypt.Decrypt(cipher, Type1Crypt.EexecKey, skip: 4);
        i.Operands.Pop();
        i.Dictionaries.Begin(i.Dictionaries.SystemDict);
        i.Execution.Push(new EexecFrame(i.CreateLexer(System.Text.Encoding.Latin1.GetString(plain)), outer, offsets, end));
    }

    /// <summary>暗号化部分のバイト列と、各バイトの元のテキストでの位置、終わりの位置。</summary>
    private static (byte[] Cipher, int[] Offsets, int End) CollectEexecData(string text, int start)
    {
        var position = start;
        while (position < text.Length && text[position] is ' ' or '\t' or '\r' or '\n' or '\f')
        {
            position++;
        }

        var isHex = position + 4 <= text.Length && text.AsSpan(position, 4).ToArray().All(char.IsAsciiHexDigit);
        var bytes = new List<byte>();
        var offsets = new List<int>();
        if (!isHex)
        {
            for (var k = position; k < text.Length; k++)
            {
                bytes.Add((byte)text[k]);
                offsets.Add(k);
            }

            return ([.. bytes], [.. offsets], text.Length);
        }

        // 16 進: 空白を飛ばして 2 桁ずつ。16 進数でも空白でもない文字で終わる
        int? high = null;
        var highAt = 0;
        while (position < text.Length)
        {
            var c = text[position];
            if (c is ' ' or '\t' or '\r' or '\n' or '\f')
            {
                position++;
                continue;
            }

            if (!char.IsAsciiHexDigit(c))
            {
                break;
            }

            var nibble = Convert.ToInt32(c.ToString(), 16);
            if (high is { } h)
            {
                bytes.Add((byte)((h << 4) | nibble));
                offsets.Add(highAt);
                high = null;
            }
            else
            {
                high = nibble;
                highAt = position;
            }

            position++;
        }

        return ([.. bytes], [.. offsets], position);
    }

    private static void CloseFile(PsInterpreter i)
    {
        var file = i.Operands.Peek<PsFile>();
        i.Operands.Pop();
        file.Close();
    }

    /// <summary>
    /// <c>file string readline → substring bool</c>: 改行（LF・CR・CR LF）の手前まで読む。改行を読んだら true、
    /// ファイルの終わりなら false。改行の前に文字列が一杯になれば rangecheck。
    /// </summary>
    private static void ReadLine(PsInterpreter i)
    {
        var ops = i.Operands;
        var target = ops.Peek<PsString>(0);
        var stream = ops.Peek<PsFile>(1).Stream;
        ops.Discard(2);
        var count = 0;
        var foundEol = false;
        while (true)
        {
            var c = stream.ReadByte();
            if (c < 0)
            {
                break;
            }

            if (c is '\n' or '\r')
            {
                if (c == '\r' && stream.PeekByte() == '\n')
                {
                    stream.ReadByte();
                }

                foundEol = true;
                break;
            }

            if (count >= target.Length)
            {
                // PLRM: 文字列が足りなければ rangecheck（読んだ部分は文字列に入っている）
                ops.Push(target);
                throw PsException.RangeCheck("the line is longer than the string");
            }

            target[count++] = (byte)c;
        }

        ops.Push(target.Substring(0, count));
        ops.Push(foundEol);
    }

    /// <summary><c>file int write</c>（下位 8 ビットを 1 バイト書く）</summary>
    private static void Write(PsInterpreter i)
    {
        var ops = i.Operands;
        var value = ops.Peek<PsInt>(0).Value;
        var output = ops.Peek<PsFile>(1).Output;
        ops.Discard(2);
        output.WriteByte((byte)value);
    }

    /// <summary><c>file string writestring</c></summary>
    private static void WriteString(PsInterpreter i)
    {
        var ops = i.Operands;
        var data = ops.Peek<PsString>(0).ToArray();
        var output = ops.Peek<PsFile>(1).Output;
        ops.Discard(2);
        output.Write(data);
    }

    /// <summary><c>file string writehexstring</c>（各バイトを 16 進数 2 文字で書く）</summary>
    private static void WriteHexString(PsInterpreter i)
    {
        var ops = i.Operands;
        var data = ops.Peek<PsString>(0).ToArray();
        var output = ops.Peek<PsFile>(1).Output;
        ops.Discard(2);
        output.Write(System.Text.Encoding.ASCII.GetBytes(Convert.ToHexStringLower(data)));
    }

    /// <summary>
    /// <c>file flushfile</c>: 書き込み用なら溜めたデータを書き出す。読み取り用ならファイルの終わりまで読み捨てる
    /// （<c>currentfile flushfile</c> は残りのプログラムを実行しない）。
    /// </summary>
    private static void FlushFile(PsInterpreter i)
    {
        var file = i.Operands.Peek<PsFile>();
        i.Operands.Pop();
        if (file.CanWrite)
        {
            file.Output.Flush();
        }
        else if (file.CanRead)
        {
            var stream = file.Stream;
            while (stream.ReadByte() >= 0)
            {
            }
        }
    }

    /// <summary><c>file bytesavailable → int</c>: すぐ読めるバイト数（ディスクのファイルは残りの長さ）。分からなければ -1、終わりなら 0。</summary>
    private static void BytesAvailable(PsInterpreter i)
    {
        var file = i.Operands.Peek<PsFile>();
        i.Operands.Pop();
        i.Operands.Push(file.CanRead && file.Stream is FileInputStream disk
            ? (int)Math.Min(int.MaxValue, disk.File.Length - disk.File.Position)
            : file.CanRead && file.Stream.PeekByte() < 0 ? 0 : -1);
    }

    /// <summary><c>file fileposition → int</c>（ディスク上のファイルだけ。それ以外は ioerror）</summary>
    private static void FilePosition(PsInterpreter i)
    {
        var stream = DiskStream(i.Operands.Peek<PsFile>());
        i.Operands.Pop();
        i.Operands.Push((int)Math.Min(int.MaxValue, stream.Position));
    }

    /// <summary><c>file int setfileposition</c>（ディスク上のファイルだけ）</summary>
    private static void SetFilePosition(PsInterpreter i)
    {
        var ops = i.Operands;
        var position = ops.Peek<PsInt>(0).Value;
        var stream = DiskStream(ops.Peek<PsFile>(1));
        if (position < 0)
        {
            throw PsException.RangeCheck("file position must not be negative");
        }

        ops.Discard(2);
        FileOutputStream.Wrap(() => stream.Position = position);
    }

    private static FileStream DiskStream(PsFile file) =>
        (file.CanRead ? (file.Stream as FileInputStream)?.File : null)
        ?? (file.CanWrite ? (file.Output as FileOutputStream)?.File : null)
        ?? throw new PsException("ioerror", detail: "the file is not positionable (only disk files are)");

    private static void CurrentFile(PsInterpreter i)
    {
        var lexer = i.Execution.InnermostLexer();
        i.Operands.Push(new PsFile(lexer is null ? null : new LexerInputStream(lexer)));
    }

    /// <summary><c>file read → int true</c> または <c>false</c>（EOD）</summary>
    private static void Read(PsInterpreter i)
    {
        var b = i.Operands.Peek<PsFile>().ReadByte();
        i.Operands.Pop();
        if (b >= 0)
        {
            i.Operands.Push(b);
        }

        i.Operands.Push(b >= 0);
    }

    /// <summary>
    /// <c>file string readhexstring|readstring → substring bool</c>。
    /// 文字列を満たせたら true、EOD に達したら読めた部分の部分文字列と false を返す。
    /// </summary>
    private static void ReadString(PsInterpreter i, bool hex)
    {
        var ops = i.Operands;
        var target = ops.Peek<PsString>(0);
        var file = ops.Peek<PsFile>(1);
        var count = hex ? file.ReadHex(target.AsSpan()) : file.ReadBytes(target.AsSpan());
        ops.Discard(2);
        ops.Push(target.Substring(0, count));
        ops.Push(count == target.Length);
    }

    /// <summary>
    /// <c>source [params] /Name filter → file</c>（デコードフィルタ）。source はファイルか文字列。
    /// <list type="bullet">
    /// <item><c>/ASCIIHexDecode</c>, <c>/ASCII85Decode</c>, <c>/RunLengthDecode</c>, <c>/DCTDecode</c></item>
    /// <item><c>/LZWDecode</c>, <c>/FlateDecode</c>: 任意のパラメータ辞書（<c>/EarlyChange</c>、<c>/Predictor</c>, <c>/Colors</c>, <c>/BitsPerComponent</c>, <c>/Columns</c>）</item>
    /// <item><c>source count string /SubFileDecode filter</c>（または辞書 <c>/EODCount</c> <c>/EODString</c>）</item>
    /// </list>
    /// </summary>
    private static void Filter(PsInterpreter i)
    {
        var ops = i.Operands;
        var name = ops.Peek<PsName>(0).Name;
        int consumed;
        PsInputStream stream;
        switch (name)
        {
            case "SubFileDecode":
            {
                int count;
                byte[] eodString;
                if (ops.Peek(1) is PsDict sub)
                {
                    count = GetInt(sub, "EODCount", 0);
                    eodString = sub.TryGet("EODString", out var s) ? (s as PsString ?? throw PsException.TypeCheck("/EODString must be a string")).ToArray() : [];
                    consumed = 3;
                }
                else
                {
                    ops.EnsureCount(4);
                    eodString = ops.Peek<PsString>(1).ToArray();
                    count = ops.Peek<PsInt>(2).Value;
                    consumed = 4;
                }

                if (count < 0)
                {
                    throw PsException.RangeCheck("EODCount must not be negative");
                }

                stream = new SubFileDecode(SourceStream(i, ops, consumed - 1), count, eodString);
                break;
            }

            case "ASCIIHexDecode" or "ASCII85Decode" or "RunLengthDecode" or "DCTDecode" or "LZWDecode" or "FlateDecode" or "CCITTFaxDecode":
            {
                // パラメータ辞書は任意（あってもこれらのフィルタでは LZW / Flate 以外は使わない）
                var parameters = ops.Peek(1) as PsDict;
                consumed = parameters is null ? 2 : 3;
                var source = SourceStream(i, ops, consumed - 1);
                stream = name switch
                {
                    "ASCIIHexDecode" => new AsciiHexDecode(source),
                    "ASCII85Decode" => new Ascii85Decode(source),
                    "RunLengthDecode" => new RunLengthDecode(source),
                    "DCTDecode" => new DctDecode(source),
                    "LZWDecode" => WithPredictor(new LzwDecode(source, GetInt(parameters, "EarlyChange", 1)), parameters),
                    "CCITTFaxDecode" => new CcittFaxDecode(source, CcittFaxParameters.From(parameters)),
                    _ => WithPredictor(new FlateDecode(source), parameters),
                };
                break;
            }

            case "ASCIIHexEncode" or "ASCII85Encode" or "RunLengthEncode" or "LZWEncode" or "FlateEncode" or "NullEncode" or "DCTEncode" or "CCITTFaxEncode":
                EncodeFilter(i, name);
                return;

            default:
                throw new PsException("undefined", detail: $"unknown filter /{name}");
        }

        ops.Discard(consumed);
        ops.Push(new PsFile(stream));
    }

    /// <summary>深さ <paramref name="depth"/> のデータソース（ファイルまたは文字列）の流れ。</summary>
    private static PsInputStream SourceStream(PsInterpreter interpreter, OperandStack ops, int depth)
    {
        ops.EnsureCount(depth + 1);
        return ops.Peek(depth) switch
        {
            PsFile f => f.Stream,
            PsString s => new ByteArrayInputStream(s.ToArray()),
            PsArray { IsExecutable: true } proc => new ProcedureInputStream(interpreter, proc),
            _ => throw PsException.TypeCheck("filter source must be a file or a string"),
        };
    }

    /// <summary>
    /// <c>target [params] /NameEncode filter → file</c>（書き込み用のファイル）。<c>RunLengthEncode</c> は
    /// <c>target [params] recordsize /RunLengthEncode filter</c>。出力先 target はファイル・文字列・プロシージャ。
    /// パラメータ辞書: すべてに <c>/CloseTarget</c>（閉じるときに出力先も閉じる。既定 false）、LZW は <c>/EarlyChange</c>、
    /// DCT は <c>/Columns</c> <c>/Rows</c> <c>/Colors</c>（必須）と <c>/QFactor</c>、CCITTFax は <c>/K</c> <c>/Columns</c> など。
    /// </summary>
    private static void EncodeFilter(PsInterpreter i, string name)
    {
        var ops = i.Operands;
        var depth = 1;
        var recordSize = 0;
        if (name == "RunLengthEncode")
        {
            recordSize = ops.Peek<PsInt>(1).Value;
            if (recordSize < 0)
            {
                throw PsException.RangeCheck("recordsize must not be negative");
            }

            depth = 2;
        }

        ops.EnsureCount(depth + 1);
        var parameters = ops.Peek(depth) as PsDict;
        if (parameters is not null)
        {
            depth++;
        }

        var target = TargetStream(i, ops, depth);
        var closeTarget = parameters is not null && parameters.TryGet("CloseTarget", out var c) && c is PsBool { Value: true };
        PsOutputStream output = name switch
        {
            "ASCIIHexEncode" => new AsciiHexEncode(target, closeTarget),
            "ASCII85Encode" => new Ascii85Encode(target, closeTarget),
            "RunLengthEncode" => new RunLengthEncode(target, closeTarget, recordSize),
            "LZWEncode" => new LzwEncode(target, closeTarget, GetInt(parameters, "EarlyChange", 1)),
            "FlateEncode" => new FlateEncode(target, closeTarget),
            "NullEncode" => new NullEncode(target, closeTarget),
            "DCTEncode" => CreateDctEncode(target, closeTarget, parameters),
            _ => new CcittFaxEncode(target, closeTarget, CcittFaxParameters.From(parameters)),
        };

        ops.Discard(depth + 1);
        ops.Push(new PsFile(null, output));
    }

    private static DctEncode CreateDctEncode(PsOutputStream target, bool closeTarget, PsDict? parameters)
    {
        var columns = GetInt(parameters, "Columns", 0);
        var rows = GetInt(parameters, "Rows", 0);
        var colors = GetInt(parameters, "Colors", 0);
        if (columns <= 0 || rows <= 0 || colors is not (1 or 3))
        {
            throw PsException.RangeCheck("DCTEncode needs /Columns, /Rows and /Colors 1 or 3");
        }

        var qfactor = parameters is not null && parameters.TryGet("QFactor", out var q) && q is PsInt or PsReal
            ? q is PsInt qi ? qi.Value : ((PsReal)q).Value
            : 1.0;
        var quality = (int)Math.Clamp(Math.Round(75 / Math.Max(qfactor, 0.01)), 1, 100);
        return new DctEncode(target, closeTarget, columns, rows, colors, quality);
    }

    /// <summary>深さ <paramref name="depth"/> の出力先（ファイル・文字列・プロシージャ）。</summary>
    private static PsOutputStream TargetStream(PsInterpreter interpreter, OperandStack ops, int depth)
    {
        ops.EnsureCount(depth + 1);
        return ops.Peek(depth) switch
        {
            PsFile f => f.Output,
            PsString s => new StringOutputStream(s),
            PsArray { IsExecutable: true } proc => new ProcedureOutputStream(interpreter, proc),
            _ => throw PsException.TypeCheck("filter target must be a file, a string or a procedure"),
        };
    }

    private static PsInputStream WithPredictor(PsInputStream decoded, PsDict? parameters)
    {
        var predictor = GetInt(parameters, "Predictor", 1);
        return predictor == 1
            ? decoded
            : new PredictorDecode(
                decoded,
                predictor,
                GetInt(parameters, "Colors", 1),
                GetInt(parameters, "BitsPerComponent", 8),
                GetInt(parameters, "Columns", 1));
    }

    private static int GetInt(PsDict? dict, string key, int defaultValue) =>
        dict is not null && dict.TryGet(key, out var value)
            ? (value as PsInt ?? throw PsException.TypeCheck($"/{key} must be an integer")).Value
            : defaultValue;
}
