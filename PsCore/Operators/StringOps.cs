using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Operators;

/// <summary>
/// 文字列・部分区間操作: string getinterval putinterval search anchorsearch token。
/// <c>getinterval</c> / <c>putinterval</c> は配列にも対応する。返す部分文字列・部分配列は元とバッファを共有する。
/// </summary>
public static class StringOps
{
    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("string", 1, NewString);
        interp.RegisterOperator("getinterval", 3, GetInterval);
        interp.RegisterOperator("putinterval", 3, PutInterval);
        interp.RegisterOperator("search", 2, Search);
        interp.RegisterOperator("anchorsearch", 2, AnchorSearch);
        interp.RegisterOperator("token", 1, Token);
    }

    /// <summary><c>int string → string</c>（全バイト 0 で初期化）</summary>
    private static void NewString(PsInterpreter i)
    {
        var length = i.Operands.Peek<PsInt>().Value;
        if (length < 0)
        {
            throw PsException.RangeCheck();
        }

        i.Operands.Pop();
        i.Operands.Push(new PsString(new byte[length]));
    }

    /// <summary><c>array|string index count getinterval → subarray|substring</c></summary>
    private static void GetInterval(PsInterpreter i)
    {
        var ops = i.Operands;
        var count = ops.Peek<PsInt>(0).Value;
        var index = ops.Peek<PsInt>(1).Value;
        PsObject result = ops.Peek(2) switch
        {
            PsArray a => CheckRange(index, count, a.Length) ? a.Subarray(index, count) : throw PsException.RangeCheck(),
            PsString s => CheckRange(index, count, s.Length) ? s.Substring(index, count) : throw PsException.RangeCheck(),
            _ => throw PsException.TypeCheck("expected array or string"),
        };
        ops.Discard(3);
        ops.Push(result);
    }

    /// <summary><c>array1 index array2 putinterval</c> / <c>string1 index string2 putinterval</c></summary>
    private static void PutInterval(PsInterpreter i)
    {
        var ops = i.Operands;
        var source = ops.Peek(0);
        var index = ops.Peek<PsInt>(1).Value;
        switch (ops.Peek(2), source)
        {
            case (PsArray dst, PsArray src):
                if (!CheckRange(index, src.Length, dst.Length))
                {
                    throw PsException.RangeCheck();
                }

                // Span.CopyTo は重なりがあっても正しくコピーする（同じバッファ内の putinterval に対応）
                dst.SetRange(index, src.AsSpan());
                break;
            case (PsString dst, PsString src):
                if (!CheckRange(index, src.Length, dst.Length))
                {
                    throw PsException.RangeCheck();
                }

                src.AsSpan().CopyTo(dst.AsSpan()[index..]);
                break;
            default:
                throw PsException.TypeCheck("expected two arrays or two strings");
        }

        ops.Discard(3);
    }

    /// <summary><c>string seek search → post match pre true</c> または <c>string false</c></summary>
    private static void Search(PsInterpreter i)
    {
        var ops = i.Operands;
        var seek = ops.Peek<PsString>(0);
        var str = ops.Peek<PsString>(1);
        var found = ((ReadOnlySpan<byte>)str.AsSpan()).IndexOf(seek.AsSpan());
        ops.Discard(2);

        if (found < 0)
        {
            ops.Push(str);
            ops.Push(false);
            return;
        }

        var end = found + seek.Length;
        ops.Push(str.Substring(end, str.Length - end));
        ops.Push(str.Substring(found, seek.Length));
        ops.Push(str.Substring(0, found));
        ops.Push(true);
    }

    /// <summary><c>string seek anchorsearch → post match true</c> または <c>string false</c></summary>
    private static void AnchorSearch(PsInterpreter i)
    {
        var ops = i.Operands;
        var seek = ops.Peek<PsString>(0);
        var str = ops.Peek<PsString>(1);
        var matches = ((ReadOnlySpan<byte>)str.AsSpan()).StartsWith(seek.AsSpan());
        ops.Discard(2);

        if (!matches)
        {
            ops.Push(str);
            ops.Push(false);
            return;
        }

        ops.Push(str.Substring(seek.Length, str.Length - seek.Length));
        ops.Push(str.Substring(0, seek.Length));
        ops.Push(true);
    }

    /// <summary>
    /// <c>string token → post any true</c> または <c>false</c>（文字列形式のみ。ファイル形式は未対応）。
    /// 先頭の 1 オブジェクトを字句解析して返す。プロシージャは実行されず実行可能配列として返る。
    /// トークン直後の空白 1 文字は消費される（PLRM の規定どおり）。
    /// </summary>
    private static void Token(PsInterpreter i)
    {
        var ops = i.Operands;
        if (ops.Peek() is PsFile file)
        {
            TokenFromFile(i, file);
            return;
        }

        var str = ops.Peek() as PsString ?? throw PsException.TypeCheck("token needs a string or a file");
        var lexer = i.CreateLexer(str.Text);
        if (!lexer.TryReadObject(out var obj))
        {
            ops.Pop();
            ops.Push(false);
            return;
        }

        var position = lexer.Position;
        if (position < str.Length && str[position] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or 0)
        {
            position++;
        }

        ops.Pop();
        ops.Push(str.Substring(position, str.Length - position));
        ops.Push(obj);
        ops.Push(true);
    }

    /// <summary>
    /// <c>file token → any true</c> または <c>false</c>（ファイルの終わり）。ファイルから 1 オブジェクト分だけ読み
    /// （名前・数値の直後の空白 1 文字も消費）、字句解析してオブジェクトにする。プロシージャは実行されない。
    /// ファイルの終わりで false を返すときはファイルを閉じる（PLRM）。
    /// </summary>
    private static void TokenFromFile(PsInterpreter i, PsFile file)
    {
        var stream = file.Stream;
        var text = Filters.StreamTokenizer.ReadToken(stream);
        i.Operands.Pop();
        if (text is null)
        {
            stream.Close();
            i.Operands.Push(false);
            return;
        }

        if (!i.CreateLexer(text).TryReadObject(out var obj))
        {
            throw new PsException("syntaxerror", detail: $"cannot read a token from '{text}'");
        }

        i.Operands.Push(obj);
        i.Operands.Push(true);
    }

    private static bool CheckRange(int index, int count, int length) =>
        index >= 0 && count >= 0 && (long)index + count <= length;
}
