using PsCore.Engine;

namespace PsCore.Tests;

/// <summary>
/// 二進トークン（PLRM 3.14）とバイナリオブジェクト列、printobject / writeobject。期待値は Ghostscript 10.07 で同じバイト列を読んだ・書いた結果。
/// </summary>
public class BinaryTokenTests
{
    /// <summary>バイトの並びを、ソースの文字列（1 バイト = 1 文字）にする。</summary>
    private static string B(params int[] bytes) => new(bytes.Select(b => (char)b).ToArray());

    private static int[] Entry(int type, int length, int value, int tag = 0) =>
        [type, tag, length >> 8 & 0xFF, length & 0xFF, value >> 24 & 0xFF, value >> 16 & 0xFF, value >> 8 & 0xFF, value & 0xFF];

    [Theory]
    [InlineData(new[] { 132, 0, 0, 1, 0 }, "256")]
    [InlineData(new[] { 133, 0, 1, 0, 0 }, "256")]
    [InlineData(new[] { 134, 0xFF, 0xFE }, "-2")]
    [InlineData(new[] { 135, 0xFE, 0xFF }, "-2")]
    [InlineData(new[] { 136, 0xFF }, "-1")]
    [InlineData(new[] { 137, 40, 1, 0x80 }, "1.5")]             // 16 ビット固定小数点、桁 8
    [InlineData(new[] { 137, 0, 0, 0, 0, 7 }, "7")]             // 桁 0 は整数
    [InlineData(new[] { 137, 128 + 40, 0x80, 1 }, "1.5")]       // 下位バイトが先
    [InlineData(new[] { 138, 0x3F, 0xC0, 0, 0 }, "1.5")]
    [InlineData(new[] { 139, 0, 0, 0xC0, 0x3F }, "1.5")]
    [InlineData(new[] { 140, 0, 0, 0xC0, 0x3F }, "1.5")]
    [InlineData(new[] { 141, 1 }, "true")]
    [InlineData(new[] { 142, 3, 'a', 'b', 'c' }, "(abc)")]
    [InlineData(new[] { 143, 0, 2, 'h', 'i' }, "(hi)")]
    [InlineData(new[] { 144, 2, 0, 'h', 'i' }, "(hi)")]
    [InlineData(new[] { 145, 1 }, "/add")]
    [InlineData(new[] { 149, 32, 0, 2, 0, 1, 0, 2 }, "[1 2]")]
    [InlineData(new[] { 149, 48 + 128, 1, 0, 0, 0, 0xC0, 0x3F }, "[1.5]")]
    public void SingleTokens(int[] bytes, string expected)
    {
        Assert.Equal(expected, Ps.Eval(B(bytes)));
    }

    [Fact]
    public void ExecutableSystemNameRuns()
    {
        Assert.Equal("5", Ps.Eval("2 3 " + B(146, 1)));                 // add
        Assert.Equal("{2 3 add}", Ps.Eval("{ 2 3 " + B(146, 1) + " }"));
    }

    [Fact]
    public void ObjectSequenceIsExecutedWhenRead()
    {
        // 最上位の 2 3 add がその場で実行される（名前の長さ 0xFFFF はシステム名の番号）
        var bos = B([128, 3, 0, 4 + 24, .. Entry(1, 0, 2), .. Entry(1, 0, 3), .. Entry(0x83, 0xFFFF, 1)]);
        Assert.Equal("5", Ps.Eval(bos));
        // token は実行せずに最上位の並びの実行可能配列を返す。プロシージャの中では要素になる
        Assert.Equal("{2 3 add}", Ps.Eval($"({bos}) token pop exch pop"));
        Assert.Equal("{{2 3 add}}", Ps.Eval("{ " + bos + " }"));
        Assert.Equal("5", Ps.Eval($"({bos}) cvx exec"));
    }

    [Fact]
    public void ObjectTypes()
    {
        // [ /abc (xy) true null mark 1.5 2.5 {1 2} //exch ]（Ghostscript で同じ結果）
        const int entries = 9, arrays = entries * 8, text = arrays + 16;
        var bos = B([
            128, 9, 0, 4 + entries * 8 + 16 + 5,
            .. Entry(0x03, 3, text), .. Entry(0x05, 2, text + 3), .. Entry(0x04, 0, 1), .. Entry(0x00, 0, 0), .. Entry(0x0A, 0, 0),
            .. Entry(0x02, 1, 3), .. Entry(0x02, 0, 0x40200000), .. Entry(0x89, 2, arrays), .. Entry(0x06, 0xFFFF, 62),
            .. Entry(1, 0, 1), .. Entry(1, 0, 2), 'a', 'b', 'c', 'x', 'y']);
        Assert.Equal("/abc (xy) true null -mark- 1.5 {1 2} 2.5", Ps.Eval(bos));
    }

    [Fact]
    public void LowOrderAndExtendedHeaders()
    {
        static int[] Low(int type, int length, int value) =>
            [type, 0, length & 0xFF, length >> 8 & 0xFF, value & 0xFF, value >> 8 & 0xFF, value >> 16 & 0xFF, value >> 24 & 0xFF];
        Assert.Equal("7 8", Ps.Eval(B([129, 2, 4 + 16, 0, .. Low(1, 0, 7), .. Low(1, 0, 8)])));
        // 最上位の数が 0 の見出しは 8 バイト（最上位の数 16 ビット、全体の長さ 32 ビット）
        Assert.Equal("7 8", Ps.Eval(B([128, 0, 0, 2, 0, 0, 0, 8 + 16, .. Entry(1, 0, 7), .. Entry(1, 0, 8)])));
    }

    [Fact]
    public void FileTokenReadsExactlyOneBinaryToken()
    {
        // 二進トークンは長さで終わるので、後ろの空白は残る
        // 手続きの中で、二進トークンを読んだ直後の 1 バイトを読む（exec の後の空白 1 文字はトークンの区切り）
        Assert.Equal("5 ( )", Ps.Eval("{ currentfile token pop currentfile 1 string readstring pop } exec " + B(136, 5) + " "));
        Assert.Equal("(ab) true", Ps.Eval("currentfile token " + B(142, 2, 'a', 'b') + "\n"));
    }

    [Theory]
    [InlineData(new[] { 150 }, "syntaxerror")]
    [InlineData(new[] { 132, 0, 0 }, "syntaxerror")]                       // 途中で終わる
    [InlineData(new[] { 145, 240 }, "undefined")]                           // 割り当ての無い番号
    [InlineData(new[] { 147, 1 }, "undefined")]                             // ユーザー名（defineusername は無い）
    [InlineData(new[] { 137, 60, 0, 0 }, "syntaxerror")]                    // 表し方が不正
    [InlineData(new[] { 128, 1, 0, 12, 0x09, 0, 0, 5, 0, 0, 0, 0 }, "syntaxerror")]   // 配列の要素が列の外
    public void Errors(int[] bytes, string error)
    {
        Ps.Error(B(bytes), error);
    }

    // ---- 書き出し ----

    // Ghostscript の printobject が書いたバイト列（1 setobjectformat [1 (ab) /nm 2.5 true null {3 add} [4]] 7 printobject 2 setobjectformat 42 0 printobject）
    private const string GhostscriptBytes =
        "80 01 00 6B 09 07 00 08 00 00 00 08 01 00 00 00 00 00 00 01 05 00 00 02 00 00 00 60 03 00 00 02 00 00 00 62 " +
        "02 00 00 00 40 20 00 00 04 00 00 00 00 00 00 01 00 00 00 00 00 00 00 00 89 00 00 02 00 00 00 48 09 00 00 01 " +
        "00 00 00 58 01 00 00 00 00 00 00 03 83 00 00 03 00 00 00 64 01 00 00 00 00 00 00 04 61 62 6E 6D 61 64 64 " +
        "81 01 0C 00 01 00 00 00 2A 00 00 00";

    [Fact]
    public void PrintObjectMatchesGhostscript()
    {
        using var output = new StringWriter();
        using var interp = new PsInterpreter { Output = output };
        interp.Execute("1 setobjectformat [1 (ab) /nm 2.5 true null {3 add} [4]] 7 printobject 2 setobjectformat 42 0 printobject currentobjectformat");
        var bytes = System.Text.Encoding.Latin1.GetBytes(output.ToString());
        Assert.Equal(GhostscriptBytes, string.Join(" ", bytes.Select(b => b.ToString("X2"))));
        Assert.Equal("2", Ps.Format(interp));
    }

    [Fact]
    public void WriteObjectRoundTrips()
    {
        // 書いたものを token で読み戻す（最上位の並びの実行可能配列の中に 1 つ）
        Assert.Equal("{[1 (ab) /nm 2.5 true null {3 add} [4]]}",
            Ps.Eval("/s 200 string def /f s /NullEncode filter def 3 setobjectformat f [1 (ab) /nm 2.5 true null {3 add} [4]] 0 writeobject f closefile s token pop exch pop"));
        Assert.Equal("[-mark- 1.5]", Ps.Eval("/s 100 string def /f s /NullEncode filter def 4 setobjectformat f 2 array dup 0 mark put dup 1 1.5 put 0 writeobject f closefile s token pop exch pop 0 get"));
    }

    [Theory]
    [InlineData("1 0 printobject", "undefined", "printobject")]                       // 既定の形式 0 では使えない（Ghostscript と同じ）
    [InlineData("1 setobjectformat 1 dict 0 printobject", "typecheck", "printobject")]
    [InlineData("1 setobjectformat 1 256 printobject", "rangecheck", "printobject")]
    [InlineData("1 setobjectformat 1 (a) printobject", "typecheck", "printobject")]
    [InlineData("1 setobjectformat /a 1 array def a 0 a put a 0 printobject", "limitcheck", "printobject")]
    [InlineData("5 setobjectformat", "rangecheck", "setobjectformat")]
    public void WriteErrors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }
}
