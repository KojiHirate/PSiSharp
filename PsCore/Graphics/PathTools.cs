using SkiaSharp;

namespace PsCore.Graphics;

/// <summary>パスの要素の種類（PostScript の 4 種類。2 次曲線・円錐曲線は 3 次曲線にする）。</summary>
public enum PathElementKind
{
    MoveTo,
    LineTo,
    CurveTo,
    ClosePath,
}

/// <summary>パスの要素。<see cref="Points"/> は MoveTo / LineTo が 1 点、CurveTo が 3 点（制御点 2 つと終点）、ClosePath は空。</summary>
public sealed record PathElement(PathElementKind Kind, SKPoint[] Points);

/// <summary>
/// パスを PostScript の要素（moveto / lineto / curveto / closepath）として扱う補助
/// （<c>pathforall</c>・<c>flattenpath</c>・<c>reversepath</c>・<c>upath</c>）。
/// </summary>
public static class PathTools
{
    /// <summary>パスの要素の並び。2 次曲線と円錐曲線（Skia が作る）は 3 次曲線に直す。</summary>
    public static List<PathElement> Elements(SKPath path)
    {
        var result = new List<PathElement>();
        using var iterator = path.CreateRawIterator();
        var points = new SKPoint[4];
        SKPathVerb verb;
        while ((verb = iterator.Next(points)) != SKPathVerb.Done)
        {
            switch (verb)
            {
                case SKPathVerb.Move:
                    result.Add(new PathElement(PathElementKind.MoveTo, [points[0]]));
                    break;
                case SKPathVerb.Line:
                    result.Add(new PathElement(PathElementKind.LineTo, [points[1]]));
                    break;
                case SKPathVerb.Quad:
                    result.Add(QuadToCubic(points[0], points[1], points[2]));
                    break;
                case SKPathVerb.Conic:
                    var quads = SKPath.ConvertConicToQuads(points[0], points[1], points[2], iterator.ConicWeight(), 2);
                    for (var k = 0; k + 2 < quads.Length; k += 2)
                    {
                        result.Add(QuadToCubic(quads[k], quads[k + 1], quads[k + 2]));
                    }

                    break;
                case SKPathVerb.Cubic:
                    result.Add(new PathElement(PathElementKind.CurveTo, [points[1], points[2], points[3]]));
                    break;
                case SKPathVerb.Close:
                    result.Add(new PathElement(PathElementKind.ClosePath, []));
                    break;
            }
        }

        return result;
    }

    private static PathElement QuadToCubic(SKPoint p0, SKPoint p1, SKPoint p2) =>
        new(PathElementKind.CurveTo, [p0 + new SKPoint((p1.X - p0.X) * 2 / 3, (p1.Y - p0.Y) * 2 / 3),
                                      p2 + new SKPoint((p1.X - p2.X) * 2 / 3, (p1.Y - p2.Y) * 2 / 3), p2]);

    /// <summary>要素の並びをパスにする。</summary>
    public static SKPath Build(IEnumerable<PathElement> elements)
    {
        using var builder = new SKPathBuilder();
        foreach (var e in elements)
        {
            switch (e.Kind)
            {
                case PathElementKind.MoveTo:
                    builder.MoveTo(e.Points[0]);
                    break;
                case PathElementKind.LineTo:
                    builder.LineTo(e.Points[0]);
                    break;
                case PathElementKind.CurveTo:
                    builder.CubicTo(e.Points[0], e.Points[1], e.Points[2]);
                    break;
                case PathElementKind.ClosePath:
                    builder.Close();
                    break;
            }
        }

        return builder.Detach();
    }

    /// <summary>
    /// パスの最後のカレントポイント（PostScript の意味: closepath の後はそのサブパスの始点）。空のパスなら null。
    /// </summary>
    public static (SKPoint Point, SKPoint SubpathStart)? CurrentPoint(SKPath path)
    {
        SKPoint? current = null;
        var start = SKPoint.Empty;
        foreach (var e in Elements(path))
        {
            switch (e.Kind)
            {
                case PathElementKind.MoveTo:
                    start = e.Points[0];
                    current = start;
                    break;
                case PathElementKind.ClosePath:
                    current = start;
                    break;
                default:
                    current = e.Points[^1];
                    break;
            }
        }

        return current is { } p ? (p, start) : null;
    }

    /// <summary>
    /// 曲線を折れ線にする（<c>flattenpath</c>）。<paramref name="tolerance"/> は折れ線と曲線の最大の隔たり（デバイス空間）。
    /// 分割数は 3 次曲線の 2 階差分の大きさから決める（Wang の公式）。
    /// </summary>
    public static SKPath Flatten(SKPath path, double tolerance)
    {
        tolerance = Math.Max(tolerance, 0.01);
        using var builder = new SKPathBuilder();
        var current = SKPoint.Empty;
        foreach (var e in Elements(path))
        {
            switch (e.Kind)
            {
                case PathElementKind.MoveTo:
                    builder.MoveTo(e.Points[0]);
                    current = e.Points[0];
                    break;
                case PathElementKind.LineTo:
                    builder.LineTo(e.Points[0]);
                    current = e.Points[0];
                    break;
                case PathElementKind.ClosePath:
                    builder.Close();
                    break;
                case PathElementKind.CurveTo:
                    var (p0, p1, p2, p3) = (current, e.Points[0], e.Points[1], e.Points[2]);
                    var dd = Math.Max(Length(p0 - p1 - p1 + p2), Length(p1 - p2 - p2 + p3));
                    var segments = (int)Math.Clamp(Math.Ceiling(Math.Sqrt(0.75 * dd / tolerance)), 1, 1000);
                    for (var k = 1; k <= segments; k++)
                    {
                        builder.LineTo(k == segments ? p3 : Cubic(p0, p1, p2, p3, (double)k / segments));
                    }

                    current = p3;
                    break;
            }
        }

        return builder.Detach();
    }

    private static double Length(SKPoint v) => Math.Sqrt((double)v.X * v.X + (double)v.Y * v.Y);

    private static SKPoint Cubic(SKPoint p0, SKPoint p1, SKPoint p2, SKPoint p3, double t)
    {
        var u = 1 - t;
        double B(float a, float b, float c, float d) => u * u * u * a + 3 * u * u * t * b + 3 * u * t * t * c + t * t * t * d;
        return new SKPoint((float)B(p0.X, p1.X, p2.X, p3.X), (float)B(p0.Y, p1.Y, p2.Y, p3.Y));
    }

    /// <summary>
    /// 各サブパスの向きを逆にする（<c>reversepath</c>）。サブパスの順番は変えない。
    /// 逆にしたサブパスは元の最後の点から始まり、閉じたサブパスは閉じたまま。
    /// </summary>
    public static SKPath Reverse(SKPath path)
    {
        var result = new List<PathElement>();
        var subpath = new List<PathElement>();
        var start = SKPoint.Empty;

        void Flush(bool closed)
        {
            if (subpath.Count <= 1)
            {
                subpath.Clear();   // moveto だけのサブパスは描かれないので捨てる
                return;
            }

            // subpath[0] は MoveTo。各要素の始点は直前の要素の終点
            var ends = subpath.Select(e => e.Points[^1]).ToList();
            result.Add(new PathElement(PathElementKind.MoveTo, [ends[^1]]));
            for (var k = subpath.Count - 1; k >= 1; k--)
            {
                var previous = ends[k - 1];
                var e = subpath[k];
                result.Add(e.Kind == PathElementKind.CurveTo
                    ? new PathElement(PathElementKind.CurveTo, [e.Points[1], e.Points[0], previous])
                    : new PathElement(PathElementKind.LineTo, [previous]));
            }

            if (closed)
            {
                result.Add(new PathElement(PathElementKind.ClosePath, []));
            }

            subpath.Clear();
        }

        foreach (var e in Elements(path))
        {
            switch (e.Kind)
            {
                case PathElementKind.MoveTo:
                    Flush(closed: false);
                    start = e.Points[0];
                    subpath.Add(e);
                    break;
                case PathElementKind.ClosePath:
                    Flush(closed: true);
                    // closepath の後に続く線はサブパスの始点から（Skia は moveto を補うが、念のため）
                    subpath.Add(new PathElement(PathElementKind.MoveTo, [start]));
                    break;
                default:
                    subpath.Add(e);
                    break;
            }
        }

        Flush(closed: false);
        return Build(result);
    }
}
