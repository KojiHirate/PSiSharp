namespace PsCore.Tests;

/// <summary><c>file token</c>（ファイルから 1 オブジェクトずつ読む）。</summary>
public class TokenFileTests
{
    // 文字列を読むファイル（SubFileDecode で EOD を設けない）
    private static string File(string content) => $"/f ({content}) 0 () /SubFileDecode filter def ";

    // ファイルのトークンを読み尽くして配列にする
    private const string ReadAll = "[ { f token not { exit } if } loop ]";

    [Theory]
    [InlineData("1 2.5 /abc def", "[1 2.5 /abc def]")]
    [InlineData("\\(str\\) <414243> <~9jqo^~>", "[(str) (ABC) (Man )]")]
    [InlineData("/a/b//true", "[/a /b --true--]")]                                       // 区切り文字の / で切れる。//name は解決される
    [InlineData("  % comment\n 7 % more\n", "[7]")]
    [InlineData("<< /k 1 >>", "[<< /k 1 >>]")]
    [InlineData("", "[]")]
    public void ReadsTokensInOrder(string content, string expected)
    {
        Assert.Equal(expected, Ps.Eval(File(content) + ReadAll));
    }

    [Fact]
    public void ProcedureIsOneToken()
    {
        Assert.Equal("{3 {4 5} (}) 6} true", Ps.Eval(File("{3 {4 5} \\(}\\) % } in comment\n 6} 7") + "f token f token pop pop"));
        Assert.Equal("arraytype true", Ps.Eval(File("{1 2}") + "f token exch type exch"));
    }

    [Fact]
    public void ConsumesOneWhitespaceAfterNameOrNumber()
    {
        // 「12 」の空白 1 文字まで読み、その後の readstring は次の文字から
        Assert.Equal("12 (ab)", Ps.Eval(File("12 ab") + "f token pop f 2 string readstring pop"));
        Assert.Equal("12 ( ab)", Ps.Eval(File("12  ab") + "f token pop f 3 string readstring pop"));
        // 区切り文字は消費しない
        Assert.Equal("/x ((s))", Ps.Eval(File("/x(s)") + "f token pop f 3 string readstring pop"));
    }

    [Fact]
    public void FromCurrentFile()
    {
        Assert.Equal("123", Ps.Eval("currentfile token 123 pop"));
        Assert.Equal("{1 add}", Ps.Eval("currentfile token { 1 add } pop"));
    }

    [Fact]
    public void EndOfFileClosesFile()
    {
        Assert.Equal("false", Ps.Eval(File("   ") + "f token"));
        Ps.Error(File("") + "f token pop f read", "ioerror", "read");
    }

    [Theory]
    [InlineData("\\(abc", "syntaxerror")]
    [InlineData("{1 2", "syntaxerror")]
    [InlineData("<41", "syntaxerror")]
    public void Errors(string content, string error)
    {
        Ps.Error(File(content) + "f token", error, "token");
    }
}
