using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Operators;

/// <summary>
/// 制御構文: exec if ifelse for repeat loop exit quit。
/// いずれも C# の再帰を使わず、実行スタックにフレームを積むだけで戻る。実際の実行は <see cref="PsInterpreter"/> の実行ループが行う。
/// </summary>
public static class ControlOps
{
    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("exec", 1, i => i.ExecuteDirect(i.Operands.Pop()));
        interp.RegisterOperator("if", 2, If);
        interp.RegisterOperator("ifelse", 3, IfElse);
        interp.RegisterOperator("for", 4, For);
        interp.RegisterOperator("repeat", 2, Repeat);
        interp.RegisterOperator("loop", 1, Loop);
        interp.RegisterOperator("exit", 0, i => i.ExitInnermostLoop());
        interp.RegisterOperator("quit", 0, i => i.Quit());
        interp.RegisterOperator("countexecstack", 0, i => i.Operands.Push(i.Execution.ToObjects().Length));
        interp.RegisterOperator("execstack", 1, ExecStack);
        interp.RegisterOperator("bind", 1, Bind);
    }

    /// <summary>
    /// <c>proc bind → proc</c>: プロシージャの中の実行可能な名前のうち、今の辞書スタックでオペレータに解決されるものを
    /// そのオペレータに置き換える（入れ子のプロシージャも。手を加えるのは元の配列そのもの）。
    /// 解決できない名前やオペレータ以外の値の名前はそのまま。自分自身を含むプロシージャでも終わる。
    /// </summary>
    private static void Bind(PsInterpreter i)
    {
        var proc = i.Operands.Peek() as PsArray ?? throw PsException.TypeCheck("bind needs a procedure");
        var visited = new HashSet<PsArray>();   // PsArray の等価性は「同じバッファの同じ範囲」
        var pending = new Stack<PsArray>();
        pending.Push(proc);
        while (pending.Count > 0)
        {
            var array = pending.Pop();
            if (!visited.Add(array))
            {
                continue;
            }

            for (var k = 0; k < array.Length; k++)
            {
                switch (array[k])
                {
                    case PsName { IsExecutable: true } name when i.Dictionaries.TryLookup(name, out var value) && value is PsOperator op:
                        array[k] = op;
                        break;
                    case PsArray { IsExecutable: true } nested:
                        pending.Push(nested);
                        break;
                }
            }
        }
    }

    /// <summary>
    /// <c>array execstack → subarray</c>: 実行スタックの内容（ボトム → トップ）を配列の先頭に書き込み、その部分配列を返す。
    /// プロシージャは残りの部分、実行中のソースはファイル、ループなどは内部オペレータ（<c>--%for_continue--</c> など）で表す。
    /// </summary>
    private static void ExecStack(PsInterpreter i)
    {
        var array = i.Operands.Peek<PsArray>();
        var entries = i.Execution.ToObjects();
        if (array.Length < entries.Length)
        {
            throw PsException.RangeCheck($"array is too short for {entries.Length} entries");
        }

        i.Operands.Pop();
        array.SetRange(0, entries);
        i.Operands.Push(array.Subarray(0, entries.Length));
    }

    /// <summary><c>bool proc if</c></summary>
    private static void If(PsInterpreter i)
    {
        var ops = i.Operands;
        var proc = ops.Peek<PsArray>(0);
        var condition = ops.Peek<PsBool>(1).Value;
        ops.Discard(2);
        if (condition)
        {
            i.ExecuteDirect(proc);
        }
    }

    /// <summary><c>bool proc1 proc2 ifelse</c></summary>
    private static void IfElse(PsInterpreter i)
    {
        var ops = i.Operands;
        var otherwise = ops.Peek<PsArray>(0);
        var then = ops.Peek<PsArray>(1);
        var condition = ops.Peek<PsBool>(2).Value;
        ops.Discard(3);
        i.ExecuteDirect(condition ? then : otherwise);
    }

    /// <summary><c>initial increment limit proc for</c></summary>
    private static void For(PsInterpreter i)
    {
        var ops = i.Operands;
        var proc = ops.Peek<PsArray>(0);
        var limit = ops.PeekNumber(1);
        ops.PeekNumber(2); // 型チェック
        ops.PeekNumber(3);
        var frame = new ForFrame(ops.Peek(3), ops.Peek(2), limit, proc);
        ops.Discard(4);
        i.Execution.Push(frame);
    }

    /// <summary><c>int proc repeat</c></summary>
    private static void Repeat(PsInterpreter i)
    {
        var ops = i.Operands;
        var proc = ops.Peek<PsArray>(0);
        var count = ops.Peek<PsInt>(1).Value;
        if (count < 0)
        {
            throw PsException.RangeCheck();
        }

        ops.Discard(2);
        i.Execution.Push(new RepeatFrame(count, proc));
    }

    /// <summary><c>proc loop</c></summary>
    private static void Loop(PsInterpreter i)
    {
        var proc = i.Operands.Pop<PsArray>();
        i.Execution.Push(new InfiniteLoopFrame(proc));
    }
}
