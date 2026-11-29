using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Graphics;

/// <summary>
/// PostScript の関数（LanguageLevel 3 の関数辞書）。m 個の入力から n 個の出力を計算する。シェーディングの色の計算に使う。
/// <list type="bullet">
/// <item>FunctionType 0: サンプル値の表（多重線形補間）</item>
/// <item>FunctionType 2: 指数補間 y = C0 + x^N × (C1 − C0)</item>
/// <item>FunctionType 3: 区間ごとに別の関数をつなぐ（Stitching）</item>
/// <item>FunctionType 4: PostScript 計算式（<see cref="CalculatorFunction"/>）</item>
/// </list>
/// 入力は <c>/Domain</c> に、出力は <c>/Range</c>（あれば）に切り詰める。
/// </summary>
public abstract class PsFunction
{
    protected PsFunction(double[] domain, double[]? range)
    {
        if (domain.Length == 0 || domain.Length % 2 != 0)
        {
            throw PsException.RangeCheck("function /Domain must have 2 entries per input");
        }

        if (range is not null && range.Length % 2 != 0)
        {
            throw PsException.RangeCheck("function /Range must have 2 entries per output");
        }

        Domain = domain;
        Range = range;
    }

    public double[] Domain { get; }

    public double[]? Range { get; }

    public int InputCount => Domain.Length / 2;

    public abstract int OutputCount { get; }

    public double[] Evaluate(params double[] input)
    {
        if (input.Length != InputCount)
        {
            throw PsException.RangeCheck($"function expects {InputCount} inputs");
        }

        var x = new double[input.Length];
        for (var k = 0; k < x.Length; k++)
        {
            x[k] = Math.Clamp(input[k], Math.Min(Domain[2 * k], Domain[2 * k + 1]), Math.Max(Domain[2 * k], Domain[2 * k + 1]));
        }

        var y = EvaluateCore(x);
        if (Range is not null)
        {
            for (var k = 0; k < y.Length && 2 * k + 1 < Range.Length; k++)
            {
                y[k] = Math.Clamp(y[k], Math.Min(Range[2 * k], Range[2 * k + 1]), Math.Max(Range[2 * k], Range[2 * k + 1]));
            }
        }

        return y;
    }

    protected abstract double[] EvaluateCore(double[] x);

    /// <summary>関数辞書から作る。</summary>
    public static PsFunction FromDictionary(PsDict dict)
    {
        var type = DictReader.Int(dict, "FunctionType");
        var domain = DictReader.Numbers(dict, "Domain");
        var range = DictReader.OptionalNumbers(dict, "Range");
        return type switch
        {
            0 => SampledFunction.Create(dict, domain, range ?? throw new PsException("undefined", detail: "a sampled function requires /Range")),
            2 => new ExponentialFunction(domain, range,
                DictReader.OptionalNumbers(dict, "C0") ?? [0],
                DictReader.OptionalNumbers(dict, "C1") ?? [1],
                DictReader.Number(dict, "N")),
            3 => StitchingFunction.Create(dict, domain, range),
            4 => CalculatorFunction.Create(dict, domain, range ?? throw new PsException("undefined", detail: "a calculator function requires /Range")),
            _ => throw PsException.RangeCheck($"unknown FunctionType {type}"),
        };
    }

    /// <summary>[x0, x1] の値を [y0, y1] に線形に対応付ける（PLRM の Interpolate）。</summary>
    protected static double Interpolate(double x, double x0, double x1, double y0, double y1) =>
        x1 == x0 ? y0 : y0 + (x - x0) * (y1 - y0) / (x1 - x0);
}

/// <summary>FunctionType 2: 指数補間。</summary>
public sealed class ExponentialFunction : PsFunction
{
    private readonly double[] c0;
    private readonly double[] c1;
    private readonly double n;

    public ExponentialFunction(double[] domain, double[]? range, double[] c0, double[] c1, double n)
        : base(domain, range)
    {
        if (InputCount != 1)
        {
            throw PsException.RangeCheck("an exponential function has exactly 1 input");
        }

        if (c0.Length != c1.Length)
        {
            throw PsException.RangeCheck("/C0 and /C1 must have the same length");
        }

        this.c0 = c0;
        this.c1 = c1;
        this.n = n;
    }

    public override int OutputCount => c0.Length;

    protected override double[] EvaluateCore(double[] x)
    {
        var p = Math.Pow(x[0], n);
        return c0.Select((c, k) => c + p * (c1[k] - c)).ToArray();
    }
}

/// <summary>FunctionType 3: 区間 /Bounds ごとに /Functions の関数を /Encode で入力を変換して使う。</summary>
public sealed class StitchingFunction : PsFunction
{
    private readonly PsFunction[] functions;
    private readonly double[] bounds;
    private readonly double[] encode;

    private StitchingFunction(double[] domain, double[]? range, PsFunction[] functions, double[] bounds, double[] encode)
        : base(domain, range)
    {
        this.functions = functions;
        this.bounds = bounds;
        this.encode = encode;
    }

    public override int OutputCount => functions[0].OutputCount;

    public static StitchingFunction Create(PsDict dict, double[] domain, double[]? range)
    {
        var functions = DictReader.Get<PsArray>(dict, "Functions").Items
            .Select(f => FromDictionary(f as PsDict ?? throw PsException.TypeCheck("/Functions must contain function dictionaries")))
            .ToArray();
        var bounds = DictReader.Numbers(dict, "Bounds");
        var encode = DictReader.Numbers(dict, "Encode");
        if (domain.Length != 2 || functions.Length == 0 || bounds.Length != functions.Length - 1 || encode.Length != functions.Length * 2)
        {
            throw PsException.RangeCheck("stitching function needs 1 input, k functions, k-1 bounds and 2k encode values");
        }

        if (functions.Any(f => f.InputCount != 1 || f.OutputCount != functions[0].OutputCount))
        {
            throw PsException.RangeCheck("stitched functions must have 1 input and the same number of outputs");
        }

        return new StitchingFunction(domain, range, functions, bounds, encode);
    }

    protected override double[] EvaluateCore(double[] x)
    {
        var k = 0;
        while (k < bounds.Length && x[0] >= bounds[k])
        {
            k++;
        }

        var low = k == 0 ? Domain[0] : bounds[k - 1];
        var high = k == bounds.Length ? Domain[1] : bounds[k];
        return functions[k].Evaluate(Interpolate(x[0], low, high, encode[2 * k], encode[2 * k + 1]));
    }
}

/// <summary>FunctionType 0: サンプル値の表を多重線形補間する。</summary>
public sealed class SampledFunction : PsFunction
{
    private readonly int[] size;
    private readonly double[] encode;
    private readonly double[] decode;
    private readonly double[] samples;   // [サンプル位置][出力] の順、Decode 前の 0..(2^bits−1)
    private readonly double maxSample;
    private readonly int outputs;

    private SampledFunction(double[] domain, double[] range, int[] size, double[] encode, double[] decode, double[] samples, int bits)
        : base(domain, range)
    {
        this.size = size;
        this.encode = encode;
        this.decode = decode;
        this.samples = samples;
        outputs = range.Length / 2;
        maxSample = Math.Pow(2, bits) - 1;
    }

    public override int OutputCount => outputs;

    public static SampledFunction Create(PsDict dict, double[] domain, double[] range)
    {
        var size = DictReader.Get<PsArray>(dict, "Size").Items
            .Select(o => o is PsInt { Value: > 0 } n ? n.Value : throw PsException.RangeCheck("/Size must contain positive integers"))
            .ToArray();
        var bits = DictReader.Int(dict, "BitsPerSample");
        if (bits is not (1 or 2 or 4 or 8 or 12 or 16 or 24 or 32))
        {
            throw PsException.RangeCheck($"unsupported BitsPerSample {bits}");
        }

        var inputs = domain.Length / 2;
        if (size.Length != inputs)
        {
            throw PsException.RangeCheck("/Size must have one entry per input");
        }

        var encode = DictReader.OptionalNumbers(dict, "Encode") ?? size.SelectMany(s => new double[] { 0, s - 1 }).ToArray();
        var decode = DictReader.OptionalNumbers(dict, "Decode") ?? range;
        var outputs = range.Length / 2;
        var count = size.Aggregate(1L, (a, s) => a * s) * outputs;
        if (count > 16_000_000)
        {
            throw new PsException("limitcheck", detail: "sampled function is too large");
        }

        var bytes = ReadData(dict, (int)((count * bits + 7) / 8));
        var samples = new double[count];
        for (var k = 0; k < count; k++)
        {
            long value = 0;
            for (var b = 0; b < bits; b++)
            {
                var bit = (long)k * bits + b;
                var index = (int)(bit / 8);
                var set = index < bytes.Length && (bytes[index] & (0x80 >> (int)(bit % 8))) != 0;
                value = (value << 1) | (set ? 1L : 0L);
            }

            samples[k] = value;
        }

        return new SampledFunction(domain, range, size, encode, decode, samples, bits);
    }

    private static byte[] ReadData(PsDict dict, int length)
    {
        var buffer = new byte[length];
        switch (DictReader.Get<PsObject>(dict, "DataSource"))
        {
            case PsString s:
                s.AsSpan()[..Math.Min(length, s.Length)].CopyTo(buffer);
                break;
            case PsFile f:
                f.ReadBytes(buffer);
                break;
            default:
                throw PsException.TypeCheck("/DataSource of a sampled function must be a string or a file");
        }

        return buffer;
    }

    protected override double[] EvaluateCore(double[] x)
    {
        var m = x.Length;
        Span<int> low = stackalloc int[m];
        Span<double> fraction = stackalloc double[m];
        for (var k = 0; k < m; k++)
        {
            var e = Math.Clamp(Interpolate(x[k], Domain[2 * k], Domain[2 * k + 1], encode[2 * k], encode[2 * k + 1]), 0, size[k] - 1);
            low[k] = Math.Min((int)Math.Floor(e), Math.Max(0, size[k] - 2));
            fraction[k] = size[k] == 1 ? 0 : e - low[k];
        }

        var result = new double[outputs];
        // 2^m 個の角の値を重み付けして足す（多重線形補間）
        for (var corner = 0; corner < 1 << m; corner++)
        {
            var weight = 1.0;
            var index = 0;
            var stride = 1;
            for (var k = 0; k < m; k++)
            {
                var upper = (corner >> k & 1) == 1;
                weight *= upper ? fraction[k] : 1 - fraction[k];
                index += (low[k] + (upper && size[k] > 1 ? 1 : 0)) * stride;
                stride *= size[k];
            }

            if (weight == 0)
            {
                continue;
            }

            for (var j = 0; j < outputs; j++)
            {
                result[j] += weight * samples[index * outputs + j];
            }
        }

        for (var j = 0; j < outputs; j++)
        {
            result[j] = Interpolate(result[j], 0, maxSample, decode[2 * j], decode[2 * j + 1]);
        }

        return result;
    }
}

/// <summary>辞書から値を読む補助（無ければ undefined、型が違えば typecheck）。</summary>
internal static class DictReader
{
    public static T Get<T>(PsDict dict, string key) where T : PsObject =>
        dict.TryGet(key, out var value)
            ? value as T ?? throw PsException.TypeCheck($"/{key} has the wrong type")
            : throw new PsException("undefined", detail: $"the dictionary has no /{key}");

    public static int Int(PsDict dict, string key) => Get<PsInt>(dict, key).Value;

    public static double Number(PsDict dict, string key) => Get<PsObject>(dict, key) switch
    {
        PsInt n => n.Value,
        PsReal r => r.Value,
        _ => throw PsException.TypeCheck($"/{key} must be a number"),
    };

    public static double[] Numbers(PsDict dict, string key) => ToNumbers(Get<PsArray>(dict, key), key);

    public static double[]? OptionalNumbers(PsDict dict, string key) =>
        dict.TryGet(key, out var value)
            ? ToNumbers(value as PsArray ?? throw PsException.TypeCheck($"/{key} must be an array"), key)
            : null;

    private static double[] ToNumbers(PsArray array, string key) => array.Items.Select(o => o switch
    {
        PsInt n => (double)n.Value,
        PsReal r => r.Value,
        _ => throw PsException.TypeCheck($"/{key} must contain numbers"),
    }).ToArray();
}
