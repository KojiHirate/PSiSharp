using System.Text;
using PsCore.Engine;

namespace PsCore.Tests;

/// <summary>出力系オペレータ: print = == =only ==only stack pstack flush。</summary>
public class OutputTests
{
    private static (string Output, PsInterpreter Interp) RunWithOutput(string source, Encoding? encoding = null)
    {
        var output = new StringWriter { NewLine = "\n" };
        var interp = new PsInterpreter { Output = output };
        if (encoding is not null)
        {
            interp.OutputEncoding = encoding;
        }

        interp.Execute(source);
        return (output.ToString(), interp);
    }

    private static string Out(string source) => RunWithOutput(source).Output;

    [Fact]
    public void PrintWritesStringWithoutNewline()
    {
        Assert.Equal("Hello, world", Out("(Hello, ) print (world) print"));
        Assert.Equal("a\nb", Out("(a\\nb) print"));
    }

    [Theory]
    [InlineData("42 =", "42\n")]
    [InlineData("-3.5 =", "-3.5\n")]
    [InlineData("2.0 =", "2.0\n")]
    [InlineData("true =", "true\n")]
    [InlineData("(abc) =", "abc\n")]
    [InlineData("/name =", "name\n")]
    [InlineData("/add load =", "add\n")]
    [InlineData("[1 2] =", "--nostringval--\n")]
    [InlineData("1 dict =", "--nostringval--\n")]
    [InlineData("null =", "--nostringval--\n")]
    public void EqualsWritesCvsText(string source, string expected)
    {
        Assert.Equal(expected, Out(source));
    }

    [Theory]
    [InlineData("42 ==", "42")]
    [InlineData("1.5 ==", "1.5")]
    [InlineData("false ==", "false")]
    [InlineData("(abc) ==", "(abc)")]
    [InlineData("(a\\(b\\)c\\\\) ==", "(a\\(b\\)c\\\\)")]
    [InlineData("(tab\\there\\n) ==", "(tab\\there\\n)")]
    [InlineData("<00FF82A0> ==", "(\\000\\377\\202\\240)")]
    [InlineData("/lit ==", "/lit")]
    [InlineData("/exe cvx ==", "exe")]
    [InlineData("[1 /a (s) [2]] ==", "[1 /a (s) [2]]")]
    [InlineData("{ 1 add dup } ==", "{1 add dup}")]
    [InlineData("/add load ==", "--add--")]
    [InlineData("3 dict ==", "-dict-")]
    [InlineData("mark ==", "-mark-")]
    [InlineData("null ==", "null")]
    [InlineData("save ==", "-save-")]
    [InlineData("/Helvetica findfont ==", "-dict-")]
    public void EqualsEqualsWritesSyntax(string source, string expected)
    {
        Assert.Equal(expected + "\n", Out(source));
    }

    [Fact]
    public void SelfContainingArrayTerminates()
    {
        var output = Out("/a 1 array def a 0 a put a ==");
        Assert.StartsWith("[[[[", output);
        Assert.Contains("...", output);
    }

    [Fact]
    public void OnlyFormsWriteWithoutNewline()
    {
        Assert.Equal("x=(s)/n", Out("(x=) =only (s) ==only /n ==only"));
    }

    [Fact]
    public void StackAndPstackWriteTopFirstAndKeepStack()
    {
        var (output, interp) = RunWithOutput("1 (two) /three [4] stack (---) = pstack");
        Assert.Equal("--nostringval--\nthree\ntwo\n1\n---\n[4]\n/three\n(two)\n1\n", output);
        Assert.Equal("1 (two) /three [1]".Length, "1 (two) /three [1]".Length);
        Assert.Equal(4, interp.Operands.Count);
        interp.Dispose();
    }

    [Fact]
    public void EmptyStackWritesNothing()
    {
        Assert.Equal("", Out("stack pstack flush"));
    }

    [Fact]
    public void OutputEncodingDecodesStringBytes()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        // 「あ」: Shift_JIS 82A0 / UTF-8 E3 81 82
        Assert.Equal("あ\n", RunWithOutput("<82A0> =", Encoding.GetEncoding(932)).Output);
        Assert.Equal("あ", RunWithOutput("<E38182> print", Encoding.UTF8).Output);

        // 既定は Latin-1（1 バイト 1 文字）
        Assert.Equal("é", Out("<E9> print"));
    }

    [Fact]
    public void FlushFlushesWriter()
    {
        var inner = new MemoryStream();
        using var writer = new StreamWriter(inner) { AutoFlush = false };
        using var interp = new PsInterpreter { Output = writer };
        interp.Execute("(abc) print");
        Assert.Equal(0, inner.Length);
        interp.Execute("flush");
        Assert.Equal(3, inner.Length);
    }

    [Fact]
    public void CliWritesToStdout()
    {
        var dir = Path.Combine(Path.GetTempPath(), "psisharp-output-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var input = Path.Combine(dir, "in.ps");
            File.WriteAllText(input, "(result: ) print 3 4 add = [1 2] ==");
            var stdout = new StringWriter();
            var exit = PsCli.Converter.Run([input, Path.Combine(dir, "out.png")], stdout, new StringWriter());
            Assert.Equal(0, exit);
            Assert.StartsWith("result: 7\n[1 2]\n", stdout.ToString().Replace("\r\n", "\n"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("shift_jis", 932)]
    [InlineData("SJIS", 932)]
    [InlineData("cp932", 932)]
    [InlineData("932", 932)]
    [InlineData("euc-jp", 51932)]
    [InlineData("utf-8", 65001)]
    [InlineData("utf8", 65001)]
    [InlineData("utf-16be", 1201)]
    [InlineData("latin1", 28591)]
    public void CliOutputEncodingNames(string name, int codePage)
    {
        var options = PsCli.CliOptions.Parse(["in.ps", "out.png", "--output-encoding", name]);
        Assert.Equal(codePage, options.OutputEncoding!.CodePage);
        Assert.Equal(codePage, PsCli.CliOptions.Parse(["in.ps", "out.png", $"--output-encoding={name}"]).OutputEncoding!.CodePage);
        Assert.Null(PsCli.CliOptions.Parse(["in.ps", "out.png"]).OutputEncoding);
    }

    [Fact]
    public void CliRejectsUnknownOutputEncoding()
    {
        var stderr = new StringWriter();
        var exit = PsCli.Converter.Run(["in.ps", "out.png", "--output-encoding", "no-such-encoding"], new StringWriter(), stderr);
        Assert.Equal(PsCli.Converter.ExitUsage, exit);
        Assert.Contains("unknown encoding 'no-such-encoding'", stderr.ToString());
    }

    [Theory]
    [InlineData("shift_jis", "<82A0 82A2> print (\\202\\244) =")]   // Shift_JIS の「あい」「う」
    [InlineData("utf-8", "<E38182 E38184> print (\\343\\201\\206) =")]
    [InlineData("euc-jp", "<A4A2 A4A4> print (\\244\\246) =")]
    public void CliWritesJapaneseWithOutputEncoding(string encoding, string program)
    {
        var dir = Path.Combine(Path.GetTempPath(), "psisharp-output-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var input = Path.Combine(dir, "in.ps");
            File.WriteAllText(input, program);
            var stdout = new StringWriter();
            var exit = PsCli.Converter.Run([input, Path.Combine(dir, "out.png"), "--output-encoding", encoding], stdout, new StringWriter());
            Assert.Equal(0, exit);
            Assert.StartsWith("あいう\n", stdout.ToString().Replace("\r\n", "\n"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("5 print", "typecheck", "print")]
    [InlineData("print", "stackunderflow", "print")]
    [InlineData("=", "stackunderflow", "=")]
    [InlineData("==", "stackunderflow", "==")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }
}
