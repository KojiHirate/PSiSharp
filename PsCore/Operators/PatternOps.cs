using PsCore.Engine;
using PsCore.Graphics;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Operators;

/// <summary>
/// パターンと色空間: makepattern setpattern setcolorspace currentcolorspace setcolor currentcolor（PLRM 4.8・4.9）。
/// <list type="bullet">
/// <item>色空間は DeviceGray / DeviceRGB / DeviceCMYK（CalGray・CalRGB・<c>[/ICCBased &lt;&lt;/N n&gt;&gt;]</c> は成分数で代替）と
/// <c>/Pattern</c>・<c>[/Pattern 下地の色空間]</c>。Indexed・Separation・DeviceN などは未対応（rangecheck）。</item>
/// <item><c>setgray</c> などは色空間もその装置色空間に変える。</item>
/// <item>パターンで塗れるのは fill / eofill / stroke / rectfill / rectstroke / show / imagemask。</item>
/// </list>
/// </summary>
public static class PatternOps
{
    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("makepattern", 2, MakePattern);
        interp.RegisterOperator("setpattern", 1, SetPattern);
        interp.RegisterOperator("setcolorspace", 1, SetColorSpace);
        interp.RegisterOperator("currentcolorspace", 0, CurrentColorSpace);
        interp.RegisterOperator("setcolor", 1, SetColor);
        interp.RegisterOperator("currentcolor", 0, CurrentColor);
    }

    /// <summary>
    /// <c>dict matrix makepattern → pattern</c>: パターン辞書を複製して <c>/Implementation</c> を加えたものを返す。
    /// パターン空間は「matrix × その時点の CTM」。タイリングパターンはここで PaintProc を実行してセルを記録する。
    /// </summary>
    private static void MakePattern(PsInterpreter i)
    {
        var ops = i.Operands;
        var matrix = GraphicsOps.ToMatrix(ops.Peek<PsArray>(0));
        var dict = ops.Peek<PsDict>(1);
        var patternMatrix = i.Graphics.Ctm.PreConcat(matrix);

        Pattern pattern;
        PsArray? paintProc = null;
        var type = DictReader.Int(dict, "PatternType");
        switch (type)
        {
            case 1:
                var paintType = DictReader.Int(dict, "PaintType");
                var tilingType = DictReader.Int(dict, "TilingType");
                var box = DictReader.Numbers(dict, "BBox");
                var xStep = DictReader.Number(dict, "XStep");
                var yStep = DictReader.Number(dict, "YStep");
                paintProc = DictReader.Get<PsArray>(dict, "PaintProc");
                if (!paintProc.IsExecutable)
                {
                    throw PsException.TypeCheck("/PaintProc must be a procedure");
                }

                if (paintType is not (1 or 2) || tilingType is < 1 or > 3 || box.Length != 4 || xStep == 0 || yStep == 0)
                {
                    throw PsException.RangeCheck("invalid tiling pattern dictionary");
                }

                var bbox = new SKRect(
                    (float)Math.Min(box[0], box[2]), (float)Math.Min(box[1], box[3]),
                    (float)Math.Max(box[0], box[2]), (float)Math.Max(box[1], box[3]));
                pattern = Pattern.CreateTiling(patternMatrix, paintType, bbox, xStep, yStep);
                break;
            case 2:
                pattern = Pattern.CreateShading(patternMatrix, Shading.FromDictionary(DictReader.Get<PsDict>(dict, "Shading"), i));
                break;
            default:
                throw PsException.RangeCheck($"unsupported PatternType {type}");
        }

        ops.Discard(2);
        var copy = new PsDict(dict.Count + 1);
        foreach (var (key, value) in dict.Entries)
        {
            copy.Put(key, value);
        }

        copy.Put("Implementation", new PsPattern(pattern));
        if (paintProc is null)
        {
            ops.Push(copy);
            return;
        }

        // セル用のグラフィックス状態: makepattern の時点の状態で、CTM をパターン空間、クリップを /BBox にしたもの
        var cell = i.Graphics.Clone();
        cell.Ctm = patternMatrix;
        cell.NewPath();
        cell.InitClip();
        cell.ClipTo(cell.CreateRectPath(pattern.BBox.Left, pattern.BBox.Top, pattern.BBox.Width, pattern.BBox.Height));
        var deviceBounds = patternMatrix.MapRect(pattern.BBox);
        i.Execution.Push(new PatternFrame(copy, pattern, paintProc, cell, deviceBounds));
    }

    /// <summary>
    /// <c>pattern setpattern</c> / <c>comp1 … compn pattern setpattern</c>（色なしパターン）。
    /// 色空間が Pattern でなければ <c>[/Pattern 現在の色空間]</c> にしてから <c>setcolor</c> と同じことをする。
    /// </summary>
    private static void SetPattern(PsInterpreter i)
    {
        var dict = i.Operands.Peek<PsDict>();
        var pattern = PatternOf(dict);
        var gs = i.Graphics;
        var space = gs.ColorSpace;
        ColorSpace? baseSpace;
        if (IsPatternSpace(space))
        {
            baseSpace = space is PsArray { Length: > 1 } ? gs.Space : null;
        }
        else
        {
            space = new PsArray([PsName.Literal("Pattern"), space]);
            baseSpace = gs.Space;   // 今の色空間が下地になる
        }

        ApplyPattern(i, space, baseSpace, dict, pattern);
    }

    /// <summary><c>array|name setcolorspace</c>: 色空間を変え、色をその初期値にする（Pattern は何も塗らないパターン）。</summary>
    private static void SetColorSpace(PsInterpreter i)
    {
        var space = i.Operands.Peek();
        var family = space switch
        {
            PsName name => name.Name,
            PsArray { Length: > 0 } array when array[0] is PsName name => name.Name,
            _ => throw PsException.TypeCheck("a color space must be a name or an array"),
        };

        var gs = i.Graphics;
        if (family == "Pattern")
        {
            // 下地の色空間（色なしパターンの色）を検査して読む
            var baseSpace = space is PsArray { Length: > 1 } withBase ? ColorSpace.From(withBase[1], i) : ColorSpace.DeviceGray;
            i.Operands.Pop();
            gs.SetDeviceColor(space, [], SKColors.Black, baseSpace);
            gs.Pattern = new PatternPaint(Pattern.None, SKColors.Black);
            return;
        }

        var parsed = ColorSpace.From(space, i);
        var initial = parsed.InitialColor;
        i.Operands.Pop();
        gs.SetDeviceColor(space, initial, parsed.ToColor(initial), parsed);
    }

    /// <summary><c>currentcolorspace → array</c>（名前で設定した色空間も 1 要素の配列で返す）。</summary>
    private static void CurrentColorSpace(PsInterpreter i) =>
        i.Operands.Push(i.Graphics.ColorSpace is PsArray array ? array : new PsArray([i.Graphics.ColorSpace]));

    /// <summary>
    /// <c>comp1 … compn setcolor</c>（現在の色空間の成分。0〜1 に丸める）、
    /// Pattern 色空間では <c>pattern setcolor</c> / <c>comp1 … compn pattern setcolor</c>。
    /// </summary>
    private static void SetColor(PsInterpreter i)
    {
        var gs = i.Graphics;
        if (IsPatternSpace(gs.ColorSpace))
        {
            var dict = i.Operands.Peek<PsDict>();
            ApplyPattern(i, gs.ColorSpace, gs.ColorSpace is PsArray { Length: > 1 } ? gs.Space : null, dict, PatternOf(dict));
            return;
        }

        var space = gs.Space;
        var values = i.Operands.PopNumbers(space.Components).Select((v, k) => space.Clamp(k, v)).ToArray();
        gs.SetDeviceColor(gs.ColorSpace, values, space.ToColor(values), space);
    }

    /// <summary><c>currentcolor → comp1 … compn</c>（Pattern 色空間では続けてパターン辞書。未設定なら null）。</summary>
    private static void CurrentColor(PsInterpreter i)
    {
        var gs = i.Graphics;
        foreach (var v in gs.ColorValues)
        {
            i.Operands.Push(v);
        }

        if (IsPatternSpace(gs.ColorSpace))
        {
            i.Operands.Push(gs.PatternDict is { } dict ? dict : PsNull.Instance);
        }
    }

    /// <summary>パターンを現在の色にする。色なしパターンは下地の色空間の成分をパターン辞書の下から取る。</summary>
    private static void ApplyPattern(PsInterpreter i, PsObject space, ColorSpace? baseSpace, PsDict dict, Pattern pattern)
    {
        var ops = i.Operands;
        double[] values = [];
        var color = SKColors.Black;
        if (pattern.IsUncolored)
        {
            var under = baseSpace ?? throw PsException.RangeCheck("an uncolored pattern needs a Pattern color space with an underlying color space");
            var n = under.Components;
            ops.EnsureCount(n + 1);
            values = Enumerable.Range(1, n).Select(k => under.Clamp(k - 1, ops.PeekNumber(n + 1 - k))).ToArray();
            color = under.ToColor(values);
            ops.Discard(n + 1);
        }
        else
        {
            ops.Pop();
        }

        var gs = i.Graphics;
        gs.SetDeviceColor(space, values, color, baseSpace ?? ColorSpace.DeviceGray);
        gs.Pattern = new PatternPaint(pattern, color);
        gs.PatternDict = dict;
    }

    private static Pattern PatternOf(PsDict dict) =>
        dict.TryGet("Implementation", out var value) && value is PsPattern p
            ? p.Pattern
            : throw PsException.TypeCheck("not a pattern made by makepattern");

    private static bool IsPatternSpace(PsObject space) => space switch
    {
        PsName { Name: "Pattern" } => true,
        PsArray { Length: > 0 } array => array[0] is PsName { Name: "Pattern" },
        _ => false,
    };
}
