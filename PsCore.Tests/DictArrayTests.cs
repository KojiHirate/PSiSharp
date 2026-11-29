namespace PsCore.Tests;

public class DictOpsTests
{
    [Theory]
    [InlineData("/x 5 def x", "5")]
    [InlineData("/x 5 def /x load", "5")]
    [InlineData("/add load", "--add--")]
    [InlineData("5 dict dup maxlength exch length", "5 0")]
    [InlineData("/d 2 dict def d /a 1 put d /a get", "1")]
    [InlineData("/d 2 dict def d begin /a 1 def end d /a get", "1")]
    [InlineData("/d 1 dict def d /a 1 put d /a known d /b known", "true false")]
    [InlineData("/x 1 def 1 dict begin /x 2 def x end x", "2 1")]
    [InlineData("/v 1 def 1 dict begin /v 2 store end v", "2")]
    [InlineData("/v 1 def /v where { /v get } if", "1")]
    [InlineData("/nope where", "false")]
    [InlineData("/d 1 dict def d /k (val) put d /k get", "(val)")]
    [InlineData("/d 1 dict def d (k) 1 put d /k get", "1")]
    [InlineData("<< /a 1 /b 2 >> /b get", "2")]
    [InlineData("<< /a 1 /b 2 >> length", "2")]
    [InlineData("<< >> length", "0")]
    // undef
    [InlineData("/d 2 dict def d /k 1 put d /k undef d /k known", "false")]
    [InlineData("/d 2 dict def d /a 1 put d /b 2 put d /a undef d length d /b get", "1 2")]
    [InlineData("/d 1 dict def d /k 1 put d (k) undef d /k known", "false")]          // 文字列キーは名前と同じ
    [InlineData("/d 1 dict def d 2 (two) put d 2.0 undef d length", "0")]              // 数値キーは値で比較
    [InlineData("1 dict /nokey undef", "")]                                            // 無いキーはエラーにしない
    [InlineData("/d 1 dict def d /x 2 put /x 1 def d begin x d /x undef x end", "2 1")] // 上の辞書から消すと下の定義が見える
    [InlineData("/d 1 dict def d /k 1 put d /k undef d /k 5 put d /k get", "5")]      // 消した後に再定義できる
    // currentdict
    [InlineData("currentdict userdict eq", "true")]
    [InlineData("1 dict dup begin currentdict eq end", "true")]
    [InlineData("/x 1 def currentdict /x get", "1")]
    [InlineData("/mydict 5 dict def mydict begin /a 1 def currentdict end /a get", "1")]   // よくある使い方
    [InlineData("1 dict begin currentdict end currentdict eq", "false")]
    // countdictstack
    [InlineData("countdictstack", "3")]
    [InlineData("1 dict begin 1 dict begin countdictstack", "5")]
    // dictstack（ボトム → トップの順）
    [InlineData("5 array dictstack length", "3")]
    [InlineData("3 array dictstack aload pop userdict eq exch globaldict eq 3 -1 roll systemdict eq", "true true true")]
    [InlineData("1 dict dup begin 4 array dictstack 3 get eq", "true")]
    [InlineData("5 array dup dictstack pop 0 get systemdict eq", "true")]                 // 渡した配列に書き込む
    [InlineData("5 array dictstack pop countdictstack", "3")]                             // 辞書スタックは変わらない
    // cleardictstack（begin した辞書を取り除き、常駐の 3 つだけにする）
    [InlineData("1 dict begin 1 dict begin cleardictstack countdictstack currentdict userdict eq", "3 true")]
    [InlineData("cleardictstack countdictstack", "3")]
    public void Operations(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Fact]
    public void StoreOfUndefinedNameDefinesInCurrentDict()
    {
        var interp = Ps.Run("1 dict dup begin /w 3 store end");
        var dict = Assert.IsType<PsCore.Types.PsDict>(interp.Operands.Pop());
        Assert.True(dict.ContainsKey("w"));
        Assert.False(interp.Dictionaries.UserDict.ContainsKey("w"));
    }

    [Theory]
    [InlineData("/d 1 dict def d begin /a 1 def end a", "undefined", "a")]
    [InlineData("/nope load", "undefined", "load")]
    [InlineData("1 dict /k get", "undefined", "get")]
    [InlineData("end", "dictstackunderflow", "end")]
    [InlineData("-1 dict", "rangecheck", "dict")]
    [InlineData("1 begin", "typecheck", "begin")]
    [InlineData("/a def", "stackunderflow", "def")]
    [InlineData("<< /a >>", "rangecheck", ">>")]
    [InlineData("1 /a known", "typecheck", "known")]
    [InlineData("1 /a undef", "typecheck", "undef")]
    [InlineData("/a undef", "stackunderflow", "undef")]
    [InlineData("/x 1 def userdict /x undef x", "undefined", "x")]
    [InlineData("2 array dictstack", "rangecheck", "dictstack")]
    [InlineData("1 dictstack", "typecheck", "dictstack")]
    [InlineData("dictstack", "stackunderflow", "dictstack")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }
}

public class ArrayOpsTests
{
    [Theory]
    [InlineData("3 array", "[null null null]")]
    [InlineData("0 array length", "0")]
    [InlineData("[1 2 3]", "[1 2 3]")]
    [InlineData("[1 2 add 4]", "[3 4]")]
    [InlineData("[ ]", "[]")]
    [InlineData("[1 [2 3] (s) /n]", "[1 [2 3] (s) /n]")]
    [InlineData("[1 2 3] length", "3")]
    [InlineData("[1 2 3] 1 get", "2")]
    [InlineData("[1 2 3] dup 1 (x) put", "[1 (x) 3]")]
    [InlineData("[1 2 3] aload", "1 2 3 [1 2 3]")]
    [InlineData("1 2 3 3 array astore", "[1 2 3]")]
    [InlineData("0 [1 2 3 4] { add } forall", "10")]
    [InlineData("[] { 1 } forall", "")]
    [InlineData("(abc) { } forall", "97 98 99")]
    [InlineData("0 << /a 1 /b 2 >> { exch pop add } forall", "3")]
    [InlineData("(abc) 1 get", "98")]
    [InlineData("(abc) dup 0 65 put", "(Abc)")]
    [InlineData("(abc) length", "3")]
    [InlineData("/abc length", "3")]
    public void Operations(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Fact]
    public void ArraysShareStorage()
    {
        Assert.Equal("[9 2]", Ps.Eval("[1 2] dup /a exch def 0 9 put a"));
    }

    [Theory]
    [InlineData("-1 array", "rangecheck", "array")]
    [InlineData("1 2 ]", "unmatchedmark", "]")]
    [InlineData("[1 2] 2 get", "rangecheck", "get")]
    [InlineData("[1 2] -1 get", "rangecheck", "get")]
    [InlineData("[1 2] (0) get", "typecheck", "get")]
    [InlineData("(ab) 0 256 put", "rangecheck", "put")]
    [InlineData("1 3 array astore", "stackunderflow", "astore")]
    [InlineData("1 aload", "typecheck", "aload")]
    [InlineData("1 { } forall", "typecheck", "forall")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }
}
