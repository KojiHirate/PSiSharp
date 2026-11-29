using PsCore.Engine;
using PsCore.Filters;

namespace PsCore.Types;

/// <summary>
/// ファイルオブジェクト。読み取りの実体は <see cref="PsInputStream"/>（実行中のソース <c>currentfile</c>・文字列・デコードフィルタ・
/// ディスク上のファイル・標準入力）、書き込みの実体は <see cref="PsOutputStream"/>（標準出力・標準エラー・ディスク上のファイル・
/// エンコードフィルタ）。<c>(r+)</c> などで開いたディスクのファイルは両方を持つ。
/// 読み取ると元の流れが進む（ソースなら読んだ部分はプログラムとして実行されない）。
/// </summary>
public sealed record PsFile : PsObject
{
    private readonly PsInputStream? input;
    private readonly PsOutputStream? output;

    /// <param name="stream">読み取り元（null は読めないファイル: 実行中のソースが無いときの <c>currentfile</c>）。</param>
    public PsFile(PsInputStream? stream) => input = stream;

    public PsFile(PsInputStream? input, PsOutputStream? output)
    {
        this.input = input;
        this.output = output;
    }

    public override string TypeName => "filetype";
    public override string ToString() => "-file-";

    public bool CanRead => input is not null;

    public bool CanWrite => output is not null;

    /// <summary>読み取りの実体（フィルタの入力に使う）。書き込み専用なら invalidaccess、読めないファイルなら ioerror。</summary>
    public PsInputStream Stream => input ?? throw (output is not null
        ? new PsException("invalidaccess", detail: "the file is open for writing only")
        : new PsException("ioerror", detail: "no file is being executed"));

    /// <summary>書き込みの実体。読み取り専用なら invalidaccess。</summary>
    public PsOutputStream Output => output ?? throw new PsException("invalidaccess", detail: "the file is open for reading only");

    /// <summary>開いているか（<c>status</c>）。</summary>
    public bool IsOpen => (input is null || !input.IsClosed) && (output is null || !output.IsClosed) && (input is not null || output is not null);

    /// <summary>生のバイト列を読む（<c>readstring</c>・画像のデータソース）。読めた数を返す（EOD なら要求より少ない）。</summary>
    public int ReadBytes(Span<byte> destination) => Stream.Read(destination);

    /// <summary>1 バイト読む（<c>read</c>）。EOD なら -1。</summary>
    public int ReadByte() => Stream.ReadByte();

    /// <summary>
    /// 16 進数の 2 文字ずつを 1 バイトとして読む（<c>readhexstring</c>）。16 進数以外の文字（空白・改行など）は読み飛ばす。
    /// 読めたバイト数を返す（EOD なら要求より少ない）。
    /// </summary>
    public int ReadHex(Span<byte> destination)
    {
        var source = Stream;
        var count = 0;
        int? high = null;
        while (count < destination.Length)
        {
            var c = source.ReadByte();
            if (c < 0)
            {
                break;
            }

            if (!char.IsAsciiHexDigit((char)c))
            {
                continue;
            }

            var nibble = Convert.ToInt32(((char)c).ToString(), 16);
            if (high is { } h)
            {
                destination[count++] = (byte)((h << 4) | nibble);
                high = null;
            }
            else
            {
                high = nibble;
            }
        }

        return count;
    }

    /// <summary><c>closefile</c>。デコードフィルタは EOD まで読み飛ばし、エンコードフィルタは残りと EOD を書く。</summary>
    public void Close()
    {
        if (input is null && output is null)
        {
            throw new PsException("ioerror", detail: "no file is being executed");
        }

        output?.Close();
        input?.Close();
    }
}
