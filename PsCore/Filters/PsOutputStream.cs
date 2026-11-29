using System.Text;
using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Filters;

/// <summary>
/// PostScript のファイル（出力）の実体: バイト列を書く流れ。
/// 標準出力・標準エラー（<c>%stdout</c> / <c>%stderr</c>）、ディスク上のファイル、文字列、プロシージャ、
/// またはエンコードフィルタ（変換して別の流れに書く）がある。
/// </summary>
public abstract class PsOutputStream
{
    public bool IsClosed { get; private set; }

    public void WriteByte(byte b)
    {
        EnsureOpen();
        WriteCore(b);
    }

    public void Write(ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
        {
            WriteByte(b);
        }
    }

    /// <summary><c>flushfile</c>: 溜めているデータを書き出す。</summary>
    public void Flush()
    {
        EnsureOpen();
        FlushCore();
    }

    /// <summary><c>closefile</c>: 残りを書き出して閉じる（エンコードフィルタは EOD を書く）。以後の書き込みは ioerror。</summary>
    public void Close()
    {
        if (!IsClosed)
        {
            OnClose();
            IsClosed = true;
        }
    }

    protected abstract void WriteCore(byte b);

    protected virtual void FlushCore()
    {
    }

    protected virtual void OnClose() => FlushCore();

    private void EnsureOpen()
    {
        if (IsClosed)
        {
            throw new PsException("ioerror", detail: "the file is closed");
        }
    }
}

/// <summary>
/// テキストの出力先（<c>%stdout</c> = <see cref="PsInterpreter.Output"/>、<c>%stderr</c> = <see cref="PsInterpreter.ErrorOutput"/>）。
/// バイト列を <see cref="PsInterpreter.OutputEncoding"/> で文字にしてすぐ書く（複数バイトの文字が書き込みの境目で分かれても正しく文字になる）。
/// </summary>
public sealed class TextWriterOutputStream(Func<TextWriter> writer, Encoding encoding) : PsOutputStream
{
    private readonly Decoder decoder = encoding.GetDecoder();
    private readonly char[] chars = new char[4];
    private readonly byte[] one = new byte[1];

    protected override void WriteCore(byte b)
    {
        one[0] = b;
        var count = decoder.GetChars(one, 0, 1, chars, 0, flush: false);
        writer().Write(chars, 0, count);
    }

    protected override void FlushCore() => writer().Flush();

    // 標準出力・標準エラーは閉じても実体は閉じない
    protected override void OnClose() => FlushCore();
}

/// <summary>ディスク上のファイルへの書き込み。</summary>
public sealed class FileOutputStream(FileStream file) : PsOutputStream
{
    public FileStream File { get; } = file;

    protected override void WriteCore(byte b) => Wrap(() => File.WriteByte(b));

    protected override void FlushCore() => Wrap(File.Flush);

    protected override void OnClose() => Wrap(File.Dispose);

    internal static void Wrap(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            throw new PsException("ioerror", detail: e.Message);
        }
    }
}

/// <summary>文字列への書き込み（エンコードフィルタの出力先が文字列の場合）。文字列の長さを超えると ioerror。</summary>
public sealed class StringOutputStream(PsString target) : PsOutputStream
{
    public int Written { get; private set; }

    protected override void WriteCore(byte b)
    {
        if (Written >= target.Length)
        {
            throw new PsException("ioerror", detail: "the target string of the filter is full");
        }

        target[Written++] = b;
    }
}

/// <summary>
/// プロシージャへの書き込み（エンコードフィルタの出力先がプロシージャの場合。PLRM 3.13.1）。
/// データを溜め、一定量ごと・<c>flushfile</c>・<c>closefile</c> のときに文字列を積んでプロシージャを呼ぶ（閉じるときは最後に空の文字列でも呼ぶ）。
/// </summary>
public sealed class ProcedureOutputStream(PsInterpreter interpreter, PsArray procedure) : PsOutputStream
{
    private const int ChunkSize = 4096;
    private readonly List<byte> buffer = [];

    protected override void WriteCore(byte b)
    {
        buffer.Add(b);
        if (buffer.Count >= ChunkSize)
        {
            Deliver();
        }
    }

    protected override void FlushCore()
    {
        if (buffer.Count > 0)
        {
            Deliver();
        }
    }

    protected override void OnClose()
    {
        FlushCore();
        interpreter.CallProcedure(procedure, new PsString([]));
    }

    private void Deliver()
    {
        var data = new PsString([.. buffer]);
        buffer.Clear();
        interpreter.CallProcedure(procedure, data);
    }
}

/// <summary>
/// プロシージャから読む流れ（デコードフィルタのデータソースがプロシージャの場合。PLRM 3.13.1）。
/// データが要るたびにプロシージャを呼び、返された文字列を読む。空の文字列はデータの終わり。
/// </summary>
public sealed class ProcedureInputStream(PsInterpreter interpreter, PsArray procedure) : PsInputStream
{
    private byte[] current = [];
    private int index;
    private bool ended;

    protected override int ReadCore()
    {
        while (index >= current.Length)
        {
            if (ended)
            {
                return -1;
            }

            var result = interpreter.CallProcedure(procedure, null);
            if (result is not PsString s)
            {
                throw PsException.TypeCheck("the data source procedure must return a string");
            }

            current = s.ToArray();
            index = 0;
            if (current.Length == 0)
            {
                ended = true;
            }
        }

        return current[index++];
    }
}

/// <summary>.NET の <see cref="System.IO.Stream"/> から読む流れ（標準入力 <c>%stdin</c>）。閉じても実体は閉じない。</summary>
public sealed class StreamInputStream(Func<Stream> stream) : PsInputStream
{
    protected override int ReadCore()
    {
        var b = -1;
        FileOutputStream.Wrap(() => b = stream().ReadByte());
        return b;
    }

    protected override void OnClose()
    {
    }
}

/// <summary>ディスク上のファイルから読む流れ。</summary>
public sealed class FileInputStream(FileStream file) : PsInputStream
{
    public FileStream File { get; } = file;

    protected override int ReadCore()
    {
        var b = -1;
        FileOutputStream.Wrap(() => b = File.ReadByte());
        return b;
    }

    protected override int PeekCore()
    {
        var b = -1;
        FileOutputStream.Wrap(() =>
        {
            b = File.ReadByte();
            if (b >= 0)
            {
                File.Seek(-1, SeekOrigin.Current);
            }
        });
        return b;
    }

    // ディスクのファイルは閉じるときに読み飛ばさない
    protected override void OnClose() => FileOutputStream.Wrap(File.Dispose);
}
