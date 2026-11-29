namespace PsCore.Tests;

public class MathOpsTests
{
    [Theory]
    [InlineData("3 4 add", "7")]
    [InlineData("3 4.5 add", "7.5")]
    [InlineData("2147483647 1 add", "2147483648.0")]
    [InlineData("10 3 sub", "7")]
    [InlineData("-2147483648 1 sub", "-2147483649.0")]
    [InlineData("6 7 mul", "42")]
    [InlineData("65536 65536 mul", "4294967296.0")]
    [InlineData("10 4 div", "2.5")]
    [InlineData("10 2 div", "5.0")]
    [InlineData("7 2 idiv", "3")]
    [InlineData("-7 2 idiv", "-3")]
    [InlineData("7 3 mod", "1")]
    [InlineData("-7 3 mod", "-1")]
    [InlineData("7 -3 mod", "1")]
    [InlineData("-5 abs", "5")]
    [InlineData("-2.5 abs", "2.5")]
    [InlineData("5 neg", "-5")]
    [InlineData("1.5 neg", "-1.5")]
    [InlineData("-2147483648 neg", "2147483648.0")]
    [InlineData("16 sqrt", "4.0")]
    public void Arithmetic(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Theory]
    [InlineData("30 sin", 0.5)]
    [InlineData("90 sin", 1.0)]
    [InlineData("180 sin", 0.0)]
    [InlineData("-90 sin", -1.0)]
    [InlineData("60 cos", 0.5)]
    [InlineData("90 cos", 0.0)]
    [InlineData("180 cos", -1.0)]
    [InlineData("1 1 atan", 45.0)]
    [InlineData("0 1 atan", 0.0)]
    [InlineData("1 0 atan", 90.0)]
    [InlineData("0 -1 atan", 180.0)]
    [InlineData("-1 -1 atan", 225.0)]
    [InlineData("-1 0 atan", 270.0)]
    [InlineData("2 sqrt", 1.41421356)]
    public void TrigonometryUsesDegrees(string source, double expected)
    {
        Assert.Equal(expected, Ps.EvalNumber(source), precision: 4);
    }

    [Theory]
    [InlineData("1 0 div", "undefinedresult", "div")]
    [InlineData("1 0 idiv", "undefinedresult", "idiv")]
    [InlineData("1 0 mod", "undefinedresult", "mod")]
    [InlineData("1.5 2 idiv", "typecheck", "idiv")]
    [InlineData("-1 sqrt", "rangecheck", "sqrt")]
    [InlineData("0 0 atan", "undefinedresult", "atan")]
    [InlineData("(a) 1 add", "typecheck", "add")]
    [InlineData("1 add", "stackunderflow", "add")]
    [InlineData("(a) neg", "typecheck", "neg")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }

    [Fact]
    public void RandIsDeterministicAfterSrand()
    {
        Assert.Equal("true", Ps.Eval("42 srand rand 42 srand rand eq"));
        Assert.Equal("false", Ps.Eval("rand rand eq"));
    }

    [Fact]
    public void RandStaysInRange()
    {
        var interp = Ps.Run("7 srand 1000 { rand } repeat");
        Assert.Equal(1000, interp.Operands.Count);
        Assert.All(interp.Operands, o =>
        {
            var v = Assert.IsType<PsCore.Types.PsInt>(o).Value;
            Assert.InRange(v, 0, int.MaxValue - 1);
        });
    }
}

public class RelationalOpsTests
{
    [Theory]
    [InlineData("1 1 eq", "true")]
    [InlineData("1 1.0 eq", "true")]
    [InlineData("1 2 eq", "false")]
    [InlineData("(abc) (abc) eq", "true")]
    [InlineData("/abc (abc) eq", "true")]
    [InlineData("/abc /abd eq", "false")]
    [InlineData("[1] [1] eq", "false")]
    [InlineData("[1] dup eq", "true")]
    [InlineData("true true eq", "true")]
    [InlineData("1 2 ne", "true")]
    [InlineData("(a) (a) ne", "false")]
    [InlineData("2 1 gt", "true")]
    [InlineData("1 1 gt", "false")]
    [InlineData("1 1 ge", "true")]
    [InlineData("1 2.5 lt", "true")]
    [InlineData("2 2 le", "true")]
    [InlineData("3 2 le", "false")]
    [InlineData("(abc) (abd) lt", "true")]
    [InlineData("(b) (abc) gt", "true")]
    [InlineData("(ab) (abc) lt", "true")]
    [InlineData("true false and", "false")]
    [InlineData("true false or", "true")]
    [InlineData("true true xor", "false")]
    [InlineData("true not", "false")]
    [InlineData("12 10 and", "8")]
    [InlineData("12 10 or", "14")]
    [InlineData("12 10 xor", "6")]
    [InlineData("0 not", "-1")]
    [InlineData("true false", "true false")]
    public void Operations(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Theory]
    [InlineData("1 (a) lt", "typecheck", "lt")]
    [InlineData("1 true and", "typecheck", "and")]
    [InlineData("(a) not", "typecheck", "not")]
    [InlineData("1 eq", "stackunderflow", "eq")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }
}
