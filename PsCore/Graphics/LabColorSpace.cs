using PsCore.Engine;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Graphics;

/// <summary>
/// <c>[/Lab dict]</c>（CIE 1976 L*a*b*。PDF の色空間だが Ghostscript は PostScript でも受け付ける）。
/// 成分は L*（0〜100）、a*・b*（/Range、既定 [−100 100 −100 100]）で、<c>setcolor</c> の時点で範囲に丸める。
/// L*a*b* を CIE の式で /WhitePoint（必須）に対する XYZ にし、CIE 系と同じく白色点を D65 に合わせて sRGB にする
/// （<see cref="CieColorSpace.ToSrgb"/>）。sRGB で表せない鮮やかな色は各成分を丸める（Ghostscript は ICC で色域を合わせるので、その場合は色が少し違う）。
/// </summary>
public sealed class LabColorSpace : ColorSpace
{
    private readonly double[] white;
    private readonly (double Min, double Max)[] range;
    private readonly double[,] xyzToSrgb;

    private LabColorSpace(double[] white, (double, double) a, (double, double) b)
    {
        this.white = white;
        range = [(0, 100), a, b];
        xyzToSrgb = CieColorSpace.XyzToSrgbMatrix(white);
    }

    public static LabColorSpace From(PsArray array)
    {
        if (array.Length < 2 || array[1] is not PsDict dict)
        {
            throw PsException.RangeCheck("[/Lab dict] needs a dictionary");
        }

        var white = Numbers(dict, "WhitePoint", 3) ?? throw PsException.RangeCheck("a Lab color space needs /WhitePoint");
        if (white[0] <= 0 || white[1] != 1 || white[2] <= 0)
        {
            throw PsException.RangeCheck("/WhitePoint must be [Xw 1 Zw] with positive Xw and Zw");
        }

        var r = Numbers(dict, "Range", 4) ?? [-100, 100, -100, 100];
        if (r[1] < r[0] || r[3] < r[2])
        {
            throw PsException.RangeCheck("/Range: the minimum is larger than the maximum");
        }

        return new LabColorSpace(white, (r[0], r[1]), (r[2], r[3]));
    }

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
            PsReal x => x.Value,
            _ => throw PsException.TypeCheck($"/{key} must contain numbers"),
        }).ToArray();
    }

    public override int Components => 3;

    /// <summary>初めの色: 各成分 0（範囲に入らなければ範囲の端。PLRM）。</summary>
    public override double[] InitialColor => range.Select(r => Math.Clamp(0, r.Min, r.Max)).ToArray();

    public override double Clamp(int component, double value) => Math.Clamp(value, range[component].Min, range[component].Max);

    public override (double Min, double Max) Range(int component) => range[component];

    /// <summary>画像の Decode の既定は成分の範囲。</summary>
    public override double[] DefaultDecode(int bitsPerComponent) => range.SelectMany(r => new[] { r.Min, r.Max }).ToArray();

    public override SKColor ToColor(ReadOnlySpan<double> values)
    {
        var l = Clamp(0, values.Length > 0 ? values[0] : 0);
        var a = Clamp(1, values.Length > 1 ? values[1] : 0);
        var b = Clamp(2, values.Length > 2 ? values[2] : 0);

        // CIE 1976: f(t) の逆関数で XYZ（白色点に対する相対値）
        var fy = (l + 16) / 116;
        var fx = fy + a / 500;
        var fz = fy - b / 200;
        static double Inverse(double t) => t > 6.0 / 29 ? t * t * t : 3 * (6.0 / 29) * (6.0 / 29) * (t - 4.0 / 29);
        return CieColorSpace.ToSrgb(xyzToSrgb, white[0] * Inverse(fx), white[1] * Inverse(fy), white[2] * Inverse(fz));
    }
}
