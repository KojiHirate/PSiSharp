using System.Text;
using PsCore.Engine;
using PsCore.Lexer;
using PsCore.Types;

namespace PsCore.Operators;

/// <summary>型・属性・変換: type cvlit cvx xcheck cvi cvr cvn cvs cvrs null</summary>
public static class ConversionOps
{
    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("type", 1, i => i.Operands.Push(PsName.Executable(i.Operands.Pop().TypeName)));
        interp.RegisterOperator("cvlit", 1, i => i.Operands.Push(i.Operands.Pop().AsLiteral()));
        interp.RegisterOperator("cvx", 1, i => i.Operands.Push(i.Operands.Pop().AsExecutable()));
        interp.RegisterOperator("xcheck", 1, i => i.Operands.Push(i.Operands.Pop().IsExecutable));
        interp.RegisterOperator("cvi", 1, Cvi);
        interp.RegisterOperator("cvr", 1, Cvr);
        interp.RegisterOperator("cvn", 1, Cvn);
        interp.RegisterOperator("cvs", 2, Cvs);
        interp.RegisterOperator("cvrs", 3, Cvrs);
        interp.RegisterOperator("null", 0, i => i.Operands.Push(PsNull.Instance));

        // アクセス属性: PSiSharp は読み書きの制限をしないので、属性を変えずにそのまま返す（rcheck / wcheck は常に true）
        foreach (var name in new[] { "readonly", "executeonly", "noaccess" })
        {
            interp.RegisterOperator(name, 1, i => RequireComposite(i.Operands.Peek()));
        }

        interp.RegisterOperator("rcheck", 1, i => { RequireComposite(i.Operands.Peek()); i.Operands.Pop(); i.Operands.Push(true); });
        interp.RegisterOperator("wcheck", 1, i => { RequireComposite(i.Operands.Peek()); i.Operands.Pop(); i.Operands.Push(true); });
    }

    // アクセス属性を持てるのは配列・文字列・辞書・ファイル（とフォント＝辞書）
    private static void RequireComposite(PsObject obj)
    {
        if (obj is not (PsArray or PsString or PsDict or PsFile or PsFont))
        {
            throw PsException.TypeCheck("access attributes apply to arrays, strings, dictionaries and files");
        }
    }

    /// <summary><c>cvs</c> が書き込むテキスト。数値・真偽値・文字列・名前・オペレータ以外は <c>--nostringval--</c>。</summary>
    public static string ToText(PsObject obj) => obj switch
    {
        PsInt or PsReal or PsBool => obj.ToString(),
        PsString s => s.Text,
        PsName n => n.Name,
        PsOperator op => op.Name,
        _ => "--nostringval--",
    };

    /// <summary><c>num|string cvi → int</c>（実数は 0 方向に切り捨て）</summary>
    private static void Cvi(PsInterpreter i)
    {
        var result = ToNumber(i.Operands.Peek()) switch
        {
            PsInt n => n,
            PsReal r when Math.Truncate(r.Value) is >= int.MinValue and <= int.MaxValue and var t => new PsInt((int)t),
            _ => throw PsException.RangeCheck("value out of integer range"),
        };
        i.Operands.Pop();
        i.Operands.Push(result);
    }

    /// <summary><c>num|string cvr → real</c></summary>
    private static void Cvr(PsInterpreter i)
    {
        var result = ToNumber(i.Operands.Peek()) switch
        {
            PsInt n => n.Value,
            PsReal r => r.Value,
            _ => throw new InvalidOperationException(),
        };
        i.Operands.Pop();
        i.Operands.Push(result);
    }

    /// <summary><c>string cvn → name</c>（実行属性は引き継ぐ）</summary>
    private static void Cvn(PsInterpreter i)
    {
        var str = i.Operands.Peek<PsString>();
        i.Operands.Pop();
        i.Operands.Push(new PsName(str.Text) { IsExecutable = str.IsExecutable });
    }

    /// <summary><c>any string cvs → substring</c>（文字列の先頭に書き込み、書いた部分の部分文字列を返す）</summary>
    private static void Cvs(PsInterpreter i)
    {
        var ops = i.Operands;
        var target = ops.Peek<PsString>(0);
        var result = WriteInto(target, ToText(ops.Peek(1)));
        ops.Discard(2);
        ops.Push(result);
    }

    /// <summary>
    /// <c>num radix string cvrs → substring</c>。基数 10 の実数は <c>cvs</c> と同じ表記、それ以外は整数に変換し、
    /// 負数は 32 ビット 2 の補数の符号なし値として表記する（例: <c>-1 16</c> → <c>FFFFFFFF</c>）。
    /// </summary>
    private static void Cvrs(PsInterpreter i)
    {
        var ops = i.Operands;
        var target = ops.Peek<PsString>(0);
        var radix = ops.Peek<PsInt>(1).Value;
        var number = ops.Peek(2);
        ops.PeekNumber(2);
        if (radix is < 2 or > 36)
        {
            throw PsException.RangeCheck("radix must be 2..36");
        }

        string text;
        if (radix == 10)
        {
            text = number.ToString();
        }
        else
        {
            var value = number switch
            {
                PsInt n => n.Value,
                PsReal r when Math.Truncate(r.Value) is >= int.MinValue and <= int.MaxValue and var t => (int)t,
                _ => throw PsException.RangeCheck("value out of integer range"),
            };
            text = FormatRadix(unchecked((uint)value), radix);
        }

        var result = WriteInto(target, text);
        ops.Discard(3);
        ops.Push(result);
    }

    /// <summary>書き込む前に長さを検査する（足りなければ文字列もオペランドも変更しない）。</summary>
    private static PsString WriteInto(PsString target, string text)
    {
        var bytes = Encoding.Latin1.GetBytes(text);
        if (bytes.Length > target.Length)
        {
            throw PsException.RangeCheck("string too small");
        }

        bytes.CopyTo(target.AsSpan());
        return target.Substring(0, bytes.Length);
    }

    private static string FormatRadix(uint value, int radix)
    {
        if (value == 0)
        {
            return "0";
        }

        var digits = new StringBuilder();
        while (value > 0)
        {
            var d = (int)(value % (uint)radix);
            digits.Insert(0, (char)(d < 10 ? '0' + d : 'A' + d - 10));
            value /= (uint)radix;
        }

        return digits.ToString();
    }

    /// <summary>数値はそのまま、文字列は数値として解釈する（できなければ syntaxerror）。</summary>
    private static PsObject ToNumber(PsObject obj) => obj switch
    {
        PsInt or PsReal => obj,
        PsString s => PsLexer.TryParseNumber(s.Text.Trim(' ', '\t', '\r', '\n', '\f', '\0'))
                      ?? throw PsException.SyntaxError($"not a number: ({s.Text})"),
        _ => throw PsException.TypeCheck("expected number or string"),
    };
}
