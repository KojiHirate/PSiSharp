using PsCore.Engine;
using PsCore.Lexer;
using PsCore.Types;

namespace PsCore.Graphics;

/// <summary>
/// FunctionType 4: PostScript 計算式関数（PDF 1.3 / Ghostscript 互換）。
/// <para>
/// <c>/Function</c> のプロシージャ（または <c>{ ... }</c> を書いた文字列＝PDF のストリームの中身）を、入力を積んだ専用のスタックで実行し、
/// 残った値を出力にする。使えるのは数値・<c>true</c> / <c>false</c>・次の演算子と、<c>if</c> / <c>ifelse</c> のオペランドとしての入れ子のプロシージャだけ:
/// </para>
/// <list type="bullet">
/// <item>算術: abs add atan ceiling cos cvi cvr div exp floor idiv ln log mod mul neg round sin sqrt sub truncate</item>
/// <item>関係・論理・ビット: and bitshift eq false ge gt le lt ne not or true xor</item>
/// <item>条件: if ifelse　スタック: copy dup exch index pop roll</item>
/// </list>
/// 関数は描画のたびに何度も評価されるので、辞書を読む時点で命令列（条件分岐はジャンプ）にコンパイルしておく。
/// 使えない演算子や形は辞書を読む時点で rangecheck / typecheck、評価中のエラー（0 除算など）はその時点で PostScript エラーになる。
/// <c>/Range</c> は必須（出力の数を決める）。
/// </summary>
public sealed class CalculatorFunction : PsFunction
{
    /// <summary>スタックの深さの上限（PDF の規定）。</summary>
    public const int MaxStack = 100;

    private enum Code
    {
        Push,
        Jump,
        JumpIfFalse,
        Abs, Add, Atan, Ceiling, Cos, Cvi, Cvr, Div, Exp, Floor, Idiv, Ln, Log, Mod, Mul, Neg, Round, Sin, Sqrt, Sub, Truncate,
        And, Bitshift, Eq, Ge, Gt, Le, Lt, Ne, Not, Or, Xor,
        Copy, Dup, Exch, Index, Pop, Roll,
    }

    private static readonly Dictionary<string, Code> Operators = new()
    {
        ["abs"] = Code.Abs, ["add"] = Code.Add, ["atan"] = Code.Atan, ["ceiling"] = Code.Ceiling, ["cos"] = Code.Cos,
        ["cvi"] = Code.Cvi, ["cvr"] = Code.Cvr, ["div"] = Code.Div, ["exp"] = Code.Exp, ["floor"] = Code.Floor,
        ["idiv"] = Code.Idiv, ["ln"] = Code.Ln, ["log"] = Code.Log, ["mod"] = Code.Mod, ["mul"] = Code.Mul,
        ["neg"] = Code.Neg, ["round"] = Code.Round, ["sin"] = Code.Sin, ["sqrt"] = Code.Sqrt, ["sub"] = Code.Sub,
        ["truncate"] = Code.Truncate, ["and"] = Code.And, ["bitshift"] = Code.Bitshift, ["eq"] = Code.Eq, ["ge"] = Code.Ge,
        ["gt"] = Code.Gt, ["le"] = Code.Le, ["lt"] = Code.Lt, ["ne"] = Code.Ne, ["not"] = Code.Not, ["or"] = Code.Or,
        ["xor"] = Code.Xor, ["copy"] = Code.Copy, ["dup"] = Code.Dup, ["exch"] = Code.Exch, ["index"] = Code.Index,
        ["pop"] = Code.Pop, ["roll"] = Code.Roll,
    };

    /// <summary>計算スタックの値（数値か真偽値。整数と実数を区別する）。</summary>
    private readonly record struct Value(double Number, bool IsInt, bool IsBool)
    {
        public static Value Int(long n) => n is >= int.MinValue and <= int.MaxValue ? new(n, true, false) : new(n, false, false);

        public static Value Real(double x) => new(x, false, false);

        public static Value Bool(bool b) => new(b ? 1 : 0, false, true);

        public bool AsBool => Number != 0;
    }

    private readonly record struct Instruction(Code Code, Value Operand = default, int Target = 0);

    private readonly Instruction[] program;
    private readonly int outputs;

    private CalculatorFunction(double[] domain, double[] range, Instruction[] program)
        : base(domain, range)
    {
        this.program = program;
        outputs = range.Length / 2;
    }

    public override int OutputCount => outputs;

    public static CalculatorFunction Create(PsDict dict, double[] domain, double[] range)
    {
        if (range.Length == 0)
        {
            throw PsException.RangeCheck("a calculator function requires a non-empty /Range");
        }

        var procedure = DictReader.Get<PsObject>(dict, "Function") switch
        {
            PsArray { IsExecutable: true } proc => proc,
            PsString text => ParseText(text),
            _ => throw PsException.TypeCheck("/Function of FunctionType 4 must be a procedure"),
        };

        var program = new List<Instruction>();
        Compile(procedure, program);
        return new CalculatorFunction(domain, range, [.. program]);
    }

    /// <summary>PDF のストリームと同じく <c>{ ... }</c> を書いた文字列を読む。</summary>
    private static PsArray ParseText(PsString text)
    {
        var lexer = new PsLexer(text.Text);
        if (!lexer.TryReadObject(out var obj) || obj is not PsArray { IsExecutable: true } proc)
        {
            throw PsException.TypeCheck("/Function of FunctionType 4 must contain a procedure { ... }");
        }

        return proc;
    }

    private static void Compile(PsArray procedure, List<Instruction> program)
    {
        var items = procedure.Items;
        for (var k = 0; k < items.Count; k++)
        {
            switch (items[k])
            {
                case PsInt n:
                    program.Add(new Instruction(Code.Push, Value.Int(n.Value)));
                    break;
                case PsReal r:
                    program.Add(new Instruction(Code.Push, Value.Real(r.Value)));
                    break;
                case PsBool b:
                    program.Add(new Instruction(Code.Push, Value.Bool(b.Value)));
                    break;
                case PsArray { IsExecutable: true } then when k + 1 < items.Count && NameOf(items[k + 1]) == "if":
                    {
                        // cond {then} if → JumpIfFalse end; then; end:
                        var branch = program.Count;
                        program.Add(new Instruction(Code.JumpIfFalse));
                        Compile(then, program);
                        program[branch] = program[branch] with { Target = program.Count };
                        k++;
                        break;
                    }

                case PsArray { IsExecutable: true } then when k + 2 < items.Count
                    && items[k + 1] is PsArray { IsExecutable: true } otherwise && NameOf(items[k + 2]) == "ifelse":
                    {
                        // cond {then} {else} ifelse → JumpIfFalse else; then; Jump end; else: else; end:
                        var branch = program.Count;
                        program.Add(new Instruction(Code.JumpIfFalse));
                        Compile(then, program);
                        var skip = program.Count;
                        program.Add(new Instruction(Code.Jump));
                        program[branch] = program[branch] with { Target = program.Count };
                        Compile(otherwise, program);
                        program[skip] = program[skip] with { Target = program.Count };
                        k += 2;
                        break;
                    }

                case PsArray { IsExecutable: true }:
                    throw PsException.TypeCheck("a procedure in a calculator function must be the operand of if or ifelse");
                case var item when NameOf(item) is { } name:
                    if (name is "true" or "false")
                    {
                        program.Add(new Instruction(Code.Push, Value.Bool(name == "true")));
                    }
                    else if (Operators.TryGetValue(name, out var code))
                    {
                        program.Add(new Instruction(code));
                    }
                    else
                    {
                        throw PsException.RangeCheck($"'{name}' is not allowed in a calculator function");
                    }

                    break;
                default:
                    throw PsException.TypeCheck($"{items[k]} is not allowed in a calculator function");
            }
        }
    }

    /// <summary>実行可能な名前か（bind 済みの）オペレータの名前。</summary>
    private static string? NameOf(PsObject obj) => obj switch
    {
        PsName { IsExecutable: true } n => n.Name,
        PsOperator op => op.Name,
        _ => null,
    };

    protected override double[] EvaluateCore(double[] x)
    {
        var stack = new Value[MaxStack];
        var sp = 0;
        foreach (var input in x)
        {
            stack[sp++] = Value.Real(input);
        }

        for (var pc = 0; pc < program.Length; pc++)
        {
            var instruction = program[pc];
            switch (instruction.Code)
            {
                case Code.Push:
                    Push(instruction.Operand);
                    break;
                case Code.Jump:
                    pc = instruction.Target - 1;
                    break;
                case Code.JumpIfFalse:
                    if (!PopBool())
                    {
                        pc = instruction.Target - 1;
                    }

                    break;
                default:
                    Apply(instruction.Code);
                    break;
            }
        }

        if (sp < outputs)
        {
            throw PsException.RangeCheck($"the calculator function left {sp} values but /Range needs {outputs}");
        }

        // 一番上の n 個を出力にする（下から順に 1 番目の出力）
        var result = new double[outputs];
        for (var k = 0; k < outputs; k++)
        {
            var v = stack[sp - outputs + k];
            if (v.IsBool)
            {
                throw PsException.TypeCheck("a calculator function must return numbers");
            }

            result[k] = v.Number;
        }

        return result;

        void Push(Value v)
        {
            if (sp >= MaxStack)
            {
                throw new PsException("stackoverflow", detail: "calculator function stack is limited to 100 values");
            }

            stack[sp++] = v;
        }

        void Need(int count)
        {
            if (sp < count)
            {
                throw PsException.StackUnderflow();
            }
        }

        Value PopAny()
        {
            Need(1);
            return stack[--sp];
        }

        Value PopNumber()
        {
            Need(1);
            var v = stack[sp - 1];
            if (v.IsBool)
            {
                throw PsException.TypeCheck("a number is required");
            }

            sp--;
            return v;
        }

        long PopInt()
        {
            Need(1);
            var v = stack[sp - 1];
            if (!v.IsInt)
            {
                throw PsException.TypeCheck("an integer is required");
            }

            sp--;
            return (long)v.Number;
        }

        bool PopBool()
        {
            Need(1);
            var v = stack[sp - 1];
            if (!v.IsBool)
            {
                throw PsException.TypeCheck("a boolean is required");
            }

            sp--;
            return v.AsBool;
        }

        void Apply(Code code)
        {
            switch (code)
            {
                case Code.Add or Code.Sub or Code.Mul:
                    {
                        Need(2);
                        var b = PopNumber();
                        var a = PopNumber();
                        Push(a.IsInt && b.IsInt
                            ? Value.Int(code switch { Code.Add => (long)a.Number + (long)b.Number, Code.Sub => (long)a.Number - (long)b.Number, _ => (long)a.Number * (long)b.Number })
                            : Value.Real(code switch { Code.Add => a.Number + b.Number, Code.Sub => a.Number - b.Number, _ => a.Number * b.Number }));
                        break;
                    }

                case Code.Div:
                    {
                        Need(2);
                        var b = PopNumber().Number;
                        var a = PopNumber().Number;
                        Push(b == 0 ? throw PsException.UndefinedResult() : Value.Real(a / b));
                        break;
                    }

                case Code.Idiv or Code.Mod:
                    {
                        Need(2);
                        var b = PopInt();
                        var a = PopInt();
                        Push(b == 0 ? throw PsException.UndefinedResult() : Value.Int(code == Code.Idiv ? a / b : a % b));
                        break;
                    }

                case Code.Abs or Code.Neg:
                    {
                        var a = PopNumber();
                        var r = code == Code.Abs ? Math.Abs(a.Number) : -a.Number;
                        Push(a.IsInt ? Value.Int((long)r) : Value.Real(r));
                        break;
                    }

                case Code.Ceiling or Code.Floor or Code.Round or Code.Truncate:
                    {
                        var a = PopNumber();
                        Push(a.IsInt ? a : Value.Real(code switch
                        {
                            Code.Ceiling => Math.Ceiling(a.Number),
                            Code.Floor => Math.Floor(a.Number),
                            Code.Round => Math.Floor(a.Number + 0.5),   // PostScript の round は .5 を大きい方へ
                            _ => Math.Truncate(a.Number),
                        }));
                        break;
                    }

                case Code.Cvi:
                    {
                        var t = Math.Truncate(PopNumber().Number);
                        Push(t is >= int.MinValue and <= int.MaxValue ? Value.Int((long)t) : throw PsException.RangeCheck("cvi: out of integer range"));
                        break;
                    }

                case Code.Cvr:
                    Push(Value.Real(PopNumber().Number));
                    break;
                case Code.Sqrt:
                    {
                        var a = PopNumber().Number;
                        Push(a < 0 ? throw PsException.RangeCheck("sqrt of a negative number") : Value.Real(Math.Sqrt(a)));
                        break;
                    }

                case Code.Sin:
                    Push(Value.Real(double.SinPi(PopNumber().Number / 180)));
                    break;
                case Code.Cos:
                    Push(Value.Real(double.CosPi(PopNumber().Number / 180)));
                    break;
                case Code.Atan:
                    {
                        Need(2);
                        var den = PopNumber().Number;
                        var num = PopNumber().Number;
                        if (num == 0 && den == 0)
                        {
                            throw PsException.UndefinedResult();
                        }

                        var degrees = Math.Atan2(num, den) * 180 / Math.PI;
                        Push(Value.Real(degrees < 0 ? degrees + 360 : degrees));
                        break;
                    }

                case Code.Exp:
                    {
                        Need(2);
                        var exponent = PopNumber().Number;
                        var @base = PopNumber().Number;
                        var r = Math.Pow(@base, exponent);
                        Push(double.IsFinite(r) ? Value.Real(r) : throw PsException.UndefinedResult());
                        break;
                    }

                case Code.Ln or Code.Log:
                    {
                        var a = PopNumber().Number;
                        Push(a <= 0 ? throw PsException.RangeCheck("logarithm of a non-positive number") : Value.Real(code == Code.Ln ? Math.Log(a) : Math.Log10(a)));
                        break;
                    }

                case Code.And or Code.Or or Code.Xor:
                    {
                        Need(2);
                        var b = PopAny();
                        var a = PopAny();
                        if (a.IsBool && b.IsBool)
                        {
                            Push(Value.Bool(code switch { Code.And => a.AsBool & b.AsBool, Code.Or => a.AsBool | b.AsBool, _ => a.AsBool ^ b.AsBool }));
                        }
                        else if (a.IsInt && b.IsInt)
                        {
                            int x1 = (int)a.Number, x2 = (int)b.Number;
                            Push(Value.Int(code switch { Code.And => x1 & x2, Code.Or => x1 | x2, _ => x1 ^ x2 }));
                        }
                        else
                        {
                            throw PsException.TypeCheck("and / or / xor need two booleans or two integers");
                        }

                        break;
                    }

                case Code.Not:
                    {
                        var a = PopAny();
                        Push(a.IsBool ? Value.Bool(!a.AsBool) : a.IsInt ? Value.Int(~(int)a.Number) : throw PsException.TypeCheck("not needs a boolean or an integer"));
                        break;
                    }

                case Code.Bitshift:
                    {
                        Need(2);
                        var shift = PopInt();
                        var value = (uint)(int)PopInt();
                        var r = shift >= 32 || shift <= -32 ? 0u : shift >= 0 ? value << (int)shift : value >> (int)-shift;
                        Push(Value.Int((int)r));
                        break;
                    }

                case Code.Eq or Code.Ne:
                    {
                        Need(2);
                        var b = PopAny();
                        var a = PopAny();
                        var equal = a.IsBool == b.IsBool && a.Number == b.Number;
                        Push(Value.Bool(code == Code.Eq ? equal : !equal));
                        break;
                    }

                case Code.Ge or Code.Gt or Code.Le or Code.Lt:
                    {
                        Need(2);
                        var b = PopNumber().Number;
                        var a = PopNumber().Number;
                        Push(Value.Bool(code switch { Code.Ge => a >= b, Code.Gt => a > b, Code.Le => a <= b, _ => a < b }));
                        break;
                    }

                case Code.Dup:
                    Need(1);
                    Push(stack[sp - 1]);
                    break;
                case Code.Pop:
                    PopAny();
                    break;
                case Code.Exch:
                    Need(2);
                    (stack[sp - 1], stack[sp - 2]) = (stack[sp - 2], stack[sp - 1]);
                    break;
                case Code.Copy:
                    {
                        var n = PopInt();
                        if (n < 0 || n > sp)
                        {
                            throw n < 0 ? PsException.RangeCheck("copy count is negative") : PsException.StackUnderflow();
                        }

                        var start = sp - (int)n;
                        for (var k = 0; k < n; k++)
                        {
                            Push(stack[start + k]);
                        }

                        break;
                    }

                case Code.Index:
                    {
                        var n = PopInt();
                        if (n < 0 || n >= sp)
                        {
                            throw n < 0 ? PsException.RangeCheck("index is negative") : PsException.StackUnderflow();
                        }

                        Push(stack[sp - 1 - (int)n]);
                        break;
                    }

                case Code.Roll:
                    {
                        Need(2);
                        var j = PopInt();
                        var n = PopInt();
                        if (n < 0 || n > sp)
                        {
                            throw n < 0 ? PsException.RangeCheck("roll count is negative") : PsException.StackUnderflow();
                        }

                        if (n > 0)
                        {
                            var shift = (int)(((j % n) + n) % n);
                            var segment = stack.AsSpan(sp - (int)n, (int)n).ToArray();
                            for (var k = 0; k < n; k++)
                            {
                                stack[sp - (int)n + (k + shift) % (int)n] = segment[k];
                            }
                        }

                        break;
                    }

                default:
                    throw new InvalidOperationException($"unexpected instruction {code}");
            }
        }
    }
}
