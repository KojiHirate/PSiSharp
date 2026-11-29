using PsCore.Engine;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Graphics;

/// <summary>
/// PostScript のグラフィックス状態。
/// <para>
/// パスとカレントポイントは<b>デバイス空間</b>で保持する。PostScript ではパス構築オペレータの座標は
/// その時点の CTM で変換されて確定するため、後から CTM を変えても既存のパスは動かない。
/// 公開メソッドの座標引数はすべてユーザー空間（現在の CTM 適用前）で受け取る。
/// </para>
/// </summary>
public sealed class GraphicsState : IDisposable
{
    public GraphicsState(SKMatrix defaultMatrix)
    {
        Ctm = defaultMatrix;
    }

    /// <summary>現在の変換行列（ユーザー空間 → デバイス空間）。</summary>
    public SKMatrix Ctm { get; set; }

    // 現在のパス（デバイス空間）。SkiaSharp 4 では SKPath の変更系 API が非推奨のため SKPathBuilder で構築する。
    private SKPathBuilder path = new();

    /// <summary>現在のパス（デバイス空間）のスナップショット。呼び出し側で Dispose すること。</summary>
    public SKPath SnapshotPath() => path.Snapshot();

    /// <summary>カレントポイント（デバイス空間）。パスが空なら null。</summary>
    public SKPoint? CurrentPoint { get; private set; }

    /// <summary>クリッピングパス（デバイス空間）。null はクリップなし（ページ全体）。</summary>
    public SKPath? ClipPath { get; private set; }

    public double LineWidth { get; set; } = 1.0;

    public SKStrokeCap LineCap { get; set; } = SKStrokeCap.Butt;

    public SKStrokeJoin LineJoin { get; set; } = SKStrokeJoin.Miter;

    public double MiterLimit { get; set; } = 10.0;

    /// <summary><c>setflat</c>（曲線を折れ線にする精度。Skia が描くので記録するだけ）。</summary>
    public double Flatness { get; set; } = 1.0;

    /// <summary><c>setstrokeadjust</c>（記録するだけ）。</summary>
    public bool StrokeAdjust { get; set; }

    /// <summary><c>setoverprint</c>（記録するだけ。画面の描画では重ね刷りを表さない）。</summary>
    public bool Overprint { get; set; }

    /// <summary><c>setsmoothness</c>（シェーディングの滑らかさ。記録するだけ）。</summary>
    public double Smoothness { get; set; } = 0.02;

    /// <summary>
    /// 破線パターン（<c>setdash</c> に渡された配列そのもの。<c>currentdash</c> はこれを返す）。空配列は実線。
    /// 長さはユーザー空間の単位で、線描時の CTM で変換される。
    /// </summary>
    public PsArray DashPattern { get; private set; } = new([]);

    /// <summary>破線パターンの各区間の長さ（<see cref="DashPattern"/> を数値化したもの）。</summary>
    public IReadOnlyList<double> DashLengths { get; private set; } = [];

    /// <summary>破線パターンの開始オフセット（ユーザー空間）。</summary>
    public double DashOffset { get; private set; }

    public SKColor Color { get; set; } = SKColors.Black;

    /// <summary>現在の色空間（<c>currentcolorspace</c> が返す名前か配列）。</summary>
    public PsObject ColorSpace { get; set; } = DeviceGray;

    /// <summary>
    /// 現在の色空間を読んだもの（成分の数と色への変換）。Pattern 色空間ではその下地（無ければ DeviceGray）。
    /// </summary>
    public ColorSpace Space { get; set; } = Graphics.ColorSpace.DeviceGray;

    /// <summary>現在の色の成分（<c>currentcolor</c> が返す値。パターンの場合は色なしパターンの下地の色成分）。</summary>
    public double[] ColorValues { get; set; } = [0];

    /// <summary>現在の色がパターンなら、そのパターン（<c>setpattern</c>）。null なら <see cref="Color"/> で塗る。</summary>
    public PatternPaint? Pattern { get; set; }

    /// <summary>現在のパターン辞書（<c>currentcolor</c> が返す）。</summary>
    public PsDict? PatternDict { get; set; }

    private static readonly PsName DeviceGray = PsName.Literal("DeviceGray");

    /// <summary>
    /// 出力先が <c>nulldevice</c>（何も描かない装置）か。グラフィックス状態の一部なので gsave / grestore で戻る（PLRM）。
    /// 描画（<see cref="SkiaRenderer"/> の Fill など）は何もせず、デフォルトの行列は単位行列、クリップは原点の 1 点。
    /// </summary>
    public bool NullDevice { get; set; }

    /// <summary>現在のフォント（<c>setfont</c> 前は null）。<see cref="PsFont"/> は不変なので Clone で共有してよい。</summary>
    public PsFont? Font { get; set; }

    // closepath 後のカレントポイント（サブパスの開始点）
    private SKPoint subpathStart;

    /// <summary>gsave 用の完全なディープコピー。パス・クリッピングパスは参照共有せず複製する。</summary>
    public GraphicsState Clone()
    {
        using var snapshot = path.Snapshot();
        var clone = new GraphicsState(Ctm)
        {
            CurrentPoint = CurrentPoint,
            subpathStart = subpathStart,
            ClipPath = ClipPath is null ? null : new SKPath(ClipPath),
            clipStack = [.. clipStack.Select(c => c is null ? null : new SKPath(c))],
            LineWidth = LineWidth,
            LineCap = LineCap,
            LineJoin = LineJoin,
            MiterLimit = MiterLimit,
            Flatness = Flatness,
            StrokeAdjust = StrokeAdjust,
            Overprint = Overprint,
            Smoothness = Smoothness,
            DashPattern = DashPattern,
            DashLengths = DashLengths,
            DashOffset = DashOffset,
            Color = Color,
            ColorSpace = ColorSpace,
            Space = Space,
            ColorValues = ColorValues,
            Pattern = Pattern,
            PatternDict = PatternDict,
            Font = Font,
            NullDevice = NullDevice,
        };
        clone.path.Dispose();
        clone.path = new SKPathBuilder(snapshot);
        return clone;
    }

    /// <summary><c>initgraphics</c>: CTM・パス・クリップ・線種・色を初期値に戻す（フォントは PLRM どおり変更しない）。</summary>
    public void Reset(SKMatrix defaultMatrix)
    {
        Ctm = defaultMatrix;
        NewPath();
        InitClip();
        LineWidth = 1.0;
        LineCap = SKStrokeCap.Butt;
        LineJoin = SKStrokeJoin.Miter;
        MiterLimit = 10.0;
        Flatness = 1.0;
        StrokeAdjust = false;
        Overprint = false;
        SetDash(new PsArray([]), [], 0);
        SetDeviceColor(DeviceGray, [0], SKColors.Black);
    }

    /// <summary><c>setdash</c>。<paramref name="lengths"/> は検証済み（すべて 0 以上で、空でなければ合計が正）であること。</summary>
    public void SetDash(PsArray pattern, IReadOnlyList<double> lengths, double offset)
    {
        DashPattern = pattern;
        DashLengths = lengths;
        DashOffset = offset;
    }

    public void SetColor(double r, double g, double b)
    {
        Color = new SKColor(ToByte(r), ToByte(g), ToByte(b));
        Pattern = null;
        PatternDict = null;
    }

    /// <summary>
    /// 色空間と色を設定する（パターンは解除）。<paramref name="space"/> を省略すると成分数の同じ装置色空間。
    /// </summary>
    public void SetDeviceColor(PsObject colorSpace, double[] values, SKColor color, ColorSpace? space = null)
    {
        ColorSpace = colorSpace;
        Space = space ?? (values.Length is 1 or 3 or 4 ? Graphics.ColorSpace.Device(values.Length) : Space);
        ColorValues = values;
        Color = color;
        Pattern = null;
        PatternDict = null;
    }

    /// <summary>色成分（DeviceGray: 1、DeviceRGB: 3、DeviceCMYK: 4）を色にする。CMYK は PLRM の単純変換。</summary>
    public static SKColor ToColor(ReadOnlySpan<double> v) => v.Length switch
    {
        1 => new SKColor(ToByte(v[0]), ToByte(v[0]), ToByte(v[0])),
        3 => new SKColor(ToByte(v[0]), ToByte(v[1]), ToByte(v[2])),
        4 => new SKColor(ToByte(1 - Math.Min(1, v[0] + v[3])), ToByte(1 - Math.Min(1, v[1] + v[3])), ToByte(1 - Math.Min(1, v[2] + v[3]))),
        _ => SKColors.Black,
    };

    // ---- 座標変換 ----

    public SKPoint ToDevice(double x, double y) => Ctm.MapPoint((float)x, (float)y);

    public SKPoint VectorToDevice(double dx, double dy) => Ctm.MapVector((float)dx, (float)dy);

    public SKPoint ToUser(SKPoint device) =>
        Ctm.TryInvert(out var inverse) ? inverse.MapPoint(device) : throw PsException.UndefinedResult();

    /// <summary>CTM に変換を前置する（PostScript の <c>M CTM concat</c>、すなわちユーザー空間側に適用）。</summary>
    public void Concat(SKMatrix m) => Ctm = Ctm.PreConcat(m);

    // ---- パス構築（引数はユーザー空間） ----

    public void NewPath()
    {
        path.Reset();
        CurrentPoint = null;
    }

    /// <summary>
    /// 現在のパスをデバイス空間のパスで置き換える（<c>clippath</c> / <c>strokepath</c> / <c>reversepath</c> など）。
    /// カレントポイントは最後の点（閉じていればそのサブパスの始点）、空のパスならカレントポイントなしになる。
    /// </summary>
    public void ReplacePath(SKPath devicePath)
    {
        path.Dispose();
        path = new SKPathBuilder(devicePath);
        if (PathTools.CurrentPoint(devicePath) is not { } current)
        {
            CurrentPoint = null;
            return;
        }

        CurrentPoint = current.Point;
        subpathStart = current.SubpathStart;
    }

    /// <summary>デバイス空間のパスを現在のパスに加える（<c>charpath</c>）。カレントポイントは変えない。</summary>
    public void AppendDevicePath(SKPath devicePath)
    {
        if (!devicePath.IsEmpty)
        {
            path.AddPath(devicePath);
        }
    }

    public SKPoint RequireCurrentPoint() => CurrentPoint ?? throw new PsException("nocurrentpoint");

    public void MoveTo(double x, double y) => MoveToDevice(ToDevice(x, y));

    public void RelativeMoveTo(double dx, double dy) => MoveToDevice(RequireCurrentPoint() + VectorToDevice(dx, dy));

    public void LineTo(double x, double y)
    {
        RequireCurrentPoint();
        LineToDevice(ToDevice(x, y));
    }

    public void RelativeLineTo(double dx, double dy) => LineToDevice(RequireCurrentPoint() + VectorToDevice(dx, dy));

    public void CurveTo(double x1, double y1, double x2, double y2, double x3, double y3)
    {
        RequireCurrentPoint();
        CurveToDevice(ToDevice(x1, y1), ToDevice(x2, y2), ToDevice(x3, y3));
    }

    public void RelativeCurveTo(double dx1, double dy1, double dx2, double dy2, double dx3, double dy3)
    {
        var p = RequireCurrentPoint();
        CurveToDevice(p + VectorToDevice(dx1, dy1), p + VectorToDevice(dx2, dy2), p + VectorToDevice(dx3, dy3));
    }

    public void ClosePath()
    {
        if (CurrentPoint is null)
        {
            return;
        }

        path.Close();
        CurrentPoint = subpathStart;
    }

    /// <summary>
    /// <c>arc</c>（反時計回り）/ <c>arcn</c>（時計回り）。角度は度数法。
    /// カレントポイントがあれば始点まで直線を引き、なければ始点へ移動する。円弧は 90° 以下の 3 次ベジェ曲線で近似する。
    /// </summary>
    public void Arc(double cx, double cy, double r, double angle1, double angle2, bool clockwise)
    {
        if (clockwise)
        {
            while (angle2 > angle1)
            {
                angle2 -= 360;
            }
        }
        else
        {
            while (angle2 < angle1)
            {
                angle2 += 360;
            }
        }

        var (sx, sy) = PointOnCircle(cx, cy, r, angle1);
        if (CurrentPoint is null)
        {
            MoveTo(sx, sy);
        }
        else
        {
            LineTo(sx, sy);
        }

        var sweep = angle2 - angle1;
        if (sweep == 0)
        {
            return;
        }

        var segments = (int)Math.Ceiling(Math.Abs(sweep) / 90 - 1e-9);
        var step = sweep / segments;
        var k = 4.0 / 3.0 * Math.Tan(step * Math.PI / 180 / 4) * r;
        for (var i = 0; i < segments; i++)
        {
            var a0 = angle1 + i * step;
            var a1 = a0 + step;
            var (x0, y0) = PointOnCircle(cx, cy, r, a0);
            var (x3, y3) = PointOnCircle(cx, cy, r, a1);
            var (c0, s0) = (double.CosPi(a0 / 180), double.SinPi(a0 / 180));
            var (c1, s1) = (double.CosPi(a1 / 180), double.SinPi(a1 / 180));
            CurveTo(x0 - k * s0, y0 + k * c0, x3 + k * s1, y3 - k * c1, x3, y3);
        }
    }

    /// <summary>ユーザー空間の矩形をデバイス空間の閉じたパスとして作る（回転・傾斜した CTM にも対応）。</summary>
    public SKPath CreateRectPath(double x, double y, double width, double height) => CreateRectPath([(x, y, width, height)]);

    /// <summary>複数の矩形をそれぞれ閉じたサブパスとして持つパス（デバイス空間）。</summary>
    public SKPath CreateRectPath(IEnumerable<(double X, double Y, double Width, double Height)> rects)
    {
        using var builder = new SKPathBuilder();
        foreach (var (x, y, width, height) in rects)
        {
            builder.MoveTo(ToDevice(x, y));
            builder.LineTo(ToDevice(x + width, y));
            builder.LineTo(ToDevice(x + width, y + height));
            builder.LineTo(ToDevice(x, y + height));
            builder.Close();
        }

        return builder.Detach();
    }

    // ---- クリッピング ----

    /// <summary>現在のパスとクリッピングパスの共通部分を新しいクリッピングパスにする（現在のパスは変更しない）。</summary>
    public void Clip(bool evenOdd)
    {
        var region = path.Snapshot();
        region.FillType = evenOdd ? SKPathFillType.EvenOdd : SKPathFillType.Winding;
        IntersectClip(region);
    }

    /// <summary>デバイス空間の領域とクリッピングパスの共通部分を新しいクリッピングパスにする（<paramref name="region"/> の所有権を受け取る）。</summary>
    public void ClipTo(SKPath region) => IntersectClip(region);

    /// <summary>
    /// <c>pathbbox</c>: 現在のパスの外接矩形（現在のユーザー空間、曲線の制御点を含む）。
    /// パスはデバイス空間で保持しているので、現在の CTM の逆行列でユーザー空間に戻してから外接矩形を求める（回転していても正確）。
    /// パスが空なら <c>nocurrentpoint</c>。
    /// </summary>
    public SKRect PathBounds()
    {
        RequireCurrentPoint();
        if (!Ctm.TryInvert(out var inverse))
        {
            throw PsException.UndefinedResult();
        }

        using var userPath = path.Snapshot();
        userPath.Transform(inverse);
        return userPath.Bounds;
    }

    private void IntersectClip(SKPath region)
    {
        if (ClipPath is null)
        {
            ClipPath = region;
            return;
        }

        var intersection = ClipPath.Op(region, SKPathOp.Intersect);
        region.Dispose();
        if (intersection is not null)
        {
            ClipPath.Dispose();
            ClipPath = intersection;
        }
    }

    public void InitClip()
    {
        ClipPath?.Dispose();
        ClipPath = NullDevice ? DegenerateClip() : null;
    }

    // clipsave で保存したクリッピングパス（null はクリップなし）。グラフィックス状態の一部（gsave で複製される）
    private List<SKPath?> clipStack = [];

    /// <summary><c>clipsave</c>: 現在のクリッピングパスの複製をクリップのスタックに積む。</summary>
    /// <summary><c>nulldevice</c> のクリップ（原点の 1 点。Ghostscript と同じく <c>clippath pathbbox</c> は 0 0 0 0）。</summary>
    private static SKPath DegenerateClip()
    {
        using var builder = new SKPathBuilder();
        builder.MoveTo(0, 0);
        builder.LineTo(0, 0);
        builder.Close();
        return builder.Detach();
    }

    public void ClipSave() => clipStack.Add(ClipPath is null ? null : new SKPath(ClipPath));

    /// <summary><c>cliprestore</c>: クリップのスタックから取り出して現在のクリッピングパスにする（空なら何もしない）。</summary>
    public void ClipRestore()
    {
        if (clipStack.Count == 0)
        {
            return;
        }

        ClipPath?.Dispose();
        ClipPath = clipStack[^1];
        clipStack.RemoveAt(clipStack.Count - 1);
    }

    /// <summary>
    /// <c>arct</c> / <c>arcto</c>: カレントポイントから (x1, y1) への直線と (x1, y1) から (x2, y2) への直線の両方に接する半径 r の円弧を加える
    /// （カレントポイントから最初の接点まで直線、接点の間は円弧）。戻り値は 2 つの接点（ユーザー空間）。
    /// 2 つの直線が一直線上にある（または長さ 0）なら (x1, y1) まで直線を引き、接点はどちらも (x1, y1)。
    /// </summary>
    public (double X1, double Y1, double X2, double Y2) ArcTo(double x1, double y1, double x2, double y2, double r)
    {
        var p0 = ToUser(RequireCurrentPoint());
        if (r < 0)
        {
            throw PsException.UndefinedResult();
        }

        var (ax, ay) = (p0.X - x1, p0.Y - y1);
        var (bx, by) = (x2 - x1, y2 - y1);
        var (la, lb) = (Math.Sqrt(ax * ax + ay * ay), Math.Sqrt(bx * bx + by * by));
        var cross = la == 0 || lb == 0 ? 0 : (ax * by - ay * bx) / (la * lb);
        if (Math.Abs(cross) < 1e-9 || r == 0)
        {
            LineTo(x1, y1);
            return (x1, y1, x1, y1);
        }

        (ax, ay, bx, by) = (ax / la, ay / la, bx / lb, by / lb);
        var theta = Math.Acos(Math.Clamp(ax * bx + ay * by, -1, 1));   // 2 つの直線のなす角
        var d = r / Math.Tan(theta / 2);                                // 角から接点までの距離
        var (t1x, t1y, t2x, t2y) = (x1 + d * ax, y1 + d * ay, x1 + d * bx, y1 + d * by);
        var k = 4.0 / 3.0 * Math.Tan((Math.PI - theta) / 4) * r;        // 円弧（中心角 π − θ）の 3 次ベジェ近似
        LineTo(t1x, t1y);
        CurveTo(t1x - k * ax, t1y - k * ay, t2x - k * bx, t2y - k * by, t2x, t2y);
        return (t1x, t1y, t2x, t2y);
    }

    public void Dispose()
    {
        path.Dispose();
        ClipPath?.Dispose();
        foreach (var c in clipStack)
        {
            c?.Dispose();
        }
    }

    private void MoveToDevice(SKPoint p)
    {
        path.MoveTo(p);
        CurrentPoint = p;
        subpathStart = p;
    }

    private void LineToDevice(SKPoint p)
    {
        path.LineTo(p);
        CurrentPoint = p;
    }

    private void CurveToDevice(SKPoint p1, SKPoint p2, SKPoint p3)
    {
        path.CubicTo(p1, p2, p3);
        CurrentPoint = p3;
    }

    private static (double X, double Y) PointOnCircle(double cx, double cy, double r, double degrees) =>
        (cx + r * double.CosPi(degrees / 180), cy + r * double.SinPi(degrees / 180));

    private static byte ToByte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
}
