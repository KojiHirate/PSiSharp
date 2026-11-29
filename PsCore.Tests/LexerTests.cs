using System.Text;
using PsCore.Engine;
using PsCore.Lexer;
using PsCore.Types;

namespace PsCore.Tests;

public class LexerTests
{
    private static PsObject Single(string source)
    {
        var objects = PsLexer.ParseAll(source);
        return Assert.Single(objects);
    }

    private static string Text(PsObject obj) => Assert.IsType<PsString>(obj).Text;

    [Theory]
    [InlineData("0", 0)]
    [InlineData("123", 123)]
    [InlineData("-98", -98)]
    [InlineData("+17", 17)]
    [InlineData("2147483647", int.MaxValue)]
    [InlineData("16#FF", 255)]
    [InlineData("8#777", 511)]
    [InlineData("2#1010", 10)]
    [InlineData("36#Z", 35)]
    [InlineData("16#FFFFFFFF", -1)]
    public void Integers(string source, int expected)
    {
        Assert.Equal(new PsInt(expected), Single(source));
    }

    [Theory]
    [InlineData("1.5", 1.5)]
    [InlineData("-.002", -0.002)]
    [InlineData("34.", 34.0)]
    [InlineData("1e3", 1000.0)]
    [InlineData("-1.5E-2", -0.015)]
    [InlineData("2147483648", 2147483648.0)]
    public void Reals(string source, double expected)
    {
        var real = Assert.IsType<PsReal>(Single(source));
        Assert.Equal(expected, real.Value, precision: 4);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("1a")]
    [InlineData("+")]
    [InlineData(".")]
    [InlineData("1e")]
    [InlineData("37#1")]
    [InlineData("16#G")]
    [InlineData("a.b-c*")]
    public void NonNumbersBecomeExecutableNames(string source)
    {
        var name = Assert.IsType<PsName>(Single(source));
        Assert.Equal(source, name.Name);
        Assert.True(name.IsExecutable);
    }

    [Fact]
    public void LiteralNames()
    {
        var name = Assert.IsType<PsName>(Single("/moveto"));
        Assert.Equal("moveto", name.Name);
        Assert.False(name.IsExecutable);

        var empty = Assert.IsType<PsName>(Single("/"));
        Assert.Equal("", empty.Name);
    }

    [Fact]
    public void DelimitersSplitTokensWithoutWhitespace()
    {
        var objects = PsLexer.ParseAll("/a(b)[1/c]<41>");
        Assert.Collection(objects,
            o => Assert.Equal(PsName.Literal("a"), o),
            o => Assert.Equal("b", Text(o)),
            o => Assert.Equal(PsName.Executable("["), o),
            o => Assert.Equal(new PsInt(1), o),
            o => Assert.Equal(PsName.Literal("c"), o),
            o => Assert.Equal(PsName.Executable("]"), o),
            o => Assert.Equal("A", Text(o)));
    }

    [Fact]
    public void DictionaryDelimiters()
    {
        var objects = PsLexer.ParseAll("<</a 1>>");
        Assert.Equal(
            [PsName.Executable("<<"), PsName.Literal("a"), new PsInt(1), PsName.Executable(">>")],
            objects);
    }

    [Fact]
    public void CommentsAreSkipped()
    {
        var objects = PsLexer.ParseAll("%!PS-Adobe-3.0\n1 % comment ( { \r\n2 %end");
        Assert.Equal([new PsInt(1), new PsInt(2)], objects);
    }

    [Fact]
    public void PercentInsideStringIsNotComment()
    {
        Assert.Equal("100%", Text(Single("(100%)")));
    }

    [Theory]
    [InlineData("(hello world)", "hello world")]
    [InlineData("()", "")]
    [InlineData("(a (nested (deep)) b)", "a (nested (deep)) b")]
    [InlineData(@"(\(unbalanced)", "(unbalanced")]
    [InlineData(@"(a\nb\tc\\d)", "a\nb\tc\\d")]
    [InlineData(@"(\r\b\f)", "\r\b\f")]
    [InlineData(@"(\101\60\0063)", "A0\u00063")]
    [InlineData(@"(\q)", "q")]
    [InlineData("(line\\\ncont)", "linecont")]
    [InlineData("(line\\\r\ncont)", "linecont")]
    [InlineData("(a\r\nb\rc)", "a\nb\nc")]
    public void Strings(string source, string expected)
    {
        Assert.Equal(expected, Text(Single(source)));
    }

    [Fact]
    public void OctalEscapeKeepsLowByte()
    {
        var s = Assert.IsType<PsString>(Single(@"(\777)"));
        Assert.Equal([0xFF], s.ToArray());
    }

    [Theory]
    [InlineData("<48656C6C6F>", "Hello")]
    [InlineData("<48 65 6c\n6c 6F>", "Hello")]
    [InlineData("<~9jqo^F*2M7/c~>", "Man sure.")]          // ASCII85 文字列（Level 2）
    [InlineData("<~ 9jqo^\nF*2M7/c ~>", "Man sure.")]        // 空白は無視
    [InlineData("<~z~>", "\0\0\0\0")]
    [InlineData("<~~>", "")]
    [InlineData("<>", "")]
    [InlineData("<901fa>", "\u0090\u001f ")]
    public void HexStrings(string source, string expected)
    {
        var s = Assert.IsType<PsString>(Single(source));
        Assert.Equal(Encoding.Latin1.GetBytes(expected), s.ToArray());
    }

    [Fact]
    public void ProcedureIsExecutableArrayWithUnevaluatedContents()
    {
        var proc = Assert.IsType<PsArray>(Single("{ 1 2 add { dup } /x }"));
        Assert.True(proc.IsExecutable);
        Assert.Equal(5, proc.Length);
        Assert.Equal(new PsInt(1), proc[0]);
        Assert.Equal(PsName.Executable("add"), proc[2]);

        var inner = Assert.IsType<PsArray>(proc[3]);
        Assert.True(inner.IsExecutable);
        Assert.Equal([PsName.Executable("dup")], inner.Items);

        Assert.Equal(PsName.Literal("x"), proc[4]);
    }

    [Fact]
    public void EmptyProcedure()
    {
        var proc = Assert.IsType<PsArray>(Single("{}"));
        Assert.True(proc.IsExecutable);
        Assert.Equal(0, proc.Length);
    }

    [Fact]
    public void LowLevelTokensExposeProcedureBrackets()
    {
        var kinds = PsLexer.Tokenize("{ 1 } //x").Select(t => t.Kind);
        Assert.Equal(
            [PsTokenKind.ProcBegin, PsTokenKind.Object, PsTokenKind.ProcEnd, PsTokenKind.ImmediateName],
            kinds);
    }

    [Fact]
    public void ImmediateNamesAreResolvedAtScanTime()
    {
        var objects = PsLexer.ParseAll("{ //x }", name => name.Name == "x" ? new PsInt(42) : throw PsException.Undefined(name.Name));
        var proc = Assert.IsType<PsArray>(Assert.Single(objects));
        Assert.Equal([new PsInt(42)], proc.Items);
    }

    [Theory]
    [InlineData("(abc")]
    [InlineData("(a(b)")]
    [InlineData(")")]
    [InlineData("<12")]
    [InlineData("<1G>")]
    [InlineData("<~abc")]          // 終わらない ASCII85 文字列
    [InlineData("<~ab{~>")]        // ASCII85 で使えない文字
    [InlineData(">")]
    [InlineData("{ 1 2")]
    [InlineData("}")]
    [InlineData("//x")]
    public void SyntaxErrors(string source)
    {
        var ex = Assert.Throws<PsException>(() => PsLexer.ParseAll(source));
        Assert.Equal("syntaxerror", ex.ErrorName);
    }
}
