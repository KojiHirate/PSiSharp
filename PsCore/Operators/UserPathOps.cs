using PsCore.Engine;
using PsCore.Graphics;
using PsCore.Lexer;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Operators;

/// <summary>
/// ユーザーパスと内側の判定（Level 2）:
/// uappend ufill ueofill ustroke ustrokepath upath ucache infill ineofill instroke inufill inueofill inustroke
/// <para>
/// ユーザーパスは、数値とパス構築の演算子（setbbox ucache moveto rmoveto lineto rlineto curveto rcurveto arc arcn arct closepath）
/// だけを並べた配列（ふつうはプロシージャ）か、符号化ユーザーパス（数値の文字列または配列と、演算子の番号の文字列の 2 要素の配列）。
/// 中身は PostScript として実行せず、ここで解釈する（ほかの演算子や名前があれば typecheck）。setbbox と ucache は読み飛ばす。
/// </para>
/// </summary>
public static class UserPathOps
{
    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("ucache", 0, _ => { });
        interp.RegisterOperator("uappend", 1, UAppend);
        interp.RegisterOperator("ufill", 1, i => UFill(i, evenOdd: false));
        interp.RegisterOperator("ueofill", 1, i => UFill(i, evenOdd: true));
        interp.RegisterOperator("ustroke", 1, UStroke);
        interp.RegisterOperator("ustrokepath", 1, UStrokePath);
        interp.RegisterOperator("upath", 1, UPath);

        interp.RegisterOperator("infill", 1, i => InPath(i, Target.Fill));
        interp.RegisterOperator("ineofill", 1, i => InPath(i, Target.EvenOddFill));
        interp.RegisterOperator("instroke", 1, i => InPath(i, Target.Stroke));
        interp.RegisterOperator("inufill", 2, i => InUserPath(i, Target.Fill));
        interp.RegisterOperator("inueofill", 2, i => InUserPath(i, Target.EvenOddFill));
        interp.RegisterOperator("inustroke", 2, i => InUserPath(i, Target.Stroke));
    }

    // ---- ユーザーパスの解釈 ----

    private static readonly (string Name, int Operands)[] Codes =
    [
        ("setbbox", 4), ("moveto", 2), ("rmoveto", 2), ("lineto", 2), ("rlineto", 2), ("curveto", 6), ("rcurveto", 6),
        ("arc", 5), ("arcn", 5), ("arct", 5), ("closepath", 0), ("ucache", 0),
    ];

    private static readonly Dictionary<string, int> OperandCounts = Codes.ToDictionary(c => c.Name, c => c.Operands);

    /// <summary>ユーザーパスを（演算子名, 数値）の並びにする。形が正しくなければ typecheck / rangecheck（パスはまだ変えない）。</summary>
    private static List<(string Name, double[] Operands)> Parse(PsObject userPath)
    {
        if (userPath is not PsArray array)
        {
            throw PsException.TypeCheck("a user path must be an array or a procedure");
        }

        var result = new List<(string, double[])>();
        if (array.Length == 2 && array[1] is PsString operators && array[0] is PsString or PsArray)
        {
            // 符号化ユーザーパス
            var numbers = array[0] switch
            {
                PsString s => EncodedNumberString.Decode(s),
                PsArray a => a.Items.Select(ToNumber).ToArray(),
                _ => [],
            };
            var position = 0;
            var codes = operators.ToArray();
            for (var k = 0; k < codes.Length; k++)
            {
                var repeat = 1;
                if (codes[k] >= 32)
                {
                    repeat = codes[k] - 32;
                    if (++k >= codes.Length)
                    {
                        throw PsException.RangeCheck("a repeat count must be followed by an operator");
                    }
                }

                if (codes[k] >= Codes.Length)
                {
                    throw PsException.RangeCheck($"unknown user path operator code {codes[k]}");
                }

                var (name, count) = Codes[codes[k]];
                for (var r = 0; r < repeat; r++)
                {
                    if (position + count > numbers.Length)
                    {
                        throw PsException.RangeCheck("the user path has too few numbers");
                    }

                    result.Add((name, numbers[position..(position + count)]));
                    position += count;
                }
            }

            return result;
        }

        var pending = new List<double>();
        foreach (var item in array.Items)
        {
            switch (item)
            {
                case PsInt or PsReal:
                    pending.Add(ToNumber(item));
                    break;
                case PsName or PsOperator:
                    var name = item is PsName n ? n.Name : ((PsOperator)item).Name;
                    if (!OperandCounts.TryGetValue(name, out var count) || pending.Count != count)
                    {
                        throw PsException.TypeCheck($"'{name}' cannot be used in a user path here");
                    }

                    result.Add((name, [.. pending]));
                    pending.Clear();
                    break;
                default:
                    throw PsException.TypeCheck("a user path may contain only numbers and path operators");
            }
        }

        if (pending.Count > 0)
        {
            throw PsException.TypeCheck("numbers left over at the end of the user path");
        }

        return result;
    }

    private static double ToNumber(PsObject o) => o switch
    {
        PsInt n => n.Value,
        PsReal r => r.Value,
        _ => throw PsException.TypeCheck("a user path may contain only numbers and path operators"),
    };

    /// <summary>解釈したユーザーパスを <paramref name="gs"/> の現在のパスに加える。</summary>
    private static void Apply(GraphicsState gs, List<(string Name, double[] Operands)> ops)
    {
        foreach (var (name, v) in ops)
        {
            switch (name)
            {
                case "moveto": gs.MoveTo(v[0], v[1]); break;
                case "rmoveto": gs.RelativeMoveTo(v[0], v[1]); break;
                case "lineto": gs.LineTo(v[0], v[1]); break;
                case "rlineto": gs.RelativeLineTo(v[0], v[1]); break;
                case "curveto": gs.CurveTo(v[0], v[1], v[2], v[3], v[4], v[5]); break;
                case "rcurveto": gs.RelativeCurveTo(v[0], v[1], v[2], v[3], v[4], v[5]); break;
                case "arc": gs.Arc(v[0], v[1], v[2], v[3], v[4], clockwise: false); break;
                case "arcn": gs.Arc(v[0], v[1], v[2], v[3], v[4], clockwise: true); break;
                case "arct": gs.ArcTo(v[0], v[1], v[2], v[3], v[4]); break;
                case "closepath": gs.ClosePath(); break;
                default: break;   // setbbox・ucache
            }
        }
    }

    /// <summary>ユーザーパスだけからなるパス（デバイス空間。現在のパスは変えない）。</summary>
    private static SKPath BuildPath(PsInterpreter i, PsObject userPath)
    {
        var ops = Parse(userPath);
        using var temp = i.Graphics.Clone();
        temp.NewPath();
        Apply(temp, ops);
        return temp.SnapshotPath();
    }

    /// <summary><c>userpath uappend</c>: ユーザーパスを現在のパスに加える。</summary>
    private static void UAppend(PsInterpreter i)
    {
        var ops = Parse(i.Operands.Peek());
        var gs = i.Graphics;
        using var before = gs.SnapshotPath();
        try
        {
            Apply(gs, ops);
        }
        catch (PsException)
        {
            gs.ReplacePath(before);   // 途中まで加えた分を戻す
            throw;
        }

        i.Operands.Discard(1);
    }

    /// <summary><c>userpath ufill|ueofill</c>: ユーザーパスを塗る（現在のパスは変えない）。</summary>
    private static void UFill(PsInterpreter i, bool evenOdd)
    {
        using var path = BuildPath(i, i.Operands.Peek());
        i.Operands.Discard(1);
        i.Renderer.Fill(i.Graphics, path, evenOdd);
    }

    /// <summary>トップが行列（6 個の数値の配列）なら、それを読んで深さ 1 を返す。</summary>
    private static (SKMatrix? Matrix, int Depth) PeekMatrix(OperandStack ops)
    {
        if (ops.Peek() is PsArray { Length: 6 } m && m.Items.All(o => o is PsInt or PsReal) && ops.Count >= 2)
        {
            return (GraphicsOps.ToMatrix(m), 1);
        }

        return (null, 0);
    }

    /// <summary><c>userpath [matrix] ustroke</c>: ユーザーパスを線描する。行列は線幅・破線を解釈する空間に連結する（rectstroke と同じ）。</summary>
    private static void UStroke(PsInterpreter i)
    {
        var (matrix, depth) = PeekMatrix(i.Operands);
        using var path = BuildPath(i, i.Operands.Peek(depth));
        i.Operands.Discard(depth + 1);
        var gs = i.Graphics;
        i.Renderer.Stroke(gs, path, matrix is { } m ? gs.Ctm.PreConcat(m) : null);
    }

    /// <summary><c>userpath [matrix] ustrokepath</c>: 現在のパスを、ユーザーパスを線描したときの輪郭で置き換える。</summary>
    private static void UStrokePath(PsInterpreter i)
    {
        var (matrix, depth) = PeekMatrix(i.Operands);
        using var path = BuildPath(i, i.Operands.Peek(depth));
        var gs = i.Graphics;
        using var outline = SkiaRenderer.StrokeOutline(gs, path, matrix is { } m ? gs.Ctm.PreConcat(m) : null);
        i.Operands.Discard(depth + 1);
        gs.ReplacePath(outline);
    }

    /// <summary>
    /// <c>bool upath → userpath</c>: 現在のパスをユーザーパス（現在のユーザー空間の座標。実行可能な配列）にする。
    /// 先頭は <c>llx lly urx ury setbbox</c>（bool が true ならさらに前に <c>ucache</c>）。
    /// </summary>
    private static void UPath(PsInterpreter i)
    {
        var withCache = i.Operands.Peek<PsBool>().Value;
        var gs = i.Graphics;
        if (!gs.Ctm.TryInvert(out var inverse))
        {
            throw PsException.UndefinedResult();
        }

        using var path = gs.SnapshotPath();
        using var userPath = new SKPath(path);
        userPath.Transform(inverse);
        var bounds = userPath.PointCount > 0 ? userPath.Bounds : SKRect.Empty;

        var items = new List<PsObject>();
        void Number(float v) => items.Add(new PsReal(GraphicsOps.ToDouble(v)));
        void Operator(string name) => items.Add(PsName.Executable(name));
        if (withCache)
        {
            Operator("ucache");
        }

        Number(bounds.Left);
        Number(bounds.Top);
        Number(bounds.Right);
        Number(bounds.Bottom);
        Operator("setbbox");
        foreach (var e in PathTools.Elements(userPath))
        {
            foreach (var p in e.Points)
            {
                Number(p.X);
                Number(p.Y);
            }

            Operator(e.Kind switch
            {
                PathElementKind.MoveTo => "moveto",
                PathElementKind.LineTo => "lineto",
                PathElementKind.CurveTo => "curveto",
                _ => "closepath",
            });
        }

        i.Operands.Discard(1);
        i.Operands.Push(new PsArray([.. items]).AsExecutable());
    }

    // ---- 内側の判定 ----

    private enum Target
    {
        Fill,
        EvenOddFill,
        Stroke,
    }

    /// <summary>判定に使う「点」または「領域（アパーチャ）」。点は (x, y)、領域はデバイス空間のパス。</summary>
    private sealed record Aperture(SKPoint? Point, SKPath? Area);

    /// <summary>
    /// 深さ <paramref name="depth"/> から、点（x y の 2 つの数値）かユーザーパス（領域）を読む。スタックは変えない。
    /// 戻り値の Consumed は占めるオペランドの数。
    /// </summary>
    private static (Aperture Aperture, int Consumed) PeekAperture(PsInterpreter i, int depth)
    {
        var ops = i.Operands;
        ops.EnsureCount(depth + 1);
        switch (ops.Peek(depth))
        {
            case PsArray userPath:
                return (new Aperture(null, BuildPath(i, userPath)), 1);
            case PsInt or PsReal:
                ops.EnsureCount(depth + 2);
                var (x, y) = (ops.PeekNumber(depth + 1), ops.PeekNumber(depth));
                return (new Aperture(i.Graphics.ToDevice(x, y), null), 2);
            default:
                throw PsException.TypeCheck("expected x y or a user path");
        }
    }

    /// <summary>
    /// 判定の対象の領域（デバイス空間）。塗りは塗りつぶし規則を付けたパス、線描は線の輪郭。
    /// </summary>
    private static SKPath TargetArea(GraphicsState gs, SKPath path, Target target, SKMatrix? strokeMatrix = null)
    {
        if (target == Target.Stroke)
        {
            return SkiaRenderer.StrokeOutline(gs, path, strokeMatrix);
        }

        var area = new SKPath(path) { FillType = target == Target.EvenOddFill ? SKPathFillType.EvenOdd : SKPathFillType.Winding };
        return area;
    }

    /// <summary>
    /// 点か領域が対象の領域に重なるか。点は、その点を含むピクセルが塗られるかを近似して、
    /// 境界のわずかに内側にある場合も含めるよう 4 方向にずらした点でも調べる。
    /// </summary>
    private static bool Hits(SKPath area, Aperture aperture)
    {
        if (aperture.Point is { } p)
        {
            const float e = 0.01f;
            return area.Contains(p.X, p.Y) || area.Contains(p.X - e, p.Y) || area.Contains(p.X + e, p.Y)
                || area.Contains(p.X, p.Y - e) || area.Contains(p.X, p.Y + e);
        }

        using var intersection = area.Op(aperture.Area!, SKPathOp.Intersect);
        return intersection is not null && !intersection.TightBounds.IsEmpty;
    }

    /// <summary><c>x y infill|ineofill|instroke → bool</c> / <c>userpath infill|ineofill|instroke → bool</c>（現在のパスに対して）。</summary>
    private static void InPath(PsInterpreter i, Target target)
    {
        var (aperture, consumed) = PeekAperture(i, 0);
        using var apertureArea = aperture.Area;
        var gs = i.Graphics;
        using var path = gs.SnapshotPath();
        using var area = TargetArea(gs, path, target);
        var result = Hits(area, aperture);
        i.Operands.Discard(consumed);
        i.Operands.Push(result);
    }

    /// <summary>
    /// <c>x y userpath inufill|inueofill → bool</c> / <c>userpath1 userpath2 inufill|inueofill → bool</c>、
    /// <c>x y userpath [matrix] inustroke → bool</c> / <c>userpath1 userpath2 [matrix] inustroke → bool</c>（ユーザーパスに対して）。
    /// </summary>
    private static void InUserPath(PsInterpreter i, Target target)
    {
        var (matrix, depth) = target == Target.Stroke ? PeekMatrix(i.Operands) : (null, 0);
        var ops = i.Operands;
        ops.EnsureCount(depth + 2);
        if (ops.Peek(depth) is not PsArray userPath)
        {
            throw PsException.TypeCheck("expected a user path");
        }

        var gs = i.Graphics;
        using var path = BuildPath(i, userPath);
        var (aperture, consumed) = PeekAperture(i, depth + 1);
        using var apertureArea = aperture.Area;
        using var area = TargetArea(gs, path, target, matrix is { } m ? gs.Ctm.PreConcat(m) : null);
        var result = Hits(area, aperture);
        ops.Discard(depth + 1 + consumed);
        ops.Push(result);
    }
}
