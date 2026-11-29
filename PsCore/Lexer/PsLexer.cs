using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Lexer;

/// <summary>
/// PostScript の字句解析器。
/// <see cref="TryReadToken"/> は低レベルのトークンを、<see cref="TryReadObject"/> はプロシージャ <c>{ ... }</c> を
/// 実行可能配列に組み立てた完成オブジェクトを返す（PostScript の <c>token</c> オペレータ相当）。
/// </summary>
public sealed partial class PsLexer
{
    private readonly string source;
    private readonly Func<PsName, PsObject>? immediateResolver;
    private int position;
    // 直前に読んだトークンの終わりの位置（トークンを終える空白 1 文字をまだ読み飛ばしていなければ position と一致する）
    private int lastTokenEnd = -1;

    /// <param name="source">ソーステキスト。</param>
    /// <param name="immediateResolver"><c>//name</c> を解決する関数。null の場合 <c>//name</c> は syntaxerror。</param>
    public PsLexer(string source, Func<PsName, PsObject>? immediateResolver = null)
    {
        this.source = source ?? throw new ArgumentNullException(nameof(source));
        this.immediateResolver = immediateResolver;
    }

    public int Position => position;

    /// <summary><c>currentfile closefile</c> で閉じたときの読み取り位置（閉じていなければ null）。</summary>
    public int? ClosedAt { get; set; }

    /// <summary>読み取り位置を戻す（先読みしたトークンを読み直す用途。<see cref="Position"/> で得た値を渡す）。</summary>
    public void Seek(int newPosition)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(newPosition);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(newPosition, source.Length);
        position = newPosition;
    }

    /// <summary>ソース全体を完成オブジェクトの列として読み出す。</summary>
    public static List<PsObject> ParseAll(string source, Func<PsName, PsObject>? immediateResolver = null)
    {
        var lexer = new PsLexer(source, immediateResolver);
        var result = new List<PsObject>();
        while (lexer.TryReadObject(out var obj))
        {
            result.Add(obj);
        }

        return result;
    }

    /// <summary>ソース全体を低レベルトークンの列として読み出す。</summary>
    public static List<PsToken> Tokenize(string source)
    {
        var lexer = new PsLexer(source);
        var result = new List<PsToken>();
        while (lexer.TryReadToken(out var token))
        {
            result.Add(token);
        }

        return result;
    }

    /// <summary>
    /// 直前に <see cref="TryReadObject"/> で読んだものがバイナリオブジェクト列だったか
    /// （ソースを実行するときは、プロシージャと違って積まずにその場で実行する）。
    /// </summary>
    public bool LastObjectWasSequence { get; private set; }

    /// <summary>次の完成オブジェクトを読む。プロシージャは中身を実行せず実行可能配列として返す。</summary>
    public bool TryReadObject([NotNullWhen(true)] out PsObject? obj)
    {
        LastObjectWasSequence = false;
        if (!TryReadToken(out var token))
        {
            obj = null;
            return false;
        }

        LastObjectWasSequence = token.Kind == PsTokenKind.BinarySequence;
        obj = token.Kind switch
        {
            PsTokenKind.ProcBegin => ReadProcedureBody(token.Position),
            PsTokenKind.ProcEnd => throw PsException.SyntaxError($"unmatched '}}' at {token.Position}"),
            _ => ResolveToken(token),
        };
        return true;
    }

    /// <summary>次の低レベルトークンを読む。入力の終わりに達したら false。</summary>
    public bool TryReadToken(out PsToken token)
    {
        var found = TryReadTokenCore(out token);
        // 二進トークンは長さで終わりが決まるので、後ろの空白を区切りとして消費しない
        lastTokenEnd = found && !binaryToken ? position : -1;
        return found;
    }

    // 直前のトークンが二進トークンだったか
    private bool binaryToken;

    /// <summary>ソーステキスト全体（ファイルとして読む <c>currentfile</c> 用）。</summary>
    internal string Source => source;

    /// <summary>
    /// 直前のトークンを終える空白 1 文字（CR LF は 1 つとみなす）を読み飛ばす（PLRM: スキャナはトークンの後の空白を 1 つ消費する）。
    /// トークンの直後からファイルとしてデータを読むとき（<c>readstring</c> など）に、最初の 1 回だけ効く。
    /// </summary>
    internal void ConsumeTokenTerminator()
    {
        if (position == lastTokenEnd && position < source.Length && IsWhitespace(source[position]))
        {
            position += source[position] == '\r' && PeekChar(1) == '\n' ? 2 : 1;
        }

        lastTokenEnd = -1;
    }

    private bool TryReadTokenCore(out PsToken token)
    {
        SkipWhitespaceAndComments();
        if (position >= source.Length)
        {
            token = default;
            return false;
        }

        var start = position;
        var c = source[position];
        binaryToken = false;
        if (BinaryToken.IsStart(c))
        {
            // 二進トークン（ソースは 1 文字 = 1 バイト）
            binaryToken = true;
            position++;
            var bytes = BinaryToken.ReadBytes(c, () => position < source.Length ? source[position++] & 0xFF : -1);
            var (value, isSequence) = BinaryToken.Decode(bytes, immediateResolver);
            token = new PsToken(isSequence ? PsTokenKind.BinarySequence : PsTokenKind.Object, value, start);
            return true;
        }

        switch (c)
        {
            case '(':
                token = new PsToken(PsTokenKind.Object, ReadString(), start);
                return true;
            case ')':
                // エラーから回復して走査を続けられるよう、不正な文字を読み進めてからスローする
                position++;
                throw PsException.SyntaxError($"unmatched ')' at {start}");
            case '<':
                if (PeekChar(1) == '<')
                {
                    position += 2;
                    token = new PsToken(PsTokenKind.Object, PsName.Executable("<<"), start);
                }
                else if (PeekChar(1) == '~')
                {
                    token = new PsToken(PsTokenKind.Object, ReadAscii85String(), start);
                }
                else
                {
                    token = new PsToken(PsTokenKind.Object, ReadHexString(), start);
                }

                return true;
            case '>':
                if (PeekChar(1) != '>')
                {
                    position++;
                    throw PsException.SyntaxError($"unexpected '>' at {start}");
                }

                position += 2;
                token = new PsToken(PsTokenKind.Object, PsName.Executable(">>"), start);
                return true;
            case '[':
            case ']':
                position++;
                token = new PsToken(PsTokenKind.Object, PsName.Executable(c.ToString()), start);
                return true;
            case '{':
                position++;
                token = new PsToken(PsTokenKind.ProcBegin, null, start);
                return true;
            case '}':
                position++;
                token = new PsToken(PsTokenKind.ProcEnd, null, start);
                return true;
            case '/':
                position++;
                var immediate = PeekChar(0) == '/';
                if (immediate)
                {
                    position++;
                }

                var name = PsName.Literal(ReadRegularChars());
                token = new PsToken(immediate ? PsTokenKind.ImmediateName : PsTokenKind.Object, name, start);
                return true;
            default:
                var text = ReadRegularChars();
                token = new PsToken(PsTokenKind.Object, TryParseNumber(text) ?? PsName.Executable(text), start);
                return true;
        }
    }

    /// <summary>数値として解釈できれば <see cref="PsInt"/> または <see cref="PsReal"/> を返す。できなければ null。</summary>
    public static PsObject? TryParseNumber(string text)
    {
        if (IntegerPattern().IsMatch(text))
        {
            return long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l)
                   && l is >= int.MinValue and <= int.MaxValue
                ? new PsInt((int)l)
                : new PsReal(double.Parse(text, CultureInfo.InvariantCulture));
        }

        if (RealPattern().IsMatch(text))
        {
            return new PsReal(double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture));
        }

        var radix = RadixPattern().Match(text);
        if (radix.Success && int.TryParse(radix.Groups[1].Value, CultureInfo.InvariantCulture, out var @base) && @base is >= 2 and <= 36)
        {
            ulong value = 0;
            foreach (var ch in radix.Groups[2].Value)
            {
                var digit = char.IsAsciiDigit(ch) ? ch - '0' : char.ToUpperInvariant(ch) - 'A' + 10;
                if (digit >= @base)
                {
                    return null;
                }

                value = value * (ulong)@base + (ulong)digit;
                if (value > uint.MaxValue)
                {
                    return null;
                }
            }

            // 基数表記は符号なし 32 ビットとして解釈し、2 の補数で整数に変換する（例: 16#FFFFFFFF = -1）
            return new PsInt(unchecked((int)(uint)value));
        }

        return null;
    }

    private PsObject ResolveToken(PsToken token)
    {
        if (token.Kind == PsTokenKind.ImmediateName)
        {
            var name = (PsName)token.Value!;
            return immediateResolver is null
                ? throw PsException.SyntaxError($"immediately evaluated name '//{name.Name}' requires a resolver")
                : immediateResolver(name);
        }

        return token.Value!;
    }

    private PsArray ReadProcedureBody(int start)
    {
        var items = new List<PsObject>();
        while (true)
        {
            if (!TryReadToken(out var token))
            {
                throw PsException.SyntaxError($"unterminated procedure starting at {start}");
            }

            switch (token.Kind)
            {
                case PsTokenKind.ProcEnd:
                    return PsArray.Procedure([.. items]);
                case PsTokenKind.ProcBegin:
                    items.Add(ReadProcedureBody(token.Position));
                    break;
                default:
                    items.Add(ResolveToken(token));
                    break;
            }
        }
    }

    private PsString ReadString()
    {
        var start = position;
        position++; // '('
        var bytes = new List<byte>();
        var depth = 1;
        while (true)
        {
            if (position >= source.Length)
            {
                throw PsException.SyntaxError($"unterminated string starting at {start}");
            }

            var c = source[position++];
            switch (c)
            {
                case '(':
                    depth++;
                    bytes.Add((byte)c);
                    break;
                case ')':
                    if (--depth == 0)
                    {
                        return new PsString([.. bytes]);
                    }

                    bytes.Add((byte)c);
                    break;
                case '\\':
                    ReadEscape(bytes, start);
                    break;
                case '\r':
                    // 文字列中の生の改行（CR, CRLF, LF）は LF に正規化する
                    bytes.Add((byte)'\n');
                    if (PeekChar(0) == '\n')
                    {
                        position++;
                    }

                    break;
                default:
                    AppendSourceChar(bytes, c);
                    break;
            }
        }
    }

    /// <summary>
    /// 文字列リテラル中の 1 文字をバイト列に加える（<see cref="PsString.AppendText"/> の規則）。
    /// サロゲートペアは 1 文字として扱い、対になっていないサロゲートは U+FFFD にする。
    /// </summary>
    private void AppendSourceChar(List<byte> bytes, char c)
    {
        Rune rune;
        if (char.IsHighSurrogate(c) && position < source.Length && char.IsLowSurrogate(source[position]))
        {
            rune = new Rune(c, source[position++]);
        }
        else if (char.IsSurrogate(c))
        {
            rune = Rune.ReplacementChar;
        }
        else
        {
            rune = new Rune(c);
        }

        PsString.AppendText(bytes, rune);
    }

    private void ReadEscape(List<byte> bytes, int stringStart)
    {
        if (position >= source.Length)
        {
            throw PsException.SyntaxError($"unterminated string starting at {stringStart}");
        }

        var e = source[position++];
        switch (e)
        {
            case 'n': bytes.Add((byte)'\n'); break;
            case 'r': bytes.Add((byte)'\r'); break;
            case 't': bytes.Add((byte)'\t'); break;
            case 'b': bytes.Add((byte)'\b'); break;
            case 'f': bytes.Add((byte)'\f'); break;
            case '\\' or '(' or ')': bytes.Add((byte)e); break;
            case '\r':
                // 行継続: バックスラッシュ + 改行は無視する
                if (PeekChar(0) == '\n')
                {
                    position++;
                }

                break;
            case '\n':
                break;
            case >= '0' and <= '7':
                var value = e - '0';
                for (var i = 0; i < 2 && PeekChar(0) is >= '0' and <= '7'; i++)
                {
                    value = value * 8 + (source[position++] - '0');
                }

                bytes.Add((byte)(value & 0xFF));
                break;
            default:
                // 未知のエスケープはバックスラッシュを無視する
                AppendSourceChar(bytes, e);
                break;
        }
    }

    /// <summary>ASCII85 文字列 <c>&lt;~ ... ~&gt;</c>（Level 2）。中身は ASCII85Decode フィルタと同じ規則で復号する。</summary>
    private PsString ReadAscii85String()
    {
        var start = position;
        var end = source.IndexOf("~>", start + 2, StringComparison.Ordinal);
        if (end < 0)
        {
            position = source.Length;
            throw PsException.SyntaxError($"unterminated ASCII85 string starting at {start}");
        }

        position = end + 2;
        var encoded = System.Text.Encoding.Latin1.GetBytes(source[(start + 2)..(end + 2)]);   // ~> を含めて復号器に渡す
        try
        {
            var decoder = new Filters.Ascii85Decode(new Filters.ByteArrayInputStream(encoded));
            var bytes = new List<byte>();
            int b;
            while ((b = decoder.ReadByte()) >= 0)
            {
                bytes.Add((byte)b);
            }

            return new PsString([.. bytes]);
        }
        catch (PsException e)
        {
            throw PsException.SyntaxError($"invalid ASCII85 string starting at {start}: {e.Detail}");
        }
    }

    private PsString ReadHexString()
    {
        var start = position;
        position++; // '<'
        var bytes = new List<byte>();
        int? high = null;
        while (true)
        {
            if (position >= source.Length)
            {
                throw PsException.SyntaxError($"unterminated hex string starting at {start}");
            }

            var c = source[position++];
            if (c == '>')
            {
                if (high is { } h)
                {
                    bytes.Add((byte)(h << 4)); // 奇数桁は末尾に 0 を補う
                }

                return new PsString([.. bytes]);
            }

            if (IsWhitespace(c))
            {
                continue;
            }

            if (!char.IsAsciiHexDigit(c))
            {
                throw PsException.SyntaxError($"invalid character '{c}' in hex string at {position - 1}");
            }

            var nibble = Convert.ToInt32(c.ToString(), 16);
            if (high is { } hi)
            {
                bytes.Add((byte)((hi << 4) | nibble));
                high = null;
            }
            else
            {
                high = nibble;
            }
        }
    }

    private string ReadRegularChars()
    {
        var start = position;
        while (position < source.Length && !IsWhitespace(source[position]) && !IsDelimiter(source[position]))
        {
            position++;
        }

        return source[start..position];
    }

    private void SkipWhitespaceAndComments()
    {
        while (position < source.Length)
        {
            var c = source[position];
            if (IsWhitespace(c))
            {
                position++;
            }
            else if (c == '%')
            {
                while (position < source.Length && source[position] is not ('\n' or '\r'))
                {
                    position++;
                }
            }
            else
            {
                break;
            }
        }
    }

    private char PeekChar(int offset) =>
        position + offset < source.Length ? source[position + offset] : '\0';


    private static bool IsWhitespace(char c) => c is ' ' or '\t' or '\r' or '\n' or '\f' or '\0';

    private static bool IsDelimiter(char c) => c is '(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '/' or '%';

    [GeneratedRegex(@"^[+-]?[0-9]+$")]
    private static partial Regex IntegerPattern();

    [GeneratedRegex(@"^[+-]?([0-9]+\.[0-9]*|\.[0-9]+|[0-9]+)([eE][+-]?[0-9]+)?$")]
    private static partial Regex RealPattern();

    [GeneratedRegex(@"^([0-9]+)#([0-9A-Za-z]+)$")]
    private static partial Regex RadixPattern();
}
