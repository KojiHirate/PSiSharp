using PsCore.Engine;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Graphics;

/// <summary>
/// シェーディング辞書（<c>shfill</c>）。座標は <c>shfill</c> を実行した時点のユーザー空間。
/// <list type="bullet">
/// <item>ShadingType 1: 関数ベース（<c>/Domain [x0 x1 y0 y1]</c> の各点の色を 2 入力の関数で決め、<c>/Matrix</c> で配置）</item>
/// <item>ShadingType 2: 軸方向（<c>/Coords [x0 y0 x1 y1]</c>）</item>
/// <item>ShadingType 3: 放射状（<c>/Coords [x0 y0 r0 x1 y1 r1]</c>）</item>
/// </list>
/// 2・3 は <c>/Domain [t0 t1]</c>（既定 [0 1]）と <c>/Extend [bool bool]</c>（両端の外側も塗るか）を持つ。
/// 色空間は <c>/DeviceGray</c> / <c>/DeviceRGB</c> / <c>/DeviceCMYK</c>（配列形式・ICCBased の /N による代替も可）。
/// <item>ShadingType 4〜7: メッシュ（三角形・格子・Coons パッチ・テンソル積パッチ。<see cref="Mesh"/>）。/Function は任意で、
/// ある場合は頂点ごとの値 t を補間してから関数で色にする。</item>
/// </summary>
public sealed class Shading
{
    /// <summary>関数を色の段階に標本化するときの段数。</summary>
    public const int StopCount = 256;

    private Shading(int type, ColorSpace space, PsFunction[] functions, double[] coords, double[] domain, bool extend0, bool extend1, SKMatrix matrix, SKRect? bbox, IReadOnlyList<MeshTriangle>? triangles = null)
    {
        Triangles = triangles ?? [];
        Type = type;
        Space = space;
        Functions = functions;
        Coords = coords;
        Domain = domain;
        Extend0 = extend0;
        Extend1 = extend1;
        Matrix = matrix;
        BBox = bbox;
    }

    public int Type { get; }
    /// <summary>色空間（/ColorSpace。Indexed・Separation・DeviceN も使える）。</summary>
    public ColorSpace Space { get; }

    public int Components => Space.Components;
    public PsFunction[] Functions { get; }
    public double[] Coords { get; }
    public double[] Domain { get; }
    public bool Extend0 { get; }
    public bool Extend1 { get; }

    /// <summary>関数ベースのシェーディングの、関数の定義域 → シェーディング空間の行列。</summary>
    public SKMatrix Matrix { get; }

    /// <summary>シェーディングを塗る範囲（シェーディング空間。無ければクリップ全体）。</summary>
    public SKRect? BBox { get; }

    /// <summary>メッシュ（ShadingType 4〜7）の三角形（シェーディング空間）。</summary>
    public IReadOnlyList<MeshTriangle> Triangles { get; }

    public bool IsMesh => Type >= 4;

    /// <param name="interpreter">色空間の tintTransform などのプロシージャを呼ぶのに使う（null ならプロシージャは使えない）。</param>
    public static Shading FromDictionary(PsDict dict, PsInterpreter? interpreter = null)
    {
        var type = DictReader.Int(dict, "ShadingType");
        if (type is < 1 or > 7)
        {
            throw PsException.RangeCheck($"unknown ShadingType {type}");
        }

        var space = ColorSpace.From(DictReader.Get<PsObject>(dict, "ColorSpace"), interpreter);
        var components = space.Components;
        // メッシュでは /Function は任意（無ければ頂点ごとに色成分を持つ）
        var functions = type >= 4 && !dict.ContainsKey("Function")
            ? []
            : ReadFunctions(DictReader.Get<PsObject>(dict, "Function"), components, inputs: type == 1 ? 2 : 1);
        var bboxValues = DictReader.OptionalNumbers(dict, "BBox");
        SKRect? bbox = bboxValues switch
        {
            null => null,
            { Length: 4 } b => new SKRect((float)Math.Min(b[0], b[2]), (float)Math.Min(b[1], b[3]), (float)Math.Max(b[0], b[2]), (float)Math.Max(b[1], b[3])),
            _ => throw PsException.RangeCheck("/BBox must have 4 numbers"),
        };

        if (type >= 4)
        {
            var triangles = Mesh.Read(dict, type, components, hasFunction: functions.Length > 0);
            return new Shading(type, space, functions, [], [0, 1], false, false, SKMatrix.Identity, bbox, triangles);
        }

        if (type == 1)
        {
            var domain = DictReader.OptionalNumbers(dict, "Domain") ?? [0, 1, 0, 1];
            var matrix = dict.ContainsKey("Matrix") ? Operators.GraphicsOps.ToMatrix(DictReader.Get<PsArray>(dict, "Matrix")) : SKMatrix.Identity;
            if (domain.Length != 4)
            {
                throw PsException.RangeCheck("/Domain of a function-based shading must have 4 numbers");
            }

            return new Shading(1, space, functions, [], domain, false, false, matrix, bbox);
        }

        var coords = DictReader.Numbers(dict, "Coords");
        if (coords.Length != (type == 2 ? 4 : 6))
        {
            throw PsException.RangeCheck($"/Coords must have {(type == 2 ? 4 : 6)} numbers");
        }

        if (type == 3 && (coords[2] < 0 || coords[5] < 0))
        {
            throw PsException.RangeCheck("radii must not be negative");
        }

        var tDomain = DictReader.OptionalNumbers(dict, "Domain") ?? [0, 1];
        var extend = dict.TryGet("Extend", out var e)
            ? (e as PsArray is { Length: 2 } a && a[0] is PsBool b0 && a[1] is PsBool b1 ? (b0.Value, b1.Value) : throw PsException.TypeCheck("/Extend must be [bool bool]"))
            : (false, false);
        return new Shading(type, space, functions, coords, tDomain, extend.Item1, extend.Item2, SKMatrix.Identity, bbox);
    }

    /// <summary>関数の値（色成分）から色を作る。</summary>
    public SKColor ColorAt(params double[] input) => FromComponents(Functions.Length == 1
        ? Functions[0].Evaluate(input)
        : Functions.Select(f => f.Evaluate(input)[0]).ToArray());

    /// <summary>メッシュの頂点の値の色（/Function があれば値は t、無ければ色成分）。</summary>
    public SKColor ColorOfVertex(double[] values) => Functions.Length > 0 ? ColorAt(values[0]) : FromComponents(values);

    private SKColor FromComponents(double[] values) => Space.ToColor(values);

    /// <summary>軸方向・放射状のパラメータ s（0〜1）の色。s は /Domain の t0〜t1 に対応する。</summary>
    public SKColor ColorAtParameter(double s) => ColorAt(Domain[0] + s * (Domain[1] - Domain[0]));

    /// <summary>s = 0〜1 を <see cref="StopCount"/> 段に標本化した色。</summary>
    public SKColor[] SampleStops() => Enumerable.Range(0, StopCount).Select(k => ColorAtParameter(k / (double)(StopCount - 1))).ToArray();

    /// <summary>
    /// 放射状シェーディングで点 <paramref name="p"/>（シェーディング空間）を塗る円のパラメータ s（PLRM: s が最大の円）。
    /// 塗らない点なら null。
    /// </summary>
    public double? RadialParameter(SKPoint p)
    {
        double x0 = Coords[0], y0 = Coords[1], r0 = Coords[2];
        double dx = Coords[3] - x0, dy = Coords[4] - y0, dr = Coords[5] - r0;
        double px = p.X - x0, py = p.Y - y0;
        var a = dx * dx + dy * dy - dr * dr;
        var b = px * dx + py * dy + r0 * dr;
        var c = px * px + py * py - r0 * r0;

        double[] roots;
        if (Math.Abs(a) < 1e-12)
        {
            roots = Math.Abs(b) < 1e-12 ? [] : [c / (2 * b)];
        }
        else
        {
            var discriminant = b * b - a * c;
            if (discriminant < 0)
            {
                return null;
            }

            var sq = Math.Sqrt(discriminant);
            roots = [(b + sq) / a, (b - sq) / a];
        }

        foreach (var s in roots.OrderDescending())
        {
            if (r0 + s * dr < 0)
            {
                continue;
            }

            if (s is >= 0 and <= 1 || (s < 0 && Extend0) || (s > 1 && Extend1))
            {
                return Math.Clamp(s, 0, 1);
            }
        }

        return null;
    }

    private static PsFunction[] ReadFunctions(PsObject value, int components, int inputs)
    {
        PsFunction[] functions = value switch
        {
            PsDict d => [PsFunction.FromDictionary(d)],
            PsArray a => a.Items.Select(f => PsFunction.FromDictionary(f as PsDict ?? throw PsException.TypeCheck("/Function must contain function dictionaries"))).ToArray(),
            _ => throw PsException.TypeCheck("/Function must be a function dictionary or an array of them"),
        };

        var valid = functions.Length == 1
            ? functions[0].OutputCount == components
            : functions.Length == components && functions.All(f => f.OutputCount == 1);
        if (!valid || functions.Any(f => f.InputCount != inputs))
        {
            throw PsException.RangeCheck($"/Function must produce {components} color components from {inputs} input(s)");
        }

        return functions;
    }

}
