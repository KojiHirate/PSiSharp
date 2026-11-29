using PsCore.Engine;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Graphics;

/// <summary>
/// 色空間（PLRM 4.8）。色成分の値を描画する色（sRGB）に変換する。
/// <list type="bullet">
/// <item>CIE 系: <c>[/CIEBasedA dict]</c> <c>[/CIEBasedABC dict]</c> <c>[/CIEBasedDEF dict]</c> <c>[/CIEBasedDEFG dict]</c>（<see cref="CieColorSpace"/>。XYZ を sRGB にする）。</item>
/// <item><c>[/Lab dict]</c>（<see cref="LabColorSpace"/>。PDF の色空間だが Ghostscript は PostScript でも受け付ける）。</item>
/// <item>装置色空間: <c>/DeviceGray</c> <c>/DeviceRGB</c> <c>/DeviceCMYK</c>（CMYK は PLRM の単純変換）。<c>/CalGray</c> <c>/CalRGB</c>、
/// <c>[/ICCBased &lt;&lt;/N n&gt;&gt;]</c> は成分数の同じ装置色空間で代替する。</item>
/// <item><c>[/Indexed base hival lookup]</c>: 値 0〜hival を表で下地の色空間の色にする。lookup は文字列（1 色につき下地の成分数のバイト、
/// 0〜255 を下地の成分の範囲に対応付ける）かプロシージャ（色空間を作るときに全部の番号で呼んで表にする）。</item>
/// <item><c>[/Separation name alt tintTransform]</c>: 濃度 0〜1（1 が最も濃い）を tintTransform で代替色空間の色にする。
/// name が <c>/All</c> なら全版に同じ濃度（グレーの 1 − 濃度）、<c>/None</c> なら何も塗らない。</item>
/// <item><c>[/DeviceN [names] alt tintTransform (attributes)]</c>: n 個の濃度を tintTransform で代替色空間の色にする（すべて <c>/None</c> なら塗らない）。</item>
/// </list>
/// tintTransform はプロシージャ（PostScript）か関数辞書（LanguageLevel 3）。プロシージャは <see cref="PsInterpreter.CallProcedure"/> で呼ぶので、
/// 画像のために結果を覚えておく（同じ値では呼び直さない）。
/// </summary>
public abstract class ColorSpace
{
    /// <summary>成分の数。</summary>
    public abstract int Components { get; }

    /// <summary><c>setcolorspace</c> 直後の色。</summary>
    public abstract double[] InitialColor { get; }

    /// <summary>成分の値を色にする（範囲外の値は丸める）。塗らない色（Separation /None）は透明。</summary>
    public abstract SKColor ToColor(ReadOnlySpan<double> values);

    /// <summary><c>setcolor</c> で受け取った成分を色空間の範囲に丸める。</summary>
    public virtual double Clamp(int component, double value) => Math.Clamp(value, 0, 1);

    /// <summary>成分の範囲（Indexed の表の 0〜255 を対応付ける先）。</summary>
    public virtual (double Min, double Max) Range(int component) => (0, 1);

    /// <summary>画像の Decode の既定（<c>[0 1]</c> の繰り返し。Indexed は <c>[0 2^bits−1]</c>）。</summary>
    public virtual double[] DefaultDecode(int bitsPerComponent) =>
        Enumerable.Range(0, Components).SelectMany(_ => new[] { 0.0, 1.0 }).ToArray();

    public static readonly ColorSpace DeviceGray = new DeviceColorSpace(1);
    public static readonly ColorSpace DeviceRGB = new DeviceColorSpace(3);
    public static readonly ColorSpace DeviceCMYK = new DeviceColorSpace(4);

    /// <summary>成分数に対応する装置色空間。</summary>
    public static ColorSpace Device(int components) => components switch
    {
        1 => DeviceGray,
        3 => DeviceRGB,
        4 => DeviceCMYK,
        _ => throw PsException.RangeCheck($"no device color space has {components} components"),
    };

    /// <summary>
    /// 色空間のオブジェクト（名前か配列）を読む。<paramref name="interpreter"/> はプロシージャ（tintTransform・Indexed の表）を呼ぶのに使う
    /// （null ならプロシージャは使えない）。Pattern は呼び出し側で扱う。
    /// </summary>
    public static ColorSpace From(PsObject space, PsInterpreter? interpreter)
    {
        switch (space)
        {
            case PsName name:
                return name.Name switch
                {
                    "DeviceGray" or "CalGray" or "G" => DeviceGray,
                    "DeviceRGB" or "CalRGB" or "RGB" => DeviceRGB,
                    "DeviceCMYK" or "CMYK" => DeviceCMYK,
                    "Indexed" or "Separation" or "DeviceN" or "ICCBased" or "CIEBasedA" or "CIEBasedABC" or "CIEBasedDEF" or "CIEBasedDEFG" or "Lab"
                        => throw PsException.RangeCheck($"/{name.Name} must be given as an array"),
                    _ => throw PsException.RangeCheck($"unsupported color space /{name.Name}"),
                };
            case PsArray { Length: > 0 } array when array[0] is PsName family:
                return family.Name switch
                {
                    "Indexed" or "I" => Indexed(array, interpreter),
                    "Separation" => Separation(array, interpreter),
                    "DeviceN" => DeviceN(array, interpreter),
                    "ICCBased" => array.Length > 1 && array[1] is PsDict icc && icc.TryGet("N", out var n) && n is PsInt { Value: 1 or 3 or 4 } count
                        ? Device(count.Value)
                        : throw PsException.RangeCheck("[/ICCBased dict] needs /N 1, 3 or 4"),
                    "CIEBasedA" or "CIEBasedABC" or "CIEBasedDEF" or "CIEBasedDEFG" => CieColorSpace.From(array, interpreter),
                    "Lab" => LabColorSpace.From(array),
                    "Pattern" => throw PsException.RangeCheck("a Pattern color space cannot be used here"),
                    _ => From(family, interpreter),
                };
            default:
                throw PsException.TypeCheck("a color space must be a name or an array");
        }
    }

    private static ColorSpace Indexed(PsArray array, PsInterpreter? interpreter)
    {
        if (array.Length != 4)
        {
            throw PsException.RangeCheck("[/Indexed base hival lookup] needs 4 elements");
        }

        var baseSpace = From(array[1], interpreter);
        if (baseSpace is IndexedColorSpace)
        {
            throw PsException.RangeCheck("the base of an Indexed color space cannot be Indexed");
        }

        var hival = array[2] is PsInt h ? h.Value : throw PsException.TypeCheck("hival must be an integer");
        if (hival is < 0 or > 4095)
        {
            throw PsException.RangeCheck("hival must be 0..4095");
        }

        var n = baseSpace.Components;
        var table = new double[hival + 1][];
        switch (array[3])
        {
            case PsString lookup:
                if (lookup.Length < (hival + 1) * n)
                {
                    throw PsException.RangeCheck("the Indexed lookup string is too short");
                }

                for (var k = 0; k <= hival; k++)
                {
                    table[k] = new double[n];
                    for (var c = 0; c < n; c++)
                    {
                        var (min, max) = baseSpace.Range(c);
                        table[k][c] = min + lookup[k * n + c] / 255.0 * (max - min);
                    }
                }

                break;
            case PsArray { IsExecutable: true } proc:
                var call = interpreter ?? throw PsException.RangeCheck("a lookup procedure cannot be used here");
                for (var k = 0; k <= hival; k++)
                {
                    table[k] = call.CallFunctionProcedure(proc, [k], n);
                }

                break;
            default:
                throw PsException.TypeCheck("the Indexed lookup must be a string or a procedure");
        }

        return new IndexedColorSpace(baseSpace, hival, table);
    }

    private static ColorSpace Separation(PsArray array, PsInterpreter? interpreter)
    {
        if (array.Length != 4)
        {
            throw PsException.RangeCheck("[/Separation name alt tintTransform] needs 4 elements");
        }

        var name = array[1] switch
        {
            PsName n => n.Name,
            PsString s => s.Text,
            _ => throw PsException.TypeCheck("the colorant name must be a name"),
        };
        var alternate = From(array[2], interpreter);
        if (alternate is IndexedColorSpace or SeparationColorSpace)
        {
            throw PsException.RangeCheck("the alternative space must be a device or CIE-based color space");
        }

        return new SeparationColorSpace([name], alternate, TintTransform.From(array[3], 1, alternate.Components, interpreter));
    }

    private static ColorSpace DeviceN(PsArray array, PsInterpreter? interpreter)
    {
        if (array.Length is < 4 or > 5)
        {
            throw PsException.RangeCheck("[/DeviceN names alt tintTransform] needs 4 or 5 elements");
        }

        var names = (array[1] as PsArray ?? throw PsException.TypeCheck("DeviceN colorant names must be an array")).Items
            .Select(o => o switch
            {
                PsName n => n.Name,
                PsString s => s.Text,
                _ => throw PsException.TypeCheck("colorant names must be names"),
            }).ToArray();
        if (names.Length is 0 or > 32)
        {
            throw PsException.RangeCheck("DeviceN needs 1 to 32 colorants");
        }

        var alternate = From(array[2], interpreter);
        if (alternate is IndexedColorSpace or SeparationColorSpace)
        {
            throw PsException.RangeCheck("the alternative space must be a device or CIE-based color space");
        }

        return new SeparationColorSpace(names, alternate, TintTransform.From(array[3], names.Length, alternate.Components, interpreter));
    }

    protected static byte ToByte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
}

/// <summary>DeviceGray / DeviceRGB / DeviceCMYK。</summary>
public sealed class DeviceColorSpace(int components) : ColorSpace
{
    public override int Components => components;

    public override double[] InitialColor => components == 4 ? [0, 0, 0, 1] : new double[components];

    public override SKColor ToColor(ReadOnlySpan<double> v) => components switch
    {
        1 => new SKColor(ToByte(v[0]), ToByte(v[0]), ToByte(v[0])),
        3 => new SKColor(ToByte(v[0]), ToByte(v[1]), ToByte(v[2])),
        _ => new SKColor(ToByte(1 - Math.Min(1, v[0] + v[3])), ToByte(1 - Math.Min(1, v[1] + v[3])), ToByte(1 - Math.Min(1, v[2] + v[3]))),
    };
}

/// <summary>[/Indexed base hival lookup]。</summary>
public sealed class IndexedColorSpace(ColorSpace baseSpace, int hival, double[][] table) : ColorSpace
{
    public ColorSpace Base { get; } = baseSpace;

    public int HiVal { get; } = hival;

    public override int Components => 1;

    public override double[] InitialColor => [0];

    public override double Clamp(int component, double value) => Math.Clamp(Math.Round(value), 0, HiVal);

    public override (double Min, double Max) Range(int component) => (0, HiVal);

    public override double[] DefaultDecode(int bitsPerComponent) => [0, (1 << bitsPerComponent) - 1];

    public override SKColor ToColor(ReadOnlySpan<double> values) => Base.ToColor(table[(int)Clamp(0, values[0])]);
}

/// <summary>[/Separation name alt tint] と [/DeviceN names alt tint]（名前が 1 つなら Separation）。</summary>
public sealed class SeparationColorSpace(string[] names, ColorSpace alternate, TintTransform tint) : ColorSpace
{
    private readonly bool all = names is ["All"];
    private readonly bool none = names.All(n => n == "None");

    public IReadOnlyList<string> Names { get; } = names;

    public override int Components => Names.Count;

    public override double[] InitialColor => Enumerable.Repeat(1.0, Names.Count).ToArray();

    public override SKColor ToColor(ReadOnlySpan<double> values)
    {
        if (none)
        {
            return SKColors.Transparent;
        }

        if (all)
        {
            var g = 1 - Math.Clamp(values[0], 0, 1);
            return new SKColor(ToByte(g), ToByte(g), ToByte(g));
        }

        return alternate.ToColor(tint.Evaluate(values));
    }
}

/// <summary>
/// 濃度を代替色空間の成分にする変換（tintTransform）。プロシージャか関数辞書。結果は値ごとに覚えておく（画像で同じ値が何度も現れるため）。
/// </summary>
public sealed class TintTransform
{
    private const int CacheLimit = 1 << 16;
    private readonly Func<double[], double[]> evaluate;
    private readonly Dictionary<string, double[]> cache = [];

    private TintTransform(Func<double[], double[]> evaluate) => this.evaluate = evaluate;

    public static TintTransform From(PsObject obj, int inputs, int outputs, PsInterpreter? interpreter) => obj switch
    {
        PsArray { IsExecutable: true } proc => interpreter is null
            ? throw PsException.RangeCheck("a tint transform procedure cannot be used here")
            : new TintTransform(x => interpreter.CallFunctionProcedure(proc, x, outputs)),
        PsDict dict => FromFunction(PsFunction.FromDictionary(dict), inputs, outputs),
        _ => throw PsException.TypeCheck("tintTransform must be a procedure or a function dictionary"),
    };

    private static TintTransform FromFunction(PsFunction function, int inputs, int outputs)
    {
        if (function.InputCount != inputs || function.OutputCount != outputs)
        {
            throw PsException.RangeCheck($"the tint transform function must map {inputs} inputs to {outputs} outputs");
        }

        return new TintTransform(x => function.Evaluate(x));
    }

    public double[] Evaluate(ReadOnlySpan<double> values)
    {
        var input = new double[values.Length];
        for (var k = 0; k < input.Length; k++)
        {
            input[k] = Math.Clamp(values[k], 0, 1);
        }

        var key = string.Join(',', input.Select(v => Math.Round(v, 4)));
        if (cache.TryGetValue(key, out var result))
        {
            return result;
        }

        result = evaluate(input);
        if (cache.Count < CacheLimit)
        {
            cache[key] = result;
        }

        return result;
    }
}
