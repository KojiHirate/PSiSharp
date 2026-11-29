namespace PsCore.Tests;

public class StringOpsTests
{
    [Theory]
    // string
    [InlineData("5 string length", "5")]
    [InlineData("3 string 0 get", "0")]
    [InlineData("0 string length", "0")]
    // getinterval
    [InlineData("(hello world) 6 5 getinterval", "(world)")]
    [InlineData("(hello) 0 0 getinterval", "()")]
    [InlineData("(hello) 5 0 getinterval", "()")]
    [InlineData("[1 2 3 4] 1 2 getinterval", "[2 3]")]
    [InlineData("{1 2 3} 1 2 getinterval", "{2 3}")]
    [InlineData("(hello) 1 3 getinterval length", "3")]
    [InlineData("(hello) 1 3 getinterval 0 get", "101")]
    [InlineData("(hello) 1 3 getinterval { } forall", "101 108 108")]
    [InlineData("(hello) 1 3 getinterval 1 1 getinterval", "(l)")]
    // putinterval
    [InlineData("(abcdef) dup 2 (XY) putinterval", "(abXYef)")]
    [InlineData("(abc) dup 1 () putinterval", "(abc)")]
    [InlineData("[1 2 3] dup 1 [8 9] putinterval", "[1 8 9]")]
    [InlineData("(abcdef) dup dup 1 exch 0 5 getinterval putinterval", "(aabcde)")]
    // search / anchorsearch
    [InlineData("(abc=def) (=) search", "(def) (=) (abc) true")]
    [InlineData("(abcabc) (bc) search", "(abc) (bc) (a) true")]
    [InlineData("(abc) (x) search", "(abc) false")]
    [InlineData("(abc) () search", "(abc) () () true")]
    [InlineData("(abcdef) (abc) anchorsearch", "(def) (abc) true")]
    [InlineData("(abcdef) (bc) anchorsearch", "(abcdef) false")]
    [InlineData("(ab) (abc) anchorsearch", "(ab) false")]
    // token
    [InlineData("(15 (St1) {1 2 add}) token", "((St1) {1 2 add}) 15 true")]
    [InlineData("((St1) {1 2 add}) token", "({1 2 add}) (St1) true")]
    [InlineData("({1 2 add}) token", "() {1 2 add} true")]
    [InlineData("(/abc 1) token", "(1) /abc true")]
    [InlineData("(abc(x)) token", "((x)) abc true")]
    [InlineData("() token", "false")]
    [InlineData("(   % only a comment) token", "false")]
    [InlineData("({1 2 add}) token pop exch pop exec", "3")]
    public void Operations(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Theory]
    // getinterval の結果は元の文字列・配列とバッファを共有する
    [InlineData("(hello) dup 1 3 getinterval 0 (ELL) putinterval", "(hELLo)")]
    [InlineData("[1 2 3 4] dup 1 2 getinterval 0 9 put", "[1 9 3 4]")]
    // search の結果も共有される
    [InlineData("(a=b) dup (=) search pop pop pop 0 88 put", "(a=X)")]
    // token の残り文字列も共有される
    [InlineData("(1 xy) dup token pop pop 0 65 put", "(1 Ay)")]
    public void SubstringsShareStorage(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Theory]
    [InlineData("-1 string", "rangecheck", "string")]
    [InlineData("(abc) 2 2 getinterval", "rangecheck", "getinterval")]
    [InlineData("(abc) -1 1 getinterval", "rangecheck", "getinterval")]
    [InlineData("(abc) 0 -1 getinterval", "rangecheck", "getinterval")]
    [InlineData("1 0 0 getinterval", "typecheck", "getinterval")]
    [InlineData("(abc) 2 (XY) putinterval", "rangecheck", "putinterval")]
    [InlineData("(abc) 0 [1] putinterval", "typecheck", "putinterval")]
    [InlineData("(abc) 1 search", "typecheck", "search")]
    [InlineData("1 token", "typecheck", "token")]
    [InlineData(@"(\(abc) token", "syntaxerror", "token")]
    [InlineData("({ 1 2) token", "syntaxerror", "token")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }
}

public class ConversionOpsTests
{
    [Theory]
    // type（結果は実行可能名）
    [InlineData("1 type", "integertype")]
    [InlineData("1.5 type", "realtype")]
    [InlineData("true type", "booleantype")]
    [InlineData("(a) type", "stringtype")]
    [InlineData("/a type", "nametype")]
    [InlineData("[1] type", "arraytype")]
    [InlineData("{1} type", "arraytype")]
    [InlineData("1 dict type", "dicttype")]
    [InlineData("mark type", "marktype")]
    [InlineData("null type", "nulltype")]
    [InlineData("/add load type", "operatortype")]
    [InlineData("1 type xcheck", "true")]
    // 実行属性
    [InlineData("{1} xcheck", "true")]
    [InlineData("{1} cvlit xcheck", "false")]
    [InlineData("/a cvx xcheck", "true")]
    [InlineData("(a) xcheck", "false")]
    [InlineData("[1 2] cvx", "{1 2}")]
    [InlineData("[1 2] dup cvx 0 9 put", "[9 2]")]
    [InlineData("(1 2 add) cvx exec", "3")]
    [InlineData("(3 4 mul) cvx /f exch def f", "12")]
    // cvi / cvr
    [InlineData("3.7 cvi", "3")]
    [InlineData("-3.7 cvi", "-3")]
    [InlineData("42 cvi", "42")]
    [InlineData("(42) cvi", "42")]
    [InlineData("(3.9) cvi", "3")]
    [InlineData("( 16#FF ) cvi", "255")]
    [InlineData("3 cvr", "3.0")]
    [InlineData("(2.5) cvr", "2.5")]
    [InlineData("(-1e2) cvr", "-100.0")]
    // cvn
    [InlineData("(abc) cvn", "/abc")]
    [InlineData("(abc) cvx cvn xcheck", "true")]
    [InlineData("(add) cvx cvn 1 2 3 -1 roll exec", "3")]
    // cvs
    [InlineData("123 10 string cvs", "(123)")]
    [InlineData("-1.5 10 string cvs", "(-1.5)")]
    [InlineData("3 cvr 10 string cvs", "(3.0)")]
    [InlineData("true 10 string cvs", "(true)")]
    [InlineData("/abc 10 string cvs", "(abc)")]
    [InlineData("(xyz) 10 string cvs", "(xyz)")]
    [InlineData("/add load 10 string cvs", "(add)")]
    [InlineData("[1] 20 string cvs", "(--nostringval--)")]
    [InlineData("/s 10 string def 42 s cvs pop s 0 2 getinterval", "(42)")]
    // cvrs
    [InlineData("255 16 10 string cvrs", "(FF)")]
    [InlineData("-1 16 10 string cvrs", "(FFFFFFFF)")]
    [InlineData("10 2 10 string cvrs", "(1010)")]
    [InlineData("0 8 5 string cvrs", "(0)")]
    [InlineData("123.9 16 10 string cvrs", "(7B)")]
    [InlineData("1.5 10 10 string cvrs", "(1.5)")]
    [InlineData("35 36 5 string cvrs", "(Z)")]
    public void Operations(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Theory]
    [InlineData("1e10 cvi", "rangecheck", "cvi")]
    [InlineData("(abc) cvi", "syntaxerror", "cvi")]
    [InlineData("true cvi", "typecheck", "cvi")]
    [InlineData("(x1) cvr", "syntaxerror", "cvr")]
    [InlineData("1 cvn", "typecheck", "cvn")]
    [InlineData("12345 3 string cvs", "rangecheck", "cvs")]
    [InlineData("1 1 cvs", "typecheck", "cvs")]
    [InlineData("1 37 5 string cvrs", "rangecheck", "cvrs")]
    [InlineData("255 2 3 string cvrs", "rangecheck", "cvrs")]
    [InlineData("(a) 16 5 string cvrs", "typecheck", "cvrs")]
    [InlineData("type", "stackunderflow", "type")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }
}

public class CompositeCopyTests
{
    [Theory]
    [InlineData("[1 2] [7 8 9] copy", "[1 2]")]
    [InlineData("[7 8 9] dup [1 2] exch copy pop", "[1 2 9]")]
    [InlineData("(ab) (xyz) copy", "(ab)")]
    [InlineData("(xyz) dup (ab) exch copy pop", "(abz)")]
    [InlineData("[] [1] copy", "[]")]
    [InlineData("<< /a 1 >> 1 dict copy /a get", "1")]
    [InlineData("1 2 3 2 copy", "1 2 3 2 3")]
    public void Operations(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Theory]
    [InlineData("(abc) (xy) copy", "rangecheck", "copy")]
    [InlineData("[1 2] [9] copy", "rangecheck", "copy")]
    [InlineData("(abc) [1 2 3] copy", "typecheck", "copy")]
    [InlineData("1 (abc) copy", "typecheck", "copy")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }
}

/// <summary>文字列操作を組み合わせたスクリプト。</summary>
public class StringScriptTests
{
    [Fact]
    public void JoinNumbersWithCvsAndPutinterval()
    {
        Assert.Equal("(1,2,3,4,5)", Ps.Eval("""
            /out 30 string def
            /pos 0 def
            /append {                 % string -> -
                /s exch def
                out pos s putinterval
                /pos pos s length add def
            } def
            1 1 5 {
                dup 10 string cvs append
                5 lt { (,) append } if
            } for
            out 0 pos getinterval
            """));
    }

    [Fact]
    public void SplitStringWithSearchLoop()
    {
        Assert.Equal("[(a) (bb) (ccc)]", Ps.Eval("""
            [ (a,bb,ccc) {
                (,) search { exch pop exch } { exit } ifelse
            } loop ]
            """));
    }

    [Fact]
    public void SumNumbersParsedWithToken()
    {
        Assert.Equal("15", Ps.Eval("""
            0 (1 2 3 4 5) {
                token { exch 3 1 roll add exch } { exit } ifelse
            } loop
            """));
    }

    [Fact]
    public void ReverseStringInPlace()
    {
        Assert.Equal("(olleh)", Ps.Eval("""
            /s (hello) def
            /n s length def
            0 1 n 2 idiv 1 sub {
                /i exch def
                /j n 1 sub i sub def
                s i get  s j get
                s exch i exch put
                s exch j exch put
            } for
            s
            """));
    }
}
