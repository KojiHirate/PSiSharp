using PsCore.Engine;
using PsCore.Graphics;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Operators;

/// <summary>
/// グラフィックス状態・座標変換:
/// gsave grestore grestoreall initgraphics setlinewidth currentlinewidth setlinecap setlinejoin
/// setrgbcolor setgray setcmykcolor translate scale rotate concat matrix currentmatrix setmatrix
/// <para>
/// 行列は PostScript の 6 要素配列 <c>[a b c d tx ty]</c>（x' = a·x + c·y + tx, y' = b·x + d·y + ty）で表す。
/// </para>
/// </summary>
public static class GraphicsOps
{
    /// <summary><c>gstate currentgstate → gstate</c>: 現在のグラフィックス状態を gstate オブジェクトに複製する。</summary>
    private static void CurrentGState(PsInterpreter i)
    {
        var target = i.Operands.Peek<PsGState>();
        var old = target.Content.State;
        target.Content.State = i.Graphics.Clone();
        if (!ReferenceEquals(old, i.Graphics))
        {
            old.Dispose();
        }
    }

    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("gsave", 0, i => i.GSave());
        interp.RegisterOperator("grestore", 0, i => i.GRestore());
        interp.RegisterOperator("grestoreall", 0, i => i.GRestoreAll());
        interp.RegisterOperator("initgraphics", 0, i => i.InitGraphics());

        // グラフィックス状態オブジェクト（Level 2）とクリップのスタック（LanguageLevel 3）
        interp.RegisterOperator("gstate", 0, i => i.Operands.Push(new PsGState(new PsGState.Holder(i.Graphics.Clone()))));
        interp.RegisterOperator("currentgstate", 1, CurrentGState);
        interp.RegisterOperator("setgstate", 1, i => i.SetGraphics(i.Operands.Pop<PsGState>().Content.State));
        interp.RegisterOperator("clipsave", 0, i => i.Graphics.ClipSave());
        interp.RegisterOperator("cliprestore", 0, i => i.Graphics.ClipRestore());

        interp.RegisterOperator("setlinewidth", 1, i => i.Graphics.LineWidth = Math.Abs(i.Operands.PopNumber()));
        interp.RegisterOperator("currentlinewidth", 0, i => i.Operands.Push(i.Graphics.LineWidth));
        interp.RegisterOperator("setlinecap", 1, i => i.Graphics.LineCap = PopEnum(i, [SKStrokeCap.Butt, SKStrokeCap.Round, SKStrokeCap.Square]));
        interp.RegisterOperator("setlinejoin", 1, i => i.Graphics.LineJoin = PopEnum(i, [SKStrokeJoin.Miter, SKStrokeJoin.Round, SKStrokeJoin.Bevel]));
        interp.RegisterOperator("setmiterlimit", 1, SetMiterLimit);
        interp.RegisterOperator("currentmiterlimit", 0, i => i.Operands.Push(i.Graphics.MiterLimit));
        interp.RegisterOperator("setdash", 2, SetDash);
        interp.RegisterOperator("currentdash", 0, CurrentDash);
        interp.RegisterOperator("setrgbcolor", 3, SetRgbColor);
        interp.RegisterOperator("setgray", 1, SetGray);
        interp.RegisterOperator("setcmykcolor", 4, SetCmykColor);

        interp.RegisterOperator("translate", 2, i => Transform(i, 2, v => SKMatrix.CreateTranslation((float)v[0], (float)v[1])));
        interp.RegisterOperator("scale", 2, i => Transform(i, 2, v => SKMatrix.CreateScale((float)v[0], (float)v[1])));
        interp.RegisterOperator("rotate", 1, i => Transform(i, 1, v => Rotation(v[0])));
        interp.RegisterOperator("concat", 1, i => i.Graphics.Concat(ToMatrix(i.Operands.Peek<PsArray>(), andPop: i)));
        interp.RegisterOperator("matrix", 0, i => i.Operands.Push(ToArray(SKMatrix.Identity)));
        interp.RegisterOperator("currentmatrix", 1, CurrentMatrix);
        interp.RegisterOperator("setmatrix", 1, i => i.Graphics.Ctm = ToMatrix(i.Operands.Peek<PsArray>(), andPop: i));

        // 座標の変換と行列
        interp.RegisterOperator("transform", 2, i => MapPoint(i, inverse: false, delta: false));
        interp.RegisterOperator("itransform", 2, i => MapPoint(i, inverse: true, delta: false));
        interp.RegisterOperator("dtransform", 2, i => MapPoint(i, inverse: false, delta: true));
        interp.RegisterOperator("idtransform", 2, i => MapPoint(i, inverse: true, delta: true));
        interp.RegisterOperator("invertmatrix", 2, InvertMatrix);
        interp.RegisterOperator("identmatrix", 1, i => StoreInto(i, SKMatrix.Identity));
        interp.RegisterOperator("defaultmatrix", 1, i => StoreInto(i, i.DefaultMatrix));
        interp.RegisterOperator("initmatrix", 0, i => i.Graphics.Ctm = i.DefaultMatrix);
        interp.RegisterOperator("concatmatrix", 3, ConcatMatrix);

        // 現在の値
        interp.RegisterOperator("currentlinecap", 0, i => i.Operands.Push(i.Graphics.LineCap switch { SKStrokeCap.Butt => 0, SKStrokeCap.Round => 1, _ => 2 }));
        interp.RegisterOperator("currentlinejoin", 0, i => i.Operands.Push(i.Graphics.LineJoin switch { SKStrokeJoin.Miter => 0, SKStrokeJoin.Round => 1, _ => 2 }));
        interp.RegisterOperator("currentgray", 0, CurrentGray);
        interp.RegisterOperator("currentrgbcolor", 0, CurrentRgbColor);
        interp.RegisterOperator("currentcmykcolor", 0, CurrentCmykColor);
        interp.RegisterOperator("sethsbcolor", 3, SetHsbColor);
        interp.RegisterOperator("currenthsbcolor", 0, CurrentHsbColor);

        // 描画に影響しない（記録して current… で返すだけの）パラメータ
        interp.RegisterOperator("setflat", 1, i => i.Graphics.Flatness = Math.Clamp(i.Operands.PopNumber(), 0.2, 100));
        interp.RegisterOperator("currentflat", 0, i => i.Operands.Push(i.Graphics.Flatness));
        interp.RegisterOperator("setstrokeadjust", 1, i => i.Graphics.StrokeAdjust = i.Operands.Pop<PsBool>().Value);
        interp.RegisterOperator("currentstrokeadjust", 0, i => i.Operands.Push(i.Graphics.StrokeAdjust));
        interp.RegisterOperator("setoverprint", 1, i => i.Graphics.Overprint = i.Operands.Pop<PsBool>().Value);
        interp.RegisterOperator("currentoverprint", 0, i => i.Operands.Push(i.Graphics.Overprint));
        interp.RegisterOperator("setsmoothness", 1, i => i.Graphics.Smoothness = Math.Clamp(i.Operands.PopNumber(), 0, 1));
        interp.RegisterOperator("currentsmoothness", 0, i => i.Operands.Push(i.Graphics.Smoothness));
    }

    /// <summary>
    /// <c>x y [matrix] transform|itransform|dtransform|idtransform → x' y'</c>。行列を省略すると CTM（ユーザー空間 ↔ デバイス空間）。
    /// d が付くものは平行移動を含めない（距離の変換）。i が付くものは逆変換（行列が逆にできなければ undefinedresult）。
    /// </summary>
    private static void MapPoint(PsInterpreter i, bool inverse, bool delta)
    {
        var ops = i.Operands;
        SKMatrix m;
        var depth = 0;
        if (ops.Peek() is PsArray array)
        {
            m = ToMatrix(array);
            depth = 1;
            ops.EnsureCount(3);
        }
        else
        {
            m = i.Graphics.Ctm;
        }

        var y = ops.PeekNumber(depth);
        var x = ops.PeekNumber(depth + 1);

        // 単精度の SKMatrix ではなく倍精度で計算する（逆変換も）
        double a = m.ScaleX, b = m.SkewY, c = m.SkewX, d = m.ScaleY, tx = delta ? 0 : m.TransX, ty = delta ? 0 : m.TransY;
        double rx, ry;
        if (inverse)
        {
            var det = a * d - b * c;
            if (det == 0)
            {
                throw PsException.UndefinedResult();
            }

            (rx, ry) = ((d * (x - tx) - c * (y - ty)) / det, (a * (y - ty) - b * (x - tx)) / det);
        }
        else
        {
            (rx, ry) = (a * x + c * y + tx, b * x + d * y + ty);
        }

        ops.Discard(depth + 2);
        ops.Push(rx);
        ops.Push(ry);
    }

    /// <summary><c>matrix1 matrix2 invertmatrix → matrix2</c></summary>
    private static void InvertMatrix(PsInterpreter i)
    {
        var ops = i.Operands;
        var target = ops.Peek<PsArray>(0);
        var source = ToMatrix(ops.Peek<PsArray>(1));
        if (target.Length != 6)
        {
            throw PsException.RangeCheck("matrix must have 6 elements");
        }

        if (!source.TryInvert(out var inverse))
        {
            throw PsException.UndefinedResult();
        }

        ops.Discard(2);
        Store(inverse, target);
        ops.Push(target);
    }

    /// <summary>
    /// <c>matrix1 matrix2 matrix3 concatmatrix → matrix3</c>: matrix1 × matrix2（matrix1 で変換してから matrix2 で変換する行列）を
    /// matrix3 に書いて返す。倍精度で計算する（transform などと同じ）。
    /// </summary>
    private static void ConcatMatrix(PsInterpreter i)
    {
        var ops = i.Operands;
        var target = ops.Peek<PsArray>(0);
        var a = Elements(ops.Peek<PsArray>(2));
        var b = Elements(ops.Peek<PsArray>(1));
        if (target.Length != 6)
        {
            throw PsException.RangeCheck("matrix must have 6 elements");
        }

        double[] product =
        [
            a[0] * b[0] + a[1] * b[2],
            a[0] * b[1] + a[1] * b[3],
            a[2] * b[0] + a[3] * b[2],
            a[2] * b[1] + a[3] * b[3],
            a[4] * b[0] + a[5] * b[2] + b[4],
            a[4] * b[1] + a[5] * b[3] + b[5],
        ];
        ops.Discard(3);
        for (var k = 0; k < 6; k++)
        {
            target[k] = new PsReal(product[k]);
        }

        ops.Push(target);
    }

    /// <summary>行列の 6 つの要素（倍精度）。6 要素でなければ rangecheck、数でなければ typecheck。</summary>
    private static double[] Elements(PsArray matrix)
    {
        if (matrix.Length != 6)
        {
            throw PsException.RangeCheck("matrix must have 6 elements");
        }

        return [.. matrix.Items.Select(o => o switch
        {
            PsInt n => n.Value,
            PsReal r => r.Value,
            _ => throw PsException.TypeCheck("matrix elements must be numbers"),
        })];
    }
    /// <summary><c>matrix identmatrix|defaultmatrix → matrix</c>: 行列を書き込んで返す。</summary>
    private static void StoreInto(PsInterpreter i, SKMatrix m)
    {
        var target = i.Operands.Peek<PsArray>();
        if (target.Length != 6)
        {
            throw PsException.RangeCheck("matrix must have 6 elements");
        }

        Store(m, target);
    }

    // 現在の色の成分（色空間が違えば今の色から換算する）
    private static (double R, double G, double B) CurrentRgb(GraphicsState gs) =>
        gs.Space == ColorSpace.DeviceRGB && gs.ColorValues.Length == 3
            ? (gs.ColorValues[0], gs.ColorValues[1], gs.ColorValues[2])
            : gs.Space == ColorSpace.DeviceGray && gs.ColorValues.Length == 1
                ? (gs.ColorValues[0], gs.ColorValues[0], gs.ColorValues[0])
                : (gs.Color.Red / 255.0, gs.Color.Green / 255.0, gs.Color.Blue / 255.0);

    /// <summary><c>currentgray → gray</c>（RGB からは NTSC の重み 0.3 R + 0.59 G + 0.11 B）</summary>
    private static void CurrentGray(PsInterpreter i)
    {
        var gs = i.Graphics;
        if (gs.Space == ColorSpace.DeviceGray && gs.ColorValues.Length == 1)
        {
            i.Operands.Push(gs.ColorValues[0]);
            return;
        }

        var (r, g, b) = CurrentRgb(gs);
        i.Operands.Push(0.3 * r + 0.59 * g + 0.11 * b);
    }

    private static void CurrentRgbColor(PsInterpreter i)
    {
        var (r, g, b) = CurrentRgb(i.Graphics);
        i.Operands.Push(r);
        i.Operands.Push(g);
        i.Operands.Push(b);
    }

    /// <summary><c>currentcmykcolor → c m y k</c>（CMYK 以外からは c = 1 − r などの単純変換、k = 0）</summary>
    private static void CurrentCmykColor(PsInterpreter i)
    {
        var gs = i.Graphics;
        double[] cmyk;
        if (gs.Space == ColorSpace.DeviceCMYK && gs.ColorValues.Length == 4)
        {
            cmyk = gs.ColorValues;
        }
        else if (gs.Space == ColorSpace.DeviceGray && gs.ColorValues.Length == 1)
        {
            cmyk = [0, 0, 0, 1 - gs.ColorValues[0]];
        }
        else
        {
            var (r, g, b) = CurrentRgb(gs);
            cmyk = [1 - r, 1 - g, 1 - b, 0];
        }

        foreach (var v in cmyk)
        {
            i.Operands.Push(v);
        }
    }

    /// <summary><c>hue saturation brightness sethsbcolor</c>（RGB に変換して DeviceRGB で設定する）</summary>
    private static void SetHsbColor(PsInterpreter i)
    {
        var v = i.Operands.PopNumbers(3).Select(x => Math.Clamp(x, 0, 1)).ToArray();
        var (h, s, b) = (v[0], v[1], v[2]);
        var sector = h * 6 % 6;
        var k = (int)Math.Floor(sector);
        var f = sector - k;
        double p = b * (1 - s), q = b * (1 - s * f), t = b * (1 - s * (1 - f));
        double[] rgb = k switch
        {
            0 => [b, t, p],
            1 => [q, b, p],
            2 => [p, b, t],
            3 => [p, q, b],
            4 => [t, p, b],
            _ => [b, p, q],
        };
        SetDeviceColor(i, "DeviceRGB", rgb);
    }

    private static void CurrentHsbColor(PsInterpreter i)
    {
        var (r, g, b) = CurrentRgb(i.Graphics);
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        var saturation = max == 0 ? 0 : delta / max;
        double hue = 0;
        if (delta > 0)
        {
            hue = max == r ? (g - b) / delta : max == g ? 2 + (b - r) / delta : 4 + (r - g) / delta;
            hue = (hue / 6 + 1) % 1;
        }

        i.Operands.Push(hue);
        i.Operands.Push(saturation);
        i.Operands.Push(max);
    }

    /// <summary>PostScript の行列配列 <c>[a b c d tx ty]</c> を <see cref="SKMatrix"/> に変換する。</summary>
    public static SKMatrix ToMatrix(PsArray array, PsInterpreter? andPop = null)
    {
        if (array.Length != 6)
        {
            throw PsException.RangeCheck("matrix must have 6 elements");
        }

        var v = array.Items.Select(o => o switch
        {
            PsInt n => (float)n.Value,
            PsReal r => (float)r.Value,
            _ => throw PsException.TypeCheck("matrix elements must be numbers"),
        }).ToArray();
        andPop?.Operands.Pop();
        return new SKMatrix(v[0], v[2], v[4], v[1], v[3], v[5], 0, 0, 1);
    }

    /// <summary><see cref="SKMatrix"/> を新しい 6 要素の行列配列に変換する。</summary>
    public static PsArray ToArray(SKMatrix m)
    {
        var array = new PsArray(new PsObject[6]);
        Store(m, array);
        return array;
    }

    /// <summary>PostScript の <c>rotate</c> 行列 <c>[cos sin −sin cos 0 0]</c>（度数法）。</summary>
    public static SKMatrix Rotation(double degrees)
    {
        var c = (float)double.CosPi(degrees / 180);
        var s = (float)double.SinPi(degrees / 180);
        return new SKMatrix(c, -s, 0, s, c, 0, 0, 0, 1);
    }

    private static void Store(SKMatrix m, PsArray array)
    {
        float[] v = [m.ScaleX, m.SkewY, m.SkewX, m.ScaleY, m.TransX, m.TransY];
        for (var k = 0; k < 6; k++)
        {
            array[k] = new PsReal(ToDouble(v[k]));
        }
    }

    /// <summary>
    /// 単精度の値を、その値を表す最も短い 10 進表記の倍精度にする（行列は SKMatrix の単精度で持つので、
    /// そのまま倍精度にすると 0.04 が 0.04000000283 のように見えるため）。
    /// </summary>
    internal static double ToDouble(float value) =>
        float.IsFinite(value) ? double.Parse(value.ToString("R", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture) : value;

    /// <summary>
    /// <c>translate</c> / <c>scale</c> / <c>rotate</c> の共通処理。
    /// 数値オペランドだけなら CTM に前置し、末尾に行列配列があればその配列に変換行列を書き込んで返す（CTM は変更しない）。
    /// </summary>
    private static void Transform(PsInterpreter i, int operandCount, Func<double[], SKMatrix> create)
    {
        var ops = i.Operands;
        if (ops.Count > 0 && ops.Peek() is PsArray target)
        {
            if (target.Length != 6)
            {
                throw PsException.RangeCheck("matrix must have 6 elements");
            }

            ops.EnsureCount(operandCount + 1);
            for (var k = 1; k <= operandCount; k++)
            {
                ops.PeekNumber(k);
            }

            ops.Pop();
            Store(create(ops.PopNumbers(operandCount)), target);
            ops.Push(target);
            return;
        }

        i.Graphics.Concat(create(ops.PopNumbers(operandCount)));
    }

    private static void CurrentMatrix(PsInterpreter i)
    {
        var target = i.Operands.Peek<PsArray>();
        if (target.Length != 6)
        {
            throw PsException.RangeCheck("matrix must have 6 elements");
        }

        Store(i.Graphics.Ctm, target);
    }

    private static T PopEnum<T>(PsInterpreter i, T[] values)
    {
        var n = i.Operands.Peek<PsInt>().Value;
        if (n < 0 || n >= values.Length)
        {
            throw PsException.RangeCheck();
        }

        i.Operands.Pop();
        return values[n];
    }

    /// <summary><c>num setmiterlimit</c>（1 未満は rangecheck）</summary>
    private static void SetMiterLimit(PsInterpreter i)
    {
        var limit = i.Operands.PeekNumber();
        if (limit < 1)
        {
            throw PsException.RangeCheck("miter limit must be >= 1");
        }

        i.Operands.Pop();
        i.Graphics.MiterLimit = limit;
    }

    /// <summary>
    /// <c>array offset setdash</c>。空配列は実線。要素はすべて 0 以上で、空でなければ合計が正でなければならない。
    /// 奇数個のパターンは PostScript と同様に繰り返して使われる（例: <c>[3]</c> は 3 描いて 3 空ける）。
    /// </summary>
    private static void SetDash(PsInterpreter i)
    {
        var ops = i.Operands;
        ops.EnsureCount(2);
        var offset = ops.PeekNumber(0);
        var pattern = ops.Peek<PsArray>(1);
        var lengths = pattern.Items.Select(o => o switch
        {
            PsInt n => (double)n.Value,
            PsReal r => r.Value,
            _ => throw PsException.TypeCheck("dash array must contain numbers"),
        }).ToArray();

        if (lengths.Any(d => d < 0) || (lengths.Length > 0 && lengths.Sum() <= 0))
        {
            throw PsException.RangeCheck("dash lengths must be non-negative and not all zero");
        }

        ops.Discard(2);
        i.Graphics.SetDash(pattern, lengths, offset);
    }

    /// <summary><c>currentdash → array offset</c>（setdash に渡された配列そのものを返す）</summary>
    private static void CurrentDash(PsInterpreter i)
    {
        var gs = i.Graphics;
        var offset = gs.DashOffset;
        i.Operands.Push(gs.DashPattern);
        i.Operands.Push(offset == Math.Truncate(offset) && offset is >= int.MinValue and <= int.MaxValue
            ? new PsInt((int)offset)
            : new PsReal(offset));
    }

    private static void SetRgbColor(PsInterpreter i) => SetDeviceColor(i, "DeviceRGB", i.Operands.PopNumbers(3));

    private static void SetGray(PsInterpreter i) => SetDeviceColor(i, "DeviceGray", [i.Operands.PopNumber()]);

    /// <summary>CMYK → RGB は PLRM の単純変換: R = 1 − min(1, C + K) など。</summary>
    private static void SetCmykColor(PsInterpreter i) => SetDeviceColor(i, "DeviceCMYK", i.Operands.PopNumbers(4));

    /// <summary><c>setgray</c> などは色空間もその装置色空間に変える（PLRM）。成分は 0〜1 に丸める。</summary>
    private static void SetDeviceColor(PsInterpreter i, string space, double[] values)
    {
        var clamped = values.Select(v => Math.Clamp(v, 0, 1)).ToArray();
        i.Graphics.SetDeviceColor(PsName.Literal(space), clamped, GraphicsState.ToColor(clamped));
    }
}
