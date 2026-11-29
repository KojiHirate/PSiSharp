using PsCore.Engine;
using PsCore.Graphics;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>FunctionType 4（PostScript 計算式関数）。</summary>
public class CalculatorFunctionTests
{
    private static PsFunction Create(string function, string domain = "[0 1]", string range = "[0 1]")
    {
        var interp = Ps.Run($"<< /FunctionType 4 /Domain {domain} /Range {range} /Function {function} >>");
        return PsFunction.FromDictionary(interp.Operands.Pop<PsDict>());
    }

    private static double Eval(string function, double x, string range = "[-100 100]") => Create(function, range: range).Evaluate(x)[0];

    private static PsException EvalError(string function, double x, string range = "[-100 100]") =>
        Assert.Throws<PsException>(() => Create(function, range: range).Evaluate(x));

    [Theory]
    [InlineData("{ 2 mul }", 0.25, 0.5)]
    [InlineData("{ 1 exch sub }", 0.25, 0.75)]
    [InlineData("{ dup mul }", 0.5, 0.25)]
    [InlineData("{ 3 div }", 0.6, 0.2)]
    [InlineData("{ neg abs }", 0.4, 0.4)]
    [InlineData("{ sqrt }", 0.25, 0.5)]
    [InlineData("{ 360 mul sin }", 0.25, 1)]
    [InlineData("{ 360 mul cos }", 0.5, -1)]
    [InlineData("{ pop 1 1 atan }", 0, 45)]
    [InlineData("{ pop -1 0 atan 360 div }", 0, 0.75)]  // 270°
    [InlineData("{ 2 exch exp }", 0.5, 1.4142135623730951)]
    [InlineData("{ pop 100 log }", 0, 2)]
    [InlineData("{ pop 1 ln }", 0, 0)]
    [InlineData("{ 4 mul round }", 0.375, 2)]       // 1.5 → 2
    [InlineData("{ 4 mul neg round }", 0.625, -2)]  // −2.5 → −2（.5 は大きい方へ）
    [InlineData("{ 4 mul floor }", 0.9, 3)]
    [InlineData("{ 4 mul ceiling }", 0.1, 1)]
    [InlineData("{ 4 mul neg truncate }", 0.9, -3)]
    [InlineData("{ 10 mul cvi 3 idiv }", 0.95, 3)]
    [InlineData("{ 10 mul cvi 4 mod }", 0.7, 3)]
    [InlineData("{ pop -7 4 mod }", 0, -3)]         // 符号は被除数に従う
    [InlineData("{ pop 1 3 bitshift }", 0, 8)]
    [InlineData("{ pop 16 -2 bitshift }", 0, 4)]
    [InlineData("{ pop 12 10 and 1 or }", 0, 9)]
    [InlineData("{ pop 5 3 xor }", 0, 6)]
    [InlineData("{ pop 0 not }", 0, -1)]
    [InlineData("{ cvr 2 cvi add }", 0.5, 2.5)]
    public void Arithmetic(string function, double x, double expected)
    {
        Assert.Equal(expected, Eval(function, x), precision: 6);
    }

    [Theory]
    [InlineData("{ dup 0.5 gt { pop 1 } if }", 0.7, 1)]
    [InlineData("{ dup 0.5 gt { pop 1 } if }", 0.3, 0.3)]
    [InlineData("{ 0.5 lt { 0.25 } { 0.75 } ifelse }", 0.2, 0.25)]
    [InlineData("{ 0.5 lt { 0.25 } { 0.75 } ifelse }", 0.8, 0.75)]
    [InlineData("{ dup 0.3 lt { pop 0 } { 0.7 gt { 1 } { 0.5 } ifelse } ifelse }", 0.1, 0)]   // 入れ子
    [InlineData("{ dup 0.3 lt { pop 0 } { 0.7 gt { 1 } { 0.5 } ifelse } ifelse }", 0.5, 0.5)]
    [InlineData("{ dup 0.3 lt { pop 0 } { 0.7 gt { 1 } { 0.5 } ifelse } ifelse }", 0.9, 1)]
    [InlineData("{ 0.5 ge true and false or { 1 } { 0 } ifelse }", 0.6, 1)]
    [InlineData("{ 0.5 le not { 1 } { 0 } ifelse }", 0.6, 1)]
    [InlineData("{ pop 1 1.0 eq { 1 } { 0 } ifelse }", 0, 1)]   // 整数と実数は数値で比べる
    [InlineData("{ pop true 1 eq { 1 } { 0 } ifelse }", 0, 0)]  // 真偽値と数値は等しくない
    [InlineData("{ pop 2 3 ne { 1 } { 0 } ifelse }", 0, 1)]
    public void Conditionals(string function, double x, double expected)
    {
        Assert.Equal(expected, Eval(function, x), precision: 6);
    }

    [Fact]
    public void StackOperatorsAndMultipleOutputs()
    {
        var f = Create("{ pop 1 2 3 3 1 roll }", range: "[0 10 0 10 0 10]");
        Assert.Equal([3, 1, 2], f.Evaluate(0));

        Assert.Equal([1, 2, 1], Create("{ pop 1 2 1 index }", range: "[0 10 0 10 0 10]").Evaluate(0));
        Assert.Equal([1, 2, 1, 2], Create("{ pop 1 2 2 copy }", range: "[0 10 0 10 0 10 0 10]").Evaluate(0));
        Assert.Equal([2, 1], Create("{ pop 1 2 exch }", range: "[0 10 0 10]").Evaluate(0));

        // 余った値は使わず、一番上の n 個が出力（下から順）
        Assert.Equal([0.5, 0.25], Create("{ dup dup mul }", range: "[0 1 0 1]").Evaluate(0.5));
        Assert.Equal([7], Create("{ pop 1 2 7 }", range: "[0 10]").Evaluate(0));
    }

    [Fact]
    public void TwoInputsAndClamping()
    {
        var f = Create("{ add 2 div }", domain: "[0 1 0 1]");
        Assert.Equal(0.4, f.Evaluate(0.2, 0.6)[0], precision: 6);
        Assert.Equal(1.0, f.Evaluate(5, 5)[0], precision: 6);            // 入力は /Domain に切り詰める
        Assert.Equal(1.0, Create("{ 3 mul }").Evaluate(0.8)[0], precision: 6);   // 出力は /Range に切り詰める
    }

    [Fact]
    public void FunctionAsStringAndBoundOperators()
    {
        // PDF のストリームと同じく文字列に書いた式
        Assert.Equal(0.25, Create("({ 0.5 mul })").Evaluate(0.5)[0], precision: 6);

        // 名前の代わりにオペレータそのもの（bind 済みのプロシージャ）
        var interp = Ps.Run("<< /FunctionType 4 /Domain [0 1] /Range [0 1] /Function [ 2 /mul load ] cvx >>");
        Assert.Equal(0.5, PsFunction.FromDictionary(interp.Operands.Pop<PsDict>()).Evaluate(0.25)[0], precision: 6);
    }

    [Fact]
    public void AxialShadingWithCalculatorFunction()
    {
        // 明るさ = t²: 中央は 0.25
        using var r = SkiaRenderer.Render("""
            << /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 100 0]
               /Function << /FunctionType 4 /Domain [0 1] /Range [0 1] /Function { dup mul } >> >> shfill
            """, 100, 100);
        var c = r.Bitmap.GetPixel(50, 50);
        Assert.InRange(c.Red, 60, 68);
    }

    [Fact]
    public void FunctionBasedShadingWithTwoInputs()
    {
        // 市松模様: (floor(4x) + floor(4y)) が偶数なら黒、奇数なら白
        using var r = SkiaRenderer.Render("""
            << /ShadingType 1 /ColorSpace /DeviceRGB /Domain [0 1 0 1] /Matrix [100 0 0 100 0 0]
               /Function << /FunctionType 4 /Domain [0 1 0 1] /Range [0 1 0 1 0 1]
                            /Function { 4 mul floor cvi exch 4 mul floor cvi add 2 mod 0 eq { 0 0 0 } { 1 0.5 0 } ifelse } >> >> shfill
            """, 100, 100);
        Assert.Equal(new SKColor(0, 0, 0), r.Bitmap.GetPixel(12, 87));     // (12, 12) は (0, 0) のマス
        var other = r.Bitmap.GetPixel(37, 87);                              // (37, 12) は (1, 0) のマス
        Assert.True(other.Red > 240 && other.Green is > 120 and < 135 && other.Blue < 10, other.ToString());
    }

    [Theory]
    [InlineData("{ 0 div }", "undefinedresult")]
    [InlineData("{ pop 1 0 idiv }", "undefinedresult")]
    [InlineData("{ pop 0 0 atan }", "undefinedresult")]
    [InlineData("{ 2 idiv }", "typecheck")]          // 入力は実数
    [InlineData("{ pop true 1 add }", "typecheck")]
    [InlineData("{ 1 { 2 } if }", "typecheck")]      // 条件が真偽値でない
    [InlineData("{ pop }", "rangecheck")]            // 出力が足りない
    [InlineData("{ pop true }", "typecheck")]        // 出力が数値でない
    [InlineData("{ pop pop }", "stackunderflow")]
    [InlineData("{ neg sqrt }", "rangecheck")]
    [InlineData("{ pop 0 ln }", "rangecheck")]
    [InlineData("{ pop 1 -1 roll }", "stackunderflow")]
    public void EvaluationErrors(string function, string error)
    {
        Assert.Equal(error, EvalError(function, 0.5).ErrorName);
    }

    [Fact]
    public void StackIsLimitedTo100()
    {
        var pushes = string.Join(" ", Enumerable.Repeat("1", 100));
        Assert.Equal("stackoverflow", EvalError($"{{ {pushes} }}", 0.5).ErrorName);   // 入力 1 + 100 個
        Assert.Equal(1.0, Eval($"{{ pop {pushes} }}", 0.5));
    }

    [Theory]
    [InlineData("{ 0 0 moveto }", "rangecheck")]                 // 使えない演算子
    [InlineData("{ { 1 } }", "typecheck")]                       // if / ifelse のオペランドでないプロシージャ
    [InlineData("{ 1 if }", "rangecheck")]                       // if の前にプロシージャが無い
    [InlineData("{ (s) }", "typecheck")]
    [InlineData("{ /lit }", "typecheck")]
    [InlineData("5", "typecheck")]
    [InlineData("[ 1 ]", "typecheck")]                           // 実行可能でない配列
    [InlineData("(1 2 add)", "typecheck")]                       // 文字列は { } で囲む
    public void CompileErrors(string function, string error)
    {
        Ps.Error($"<< /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 1 0] /Function << /FunctionType 4 /Domain [0 1] /Range [0 1] /Function {function} >> >> shfill", error, "shfill");
    }

    [Fact]
    public void MissingEntries()
    {
        Ps.Error("<< /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 1 0] /Function << /FunctionType 4 /Domain [0 1] /Range [0 1] >> >> shfill", "undefined", "shfill");
        Ps.Error("<< /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 1 0] /Function << /FunctionType 4 /Domain [0 1] /Function { } >> >> shfill", "undefined", "shfill");
        Ps.Error("<< /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 1 0] /Function << /FunctionType 4 /Domain [0 1] /Range [0 1] /Function { 0 div } >> >> shfill", "undefinedresult", "shfill");
    }
}
