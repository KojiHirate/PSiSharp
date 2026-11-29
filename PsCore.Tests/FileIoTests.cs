using System.Text;
using PsCore.Engine;

namespace PsCore.Tests;

/// <summary>ディスク上のファイル（file run deletefile renamefile status filenameforall）、書き込み、%stdout など、許可の仕組み。</summary>
public sealed class FileIoTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "psisharp-file-" + Guid.NewGuid().ToString("N"));
    private readonly string readable;
    private readonly string writable;
    private readonly string outside;

    public FileIoTests()
    {
        readable = Directory.CreateDirectory(Path.Combine(root, "read")).FullName;
        writable = Directory.CreateDirectory(Path.Combine(root, "write")).FullName;
        outside = Directory.CreateDirectory(Path.Combine(root, "readable-not")).FullName;   // 名前の前方が一致しても別のディレクトリ
    }

    private readonly List<PsInterpreter> interpreters = [];

    public void Dispose()
    {
        foreach (var interp in interpreters)
        {
            interp.Dispose();   // 開いたままのファイルを閉じる
        }

        Directory.Delete(root, recursive: true);
    }

    // PostScript の文字列に書けるパス（/ 区切り）
    private static string Ps(string path) => path.Replace('\\', '/');

    private PsInterpreter Interp(bool allow = true)
    {
        var interp = new PsInterpreter();
        interpreters.Add(interp);
        if (allow)
        {
            interp.FileAccess = new FileAccessPolicy([readable], [writable]);
        }

        return interp;
    }

    private string Eval(string source, PsInterpreter? interp = null)
    {
        interp ??= Interp();
        interp.Execute(source);
        return Tests.Ps.Format(interp);
    }

    private string Error(string source, PsInterpreter? interp = null)
    {
        interp ??= Interp();
        return Assert.Throws<PsException>(() => interp.Execute(source)).ErrorName;
    }

    private string In(string dir, string name) => Ps(Path.Combine(dir, name));

    [Fact]
    public void DeniedByDefault()
    {
        File.WriteAllText(Path.Combine(readable, "a.txt"), "data");
        var path = In(readable, "a.txt");
        Assert.Equal("invalidfileaccess", Error($"({path}) (r) file", Interp(allow: false)));
        Assert.Equal("invalidfileaccess", Error($"({path}) run", Interp(allow: false)));
        Assert.Equal("invalidfileaccess", Error($"({path}) status", Interp(allow: false)));
        Assert.Equal("invalidfileaccess", Error($"({path}) deletefile", Interp(allow: false)));
        Assert.True(File.Exists(Path.Combine(readable, "a.txt")));
    }

    [Fact]
    public void ReadPermissionIsLimitedToDirectories()
    {
        File.WriteAllText(Path.Combine(readable, "a.txt"), "data");
        File.WriteAllText(Path.Combine(outside, "b.txt"), "secret");
        Assert.Equal("(data)", Eval($"({In(readable, "a.txt")}) (r) file 10 string readstring pop"));
        Assert.Equal("invalidfileaccess", Error($"({In(outside, "b.txt")}) (r) file"));
        Assert.Equal("invalidfileaccess", Error($"({In(readable, "../readable-not/b.txt")}) (r) file"));   // .. で外に出られない
        Assert.Equal("invalidfileaccess", Error($"({In(readable, "c.txt")}) (w) file"));                   // 読み取りだけ許可
    }

    [Fact]
    public void WriteAndAppend()
    {
        var path = In(writable, "out.txt");
        Eval($"({path}) (w) file dup (Hello) writestring dup 44 write dup ( ) writestring dup <414243> writehexstring closefile");
        Assert.Equal("Hello, 414243", File.ReadAllText(Path.Combine(writable, "out.txt")));
        Eval($"({path}) (a) file dup (!) writestring closefile");
        Assert.Equal("Hello, 414243!", File.ReadAllText(Path.Combine(writable, "out.txt")));
        Assert.Equal("(Hello, 414243!)", Eval($"({path}) (r) file 100 string readstring pop"));   // 書き込みの許可は読み取りも含む
    }

    [Fact]
    public void ReadlineAndPositions()
    {
        File.WriteAllBytes(Path.Combine(readable, "lines.txt"), Encoding.ASCII.GetBytes("one\r\ntwo\nthree"));
        var path = In(readable, "lines.txt");
        Assert.Equal("(one) true (two) true (three) false", Eval($"/f ({path}) (r) file def f 10 string readline f 10 string readline f 10 string readline"));
        Assert.Equal("rangecheck", Error($"({path}) (r) file 2 string readline"));
        Assert.Equal("14 5 (two)", Eval($"/f ({path}) (r) file def f bytesavailable f 5 setfileposition f fileposition f 3 string readstring pop"));
    }

    [Fact]
    public void RunExecutesFile()
    {
        File.WriteAllText(Path.Combine(readable, "lib.ps"), "/square { dup mul } def 7 square");
        Assert.Equal("49 9", Eval($"({In(readable, "lib.ps")}) run 3 square"));
    }

    [Fact]
    public void TokenFromDiskFile()
    {
        File.WriteAllText(Path.Combine(readable, "data.ps"), "1 (two) /three");
        Assert.Equal("[1 (two) /three]", Eval($"/f ({In(readable, "data.ps")}) (r) file def [ {{ f token not {{ exit }} if }} loop ]"));
    }

    [Fact]
    public void DeleteRenameStatus()
    {
        File.WriteAllText(Path.Combine(writable, "x.txt"), "12345");
        var x = In(writable, "x.txt");
        var y = In(writable, "y.txt");
        Assert.Equal("1 5 true", Eval($"({x}) status 4 1 roll pop pop exch"));
        Eval($"({x}) ({y}) renamefile");
        Assert.True(File.Exists(Path.Combine(writable, "y.txt")));
        Assert.Equal("false", Eval($"({x}) status"));
        Eval($"({y}) deletefile");
        Assert.False(File.Exists(Path.Combine(writable, "y.txt")));
        Assert.Equal("undefinedfilename", Error($"({y}) deletefile"));
        Assert.Equal("undefinedfilename", Error($"({y}) (r) file"));
        Assert.Equal("true false", Eval($"({In(writable, "z.txt")}) (w) file dup status exch closefile ({In(writable, "z.txt")}) (r) file dup closefile status"));
    }

    [Fact]
    public void FilenameForAll()
    {
        File.WriteAllText(Path.Combine(readable, "a.ps"), "");
        File.WriteAllText(Path.Combine(readable, "b.ps"), "");
        File.WriteAllText(Path.Combine(readable, "c.txt"), "");
        var template = In(readable, "*.ps");
        var expected = $"[({In(readable, "a.ps")}) ({In(readable, "b.ps")})]".Replace('/', Path.DirectorySeparatorChar);
        Assert.Equal(expected.Replace(Path.DirectorySeparatorChar, '/'), Eval($"[ ({template}) {{ dup length string copy }} 256 string filenameforall ]").Replace('\\', '/'));
        Assert.Equal("rangecheck", Error($"({template}) {{ }} 3 string filenameforall"));
    }

    [Fact]
    public void StandardFilesAreAlwaysAvailable()
    {
        var output = new StringWriter();
        var errors = new StringWriter();
        var interp = Interp(allow: false);
        interp.Output = output;
        interp.ErrorOutput = errors;
        interp.StandardInput = new MemoryStream(Encoding.ASCII.GetBytes("input line\nrest"));
        Assert.Equal("(input line) true", Eval("(%stdout) (w) file dup (out) writestring flushfile (%stderr) (w) file (err) writestring (%stdin) (r) file 20 string readline", interp));
        Assert.Equal("out", output.ToString());
        Assert.Equal("err", errors.ToString());
    }

    [Fact]
    public void StdoutSharesOutputEncoding()
    {
        var output = new StringWriter();
        var interp = new PsInterpreter { Output = output, OutputEncoding = Encoding.UTF8 };
        interp.Execute("(%stdout) (w) file dup <E3> writestring dup <8182> writestring closefile (x) print");
        Assert.Equal("あx", output.ToString());   // 書き込みの境目で分かれた UTF-8 も 1 文字になる
    }

    [Theory]
    [InlineData("(%stdout) (r) file", "invalidfileaccess")]
    [InlineData("(%stdin) (w) file", "invalidfileaccess")]
    [InlineData("(%nosuchdevice) (r) file", "undefinedfilename")]
    [InlineData("(x) (rw) file", "invalidfileaccess")]
    [InlineData("(abc) 0 () /SubFileDecode filter (x) writestring", "invalidaccess")]
    [InlineData("(%stdout) (w) file 10 string readstring", "invalidaccess")]
    [InlineData("(%stdout) (w) file dup closefile (x) writestring", "ioerror")]
    [InlineData("(abc) 0 () /SubFileDecode filter fileposition", "ioerror")]
    public void Errors(string source, string error)
    {
        Assert.Equal(error, Error(source, Interp(allow: false)));
    }

    [Fact]
    public void ProcedureAsFilterDataSource()
    {
        // データソースのプロシージャは呼ばれるたびに文字列を返す（空文字列で終わり）
        Assert.Equal("(ABC)", Eval("/n 0 def { /n n 1 add def n 1 eq { (4142) } { (43>) } ifelse } /ASCIIHexDecode filter 10 string readstring pop", Interp(allow: false)));
        Assert.Equal("(abcabc)", Eval("/n 0 def { /n n 1 add def n 3 lt { (abc) } { () } ifelse } 0 () /SubFileDecode filter 10 string readstring pop", Interp(allow: false)));
        Assert.Equal("typecheck", Error("{ 5 } /ASCIIHexDecode filter read", Interp(allow: false)));
    }

    [Fact]
    public void CliAllowsFileAccessWithOptions()
    {
        File.WriteAllText(Path.Combine(readable, "lib.ps"), "/sq { dup mul } def");
        var input = Path.Combine(writable, "main.ps");
        File.WriteAllText(input, $"({In(readable, "lib.ps")}) run 6 sq = ({In(writable, "made.txt")}) (w) file dup (ok) writestring closefile");
        var png = Path.Combine(writable, "out.png");

        var denied = new StringWriter();
        Assert.Equal(PsCli.Converter.ExitPostScriptError, PsCli.Converter.Run([input, png], new StringWriter(), denied));
        Assert.Contains("invalidfileaccess", denied.ToString());

        var stdout = new StringWriter();
        Assert.Equal(PsCli.Converter.ExitOk, PsCli.Converter.Run([input, png, "--allow-file-read", readable, "--allow-file-write", writable], stdout, new StringWriter()));
        Assert.StartsWith("36", stdout.ToString());
        Assert.Equal("ok", File.ReadAllText(Path.Combine(writable, "made.txt")));

        var usage = new StringWriter();
        Assert.Equal(PsCli.Converter.ExitUsage, PsCli.Converter.Run([input, png, "--allow-file-read", Path.Combine(root, "missing")], new StringWriter(), usage));
        Assert.Contains("does not exist", usage.ToString());
    }

    [Fact]
    public void PolicyMatchesWholeDirectoryNames()
    {
        var policy = new FileAccessPolicy([readable], []);
        Assert.True(policy.CanRead(Path.Combine(readable, "x")));
        Assert.True(policy.CanRead(Path.Combine(readable, "sub", "x")));
        Assert.False(policy.CanRead(Path.Combine(outside, "x")));
        Assert.False(policy.CanWrite(Path.Combine(readable, "x")));
        Assert.False(FileAccessPolicy.DenyAll.CanRead(Path.Combine(readable, "x")));
    }
}
