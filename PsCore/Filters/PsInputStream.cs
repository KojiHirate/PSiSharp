using PsCore.Engine;
using PsCore.Lexer;

namespace PsCore.Filters;

/// <summary>
/// PostScript のファイル（入力）の実体: バイト列を 1 バイトずつ読む流れ。
/// 実行中のソース（<c>currentfile</c>）、文字列、またはデコードフィルタ（別の流れを読んで変換する）がある。
/// フィルタは前の流れを必要な分だけ読むので、データの後ろに続くプログラムを読み過ぎない。
/// </summary>
public abstract class PsInputStream
{
    private const int None = -2;
    private int pushedBack = None;

    public bool IsClosed { get; private set; }

    /// <summary>次の 1 バイト。データの終わり（EOD）なら -1。</summary>
    public int ReadByte()
    {
        EnsureOpen();
        if (pushedBack != None)
        {
            var b = pushedBack;
            pushedBack = None;
            return b;
        }

        return ReadCore();
    }

    /// <summary>次の 1 バイトを読まずに見る。EOD なら -1。</summary>
    public int PeekByte()
    {
        EnsureOpen();
        return PeekCore();
    }

    /// <summary>読めるだけ読む。読めたバイト数（EOD に達したら要求より少ない）。</summary>
    public int Read(Span<byte> destination)
    {
        var count = 0;
        while (count < destination.Length)
        {
            var b = ReadByte();
            if (b < 0)
            {
                break;
            }

            destination[count++] = (byte)b;
        }

        return count;
    }

    /// <summary><c>closefile</c>。以後の読み取りは ioerror。</summary>
    public void Close()
    {
        if (!IsClosed)
        {
            OnClose();
            IsClosed = true;
        }
    }

    protected abstract int ReadCore();

    /// <summary>既定は 1 バイト読んで押し戻す。前の流れを持つ実装は読まずに見る方法で上書きできる。</summary>
    protected virtual int PeekCore()
    {
        if (pushedBack == None)
        {
            pushedBack = ReadCore();
        }

        return pushedBack;
    }

    /// <summary>閉じるときの処理。デコードフィルタは EOD まで読み飛ばす（後ろに続くプログラムを正しく読めるように）。</summary>
    protected virtual void OnClose()
    {
        while (ReadByte() >= 0)
        {
        }
    }

    protected static bool IsWhitespace(int c) => c is ' ' or '\t' or '\r' or '\n' or '\f' or 0;

    private void EnsureOpen()
    {
        if (IsClosed)
        {
            throw new PsException("ioerror", detail: "the file is closed");
        }
    }
}

/// <summary>実行中のソーステキスト（<c>currentfile</c>）。読んだ分だけ字句解析器の位置が進む。</summary>
public sealed class LexerInputStream(PsLexer lexer) : PsInputStream
{
    /// <summary>読んでいるソース（<c>eexec</c> が元のソースの位置を知るのに使う）。</summary>
    public PsLexer Lexer => lexer;

    protected override int ReadCore()
    {
        var b = PeekCore();
        if (b >= 0)
        {
            lexer.Seek(lexer.Position + 1);
        }

        return b;
    }

    protected override int PeekCore()
    {
        // トークンの直後から読むときは、トークンを終える空白 1 文字を読み飛ばす（PLRM）
        lexer.ConsumeTokenTerminator();
        var text = lexer.Source;
        return lexer.Position < text.Length ? text[lexer.Position] & 0xFF : -1;   // ソースは 1 文字 = 1 バイト（Latin-1）
    }

    /// <summary><c>currentfile closefile</c>: ソースの残りを読まずに終える。</summary>
    protected override void OnClose()
    {
        lexer.ClosedAt ??= lexer.Position;   // 閉じた位置（eexec の後に元のソースのどこから続けるかを決めるのに使う）
        lexer.Seek(lexer.Source.Length);
    }
}

/// <summary>文字列を読む流れ（フィルタのデータソースが文字列の場合）。</summary>
public sealed class ByteArrayInputStream(byte[] data) : PsInputStream
{
    private int index;

    protected override int ReadCore() => index < data.Length ? data[index++] : -1;

    protected override int PeekCore() => index < data.Length ? data[index] : -1;
}

/// <summary>
/// デコードフィルタの基底。前の流れ（<see cref="Source"/>）を読んで変換し、変換結果をキューから 1 バイトずつ返す。
/// </summary>
public abstract class DecodeFilter(PsInputStream source) : PsInputStream
{
    private readonly Queue<byte> output = new();
    private bool ended;

    protected PsInputStream Source { get; } = source;

    protected override int ReadCore()
    {
        while (output.Count == 0)
        {
            if (ended || !Decode(output))
            {
                ended = true;
                return -1;
            }
        }

        return output.Dequeue();
    }

    /// <summary>
    /// 次の塊を変換して <paramref name="destination"/> に加える。EOD に達して加えるものが無ければ false
    /// （最後の塊を加えて EOD に達した場合は true を返し、次の呼び出しで false を返す）。
    /// </summary>
    protected abstract bool Decode(Queue<byte> destination);

    protected static PsException IoError(string message) => new("ioerror", detail: message);
}
