using System.Text;
using PsCore.Engine;
using PsCore.Filters;
using PsCore.Types;

namespace PsCore.Operators;

/// <summary>
/// ファイルを開く・ファイルシステム: file run deletefile renamefile status filenameforall。
/// <list type="bullet">
/// <item>特別なファイル名 <c>%stdin</c>（<c>%lineedit</c> / <c>%statementedit</c>）・<c>%stdout</c>・<c>%stderr</c> はいつでも使える
/// （<see cref="PsInterpreter.StandardInput"/> / <see cref="PsInterpreter.Output"/> / <see cref="PsInterpreter.ErrorOutput"/>）。</item>
/// <item>ディスク上のファイルは <see cref="PsInterpreter.FileAccess"/> で許可したディレクトリの下だけ。既定はすべて不許可で
/// <c>invalidfileaccess</c>（PsCli は <c>--allow-file-read</c> / <c>--allow-file-write</c> で許可する）。相対パスは現在のディレクトリ基準。</item>
/// <item>アクセス文字列は <c>r</c> <c>w</c> <c>a</c> <c>r+</c> <c>w+</c> <c>a+</c>。</item>
/// </list>
/// </summary>
public static class FileSystemOps
{
    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("file", 2, OpenFile);
        interp.RegisterOperator("run", 1, Run);
        interp.RegisterOperator("deletefile", 1, DeleteFile);
        interp.RegisterOperator("renamefile", 2, RenameFile);
        interp.RegisterOperator("status", 1, Status);
        interp.RegisterOperator("filenameforall", 3, FilenameForAll);
    }

    /// <summary>ファイル名の文字列（UTF-8 として正しければ UTF-8、そうでなければ Latin-1）。</summary>
    private static string NameOf(PsString s)
    {
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(s.AsSpan());
        }
        catch (DecoderFallbackException)
        {
            return s.Text;
        }
    }

    private static string FullPath(string name)
    {
        try
        {
            return Path.GetFullPath(name);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new PsException("undefinedfilename", detail: $"invalid file name '{name}'");
        }
    }

    private static void RequireRead(PsInterpreter i, string path)
    {
        if (!i.FileAccess.CanRead(path))
        {
            throw new PsException("invalidfileaccess", detail: $"reading '{path}' is not permitted (allow it with --allow-file-read)");
        }
    }

    private static void RequireWrite(PsInterpreter i, string path)
    {
        if (!i.FileAccess.CanWrite(path))
        {
            throw new PsException("invalidfileaccess", detail: $"writing '{path}' is not permitted (allow it with --allow-file-write)");
        }
    }

    /// <summary>.NET の例外を PostScript のエラーにする。</summary>
    private static T Io<T>(string path, Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new PsException("undefinedfilename", detail: $"'{path}' does not exist");
        }
        catch (UnauthorizedAccessException e)
        {
            throw new PsException("invalidfileaccess", detail: e.Message);
        }
        catch (IOException e)
        {
            throw new PsException("ioerror", detail: e.Message);
        }
    }

    /// <summary><c>filename access file → file</c></summary>
    private static void OpenFile(PsInterpreter i)
    {
        var ops = i.Operands;
        var access = ops.Peek<PsString>(0).Text;
        var name = NameOf(ops.Peek<PsString>(1));
        if (access is not ("r" or "w" or "a" or "r+" or "w+" or "a+"))
        {
            throw new PsException("invalidfileaccess", detail: $"invalid access string '{access}'");
        }

        var reading = access.StartsWith('r') || access.EndsWith('+');
        var writing = !access.StartsWith('r') || access.EndsWith('+');
        PsFile file;
        switch (name)
        {
            case "%stdin" or "%lineedit" or "%statementedit":
                file = writing
                    ? throw new PsException("invalidfileaccess", detail: $"{name} can only be read")
                    : new PsFile(new StreamInputStream(() => i.StandardInput));
                break;
            case "%stdout" or "%stderr":
                file = reading
                    ? throw new PsException("invalidfileaccess", detail: $"{name} can only be written")
                    : new PsFile(null, new TextWriterOutputStream(name == "%stdout" ? () => i.Output : () => i.ErrorOutput, i.OutputEncoding));
                break;
            case var device when device.StartsWith('%'):
                throw new PsException("undefinedfilename", detail: $"unknown device '{device}'");
            default:
                var path = FullPath(name);
                if (reading)
                {
                    RequireRead(i, path);
                }

                if (writing)
                {
                    RequireWrite(i, path);
                }

                var stream = Io(path, () => access switch
                {
                    "r" => new FileStream(path, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite),
                    "w" => new FileStream(path, FileMode.Create, System.IO.FileAccess.Write, FileShare.Read),
                    "a" => new FileStream(path, FileMode.Append, System.IO.FileAccess.Write, FileShare.Read),
                    "r+" => new FileStream(path, FileMode.Open, System.IO.FileAccess.ReadWrite, FileShare.Read),
                    "w+" => new FileStream(path, FileMode.Create, System.IO.FileAccess.ReadWrite, FileShare.Read),
                    _ => OpenAppendReadWrite(path),
                });
                i.TrackFile(stream);
                file = new PsFile(reading ? new FileInputStream(stream) : null, writing ? new FileOutputStream(stream) : null);
                break;
        }

        ops.Discard(2);
        ops.Push(file);
    }

    private static FileStream OpenAppendReadWrite(string path)
    {
        var stream = new FileStream(path, FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, FileShare.Read);
        stream.Seek(0, SeekOrigin.End);
        return stream;
    }

    /// <summary><c>filename run</c>: ファイルの中身を PostScript のプログラムとして実行する（バイト列を 1 バイト 1 文字で読む）。</summary>
    private static void Run(PsInterpreter i)
    {
        var name = NameOf(i.Operands.Peek<PsString>());
        string source;
        if (name is "%stdin" or "%lineedit" or "%statementedit")
        {
            using var buffer = new MemoryStream();
            i.StandardInput.CopyTo(buffer);
            source = Encoding.Latin1.GetString(buffer.ToArray());
        }
        else
        {
            var path = FullPath(name);
            RequireRead(i, path);
            source = Io(path, () => File.ReadAllText(path, Encoding.Latin1));
        }

        i.Operands.Pop();
        i.Execution.Push(new LexerFrame(i.CreateLexer(source)));
    }

    /// <summary><c>filename deletefile</c></summary>
    private static void DeleteFile(PsInterpreter i)
    {
        var path = FullPath(NameOf(i.Operands.Peek<PsString>()));
        RequireWrite(i, path);
        Io(path, () =>
        {
            if (!File.Exists(path))
            {
                throw new FileNotFoundException();
            }

            File.Delete(path);
            return 0;
        });
        i.Operands.Pop();
    }

    /// <summary><c>oldname newname renamefile</c></summary>
    private static void RenameFile(PsInterpreter i)
    {
        var ops = i.Operands;
        var target = FullPath(NameOf(ops.Peek<PsString>(0)));
        var source = FullPath(NameOf(ops.Peek<PsString>(1)));
        RequireWrite(i, source);
        RequireWrite(i, target);
        Io(source, () =>
        {
            File.Move(source, target, overwrite: true);
            return 0;
        });
        ops.Discard(2);
    }

    /// <summary>
    /// <c>file status → bool</c>（開いているか）、
    /// <c>filename status → pages bytes referenced created true</c> または <c>false</c>（無い）。
    /// 時刻は 1970 年からの秒、pages は 1024 バイト単位。
    /// </summary>
    private static void Status(PsInterpreter i)
    {
        var ops = i.Operands;
        switch (ops.Peek())
        {
            case PsFile file:
                ops.Pop();
                ops.Push(file.IsOpen);
                break;
            case PsString s:
                var path = FullPath(NameOf(s));
                RequireRead(i, path);
                ops.Pop();
                var info = new FileInfo(path);
                if (!info.Exists)
                {
                    ops.Push(false);
                    break;
                }

                ops.Push((int)Math.Min(int.MaxValue, (info.Length + 1023) / 1024));
                ops.Push((int)Math.Min(int.MaxValue, info.Length));
                ops.Push(Seconds(info.LastAccessTimeUtc));
                ops.Push(Seconds(info.LastWriteTimeUtc));
                ops.Push(true);
                break;
            default:
                throw PsException.TypeCheck("status needs a file or a file name");
        }

        static int Seconds(DateTime time) => (int)Math.Clamp((time - DateTime.UnixEpoch).TotalSeconds, int.MinValue, int.MaxValue);
    }

    /// <summary>
    /// <c>template proc scratch filenameforall</c>: テンプレート（<c>*</c> <c>?</c> を含むファイル名。ディレクトリ部分は固定）に合う、
    /// 読み取りを許可したファイルの名前ごとに proc を呼ぶ。名前はテンプレートと同じ書き方（ディレクトリ部分も含む）。
    /// scratch より長い名前があれば rangecheck。
    /// </summary>
    private static void FilenameForAll(PsInterpreter i)
    {
        var ops = i.Operands;
        var scratch = ops.Peek<PsString>(0);
        var proc = ops.Peek<PsArray>(1);
        var template = NameOf(ops.Peek<PsString>(2));
        var directoryPart = Path.GetDirectoryName(template) ?? "";
        var pattern = Path.GetFileName(template);
        var directory = FullPath(directoryPart.Length == 0 ? "." : directoryPart);
        RequireRead(i, Path.Combine(directory, "x"));

        var names = Directory.Exists(directory) && pattern.Length > 0
            ? Directory.EnumerateFiles(directory, pattern)
                .Where(i.FileAccess.CanRead)
                .Order(StringComparer.Ordinal)
                .Select(p => directoryPart.Length == 0 ? Path.GetFileName(p) : Path.Combine(directoryPart, Path.GetFileName(p)))
                .Select(n => new PsString(Encoding.UTF8.GetBytes(n)))
                .ToArray()
            : [];
        if (names.Any(n => n.Length > scratch.Length))
        {
            throw PsException.RangeCheck("a file name is longer than the scratch string");
        }

        ops.Discard(3);
        i.Execution.Push(new ForallFrame(new PsArray([.. names]), proc));
    }
}
