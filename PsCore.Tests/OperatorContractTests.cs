using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Tests;

/// <summary>
/// すべての組み込みオペレータが守るべき約束事を、systemdict を列挙して一括で検証する（新しいオペレータも自動的に対象になる）。
/// <list type="number">
/// <item>オペランドが宣言数（<see cref="PsOperator.MinOperands"/>）に満たなければ、型にかかわらず stackunderflow。</item>
/// <item>宣言数ちょうどあれば（型が不正でも）stackunderflow にはならない（宣言数が大きすぎないこと）。</item>
/// <item>エラーになったときはオペランドスタックを変更しない。</item>
/// </list>
/// 型の合わないオペランドとしてマーク（どのオペレータにとっても有効な値にならない）を使う。
/// </summary>
public class OperatorContractTests
{
    public static TheoryData<string> OperatorsWithOperands()
    {
        using var interp = new PsInterpreter();
        var data = new TheoryData<string>();
        foreach (var (_, value) in interp.Dictionaries.SystemDict.Entries)
        {
            if (value is PsOperator { MinOperands: > 0 } op)
            {
                data.Add(op.Name);
            }
        }

        return data;
    }

    private static PsOperator Lookup(PsInterpreter interp, string name) =>
        Assert.IsType<PsOperator>(interp.Dictionaries.SystemDict.TryGet(name, out var v) ? v : null);

    [Fact]
    public void EveryOperatorDeclaresItsOperandCount()
    {
        // 代表的なオペレータの宣言数が PLRM の最少形式と一致していること（宣言漏れ・誤りの検出）
        using var interp = new PsInterpreter();
        var expected = new Dictionary<string, int>
        {
            ["pop"] = 1,
            ["exch"] = 2,
            ["copy"] = 1,
            ["roll"] = 2,
            ["add"] = 2,
            ["atan"] = 2,
            ["not"] = 1,
            ["put"] = 3,
            ["get"] = 2,
            ["def"] = 2,
            ["astore"] = 1,
            ["forall"] = 2,
            ["ifelse"] = 3,
            ["for"] = 4,
            ["getinterval"] = 3,
            ["cvrs"] = 3,
            ["setdash"] = 2,
            ["setcmykcolor"] = 4,
            ["curveto"] = 6,
            ["arc"] = 5,
            ["rectfill"] = 1,
            ["rectstroke"] = 1,
            ["translate"] = 2,
            ["scalefont"] = 2,
            ["show"] = 1,
            ["count"] = 0,
            ["mark"] = 0,
            ["]"] = 0,
            ["stop"] = 0,
            ["gsave"] = 0,
            ["showpage"] = 0,
        };
        foreach (var (name, count) in expected)
        {
            Assert.True(Lookup(interp, name).MinOperands == count, $"{name}: expected {count}, declared {Lookup(interp, name).MinOperands}");
        }

        // 列挙が空になっていないこと（MemberData が何も検証しない状態を防ぐ）
        Assert.True(OperatorsWithOperands().Count > 80);
    }

    [Theory]
    [MemberData(nameof(OperatorsWithOperands))]
    public void TooFewOperandsIsStackUnderflowRegardlessOfType(string name)
    {
        using var interp = new PsInterpreter();
        var op = Lookup(interp, name);
        for (var k = 0; k < op.MinOperands - 1; k++)
        {
            interp.Operands.Push(PsMark.Instance);
        }

        var ex = Assert.Throws<PsException>(() => interp.Execute(op));
        Assert.Equal("stackunderflow", ex.ErrorName);
        Assert.Equal(name, ex.OperatorName);
        Assert.Equal(op.MinOperands - 1, interp.Operands.Count);
    }

    [Theory]
    [MemberData(nameof(OperatorsWithOperands))]
    public void DeclaredOperandCountIsEnoughAndErrorsLeaveOperandsIntact(string name)
    {
        using var interp = new PsInterpreter();
        var op = Lookup(interp, name);
        for (var k = 0; k < op.MinOperands; k++)
        {
            interp.Operands.Push(PsMark.Instance);
        }

        try
        {
            interp.Execute(op);
        }
        catch (PsException ex)
        {
            Assert.NotEqual("stackunderflow", ex.ErrorName);
            Assert.Equal(op.MinOperands, interp.Operands.Count);
            Assert.All(interp.Operands, o => Assert.IsType<PsMark>(o));
        }
    }

    [Theory]
    // 型は正しいが値が不正なケース: エラー後のオペランドスタックは実行前と同じ
    [InlineData("[1 2 3] concat", "rangecheck", "[1 2 3]")]
    [InlineData("12345 3 string cvs", "rangecheck", "12345 (\0\0\0)")]
    [InlineData("255 2 3 string cvrs", "rangecheck", "255 2 (\0\0\0)")]
    [InlineData("1 37 2 string cvrs", "rangecheck", "1 37 (\0\0)")]
    [InlineData("(abc) (xy) copy", "rangecheck", "(abc) (xy)")]
    [InlineData("[1 2 3] rectfill", "rangecheck", "[1 2 3]")]
    [InlineData("1 2 3 4 [1 0 0 1 0 (x)] rectstroke", "typecheck", "1 2 3 4 [1 0 0 1 0 (x)]")]
    [InlineData("1 dict /k get", "undefined", "-dict- /k")]
    [InlineData("[1 2] 5 get", "rangecheck", "[1 2] 5")]
    [InlineData("(ab) 0 300 put", "rangecheck", "(ab) 0 300")]
    [InlineData("-1 array", "rangecheck", "-1")]
    [InlineData("-1 string", "rangecheck", "-1")]
    [InlineData("-1 dict", "rangecheck", "-1")]
    [InlineData("1 0 div", "undefinedresult", "1 0")]
    [InlineData("-4 sqrt", "rangecheck", "-4")]
    [InlineData("(ab) 1 (xyz) putinterval", "rangecheck", "(ab) 1 (xyz)")]
    [InlineData("(abc) 2 5 getinterval", "rangecheck", "(abc) 2 5")]
    [InlineData("[1 -1] 0 setdash", "rangecheck", "[1 -1] 0")]
    [InlineData("10 20 lineto", "nocurrentpoint", "10 20")]
    [InlineData("1e10 cvi", "rangecheck", "10000000000.0")]
    [InlineData("(abc) cvi", "syntaxerror", "(abc)")]
    [InlineData("(a) 1 2 { } for", "typecheck", "(a) 1 2 {}")]
    [InlineData("-1 { } repeat", "rangecheck", "-1 {}")]
    [InlineData("0.5 setmiterlimit", "rangecheck", "0.5")]
    [InlineData("3 setlinecap", "rangecheck", "3")]
    [InlineData("1 2 3 -1 index", "rangecheck", "1 2 3 -1")]
    [InlineData("1 2 5 1 roll", "stackunderflow", "1 2 5 1")]
    [InlineData("1 2 3 3 array astore pop 9 3 array astore", "stackunderflow", "9 [null null null]")]
    [InlineData("1 2 ]", "unmatchedmark", "1 2")]
    [InlineData("mark /a >>", "rangecheck", "-mark- /a")]
    [InlineData("1 2 (x) roll", "typecheck", "1 2 (x)")]
    public void ValueErrorsLeaveOperandsIntact(string source, string error, string expectedStack)
    {
        using var interp = new PsInterpreter();
        var ex = Assert.Throws<PsException>(() => interp.Execute(source));
        Assert.Equal(error, ex.ErrorName);
        Assert.Equal(expectedStack, Ps.Format(interp));
    }

    [Theory]
    // 数が足りないときは、最初に見たオペランドの型が不正でも stackunderflow（以前は typecheck だったもの）
    [InlineData("/Helvetica findfont scalefont", "scalefont")]
    [InlineData("[1 0 0 1 0 0] makefont", "makefont")]
    [InlineData("(a) add", "add")]
    [InlineData("{ } if", "if")]
    [InlineData("(a) (b) putinterval", "putinterval")]
    [InlineData("(a) cvs", "cvs")]
    [InlineData("16 (abc) cvrs", "cvrs")]
    [InlineData("{ } forall", "forall")]
    [InlineData("{ } 1 2 for", "for")]
    [InlineData("(abc) search", "search")]
    [InlineData("/k 1 put", "put")]
    [InlineData("1 2 3 setcmykcolor", "setcmykcolor")]
    [InlineData("1 2 3 4 5 curveto", "curveto")]
    public void MixedTypeUnderflowIsStackUnderflow(string source, string op)
    {
        Ps.Error(source, "stackunderflow", op);
    }

    [Theory]
    // 可変個の形式: どの形式にも当てはまらない型なら、残りのオペランド数より先に typecheck
    [InlineData("/x copy", "copy")]
    [InlineData("/x rectfill", "rectfill")]
    [InlineData("/x rectstroke", "rectstroke")]
    public void UnrecognizedFormIsTypecheckEvenWithFewOperands(string source, string op)
    {
        Ps.Error(source, "typecheck", op);
    }
}
