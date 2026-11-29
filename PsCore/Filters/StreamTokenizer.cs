using System.Text;
using PsCore.Engine;

namespace PsCore.Filters;

/// <summary>
/// <c>file token</c> 用: ファイルから 1 オブジェクト分のテキストだけを読み取る（後ろに続くデータを読み過ぎない）。
/// 空白とコメントを読み飛ばし、文字列 <c>(...)</c>・16 進文字列 <c>&lt;...&gt;</c>・ASCII85 文字列 <c>&lt;~...~&gt;</c>・
/// プロシージャ <c>{...}</c>（入れ子・中の文字列やコメントも考慮）・<c>&lt;&lt;</c> <c>&gt;&gt;</c> <c>[</c> <c>]</c>・名前・数値を切り出す。
/// 名前・数値の直後の空白 1 文字は消費し、区切り文字（<c>(</c> <c>/</c> など）は次のトークンのために残す（PLRM）。
/// 切り出したテキストは字句解析器（<see cref="Lexer.PsLexer"/>）でオブジェクトにする。
/// </summary>
public static class StreamTokenizer
{
    /// <summary>次のトークンのテキスト。空白とコメントしか残っていなければ null。</summary>
    public static string? ReadToken(PsInputStream input)
    {
        var text = new StringBuilder();
        return ReadObject(input, text, topLevel: true) ? text.ToString() : null;
    }

    private static bool ReadObject(PsInputStream input, StringBuilder text, bool topLevel)
    {
        int c;
        while (true)
        {
            c = input.ReadByte();
            if (c < 0)
            {
                return false;
            }

            if (c == '%')
            {
                while (c >= 0 && c != '\n' && c != '\r' && c != '\f')
                {
                    c = input.ReadByte();
                }

                continue;
            }

            if (!IsWhitespace(c))
            {
                break;
            }
        }

        if (Lexer.BinaryToken.IsStart(c))
        {
            // 二進トークン: 長さの分だけ読む（後ろの空白は消費しない）
            foreach (var b in Lexer.BinaryToken.ReadBytes(c, input.ReadByte))
            {
                text.Append((char)b);
            }

            return true;
        }

        text.Append((char)c);
        switch (c)
        {
            case '(':
                ReadString(input, text);
                return true;
            case '<':
                if (input.PeekByte() == '<')
                {
                    text.Append((char)input.ReadByte());
                }
                else
                {
                    ReadUntil(input, text, input.PeekByte() == '~' ? "~>" : ">");
                }

                return true;
            case '>':
                if (input.PeekByte() == '>')
                {
                    text.Append((char)input.ReadByte());
                }

                return true;
            case '[' or ']' or '}' or ')':
                return true;
            case '{':
                // 対応する } まで、中のトークンをそのまま集める
                while (true)
                {
                    text.Append(' ');
                    var length = text.Length;
                    if (!ReadObject(input, text, topLevel: false))
                    {
                        throw new PsException("syntaxerror", detail: "unterminated procedure in the file");
                    }

                    if (text.Length == length + 1 && text[^1] == '}')
                    {
                        return true;
                    }
                }

            default:
                // 名前（/name, //name）・数値・実行可能名: 区切り文字か空白まで
                while (true)
                {
                    var next = input.PeekByte();
                    if (next == '/' && text.Length == 1 && text[0] == '/')
                    {
                        text.Append((char)input.ReadByte());   // //name（即時評価の名前）
                        continue;
                    }

                    if (next < 0 || IsDelimiter(next) || IsWhitespace(next))
                    {
                        if (next >= 0 && IsWhitespace(next) && topLevel)
                        {
                            ConsumeWhitespace(input);
                        }

                        return true;
                    }

                    text.Append((char)input.ReadByte());
                }
        }
    }

    // 名前・数値の後の空白 1 文字（CR LF は 2 文字で 1 つ）を消費する
    private static void ConsumeWhitespace(PsInputStream input)
    {
        if (input.ReadByte() == '\r' && input.PeekByte() == '\n')
        {
            input.ReadByte();
        }
    }

    private static void ReadString(PsInputStream input, StringBuilder text)
    {
        var depth = 1;
        while (depth > 0)
        {
            var c = input.ReadByte();
            if (c < 0)
            {
                throw new PsException("syntaxerror", detail: "unterminated string in the file");
            }

            text.Append((char)c);
            switch (c)
            {
                case '\\':
                    var escaped = input.ReadByte();
                    if (escaped >= 0)
                    {
                        text.Append((char)escaped);
                    }

                    break;
                case '(':
                    depth++;
                    break;
                case ')':
                    depth--;
                    break;
            }
        }
    }

    // 先頭の < の後から、16 進文字列は > まで、ASCII85 文字列（<~）は ~> まで読む
    private static void ReadUntil(PsInputStream input, StringBuilder text, string terminator)
    {
        var minimumLength = terminator == "~>" ? 4 : 2;   // <~~> / <>
        while (true)
        {
            var c = input.ReadByte();
            if (c < 0)
            {
                throw new PsException("syntaxerror", detail: $"unterminated string in the file (expected '{terminator}')");
            }

            text.Append((char)c);
            if (c == '>' && text.Length >= minimumLength && (terminator == ">" || text[^2] == '~'))
            {
                return;
            }
        }
    }

    private static bool IsWhitespace(int c) => c is ' ' or '\t' or '\r' or '\n' or '\f' or 0;

    private static bool IsDelimiter(int c) => c is '(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '/' or '%';
}
