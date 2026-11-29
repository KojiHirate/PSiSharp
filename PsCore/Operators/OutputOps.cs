using System.Text;
using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Operators;

/// <summary>
/// 出力: print = == stack pstack flush（と Ghostscript 互換の =only ==only）。
/// 出力先は <see cref="PsInterpreter.Output"/>（PsCli では標準出力）。文字列はバイト列なので、
/// <see cref="PsInterpreter.OutputEncoding"/>（既定は Latin-1 = 1 バイト 1 文字）で文字にして書く。
/// <list type="bullet">
/// <item><c>=</c> / <c>stack</c>: <c>cvs</c> と同じテキスト（文字列は中身そのまま、数値・真偽値・名前・オペレータ以外は <c>--nostringval--</c>）。</item>
/// <item><c>==</c> / <c>pstack</c>: 読み戻せる表記（文字列は <c>(...)</c> でエスケープ、リテラル名は <c>/name</c>、配列は <c>[...]</c>、
/// プロシージャは <c>{...}</c>、オペレータは <c>--add--</c>、辞書は <c>-dict-</c> など）。</item>
/// <item><c>stack</c> / <c>pstack</c> はオペランドスタックをトップから順に 1 行ずつ書き、スタックは変更しない。</item>
/// </list>
/// </summary>
public static class OutputOps
{
    /// <summary><c>==</c> で配列を入れ子に辿る最大の深さ（自分自身を含む配列で終わらなくならないように）。</summary>
    private const int MaxDepth = 100;

    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("print", 1, Print);
        interp.RegisterOperator("=", 1, i => WriteLine(i, Text(i, i.Operands.Pop())));
        interp.RegisterOperator("==", 1, i => WriteLine(i, Syntax(i.Operands.Pop())));
        interp.RegisterOperator("=only", 1, i => i.Output.Write(Text(i, i.Operands.Pop())));
        interp.RegisterOperator("==only", 1, i => i.Output.Write(Syntax(i.Operands.Pop())));
        interp.RegisterOperator("stack", 0, i => WriteStack(i, o => Text(i, o)));
        interp.RegisterOperator("pstack", 0, i => WriteStack(i, Syntax));
        interp.RegisterOperator("flush", 0, i => i.Output.Flush());
    }

    /// <summary><c>string print</c>: 文字列のバイト列をそのまま書く（改行は付けない）。</summary>
    private static void Print(PsInterpreter i)
    {
        var s = i.Operands.Peek<PsString>();
        i.Operands.Pop();
        i.Output.Write(i.OutputEncoding.GetString(s.AsSpan()));
    }

    private static void WriteLine(PsInterpreter i, string text)
    {
        i.Output.Write(text);
        i.Output.Write('\n');
    }

    private static void WriteStack(PsInterpreter i, Func<PsObject, string> format)
    {
        // OperandStack の列挙はボトムから。トップから書く
        foreach (var obj in i.Operands.ToArray().Reverse())
        {
            WriteLine(i, format(obj));
        }
    }

    /// <summary><c>=</c> のテキスト（<c>cvs</c> と同じ。文字列は出力用の文字コードで文字にする）。</summary>
    private static string Text(PsInterpreter i, PsObject obj) =>
        obj is PsString s ? i.OutputEncoding.GetString(s.AsSpan()) : ConversionOps.ToText(obj);

    /// <summary><c>==</c> の表記。</summary>
    public static string Syntax(PsObject obj)
    {
        var builder = new StringBuilder();
        AppendSyntax(builder, obj, 0);
        return builder.ToString();
    }

    private static void AppendSyntax(StringBuilder b, PsObject obj, int depth)
    {
        switch (obj)
        {
            case PsString s:
                AppendString(b, s.AsSpan());
                break;
            case PsName n:
                b.Append(n.IsExecutable ? "" : "/").Append(n.Name);
                break;
            case PsArray a:
                var (open, close) = a.IsExecutable ? ('{', '}') : ('[', ']');
                b.Append(open);
                if (depth >= MaxDepth)
                {
                    b.Append("...");
                }
                else
                {
                    for (var k = 0; k < a.Length; k++)
                    {
                        if (k > 0)
                        {
                            b.Append(' ');
                        }

                        AppendSyntax(b, a[k], depth + 1);
                    }
                }

                b.Append(close);
                break;
            case PsDict or PsFont:
                b.Append("-dict-");   // フォントも PostScript では辞書
                break;
            default:
                b.Append(obj.ToString());   // 数値・真偽値・null・-mark-・--add--・-save-・-file- など
                break;
        }
    }

    /// <summary>文字列を <c>(...)</c> で囲み、括弧・バックスラッシュ・印字できないバイトをエスケープする。</summary>
    private static void AppendString(StringBuilder b, ReadOnlySpan<byte> bytes)
    {
        b.Append('(');
        foreach (var c in bytes)
        {
            switch (c)
            {
                case (byte)'(' or (byte)')' or (byte)'\\':
                    b.Append('\\').Append((char)c);
                    break;
                case (byte)'\n':
                    b.Append("\\n");
                    break;
                case (byte)'\r':
                    b.Append("\\r");
                    break;
                case (byte)'\t':
                    b.Append("\\t");
                    break;
                case 0x08:
                    b.Append("\\b");
                    break;
                case 0x0C:
                    b.Append("\\f");
                    break;
                case < 0x20 or >= 0x7F:
                    b.Append('\\').Append(Convert.ToString(c, 8).PadLeft(3, '0'));
                    break;
                default:
                    b.Append((char)c);
                    break;
            }
        }

        b.Append(')');
    }
}
