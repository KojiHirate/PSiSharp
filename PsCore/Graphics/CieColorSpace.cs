using PsCore.Engine;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Graphics;

/// <summary>
/// CIE 系の色空間（PLRM 4.8.3）: <c>[/CIEBasedA dict]</c> <c>[/CIEBasedABC dict]</c> <c>[/CIEBasedDEF dict]</c> <c>[/CIEBasedDEFG dict]</c>。
/// <list type="number">
/// <item>DEF(G): 成分を RangeDEF(G) に丸めて DecodeDEF(G) → RangeHIJ(K) の表の位置 → /Table を多重線形補間して ABC（表の 0〜255 を RangeABC に対応付ける）。</item>
/// <item>ABC: RangeABC に丸めて DecodeABC → MatrixABC で LMN。A: RangeA に丸めて DecodeA → MatrixA（3 個）で LMN。</item>
/// <item>LMN: RangeLMN に丸めて DecodeLMN → MatrixLMN で CIE XYZ。</item>
/// <item>XYZ → 表示: 白色点（/WhitePoint）を D65 に合わせ（Bradford 変換）、sRGB にする（Ghostscript の既定の描き方と同じ。/BlackPoint と
/// setcolorrendering の色の描き方の辞書は使わない）。</item>
/// </list>
/// Decode の手続きは色空間を作るときに <see cref="Samples"/> 点で呼んで表にし、間は線形補間する（画像の画素ごとに PostScript を呼ばないため。
/// Ghostscript も同じく表にする）。範囲（RangeLMN など）で丸めるのは、その段に Decode の手続きがあるときだけ（表の範囲の外は端の値）。
/// 手続きが無ければ途中の値は丸めない（Ghostscript と同じ。D65 の白色点の Z = 1.089 が既定の RangeLMN [0 1] で欠けないように）。
/// 入力の成分は <c>setcolor</c> の時点で範囲に丸める。
/// </summary>
public sealed class CieColorSpace : ColorSpace
{
    /// <summary>Decode の手続きを標本化する点の数。</summary>
    public const int Samples = 512;

    private readonly int components;
    private readonly (double Min, double Max)[] range;
    private readonly Func<double, double>[] decodeInput;     // DEF(G) か ABC / A の Decode
    private readonly Table? table;                           // DEF(G) の表（ABC を返す）
    private readonly (double Min, double Max)[] rangeAbc = [];
    private readonly Func<double, double>[] decodeAbc = [];
    private readonly double[] matrixAbc;                     // ABC（または A）→ LMN。[LA MA NA LB MB NB LC MC NC]
    private readonly (double Min, double Max)[] rangeLmn;
    private readonly Func<double, double>[] decodeLmn;
    private readonly double[] matrixLmn;                     // LMN → XYZ
    private readonly double[,] xyzToSrgb;                    // 白色点の補正と sRGB の行列をまとめたもの

    private CieColorSpace(string family, PsDict dict, PsInterpreter? interpreter)
    {
        var isA = family == "CIEBasedA";
        var isDef = family is "CIEBasedDEF" or "CIEBasedDEFG";
        components = family switch { "CIEBasedA" => 1, "CIEBasedDEFG" => 4, _ => 3 };
        var suffix = family switch { "CIEBasedA" => "A", "CIEBasedDEF" => "DEF", "CIEBasedDEFG" => "DEFG", _ => "ABC" };

        range = Ranges(dict, "Range" + suffix, components);
        decodeInput = Decodes(dict, "Decode" + suffix, range, interpreter);
        if (isDef)
        {
            var hij = Ranges(dict, components == 3 ? "RangeHIJ" : "RangeHIJK", components);
            // DecodeDEF(G) の結果は表の位置の範囲 RangeHIJ(K) に入れる
            decodeInput = decodeInput.Select((f, k) => (Func<double, double>)(x => Math.Clamp(f(x), hij[k].Min, hij[k].Max))).ToArray();
            table = Table.From(dict, components, hij);
            rangeAbc = Ranges(dict, "RangeABC", 3);
            decodeAbc = Decodes(dict, "DecodeABC", rangeAbc, interpreter);
        }

        matrixAbc = isA
            ? Numbers(dict, "MatrixA", 3) ?? [1, 1, 1]
            : Numbers(dict, "MatrixABC", 9) ?? [1, 0, 0, 0, 1, 0, 0, 0, 1];
        rangeLmn = Ranges(dict, "RangeLMN", 3);
        decodeLmn = Decodes(dict, "DecodeLMN", rangeLmn, interpreter);
        matrixLmn = Numbers(dict, "MatrixLMN", 9) ?? [1, 0, 0, 0, 1, 0, 0, 0, 1];

        var white = Numbers(dict, "WhitePoint", 3) ?? throw PsException.RangeCheck($"a {family} color space needs /WhitePoint");
        if (white[0] <= 0 || white[1] != 1 || white[2] <= 0)
        {
            throw PsException.RangeCheck("/WhitePoint must be [Xw 1 Zw] with positive Xw and Zw");
        }

        xyzToSrgb = XyzToSrgbMatrix(white);
    }

    /// <summary>辞書を読んで CIE 系の色空間にする（<c>[/CIEBasedABC dict]</c> など）。</summary>
    public static CieColorSpace From(PsArray array, PsInterpreter? interpreter)
    {
        var family = ((PsName)array[0]).Name;
        if (array.Length < 2 || array[1] is not PsDict dict)
        {
            throw PsException.RangeCheck($"[/{family} dict] needs a dictionary");
        }

        return new CieColorSpace(family, dict, interpreter);
    }

    public override int Components => components;

    /// <summary>初めの色: 各成分 0（範囲に入らなければ範囲の端）。</summary>
    public override double[] InitialColor => range.Select(r => Math.Clamp(0, r.Min, r.Max)).ToArray();

    public override double Clamp(int component, double value) => Math.Clamp(value, range[component].Min, range[component].Max);

    public override (double Min, double Max) Range(int component) => range[component];

    /// <summary>画像の Decode の既定は成分の範囲（PLRM）。</summary>
    public override double[] DefaultDecode(int bitsPerComponent) => range.SelectMany(r => new[] { r.Min, r.Max }).ToArray();

    public override SKColor ToColor(ReadOnlySpan<double> values)
    {
        // 入力（DEF(G) か ABC / A）を範囲に丸めて Decode
        Span<double> v = stackalloc double[components];
        for (var k = 0; k < components; k++)
        {
            v[k] = decodeInput[k](Clamp(k, k < values.Length ? values[k] : 0));
        }

        Span<double> abc = stackalloc double[3];
        if (table is not null)
        {
            // DEF(G) → 表 → ABC
            table.Lookup(v, abc, rangeAbc);
            for (var k = 0; k < 3; k++)
            {
                abc[k] = decodeAbc[k](abc[k]);   // 表の値はもともと RangeABC の中
            }
        }

        Span<double> lmn = stackalloc double[3];
        if (components == 1)
        {
            for (var k = 0; k < 3; k++)
            {
                lmn[k] = matrixAbc[k] * v[0];
            }
        }
        else
        {
            ReadOnlySpan<double> input = table is null ? v : abc;
            for (var k = 0; k < 3; k++)
            {
                lmn[k] = matrixAbc[k] * input[0] + matrixAbc[3 + k] * input[1] + matrixAbc[6 + k] * input[2];
            }
        }

        Span<double> xyz = stackalloc double[3];
        for (var k = 0; k < 3; k++)
        {
            lmn[k] = decodeLmn[k](lmn[k]);
        }

        for (var k = 0; k < 3; k++)
        {
            xyz[k] = matrixLmn[k] * lmn[0] + matrixLmn[3 + k] * lmn[1] + matrixLmn[6 + k] * lmn[2];
        }

        return FromXyz(xyz);
    }

    /// <summary>白色点を合わせた XYZ を sRGB（ガンマ付き）の色にする。</summary>
    private SKColor FromXyz(ReadOnlySpan<double> xyz) => ToSrgb(xyzToSrgb, xyz[0], xyz[1], xyz[2]);

    /// <summary>白色点 <paramref name="white"/> の XYZ → 線形の sRGB の行列（白色点を D65 に合わせる Bradford 変換を含む）。</summary>
    internal static double[,] XyzToSrgbMatrix(double[] white) => Multiply(XyzToLinearSrgb, Bradford(white, D65));

    /// <summary>XYZ を <see cref="XyzToSrgbMatrix"/> の行列で sRGB（ガンマ付き。範囲の外は丸める）の色にする。</summary>
    internal static SKColor ToSrgb(double[,] xyzToSrgb, double x, double y, double z)
    {
        byte Channel(int row)
        {
            var linear = Math.Clamp(xyzToSrgb[row, 0] * x + xyzToSrgb[row, 1] * y + xyzToSrgb[row, 2] * z, 0, 1);
            var encoded = linear <= 0.0031308 ? 12.92 * linear : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055;
            return (byte)Math.Round(Math.Clamp(encoded, 0, 1) * 255);
        }

        return new SKColor(Channel(0), Channel(1), Channel(2));
    }

    // ---- 白色点の補正と sRGB ----

    private static readonly double[] D65 = [0.95047, 1.0, 1.08883];

    private static readonly double[,] XyzToLinearSrgb =
    {
        { 3.2404542, -1.5371385, -0.4985314 },
        { -0.9692660, 1.8760108, 0.0415560 },
        { 0.0556434, -0.2040259, 1.0572252 },
    };

    private static readonly double[,] BradfordMatrix =
    {
        { 0.8951, 0.2664, -0.1614 },
        { -0.7502, 1.7135, 0.0367 },
        { 0.0389, -0.0685, 1.0296 },
    };

    private static readonly double[,] BradfordInverse = Invert(BradfordMatrix);

    private static double[,] Invert(double[,] m)
    {
        var det = m[0, 0] * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1])
                - m[0, 1] * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0])
                + m[0, 2] * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]);
        var r = new double[3, 3];
        r[0, 0] = (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1]) / det;
        r[0, 1] = (m[0, 2] * m[2, 1] - m[0, 1] * m[2, 2]) / det;
        r[0, 2] = (m[0, 1] * m[1, 2] - m[0, 2] * m[1, 1]) / det;
        r[1, 0] = (m[1, 2] * m[2, 0] - m[1, 0] * m[2, 2]) / det;
        r[1, 1] = (m[0, 0] * m[2, 2] - m[0, 2] * m[2, 0]) / det;
        r[1, 2] = (m[0, 2] * m[1, 0] - m[0, 0] * m[1, 2]) / det;
        r[2, 0] = (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]) / det;
        r[2, 1] = (m[0, 1] * m[2, 0] - m[0, 0] * m[2, 1]) / det;
        r[2, 2] = (m[0, 0] * m[1, 1] - m[0, 1] * m[1, 0]) / det;
        return r;
    }

    /// <summary>白色点 <paramref name="source"/> の XYZ を <paramref name="target"/> の XYZ に移す Bradford の行列。</summary>
    private static double[,] Bradford(double[] source, double[] target)
    {
        var s = Apply(BradfordMatrix, source);
        var t = Apply(BradfordMatrix, target);
        var scale = new double[3, 3];
        for (var k = 0; k < 3; k++)
        {
            scale[k, k] = t[k] / s[k];
        }

        return Multiply(BradfordInverse, Multiply(scale, BradfordMatrix));
    }

    private static double[] Apply(double[,] m, double[] v) =>
        [m[0, 0] * v[0] + m[0, 1] * v[1] + m[0, 2] * v[2], m[1, 0] * v[0] + m[1, 1] * v[1] + m[1, 2] * v[2], m[2, 0] * v[0] + m[2, 1] * v[1] + m[2, 2] * v[2]];

    private static double[,] Multiply(double[,] a, double[,] b)
    {
        var result = new double[3, 3];
        for (var i = 0; i < 3; i++)
        {
            for (var j = 0; j < 3; j++)
            {
                result[i, j] = a[i, 0] * b[0, j] + a[i, 1] * b[1, j] + a[i, 2] * b[2, j];
            }
        }

        return result;
    }

    // ---- 辞書の読み取り ----

    private static double[]? Numbers(PsDict dict, string key, int count)
    {
        if (!dict.TryGet(key, out var value))
        {
            return null;
        }

        if (value is not PsArray array || array.Length != count)
        {
            throw PsException.RangeCheck($"/{key} must be an array of {count} numbers");
        }

        return array.Items.Select(o => o switch
        {
            PsInt n => (double)n.Value,
            PsReal r => r.Value,
            _ => throw PsException.TypeCheck($"/{key} must contain numbers"),
        }).ToArray();
    }

    /// <summary>/RangeXXX（無ければ各成分 [0 1]）。</summary>
    private static (double Min, double Max)[] Ranges(PsDict dict, string key, int count)
    {
        var values = Numbers(dict, key, count * 2);
        var ranges = new (double, double)[count];
        for (var k = 0; k < count; k++)
        {
            ranges[k] = values is null ? (0, 1) : (values[2 * k], values[2 * k + 1]);
            if (ranges[k].Item2 < ranges[k].Item1)
            {
                throw PsException.RangeCheck($"/{key}: the minimum is larger than the maximum");
            }
        }

        return ranges;
    }

    /// <summary>
    /// /DecodeXXX（手続きの配列。無ければそのまま）を、範囲 <paramref name="ranges"/> で <see cref="Samples"/> 点に標本化した関数にする。
    /// </summary>
    private static Func<double, double>[] Decodes(PsDict dict, string key, (double Min, double Max)[] ranges, PsInterpreter? interpreter)
    {
        if (!dict.TryGet(key, out var value))
        {
            return ranges.Select(_ => (Func<double, double>)(x => x)).ToArray();
        }

        PsObject[] procedures = ranges.Length == 1 && value.IsExecutable
            ? [value]
            : value is PsArray { IsExecutable: false } array && array.Length == ranges.Length
                ? array.Items.ToArray()
                : throw PsException.RangeCheck($"/{key} must be {(ranges.Length == 1 ? "a procedure" : $"an array of {ranges.Length} procedures")}");

        return procedures.Select((proc, k) => Sample(proc, ranges[k], key, interpreter)).ToArray();
    }

    private static Func<double, double> Sample(PsObject procedure, (double Min, double Max) range, string key, PsInterpreter? interpreter)
    {
        var proc = procedure switch
        {
            PsArray { IsExecutable: true } p => p,
            PsOperator op => new PsArray([op]) { IsExecutable = true },
            _ => throw PsException.TypeCheck($"/{key} must contain procedures"),
        };
        if (interpreter is null)
        {
            throw PsException.TypeCheck($"/{key}: procedures cannot be called here");
        }

        var (min, max) = range;
        var samples = new double[Samples];
        for (var k = 0; k < Samples; k++)
        {
            var x = min + (max - min) * k / (Samples - 1);
            samples[k] = interpreter.CallFunctionProcedure(proc, [x], 1)[0];
        }

        if (max <= min)
        {
            return _ => samples[0];
        }

        return x =>
        {
            var position = (Math.Clamp(x, min, max) - min) / (max - min) * (Samples - 1);
            var i = Math.Min((int)position, Samples - 2);
            var t = position - i;
            return samples[i] + (samples[i + 1] - samples[i]) * t;
        };
    }

    /// <summary>
    /// CIEBasedDEF(G) の /Table: <c>[NH NI NJ strings]</c>（DEF: NH 個の文字列、それぞれ NI × NJ × 3 バイト）、
    /// <c>[NH NI NJ NK arrays]</c>（DEFG: NH 個の配列、それぞれ NI 個の文字列で、各文字列は NJ × NK × 3 バイト）。表の 1 点は ABC の 3 バイト。
    /// 値は 0〜255 を RangeABC に対応付ける。位置は RangeHIJ(K) を 0〜N−1 に対応付けて多重線形補間する。
    /// </summary>
    private sealed class Table
    {
        private readonly int[] size;
        private readonly byte[] data;   // 最後の次元が最も速く変わる順に、3 バイトずつ
        private readonly (double Min, double Max)[] positions;

        private Table(int[] size, byte[] data, (double Min, double Max)[] positions)
        {
            this.size = size;
            this.data = data;
            this.positions = positions;
        }

        public static Table From(PsDict dict, int dimensions, (double Min, double Max)[] hij)
        {
            if (!dict.TryGet("Table", out var t) || t is not PsArray table || table.Length != dimensions + 1)
            {
                throw PsException.RangeCheck($"/Table must be [{string.Join(" ", Enumerable.Repeat("N", dimensions))} data]");
            }

            var size = new int[dimensions];
            for (var k = 0; k < dimensions; k++)
            {
                size[k] = table[k] is PsInt { Value: >= 1 } n ? n.Value : throw PsException.RangeCheck("/Table sizes must be positive integers");
            }

            var bytes = new List<byte>();
            if (table[dimensions] is not PsArray outer || outer.Length != size[0])
            {
                throw PsException.RangeCheck($"/Table needs {size[0]} entries for the first dimension");
            }

            foreach (var item in outer.Items)
            {
                if (dimensions == 3)
                {
                    bytes.AddRange(item is PsString s && s.Length == size[1] * size[2] * 3
                        ? s.ToArray()
                        : throw PsException.RangeCheck($"each /Table string must have {size[1] * size[2] * 3} bytes"));
                }
                else
                {
                    if (item is not PsArray inner || inner.Length != size[1])
                    {
                        throw PsException.RangeCheck($"each /Table entry must be an array of {size[1]} strings");
                    }

                    foreach (var s in inner.Items)
                    {
                        bytes.AddRange(s is PsString str && str.Length == size[2] * size[3] * 3
                            ? str.ToArray()
                            : throw PsException.RangeCheck($"each /Table string must have {size[2] * size[3] * 3} bytes"));
                    }
                }
            }

            return new Table(size, [.. bytes], hij);
        }

        /// <summary>位置（RangeHIJ(K) の値）の ABC（RangeABC の値）。</summary>
        public void Lookup(ReadOnlySpan<double> position, Span<double> abc, (double Min, double Max)[] rangeAbc)
        {
            var n = size.Length;
            Span<int> low = stackalloc int[n];
            Span<double> frac = stackalloc double[n];
            for (var k = 0; k < n; k++)
            {
                var (min, max) = positions[k];
                var p = max > min ? (position[k] - min) / (max - min) * (size[k] - 1) : 0;
                p = Math.Clamp(p, 0, size[k] - 1);
                low[k] = Math.Min((int)p, Math.Max(0, size[k] - 2));
                frac[k] = size[k] > 1 ? p - low[k] : 0;
            }

            abc.Clear();
            // 2^n 個の角の重み付きの和
            for (var corner = 0; corner < 1 << n; corner++)
            {
                double weight = 1;
                var index = 0;
                for (var k = 0; k < n; k++)
                {
                    var up = (corner >> (n - 1 - k) & 1) == 1;
                    if (up && size[k] == 1)
                    {
                        weight = 0;
                        break;
                    }

                    weight *= up ? frac[k] : 1 - frac[k];
                    index = index * size[k] + low[k] + (up ? 1 : 0);
                }

                if (weight == 0)
                {
                    continue;
                }

                for (var c = 0; c < 3; c++)
                {
                    abc[c] += weight * data[index * 3 + c];
                }
            }

            for (var c = 0; c < 3; c++)
            {
                abc[c] = rangeAbc[c].Min + abc[c] / 255 * (rangeAbc[c].Max - rangeAbc[c].Min);
            }
        }
    }
}
