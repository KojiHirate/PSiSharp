using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Tests;

public class OperandStackTests
{
    [Fact]
    public void PushPopIsLifo()
    {
        var stack = new OperandStack();
        stack.Push(1);
        stack.Push(2.5);
        stack.Push(true);

        Assert.Equal(3, stack.Count);
        Assert.Equal(PsBool.True, stack.Pop());
        Assert.Equal(new PsReal(2.5), stack.Pop());
        Assert.Equal(new PsInt(1), stack.Pop());
        Assert.Equal(0, stack.Count);
    }

    [Fact]
    public void PeekUsesDepthFromTop()
    {
        var stack = new OperandStack();
        stack.Push(10);
        stack.Push(20);
        stack.Push(30);

        Assert.Equal(new PsInt(30), stack.Peek());
        Assert.Equal(new PsInt(10), stack[2]);
        Assert.Equal(3, stack.Count);
        Assert.Equal([new PsInt(10), new PsInt(20), new PsInt(30)], stack.ToArray());
    }

    [Fact]
    public void PopOnEmptyStackIsStackUnderflow()
    {
        var stack = new OperandStack();
        Assert.Equal("stackunderflow", Assert.Throws<PsException>(() => stack.Pop()).ErrorName);
        Assert.Equal("stackunderflow", Assert.Throws<PsException>(() => stack.Peek(0)).ErrorName);

        stack.Push(1);
        Assert.Equal("stackunderflow", Assert.Throws<PsException>(() => stack.Peek(1)).ErrorName);
        Assert.Equal("stackunderflow", Assert.Throws<PsException>(() => stack.Discard(2)).ErrorName);
    }

    [Fact]
    public void TypedPopLeavesStackUnchangedOnTypeCheck()
    {
        var stack = new OperandStack();
        stack.Push(PsString.FromText("x"));

        Assert.Equal("typecheck", Assert.Throws<PsException>(() => stack.PopInt()).ErrorName);
        Assert.Equal("typecheck", Assert.Throws<PsException>(() => stack.PopNumber()).ErrorName);
        Assert.Equal(1, stack.Count);
        Assert.Equal("x", stack.Pop<PsString>().Text);
    }

    [Fact]
    public void PopNumberAcceptsIntAndReal()
    {
        var stack = new OperandStack();
        stack.Push(3);
        stack.Push(1.25);

        Assert.Equal(1.25, stack.PopNumber(), precision: 4);
        Assert.Equal(3.0, stack.PopNumber(), precision: 4);
    }

    [Fact]
    public void CountToMark()
    {
        var stack = new OperandStack();
        stack.Push(1);
        stack.Push(PsMark.Instance);
        stack.Push(2);
        stack.Push(3);

        Assert.Equal(2, stack.CountToMark());

        stack.Clear();
        Assert.Equal("unmatchedmark", Assert.Throws<PsException>(() => stack.CountToMark()).ErrorName);
    }
}

public class StackOpsTests
{
    [Theory]
    [InlineData("1 2 3 pop", "1 2")]
    [InlineData("1 2 exch", "2 1")]
    [InlineData("1 dup", "1 1")]
    [InlineData("1 2 3 2 copy", "1 2 3 2 3")]
    [InlineData("1 2 3 0 copy", "1 2 3")]
    [InlineData("10 20 30 2 index", "10 20 30 10")]
    [InlineData("10 20 30 0 index", "10 20 30 30")]
    [InlineData("(a) (b) (c) 3 1 roll", "(c) (a) (b)")]
    [InlineData("(a) (b) (c) 3 -1 roll", "(b) (c) (a)")]
    [InlineData("(a) (b) (c) 3 4 roll", "(c) (a) (b)")]
    [InlineData("(x) (a) (b) (c) 3 3 roll", "(x) (a) (b) (c)")]
    [InlineData("1 2 0 5 roll", "1 2")]
    [InlineData("1 2 3 clear", "")]
    [InlineData("1 2 count", "1 2 2")]
    [InlineData("count", "0")]
    [InlineData("1 mark 2 3 counttomark", "1 -mark- 2 3 2")]
    [InlineData("1 mark 2 3 cleartomark", "1")]
    [InlineData("mark mark 1 cleartomark", "-mark-")]
    public void Operations(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Theory]
    [InlineData("pop", "stackunderflow", "pop")]
    [InlineData("1 exch", "stackunderflow", "exch")]
    [InlineData("dup", "stackunderflow", "dup")]
    [InlineData("1 2 copy", "stackunderflow", "copy")]
    [InlineData("1 -1 copy", "rangecheck", "copy")]
    [InlineData("1 2 2 index", "stackunderflow", "index")]
    [InlineData("1 -1 index", "rangecheck", "index")]
    [InlineData("1 2 3 4 roll", "stackunderflow", "roll")]
    [InlineData("1 2 (x) roll", "typecheck", "roll")]
    [InlineData("1 2 cleartomark", "unmatchedmark", "cleartomark")]
    [InlineData("counttomark", "unmatchedmark", "counttomark")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }

    [Fact]
    public void FailedOperatorLeavesOperandsIntact()
    {
        var interp = new PsInterpreter();
        Assert.Throws<PsException>(() => interp.Execute("1 2 (x) roll"));
        Assert.Equal("1 2 (x)", Ps.Format(interp));
    }
}

public class DictionaryStackTests
{
    [Fact]
    public void StartsWithSystemGlobalUserDictInOrder()
    {
        var dicts = new DictionaryStack();
        Assert.Equal(3, dicts.Count);
        Assert.Equal([dicts.SystemDict, dicts.GlobalDict, dicts.UserDict], dicts.ToArray());
        Assert.Same(dicts.UserDict, dicts.Current);
    }

    [Fact]
    public void PermanentDictionariesCannotBeEnded()
    {
        var dicts = new DictionaryStack();
        Assert.Equal("dictstackunderflow", Assert.Throws<PsException>(() => dicts.End()).ErrorName);
        Assert.Equal(3, dicts.Count);
    }

    [Fact]
    public void LookupSearchesFromTopAndBeginShadows()
    {
        var dicts = new DictionaryStack();
        dicts.SystemDict.Put("x", new PsInt(1));
        Assert.Equal(new PsInt(1), dicts.Lookup("x"));

        var local = new PsDict(1);
        local.Put("x", new PsInt(2));
        dicts.Begin(local);
        Assert.Equal(new PsInt(2), dicts.Lookup("x"));
        Assert.Same(local, dicts.Where(PsName.Literal("x")));

        Assert.Same(local, dicts.End());
        Assert.Equal(new PsInt(1), dicts.Lookup("x"));
        Assert.Same(dicts.SystemDict, dicts.Where(PsName.Literal("x")));
    }

    [Fact]
    public void LookupOfUnknownNameIsUndefinedWithName()
    {
        var dicts = new DictionaryStack();
        var ex = Assert.Throws<PsException>(() => dicts.Lookup("nosuchname"));
        Assert.Equal("undefined", ex.ErrorName);
        Assert.Equal("nosuchname", ex.OperatorName);
        Assert.Null(dicts.Where(PsName.Literal("nosuchname")));
    }

    [Fact]
    public void DefineWritesCurrentButStoreUpdatesDefiningDict()
    {
        var dicts = new DictionaryStack();
        dicts.UserDict.Put("v", new PsInt(1));
        var local = new PsDict();
        dicts.Begin(local);

        dicts.Store(PsName.Literal("v"), new PsInt(2));
        Assert.Equal(new PsInt(2), dicts.UserDict.TryGet("v", out var u) ? u : null);
        Assert.False(local.ContainsKey("v"));

        dicts.Store(PsName.Literal("w"), new PsInt(3));
        Assert.True(local.ContainsKey("w"));

        dicts.Define("v", new PsInt(9));
        Assert.Equal(new PsInt(9), dicts.Lookup("v"));
        Assert.Equal(new PsInt(2), dicts.UserDict.TryGet("v", out u) ? u : null);
    }

    [Fact]
    public void DictKeysCompareByValue()
    {
        var dict = new PsDict();
        dict.Put(PsString.FromText("key"), new PsInt(1));
        dict.Put(new PsInt(2), new PsInt(2));

        Assert.True(dict.TryGet(PsName.Executable("key"), out var byName));
        Assert.Equal(new PsInt(1), byName);
        Assert.True(dict.TryGet(new PsReal(2.0), out var byReal));
        Assert.Equal(new PsInt(2), byReal);
        Assert.Equal(2, dict.Count);
    }

    [Fact]
    public void ExecutableCopySharesDictStorage()
    {
        var dict = new PsDict();
        var copy = (PsDict)dict.AsExecutable();
        copy.Put("a", PsNull.Instance);
        Assert.True(dict.ContainsKey("a"));
        Assert.NotEqual(new PsDict(), dict);
    }
}

public class InterpreterTests
{
    private static PsInterpreter CreateWithAdd()
    {
        var interp = new PsInterpreter();
        interp.RegisterOperator("add", 2, i =>
        {
            var b = i.Operands.Pop<PsInt>();
            var a = i.Operands.Pop<PsInt>();
            i.Operands.Push(a.Value + b.Value);
        });
        interp.RegisterOperator("exec", 1, i => i.ExecuteDirect(i.Operands.Pop()));
        return interp;
    }

    [Fact]
    public void LiteralsArePushed()
    {
        var interp = new PsInterpreter();
        interp.Execute("1 2.5 (s) /n");

        Assert.Equal(4, interp.Operands.Count);
        Assert.Equal(PsName.Literal("n"), interp.Operands.Pop());
        Assert.Equal("s", interp.Operands.Pop<PsString>().Text);
        Assert.Equal(2.5, interp.Operands.PopNumber(), precision: 4);
        Assert.Equal(1, interp.Operands.PopInt());
    }

    [Fact]
    public void ExecutableNameInvokesOperator()
    {
        var interp = CreateWithAdd();
        interp.Execute("1 2 add");
        Assert.Equal(new PsInt(3), Assert.Single(interp.Operands));
    }

    [Fact]
    public void ProcedureIsDeferredUntilExecuted()
    {
        var interp = CreateWithAdd();
        interp.Execute("{ 1 2 add }");

        var proc = Assert.IsType<PsArray>(Assert.Single(interp.Operands));
        Assert.True(proc.IsExecutable);

        interp.Execute("exec");
        Assert.Equal(new PsInt(3), Assert.Single(interp.Operands));
    }

    [Fact]
    public void NestedProcedureInsideExecutedProcedureIsPushed()
    {
        var interp = CreateWithAdd();
        interp.Execute("{ 5 { 1 2 add } } exec");

        Assert.Equal(2, interp.Operands.Count);
        Assert.IsType<PsArray>(interp.Operands.Pop());
        Assert.Equal(5, interp.Operands.PopInt());
    }

    [Fact]
    public void NameBoundToProcedureCallsIt()
    {
        var interp = CreateWithAdd();
        interp.Dictionaries.Define("inc", PsLexer_Parse("{ 1 add }"));
        interp.Execute("10 inc inc");
        Assert.Equal(new PsInt(12), Assert.Single(interp.Operands));
    }

    [Fact]
    public void NameBoundToLiteralPushesValue()
    {
        var interp = new PsInterpreter();
        interp.Dictionaries.Define("pi", new PsReal(3.14159));
        interp.Execute("pi");
        Assert.Equal(3.14159, interp.Operands.PopNumber(), precision: 4);
    }

    [Fact]
    public void PermanentDictionariesAreNamedInSystemDict()
    {
        var interp = new PsInterpreter();
        interp.Execute("systemdict globaldict userdict");
        Assert.Same(interp.Dictionaries.UserDict, interp.Operands.Pop());
        Assert.Same(interp.Dictionaries.GlobalDict, interp.Operands.Pop());
        Assert.Same(interp.Dictionaries.SystemDict, interp.Operands.Pop());
    }

    [Fact]
    public void ImmediateNameIsResolvedWhenScanned()
    {
        var interp = new PsInterpreter();
        interp.Dictionaries.Define("x", new PsInt(7));
        interp.Execute("{ //x }");
        var proc = interp.Operands.Pop<PsArray>();
        Assert.Equal([new PsInt(7)], proc.Items);
    }

    [Fact]
    public void ExecutableStringIsScannedAndExecuted()
    {
        var interp = CreateWithAdd();
        interp.Execute(PsString.FromText("20 22 add").AsExecutable());
        Assert.Equal(new PsInt(42), Assert.Single(interp.Operands));
    }

    [Fact]
    public void UndefinedNameReportsName()
    {
        var interp = new PsInterpreter();
        var ex = Assert.Throws<PsException>(() => interp.Execute("1 frobnicate"));
        Assert.Equal("undefined", ex.ErrorName);
        Assert.Equal("frobnicate", ex.OperatorName);
        Assert.Equal(0, interp.Execution.Count);
    }

    [Fact]
    public void OperatorErrorsAreTaggedWithOperatorName()
    {
        var interp = CreateWithAdd();

        var underflow = Assert.Throws<PsException>(() => interp.Execute("1 add"));
        Assert.Equal("stackunderflow", underflow.ErrorName);
        Assert.Equal("add", underflow.OperatorName);
        Assert.Contains("OffendingCommand: add", underflow.Message);

        interp.Operands.Clear();
        var typecheck = Assert.Throws<PsException>(() => interp.Execute("1 (x) add"));
        Assert.Equal("typecheck", typecheck.ErrorName);
        Assert.Equal("add", typecheck.OperatorName);
        Assert.Equal(0, interp.Execution.Count);
    }

    [Fact]
    public void DeepTailRecursionDoesNotGrowExecutionStack()
    {
        var interp = CreateWithAdd();
        var maxDepth = 0;
        interp.RegisterOperator("dup", 1, i => i.Operands.Push(i.Operands.Peek()));
        interp.RegisterOperator("probe", 0, i => maxDepth = Math.Max(maxDepth, i.Execution.Count));
        interp.RegisterOperator("ifpos", 2, i =>
        {
            var proc = i.Operands.Pop<PsArray>();
            if (i.Operands.PopInt() > 0)
            {
                i.ExecuteDirect(proc);
            }
        });
        // countdown: n -> n-1 を、n が 0 になるまで末尾再帰で繰り返す
        interp.Dictionaries.Define("countdown", PsLexer_Parse("{ probe -1 add dup { countdown } ifpos }"));
        interp.Execute("10000 countdown");

        Assert.Equal(0, interp.Operands.PopInt());
        Assert.True(maxDepth <= 4, $"execution stack grew to {maxDepth}");
    }

    private static PsObject PsLexer_Parse(string source) => Assert.Single(PsCore.Lexer.PsLexer.ParseAll(source));
}
