using PsCore.Types;

namespace PsCore.Tests;

/// <summary>実行スタックの内容: <c>$error</c> の estack、execstack、countexecstack。</summary>
public class ExecStackTests
{
    private static string[] Estack(string source)
    {
        var interp = Ps.Run(source);
        Assert.True(interp.ErrorInfo.TryGet("estack", out var estack));
        return ((PsArray)estack).Items.Select(o => o.ToString()).ToArray();
    }

    [Fact]
    public void ErrorRecordsExecutionStack()
    {
        var entries = Estack("/p { 1 nosuch 2 3 } def { p } stopped pop pop");
        Assert.Equal("-file-", entries[0]);                       // 実行中のソース
        Assert.Contains("--%stopped_push--", entries);              // stopped のコンテキスト
        Assert.Contains("{2 3}", entries);                          // プロシージャはまだ実行していない残り
    }

    [Fact]
    public void LoopsAppearAsInternalOperators()
    {
        Assert.Contains("--%repeat_continue--", Estack("{ 3 { nosuch } repeat } stopped pop"));
        Assert.Contains("--%for_continue--", Estack("{ 1 1 3 { nosuch } for } stopped pop pop"));
        Assert.Contains("--%forall_continue--", Estack("{ [1 2] { nosuch } forall } stopped pop pop"));
    }

    [Fact]
    public void EstackIsRecordedOnlyByDefaultHandler()
    {
        Assert.Equal("true", Ps.Eval("{ nosuch } stopped pop $error /estack known"));
    }

    [Theory]
    [InlineData("countexecstack", "1")]                        // ソースだけ
    [InlineData("{ countexecstack 0 pop } exec", "2")]
    [InlineData("10 array execstack length", "1")]
    [InlineData("10 array execstack 0 get type", "filetype")]
    [InlineData("{ 10 array execstack 1 get 0 pop } exec length", "4")]   // 残りの {1 get 0 pop}
    [InlineData("1 { countexecstack } repeat", "3")]           // ソース + repeat のループ（プロシージャ + 内部オペレータ）
    public void ExecstackOperators(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Theory]
    [InlineData("0 array execstack", "rangecheck", "execstack")]
    [InlineData("5 execstack", "typecheck", "execstack")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }
}
