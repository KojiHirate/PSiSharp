using System.Globalization;
using System.Xml.Linq;
using PsCore.Engine;
using SkiaSharp;

namespace PsCore.Graphics;

/// <summary>出力するページの回し方（DSC の向き）。</summary>
public enum PageRotation
{
    /// <summary>回さない（Portrait）。</summary>
    None,

    /// <summary>時計回りに 90°（Landscape）。</summary>
    Clockwise90,

    /// <summary>180°（Upside-Down）。</summary>
    Rotate180,

    /// <summary>反時計回りに 90°（Seascape）。</summary>
    CounterClockwise90,
}

/// <summary>
/// SkiaSharp による描画先（ページ）。サイズはポイント（1/72 inch）単位で指定する。
/// <para>
/// PostScript は左下原点・Y 軸上向き、Skia は左上原点・Y 軸下向きなので、
/// <see cref="DefaultMatrix"/> は「Y 軸反転 + ページ高さ分の平行移動」になる。<c>initgraphics</c> はこれを CTM に設定する。
/// </para>
/// <para>
/// 2 つのモードがある。
/// ラスター（コンストラクタ）: <see cref="SKBitmap"/> に直接描く。PNG 出力・ピクセル検証用。
/// ベクター（<see cref="CreateVector"/>）: 描画命令を <see cref="SKPicture"/> に記録し、<see cref="SaveSvg"/> で SVG に書き出す。
/// ベクターモードでは文字をグリフの輪郭（パス）として描く（SVG を表示する環境にフォントが無くても同じ見た目にするため）。
/// </para>
/// </summary>
public sealed class SkiaRenderer : IDisposable
{
    private SKBitmap? bitmap;
    private readonly SKPictureRecorder? recorder;
    private SKCanvas canvas;

    /// <summary>ラスター（ビットマップ）のページを作る。</summary>
    /// <param name="widthPoints">ページ幅（pt）。</param>
    /// <param name="heightPoints">ページ高さ（pt）。</param>
    /// <param name="pixelsPerPoint">解像度（1 = 72 dpi）。</param>
    /// <param name="background">背景色（既定は白）。</param>
    /// <param name="originX">ページ左下に対応するユーザー空間の X 座標（EPS の BoundingBox 左下に合わせる用途）。</param>
    /// <param name="originY">ページ左下に対応するユーザー空間の Y 座標。</param>
    public SkiaRenderer(
        double widthPoints,
        double heightPoints,
        double pixelsPerPoint = 1.0,
        SKColor? background = null,
        double originX = 0,
        double originY = 0)
        : this(vector: false, widthPoints, heightPoints, pixelsPerPoint, background, originX, originY)
    {
    }

    private SkiaRenderer(bool vector, double widthPoints, double heightPoints, double pixelsPerPoint, SKColor? background, double originX, double originY)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(widthPoints);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(heightPoints);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelsPerPoint);

        PageWidth = widthPoints;
        PageHeight = heightPoints;
        PixelsPerPoint = pixelsPerPoint;
        OriginX = originX;
        OriginY = originY;
        Background = background ?? SKColors.White;
        PixelWidth = (int)Math.Ceiling(widthPoints * pixelsPerPoint);
        PixelHeight = (int)Math.Ceiling(heightPoints * pixelsPerPoint);

        if (vector)
        {
            recorder = new SKPictureRecorder();
            canvas = recorder.BeginRecording(Bounds);
            TextAsPaths = true;
        }
        else
        {
            bitmap = new SKBitmap(PixelWidth, PixelHeight, SKColorType.Rgba8888, SKAlphaType.Premul);
            canvas = new SKCanvas(bitmap);
        }

        canvas.Clear(Background);
    }

    /// <summary>
    /// ベクター（SVG 出力用）のページを作る。座標の単位は pt（1 pt = SVG の 1 ユーザー単位）。
    /// </summary>
    public static SkiaRenderer CreateVector(
        double widthPoints,
        double heightPoints,
        SKColor? background = null,
        double originX = 0,
        double originY = 0) =>
        new(vector: true, widthPoints, heightPoints, 1.0, background, originX, originY);

    public double PageWidth { get; private set; }
    public double PageHeight { get; private set; }
    public double PixelsPerPoint { get; }
    public double OriginX { get; private set; }
    public double OriginY { get; private set; }
    public SKColor Background { get; }

    /// <summary>デバイス空間のページの幅（ラスターはピクセル、ベクターは pt）。</summary>
    public int PixelWidth { get; private set; }

    /// <summary>デバイス空間のページの高さ（ラスターはピクセル、ベクターは pt）。</summary>
    public int PixelHeight { get; private set; }

    /// <summary>ベクターモード（SVG 出力用）か。</summary>
    public bool IsVector => recorder is not null;

    /// <summary>
    /// 文字をグリフの輪郭（パス）として描くか（ベクターモードでは既定 true）。PDF を文字のまま書くときは false にする
    /// （SVG では表示環境のフォントに依存するので true のまま使う）。
    /// </summary>
    public bool TextAsPaths { get; set; }

    /// <summary>ラスターモードのビットマップ。ベクターモードでは <see cref="InvalidOperationException"/>。</summary>
    public SKBitmap Bitmap => bitmap ?? throw new InvalidOperationException(
        "a vector renderer has no bitmap; use SaveSvg, or SavePng to rasterize it");

    /// <summary>現在のページの描画先（ベクターモードでは記録用のキャンバス。<see cref="Erase"/> や保存の後は別のオブジェクトになる）。</summary>
    public SKCanvas Canvas => canvas;

    private SKRect Bounds => new(0, 0, PixelWidth, PixelHeight);

    /// <summary>
    /// ページの絵を装置の上でずらす量（デバイス空間 = ピクセル。x は右、y は下向き）。<c>setpagedevice</c> の /PageOffset（pt）と
    /// /Margins（ピクセル）の和（Ghostscript と同じ）。<see cref="DefaultMatrix"/> に入る。
    /// </summary>
    public SKPoint DeviceOffset { get; set; }

    /// <summary>デフォルト CTM: (x, y) [pt] → ((x − ox)·s + dx, (H − (y − oy))·s + dy) [px]。左下原点・Y 軸上向き。</summary>
    public SKMatrix DefaultMatrix
    {
        get
        {
            var s = PixelsPerPoint;
            // + 0 で −0 を 0 にする（原点 0 のとき matrix defaultmatrix が -0.0 と表示されないように）
            return new SKMatrix(
                (float)s, 0, (float)(-OriginX * s + DeviceOffset.X) + 0f,
                0, (float)-s, (float)((PageHeight + OriginY) * s + DeviceOffset.Y),
                0, 0, 1);
        }
    }

    /// <summary>
    /// ページの大きさを変える（<c>setpagedevice</c> の /PageSize）。新しい大きさの白紙のページになり、原点は (0, 0)（用紙の左下）。
    /// パターンのセルを記録している間は変えられない（false を返す）。
    /// </summary>
    public bool Resize(double widthPoints, double heightPoints)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(widthPoints);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(heightPoints);
        if (cellRecordings.Count > 0)
        {
            return false;
        }

        PageWidth = widthPoints;
        PageHeight = heightPoints;
        OriginX = 0;
        OriginY = 0;
        PixelWidth = (int)Math.Ceiling(widthPoints * PixelsPerPoint);
        PixelHeight = (int)Math.Ceiling(heightPoints * PixelsPerPoint);
        if (recorder is not null)
        {
            recorder.EndRecording()?.Dispose();
            canvas = recorder.BeginRecording(Bounds);
        }
        else
        {
            canvas.Dispose();
            bitmap?.Dispose();
            bitmap = new SKBitmap(PixelWidth, PixelHeight, SKColorType.Rgba8888, SKAlphaType.Premul);
            canvas = new SKCanvas(bitmap);
        }

        canvas.Clear(Background);
        return true;
    }

    /// <summary><c>erasepage</c>: ページ全体を背景色で塗りつぶす（ベクターモードではそれまでの記録を捨てる）。</summary>
    public void Erase()
    {
        if (recorder is not null)
        {
            recorder.EndRecording()?.Dispose();
            canvas = recorder.BeginRecording(Bounds);
        }

        canvas.Clear(Background);
    }

    /// <summary>
    /// 設定されていれば、塗りと線を描かずにパスとして集める（Type 3 フォントの charpath の BuildChar の中）。
    /// </summary>
    public PathCapture? PathCapture { get; set; }

    /// <summary>デバイス空間のパスを現在の色で塗りつぶす。</summary>
    public void Fill(GraphicsState gs, SKPath devicePath, bool evenOdd)
    {
        if (PathCapture is { } capture)
        {
            capture.AddFill(devicePath);
            return;
        }

        if (gs.NullDevice)
        {
            return;   // nulldevice: 何も描かない
        }

        using var path = new SKPath(devicePath) { FillType = evenOdd ? SKPathFillType.EvenOdd : SKPathFillType.Winding };
        CaptureStencil(gs, path);
        if (gs.Pattern is { } pattern)
        {
            FillWithPattern(gs, pattern, path);
            return;
        }

        using var paint = new SKPaint { Color = gs.Color, IsAntialias = true, Style = SKPaintStyle.Fill };

        canvas.Save();
        try
        {
            ApplyClip(gs);
            canvas.DrawPath(path, paint);
        }
        finally
        {
            canvas.Restore();
        }
    }

    /// <summary>
    /// デバイス空間のパスを線描する。線幅・線端・結合はユーザー空間で解釈されるため、
    /// パスを CTM の逆行列でユーザー空間に戻し、キャンバスに CTM を設定して描く（非等方スケールでも正しい線幅になる）。
    /// </summary>
    /// <param name="gs">線幅・線端・結合・破線・色・クリップの取得元。</param>
    /// <param name="devicePath">描くパス（デバイス空間）。</param>
    /// <param name="strokeMatrix">
    /// 線幅・破線を解釈する座標系（省略時は CTM）。<c>rectstroke</c> の行列形式で「CTM に行列を連結した空間」を指定する。
    /// </param>
    public void Stroke(GraphicsState gs, SKPath devicePath, SKMatrix? strokeMatrix = null)
    {
        if (PathCapture is { } capture)
        {
            capture.AddStroke(gs, devicePath, strokeMatrix);
            return;
        }

        if (gs.NullDevice)
        {
            return;   // nulldevice: 何も描かない
        }

        var matrix = strokeMatrix ?? gs.Ctm;
        if (!matrix.TryInvert(out var inverse))
        {
            return; // 退化した行列では何も描けない
        }

        using var userPath = new SKPath(devicePath);
        userPath.Transform(inverse);
        using var dash = CreateDashEffect(gs);
        using var paint = CreateStrokePaint(gs, dash);

        if (gs.Pattern is not null || CurrentStencil is not null)
        {
            // 線の輪郭（ユーザー空間）を求め、デバイス空間に戻す。パターンならその内側をパターンで塗る
            using var outline = paint.GetFillPath(userPath) ?? new SKPath();
            outline.Transform(matrix);
            CaptureStencil(gs, outline);
            if (gs.Pattern is { } pattern)
            {
                FillWithPattern(gs, pattern, outline);
                return;
            }
        }

        canvas.Save();
        try
        {
            ApplyClip(gs);
            if (gs.LineWidth <= 0 || (ThinLinesAsHairlines && DeviceLineWidth(matrix, gs.LineWidth) < 1))
            {
                // 装置の上で 1 ピクセルより細い線（線幅 0 も）は、アンチエイリアスなしの 1 ピクセルの線で描く。
                // PLRM の塗り方（少しでもかかるピクセルは塗る）と同じで、Ghostscript も同じく描く
                // （アンチエイリアスで描くと、.05 scale した帳票の罫線などが細さに応じて薄くなり、解像度を上げるほど消えかける）。
                // SVG では 1 単位（1 pt）を 72 dpi の 1 ピクセルとみなし、Skia は線幅 0 の線を vector-effect="non-scaling-stroke" の
                // 1 ピクセルの線として書く（表示の倍率にかかわらず 1 ピクセル。ブラウザで極細の罫線が薄くならない）。
                // PDF（ThinLinesAsHairlines = false）は線幅をそのまま書き、線幅 0 だけを最も細い線にする（細い線を太く見せるのは
                // PDF のビューアやプリンタの役目。Ghostscript の pdfwrite と同じ。0.5 pt の線が印刷で細くならないように）
                using var dashed = dash is null ? new SKPath(userPath) : DashOnly(userPath, dash) ?? new SKPath(userPath);
                dashed.Transform(matrix);
                using var hairline = new SKPaint { Color = gs.Color, IsAntialias = false, Style = SKPaintStyle.Stroke, StrokeWidth = 0 };
                canvas.ResetMatrix();
                canvas.DrawPath(dashed, hairline);
            }
            else
            {
                canvas.SetMatrix(matrix);
                canvas.DrawPath(userPath, paint);
            }
        }
        finally
        {
            canvas.Restore();
        }
    }

    /// <summary>
    /// 装置の上で 1 ピクセル（ベクターでは 1 pt）より細い線を、最も細い 1 ピクセルの線として描くか（既定 true: PNG と SVG）。
    /// PDF の出力では false にして、線幅 0 以外は線幅のまま書く。
    /// </summary>
    public bool ThinLinesAsHairlines { get; set; } = true;

    /// <summary>線幅（ユーザー空間）の装置の上での太さ（ピクセル。縦横で違うときは相乗平均）。</summary>
    private static double DeviceLineWidth(SKMatrix matrix, double lineWidth) =>
        lineWidth * Math.Sqrt(Math.Abs((double)matrix.ScaleX * matrix.ScaleY - (double)matrix.SkewX * matrix.SkewY));

    private static SKPaint CreateStrokePaint(GraphicsState gs, SKPathEffect? dash) => new()
    {
        Color = gs.Color,
        IsAntialias = true,
        Style = SKPaintStyle.Stroke,
        StrokeWidth = (float)gs.LineWidth,
        StrokeCap = gs.LineCap,
        StrokeJoin = gs.LineJoin,
        StrokeMiter = (float)gs.MiterLimit,
        PathEffect = dash,
    };

    /// <summary>
    /// 線描したときに塗られる領域の輪郭（デバイス空間、非ゼロ巻き数規則）。<c>strokepath</c> / <c>instroke</c> 用。
    /// 線幅・破線は <paramref name="strokeMatrix"/>（省略時は CTM）の空間で解釈する（<see cref="Stroke"/> と同じ）。
    /// 線幅 0 は Skia ではヘアライン（輪郭なし）になるので、デバイスの 1 ピクセル幅の線として輪郭を作る。
    /// </summary>
    public static SKPath StrokeOutline(GraphicsState gs, SKPath devicePath, SKMatrix? strokeMatrix = null)
    {
        var matrix = strokeMatrix ?? gs.Ctm;
        if (!matrix.TryInvert(out var inverse))
        {
            return new SKPath();
        }

        using var dash = CreateDashEffect(gs);
        using var paint = CreateStrokePaint(gs, dash);
        SKPath outline;
        if (gs.LineWidth <= 0)
        {
            // 細線: デバイス空間で 1 ピクセル幅（破線はユーザー空間の長さなので、パスをユーザー空間で破線にしてから戻す）
            using var userPath = new SKPath(devicePath);
            userPath.Transform(inverse);
            using var dashed = dash is null ? new SKPath(userPath) : (DashOnly(userPath, dash) ?? new SKPath(userPath));
            dashed.Transform(matrix);
            using var hairline = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 1, StrokeCap = gs.LineCap, StrokeJoin = gs.LineJoin, StrokeMiter = (float)gs.MiterLimit };
            outline = hairline.GetFillPath(dashed) ?? new SKPath();
        }
        else
        {
            using var userPath = new SKPath(devicePath);
            userPath.Transform(inverse);
            outline = paint.GetFillPath(userPath) ?? new SKPath();
            outline.Transform(matrix);
        }

        // Skia の輪郭は線分ごとの形が重なっている（strokepath stroke で継ぎ目の線が見える）ので、できれば 1 つの領域にまとめる
        outline.FillType = SKPathFillType.Winding;
        if (outline.Simplify() is { } simplified)
        {
            outline.Dispose();
            simplified.FillType = SKPathFillType.Winding;
            return simplified;
        }

        return outline;
    }

    /// <summary>
    /// 破線の効果だけをかけたパス（線幅をかけない）。
    /// 書き込み先を渡す GetFillPath を使う: 結果を返す形の GetFillPath は、線幅 0（細線）では「塗りではなく細線で描くもの」として
    /// null を返すので、破線にならず元の実線のまま描かれていた（.05 scale した帳票の点線が実線になる）。戻り値は塗りか細線かの区別なので使わない
    /// </summary>
    private static SKPath? DashOnly(SKPath path, SKPathEffect dash)
    {
        using var paint = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 0, PathEffect = dash };
        using var builder = new SKPathBuilder();
        paint.GetFillPath(path, builder);
        return builder.Detach();
    }

    /// <summary>
    /// 画像を描く。画像空間（サンプル 1 つが 1 単位、行は y の正方向）→ ユーザー空間は ImageMatrix の逆行列、
    /// ユーザー空間 → デバイスは CTM。既定は補間しない（最近傍。PostScript の既定）。
    /// ベクターモードでは SVG に埋め込み画像として出力される。
    /// </summary>
    public void DrawImage(GraphicsState gs, SKBitmap bitmap, SKMatrix imageMatrix, bool interpolate)
    {
        if (gs.NullDevice)
        {
            return;   // nulldevice: 何も描かない
        }

        MarkStencilIncomplete();
        if (!imageMatrix.TryInvert(out var imageToUser))
        {
            return;
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var paint = new SKPaint { IsAntialias = false };
        var sampling = new SKSamplingOptions(interpolate ? SKFilterMode.Linear : SKFilterMode.Nearest);

        canvas.Save();
        try
        {
            ApplyClip(gs);
            canvas.SetMatrix(gs.Ctm.PreConcat(imageToUser));
            canvas.DrawImage(image, 0, 0, sampling, paint);
        }
        finally
        {
            canvas.Restore();
        }
    }

    /// <summary>
    /// <c>shfill</c>: シェーディングでクリップ領域（と /BBox）を塗る。座標は現在のユーザー空間（CTM）。
    /// 軸方向・放射状は Skia のグラデーション（SVG でもグラデーションとして出力できる）、
    /// 放射状で片側だけ延長する場合と関数ベースはピクセルごとに計算した画像で塗る。
    /// </summary>
    public void FillShading(GraphicsState gs, Shading shading)
    {
        if (gs.NullDevice)
        {
            return;   // nulldevice: 何も描かない
        }

        MarkStencilIncomplete();
        canvas.Save();
        try
        {
            ApplyClip(gs);
            FillShadingCore(gs.Ctm, shading);
        }
        finally
        {
            canvas.Restore();
        }
    }

    /// <summary>シェーディングを現在のクリップに塗る（<paramref name="ctm"/> はシェーディング空間 → デバイス空間）。キャンバスの行列を変える。</summary>
    private void FillShadingCore(SKMatrix ctm, Shading shading)
    {
        canvas.SetMatrix(ctm);
        if (shading.BBox is { } bbox)
        {
            canvas.ClipRect(bbox, SKClipOperation.Intersect, antialias: true);
        }

        switch (shading.Type)
        {
                case >= 4:
                    FillMesh(ctm, shading);
                    break;
                case 1:
                    FillFunctionShading(shading);
                    break;
                case 2:
                    FillAxialShading(shading);
                    break;
                default:
                    // SVG 出力では計算した画像にする: Skia の SVG 出力は放射状グラデーションの 2 つの円を取り違え、
                    // また SVG のグラデーションは「延長しない」（/Extend false）を表せないため。
                    // ラスターでも片側だけ延長する場合は Skia のグラデーションで表せないので計算する
                    if (IsVector)
                    {
                        FillRadialPerPixel(ctm, shading, oversample: 4);
                    }
                    else if (shading.Extend0 == shading.Extend1)
                    {
                        FillRadialWithShader(shading);
                    }
                    else
                    {
                        FillRadialPerPixel(ctm, shading, oversample: 1);
                    }

                    break;
        }
    }

    private void FillAxialShading(Shading shading)
    {
        var p0 = new SKPoint((float)shading.Coords[0], (float)shading.Coords[1]);
        var p1 = new SKPoint((float)shading.Coords[2], (float)shading.Coords[3]);
        var axis = p1 - p0;
        var length = axis.Length;
        if (length == 0)
        {
            return;   // 軸の長さが 0 なら何も塗らない
        }

        // 端の色で延長して描き、延長しない側は端の線で半平面に切る（Decal は SVG のグラデーションで表せないため、
        // 延長しない場合もクリップで表す。クリップパスは SVG にそのまま出力される）
        var direction = new SKPoint(axis.X / length, axis.Y / length);
        var normal = new SKPoint(-direction.Y, direction.X);
        const float far = 1e6f;
        if (!shading.Extend0)
        {
            ClipHalfPlane(p0, direction, normal, far);
        }

        if (!shading.Extend1)
        {
            ClipHalfPlane(p1, new SKPoint(-direction.X, -direction.Y), normal, far);
        }

        using var shader = SKShader.CreateLinearGradient(p0, p1, shading.SampleStops(), StopPositions(), SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader, IsAntialias = true };
        canvas.DrawPaint(paint);
    }

    /// <summary>点 <paramref name="origin"/> を通り <paramref name="inward"/> の向きの半平面だけを残す。</summary>
    private void ClipHalfPlane(SKPoint origin, SKPoint inward, SKPoint normal, float far)
    {
        using var builder = new SKPathBuilder();
        builder.MoveTo(origin + new SKPoint(normal.X * far, normal.Y * far));
        builder.LineTo(origin + new SKPoint(normal.X * far + inward.X * far, normal.Y * far + inward.Y * far));
        builder.LineTo(origin + new SKPoint(-normal.X * far + inward.X * far, -normal.Y * far + inward.Y * far));
        builder.LineTo(origin + new SKPoint(-normal.X * far, -normal.Y * far));
        builder.Close();
        using var half = builder.Detach();
        canvas.ClipPath(half, SKClipOperation.Intersect, antialias: true);
    }

    private void FillRadialWithShader(Shading shading)
    {
        var c = shading.Coords;
        using var shader = SKShader.CreateTwoPointConicalGradient(
            new SKPoint((float)c[0], (float)c[1]), (float)c[2],
            new SKPoint((float)c[3], (float)c[4]), (float)c[5],
            shading.SampleStops(), StopPositions(),
            shading.Extend0 ? SKShaderTileMode.Clamp : SKShaderTileMode.Decal);
        using var paint = new SKPaint { Shader = shader, IsAntialias = true };
        canvas.DrawPaint(paint);
    }

    /// <summary>
    /// 放射状シェーディングを点ごとに計算して塗る（各点を塗る円のパラメータを求める。PLRM の定義どおり）。
    /// <paramref name="oversample"/> はデバイスの 1 単位あたりの標本数（SVG 出力では 1 pt あたり 4 点＝288 dpi 相当）。
    /// </summary>
    private void FillRadialPerPixel(SKMatrix ctm, Shading shading, int oversample)
    {
        var bounds = canvas.DeviceClipBounds;
        if (bounds.IsEmpty || !ctm.TryInvert(out var deviceToUser))
        {
            return;
        }

        var stops = shading.SampleStops();
        var (width, height) = (bounds.Width * oversample, bounds.Height * oversample);
        var pixels = new SKColor[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var user = deviceToUser.MapPoint(bounds.Left + (x + 0.5f) / oversample, bounds.Top + (y + 0.5f) / oversample);
                pixels[y * width + x] = shading.RadialParameter(user) is { } s
                    ? stops[(int)Math.Round(s * (stops.Length - 1))]
                    : SKColors.Transparent;
            }
        }

        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        bitmap.Pixels = pixels;
        using var image = SKImage.FromBitmap(bitmap);
        canvas.ResetMatrix();
        canvas.Translate(bounds.Left, bounds.Top);
        canvas.Scale(1f / oversample);
        canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear), null);
    }

    /// <summary>関数ベース: 定義域を 256×256 に標本化した画像を /Matrix で配置し、線形補間して描く。</summary>
    private void FillFunctionShading(Shading shading)
    {
        const int resolution = 256;
        var d = shading.Domain;
        var pixels = new SKColor[resolution * resolution];
        for (var j = 0; j < resolution; j++)
        {
            var v = d[2] + (j + 0.5) * (d[3] - d[2]) / resolution;
            for (var i = 0; i < resolution; i++)
            {
                var u = d[0] + (i + 0.5) * (d[1] - d[0]) / resolution;
                pixels[j * resolution + i] = shading.ColorAt(u, v);
            }
        }

        using var bitmap = new SKBitmap(resolution, resolution, SKColorType.Rgba8888, SKAlphaType.Premul);
        bitmap.Pixels = pixels;
        using var image = SKImage.FromBitmap(bitmap);
        var placement = shading.Matrix
            .PreConcat(SKMatrix.CreateTranslation((float)d[0], (float)d[2]))
            .PreConcat(SKMatrix.CreateScale((float)((d[1] - d[0]) / resolution), (float)((d[3] - d[2]) / resolution)));
        canvas.Concat(in placement);
        canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear));
    }

    /// <summary>
    /// メッシュ（ShadingType 4〜7）: 三角形を頂点の色で補間して描く（Gouraud）。値と色の関係が線形でない場合
    /// （/Function・CMYK）は三角形を細かく分割する。SVG 出力では頂点の描画を表せないので 4 倍の解像度の画像にする。
    /// </summary>
    private void FillMesh(SKMatrix ctm, Shading shading)
    {
        const int subdivisions = 8;
        var triangles = shading.Triangles.SelectMany(t => t.Subdivide ? Mesh.SubdivideTriangle(t, subdivisions) : [t]).ToList();
        if (triangles.Count == 0)
        {
            return;
        }

        var positions = new SKPoint[triangles.Count * 3];
        var colors = new SKColor[triangles.Count * 3];
        for (var k = 0; k < triangles.Count; k++)
        {
            var t = triangles[k];
            (positions[3 * k], positions[3 * k + 1], positions[3 * k + 2]) = (t.A.Position, t.B.Position, t.C.Position);
            colors[3 * k] = shading.ColorOfVertex(t.A.Values);
            colors[3 * k + 1] = shading.ColorOfVertex(t.B.Values);
            colors[3 * k + 2] = shading.ColorOfVertex(t.C.Values);
        }

        using var vertices = SKVertices.CreateCopy(SKVertexMode.Triangles, positions, colors);
        // 頂点の色は描画の色と乗算される（Modulate）ので、描画の色は白にして頂点の色をそのまま使う
        using var paint = new SKPaint { Color = SKColors.White };
        if (!IsVector)
        {
            canvas.DrawVertices(vertices, SKBlendMode.Modulate, paint);
            return;
        }

        // SVG: クリップ範囲を 4 倍の解像度で描いた画像にする
        DrawOffscreen(offscreen =>
        {
            offscreen.Concat(ctm);
            offscreen.DrawVertices(vertices, SKBlendMode.Modulate, paint);
        });
    }

    /// <summary>
    /// クリップ範囲（デバイス空間）を <paramref name="oversample"/> 倍の解像度のビットマップに描き、画像として現在のキャンバスに置く
    /// （SVG で表せない描画の代わり）。<paramref name="draw"/> にはデバイス空間を座標とするキャンバスが渡される。
    /// キャンバスの行列を変える。
    /// </summary>
    private void DrawOffscreen(Action<SKCanvas> draw, int oversample = 4)
    {
        var bounds = canvas.DeviceClipBounds;
        if (bounds.IsEmpty)
        {
            return;
        }

        using var bitmap = new SKBitmap(bounds.Width * oversample, bounds.Height * oversample, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var offscreen = new SKCanvas(bitmap))
        {
            offscreen.Clear(SKColors.Transparent);
            offscreen.Scale(oversample);
            offscreen.Translate(-bounds.Left, -bounds.Top);
            draw(offscreen);
        }

        using var image = SKImage.FromBitmap(bitmap);
        canvas.ResetMatrix();
        canvas.Translate(bounds.Left, bounds.Top);
        canvas.Scale(1f / oversample);
        canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear), null);
    }

    // ---- パターン ----

    // パターンのセルを記録している間、元の描画先を退避しておくスタック
    private readonly Stack<(SKCanvas Canvas, SKPictureRecorder Recorder, StencilCapture? Stencil)> cellRecordings = new();

    /// <summary>色なしパターンのセルの形（塗った領域のパスとその時のクリップ）。パスで表せない描画があれば不完全。</summary>
    private sealed class StencilCapture
    {
        public List<(SKPath Path, SKPath? Clip)> Shapes { get; } = [];

        public bool Complete { get; set; } = true;
    }

    private StencilCapture? CurrentStencil => cellRecordings.Count > 0 ? cellRecordings.Peek().Stencil : null;

    private void CaptureStencil(GraphicsState gs, SKPath devicePath) =>
        CurrentStencil?.Shapes.Add((new SKPath(devicePath), gs.ClipPath is null ? null : new SKPath(gs.ClipPath)));

    private void MarkStencilIncomplete()
    {
        if (CurrentStencil is { } stencil)
        {
            stencil.Complete = false;
        }
    }

    /// <summary>
    /// パターンのセルの記録を始める。以降の描画は <paramref name="deviceBounds"/>（デバイス空間）の記録に入る。
    /// <paramref name="captureStencil"/> なら塗った形もパスとして集める（色なしパターンを SVG でパスのまま描くため）。
    /// </summary>
    public void BeginPatternCell(SKRect deviceBounds, bool captureStencil)
    {
        var cellRecorder = new SKPictureRecorder();
        cellRecordings.Push((canvas, cellRecorder, captureStencil ? new StencilCapture() : null));
        canvas = cellRecorder.BeginRecording(deviceBounds);
    }

    /// <summary>セルの記録を終えて、元の描画先に戻す。形を集めていて、すべてパスで表せたならその形も返す。</summary>
    public (SKPicture Picture, IReadOnlyList<(SKPath Path, SKPath? Clip)>? Stencil) EndPatternCell()
    {
        var (previous, cellRecorder, stencil) = cellRecordings.Pop();
        var picture = cellRecorder.EndRecording();
        cellRecorder.Dispose();
        canvas = previous;
        return (picture, stencil is { Complete: true } ? stencil.Shapes : null);
    }

    /// <summary>デバイス空間の領域（<paramref name="devicePath"/>）をパターンで塗る。</summary>
    private void FillWithPattern(GraphicsState gs, PatternPaint pattern, SKPath devicePath)
    {
        canvas.Save();
        try
        {
            ApplyClip(gs);
            canvas.ClipPath(devicePath, SKClipOperation.Intersect, antialias: true);
            PaintPattern(pattern);
        }
        finally
        {
            canvas.Restore();
        }
    }

    /// <summary>
    /// 形を描く処理 <paramref name="drawShape"/> を現在の色で描く。色がパターンなら、形（の不透明な部分）をパターンで塗る
    /// （文字・<c>imagemask</c> 用。形をレイヤーに描いてからパターンを SrcIn で重ねる。SVG 出力では 4 倍の解像度の画像にする）。
    /// </summary>
    public void DrawMasked(GraphicsState gs, Action<SKCanvas> drawShape)
    {
        if (gs.NullDevice)
        {
            return;   // nulldevice: 何も描かない
        }

        MarkStencilIncomplete();
        if (gs.Pattern is not { } pattern)
        {
            drawShape(canvas);
            return;
        }

        canvas.Save();
        try
        {
            ApplyClip(gs);
            if (IsVector)
            {
                // デバイス空間のまま記録してから画像にする（形を描く処理はキャンバスの行列を SetMatrix で置き換えるため、
                // 拡大したキャンバスに直接は描けない。記録の再生では SetMatrix が再生先の行列からの相対になる）
                var bounds = canvas.DeviceClipBounds;
                using var recorder = new SKPictureRecorder();
                var recording = recorder.BeginRecording(new SKRect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom));
                DrawMaskedLayers(recording, pattern, drawShape);
                using var picture = recorder.EndRecording();
                DrawOffscreen(offscreen => offscreen.DrawPicture(picture));
            }
            else
            {
                DrawMaskedLayers(canvas, pattern, drawShape);
            }
        }
        finally
        {
            canvas.Restore();
        }
    }

    private void DrawMaskedLayers(SKCanvas target, PatternPaint pattern, Action<SKCanvas> drawShape)
    {
        var outer = canvas;
        canvas = target;
        try
        {
            canvas.SaveLayer();
            drawShape(canvas);
            using var srcIn = new SKPaint { BlendMode = SKBlendMode.SrcIn };
            canvas.SaveLayer(srcIn);
            PaintPattern(pattern);
            canvas.Restore();
            canvas.Restore();
        }
        finally
        {
            canvas = outer;
        }
    }

    /// <summary>
    /// 現在のクリップ全体をパターンで塗る。タイリングは見えている範囲にかかるタイルだけを、記録したセルをずらして描く
    /// （SVG でもベクターのまま出力される）。色なしパターンはセルの形を指定した色で塗る。
    /// </summary>
    private void PaintPattern(PatternPaint paint)
    {
        var pattern = paint.Pattern;
        canvas.Save();
        try
        {
            if (pattern.Shading is { } shading)
            {
                FillShadingCore(pattern.Matrix, shading);
                return;
            }

            if (pattern.Cell is not { } cell || pattern.Type != 1 || !pattern.Matrix.TryInvert(out var deviceToPattern))
            {
                return;   // 空のパターン（setcolorspace /Pattern の初期値など）
            }

            var deviceClip = canvas.DeviceClipBounds;
            var visible = deviceToPattern.MapRect(new SKRect(deviceClip.Left, deviceClip.Top, deviceClip.Right, deviceClip.Bottom));
            var (iMin, iMax) = TileRange(visible.Left, visible.Right, pattern.BBox.Left, pattern.BBox.Right, pattern.XStep);
            var (jMin, jMax) = TileRange(visible.Top, visible.Bottom, pattern.BBox.Top, pattern.BBox.Bottom, pattern.YStep);
            const long maxTiles = 250_000;
            if ((iMax - iMin + 1L) * (jMax - jMin + 1L) > maxTiles)
            {
                return;   // セルが極端に小さい（実用上は塗りつぶしと区別がつかないが、描くと終わらない）
            }

            var offsets = new List<SKPoint>();
            for (var j = jMin; j <= jMax; j++)
            {
                for (var i = iMin; i <= iMax; i++)
                {
                    offsets.Add(pattern.Matrix.MapVector((float)(i * pattern.XStep), (float)(j * pattern.YStep)));
                }
            }

            if (!pattern.IsUncolored)
            {
                foreach (var offset in offsets)
                {
                    var placement = SKMatrix.CreateTranslation(offset.X, offset.Y);
                    canvas.DrawPicture(cell, in placement);
                }

                return;
            }

            // 色なし: SVG では集めた形をパスのまま指定の色で塗る（SVG 出力はカラーフィルタを表せないため）
            if (IsVector && pattern.Stencil is { } stencil)
            {
                using var fill = new SKPaint { Color = paint.Color, IsAntialias = true, Style = SKPaintStyle.Fill };
                foreach (var offset in offsets)
                {
                    foreach (var (shape, clip) in stencil)
                    {
                        canvas.Save();
                        canvas.Translate(offset.X, offset.Y);
                        if (clip is not null)
                        {
                            canvas.ClipPath(clip, SKClipOperation.Intersect, antialias: true);
                        }

                        canvas.DrawPath(shape, fill);
                        canvas.Restore();
                    }
                }

                return;
            }

            // セルの形の不透明な部分を指定の色にする。SVG ではパスで表せない形（文字など）を含むので画像にする
            using var recolor = new SKPaint { ColorFilter = SKColorFilter.CreateBlendMode(paint.Color, SKBlendMode.SrcIn) };
            void DrawTiles(SKCanvas target)
            {
                foreach (var offset in offsets)
                {
                    var placement = SKMatrix.CreateTranslation(offset.X, offset.Y);
                    target.DrawPicture(cell, in placement, recolor);
                }
            }

            if (IsVector)
            {
                using var recorder = new SKPictureRecorder();
                DrawTiles(recorder.BeginRecording(new SKRect(deviceClip.Left, deviceClip.Top, deviceClip.Right, deviceClip.Bottom)));
                using var tiles = recorder.EndRecording();
                DrawOffscreen(offscreen => offscreen.DrawPicture(tiles));
            }
            else
            {
                DrawTiles(canvas);
            }
        }
        finally
        {
            canvas.Restore();
        }
    }

    /// <summary>[lo, hi] にかかるタイルの番号の範囲（タイル k は [boxLo, boxHi] + k·step）。</summary>
    private static (long Min, long Max) TileRange(float lo, float hi, float boxLo, float boxHi, double step)
    {
        var a = (lo - boxHi) / step;
        var b = (hi - boxLo) / step;
        return ((long)Math.Floor(Math.Min(a, b)), (long)Math.Ceiling(Math.Max(a, b)));
    }

    private static float[] StopPositions() =>
        Enumerable.Range(0, Shading.StopCount).Select(k => k / (float)(Shading.StopCount - 1)).ToArray();

    /// <summary>ページ全体を覆う矩形パス（デバイス空間）。クリップ未設定時の <c>clippath</c> が返す。</summary>
    public SKPath CreatePagePath()
    {
        using var builder = new SKPathBuilder();
        builder.AddRect(Bounds, SKPathDirection.Clockwise);
        return builder.Detach();
    }

    /// <summary>
    /// 破線のパスエフェクト（ユーザー空間の長さ。キャンバスに CTM を設定して描くのでそのまま使える）。
    /// Skia は区間数が偶数でなければならないため、奇数個のパターンは PostScript と同じく 2 回繰り返した形にする。
    /// </summary>
    private static SKPathEffect? CreateDashEffect(GraphicsState gs)
    {
        if (gs.DashLengths.Count == 0)
        {
            return null;
        }

        var intervals = gs.DashLengths.Select(d => (float)d).ToArray();
        if (intervals.Length % 2 != 0)
        {
            intervals = [.. intervals, .. intervals];
        }

        return SKPathEffect.CreateDash(intervals, (float)gs.DashOffset);
    }

    // ---- 出力 ----

    /// <summary>
    /// 現在のページを PNG にする。ベクターモードでは記録を <see cref="PixelsPerPoint"/>（= 1 px/pt）でラスタライズする。
    /// <paramref name="rotation"/> で出力を回す（DSC の向き。ページの解釈は変えず、できた画像を回す）。
    /// </summary>
    public byte[] EncodePng(PageRotation rotation = PageRotation.None)
    {
        if (bitmap is not null && rotation == PageRotation.None)
        {
            return Encode(bitmap);
        }

        var (width, height) = OutputSize(rotation);
        using var raster = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var rasterCanvas = new SKCanvas(raster))
        {
            ApplyRotation(rasterCanvas, rotation);
            if (bitmap is not null)
            {
                using var image = SKImage.FromBitmap(bitmap);
                rasterCanvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest), null);
            }
            else
            {
                using var picture = SnapshotPicture();
                rasterCanvas.DrawPicture(picture);
            }
        }

        return Encode(raster);
    }

    public void SavePng(string path, PageRotation rotation = PageRotation.None) => File.WriteAllBytes(path, EncodePng(rotation));

    /// <summary>回した出力の大きさ（90° / 270° なら幅と高さが入れ替わる）。</summary>
    public (int Width, int Height) OutputSize(PageRotation rotation) =>
        rotation is PageRotation.Clockwise90 or PageRotation.CounterClockwise90 ? (PixelHeight, PixelWidth) : (PixelWidth, PixelHeight);

    // ページ（PixelWidth × PixelHeight）を回して出力のキャンバスに置く変換（Skia の座標は Y 下向きなので正の角度が時計回り）
    private void ApplyRotation(SKCanvas target, PageRotation rotation)
    {
        switch (rotation)
        {
            case PageRotation.Clockwise90:
                target.Translate(PixelHeight, 0);   // (x, y) → (H − y, x)
                target.RotateDegrees(90);
                break;
            case PageRotation.Rotate180:
                target.Translate(PixelWidth, PixelHeight);
                target.RotateDegrees(180);
                break;
            case PageRotation.CounterClockwise90:
                target.Translate(0, PixelWidth);    // (x, y) → (y, W − x)
                target.RotateDegrees(-90);
                break;
        }
    }

    /// <summary>
    /// 現在のページを SVG にする（ベクターモードのみ）。図形はパス、文字はグリフの輪郭のパスとして出力する。
    /// ルート要素の幅・高さは pt 単位（<c>width="595pt"</c>）で、<c>viewBox</c> の 1 単位 = 1 pt。
    /// </summary>
    public byte[] EncodeSvg(PageRotation rotation = PageRotation.None)
    {
        if (recorder is null)
        {
            throw new InvalidOperationException("SVG output requires a vector renderer (SkiaRenderer.CreateVector)");
        }

        using var picture = SnapshotPicture();
        using var stream = new MemoryStream();
        var (width, height) = OutputSize(rotation);
        using (var svgCanvas = SKSvgCanvas.Create(new SKRect(0, 0, width, height), stream))
        {
            ApplyRotation(svgCanvas, rotation);
            svgCanvas.DrawPicture(picture);
        }

        return SetPhysicalSize(stream.ToArray(), rotation);
    }

    public void SaveSvg(string path, PageRotation rotation = PageRotation.None) => File.WriteAllBytes(path, EncodeSvg(rotation));

    /// <summary>
    /// 現在のページを PDF の 1 ページとして <paramref name="document"/> に書く（ベクターモードのみ。<see cref="PdfWriter"/> が使う）。
    /// ページの大きさは pt（ベクターモードの 1 単位 = 1 pt）。図形と文字の扱いは SVG と同じ（文字はグリフの輪郭のパス）。
    /// </summary>
    internal void WritePdfPage(SKDocument document, PageRotation rotation)
    {
        if (recorder is null)
        {
            throw new InvalidOperationException("PDF output requires a vector renderer (SkiaRenderer.CreateVector)");
        }

        using var picture = SnapshotPicture();
        var swap = rotation is PageRotation.Clockwise90 or PageRotation.CounterClockwise90;
        var (width, height) = swap ? (PageHeight, PageWidth) : (PageWidth, PageHeight);
        var page = document.BeginPage((float)width, (float)height);
        ApplyRotation(page, rotation);
        page.DrawPicture(picture);
        document.EndPage();
    }

    /// <summary>現在のページだけの PDF（1 ページ）を作る（ベクターモードのみ）。</summary>
    public byte[] EncodePdf(PageRotation rotation = PageRotation.None)
    {
        var stream = new MemoryStream();
        using (var writer = new PdfWriter(stream))
        {
            writer.AddPage(this, rotation);
        }

        return stream.ToArray();
    }

    public void SavePdf(string path, PageRotation rotation = PageRotation.None) => File.WriteAllBytes(path, EncodePdf(rotation));

    /// <summary>
    /// これまでの記録を確定して返し、同じ内容から記録を続ける（<c>copypage</c> のように保存後も描画が続くため）。
    /// </summary>
    private SKPicture SnapshotPicture()
    {
        var picture = recorder!.EndRecording();
        canvas = recorder.BeginRecording(Bounds);
        canvas.DrawPicture(picture);
        return picture;
    }

    /// <summary>Skia の SVG はサイズが単位なし（CSS の px）なので、pt 単位の幅・高さと viewBox に書き換える。</summary>
    private byte[] SetPhysicalSize(byte[] svg, PageRotation rotation)
    {
        var document = XDocument.Load(new MemoryStream(svg));
        var root = document.Root ?? throw new InvalidOperationException("empty SVG");
        var swap = rotation is PageRotation.Clockwise90 or PageRotation.CounterClockwise90;
        var width = (swap ? PageHeight : PageWidth).ToString("0.###", CultureInfo.InvariantCulture);
        var height = (swap ? PageWidth : PageHeight).ToString("0.###", CultureInfo.InvariantCulture);
        var (pixelWidth, pixelHeight) = OutputSize(rotation);
        root.SetAttributeValue("width", width + "pt");
        root.SetAttributeValue("height", height + "pt");
        root.SetAttributeValue("viewBox", $"0 0 {pixelWidth} {pixelHeight}");

        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    /// <summary>PNG の行のフィルター（null = Skia の既定 = すべてのフィルターから行ごとに選ぶ）。</summary>
    public SKPngEncoderFilterFlags? PngFilter { get; set; }

    /// <summary>PNG の zlib の圧縮レベル 0〜9（null = Skia の既定 = 6）。</summary>
    public int? PngZLibLevel
    {
        get;
        set => field = value is null or (>= 0 and <= 9) ? value : throw new ArgumentOutOfRangeException(nameof(value), "zlib level must be 0 to 9");
    }

    private byte[] Encode(SKBitmap source)
    {
        if (PngFilter is null && PngZLibLevel is null)
        {
            using var image = SKImage.FromBitmap(source);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        // 指定しなかった方は Skia の既定の値
        var defaults = SKPngEncoderOptions.Default;
        var options = new SKPngEncoderOptions(PngFilter ?? defaults.FilterFlags, PngZLibLevel ?? defaults.ZLibLevel);
        using var pixmap = source.PeekPixels();
        using var encoded = pixmap.Encode(options) ?? throw new InvalidOperationException("PNG encoding failed");
        return encoded.ToArray();
    }

    /// <summary>PostScript を実行して描画したページを返す。呼び出し側で Dispose すること。</summary>
    public static SkiaRenderer Render(string source, double widthPoints, double heightPoints, double pixelsPerPoint = 1.0) =>
        RenderInto(new SkiaRenderer(widthPoints, heightPoints, pixelsPerPoint), source);

    /// <summary>PostScript を実行して PNG ファイルに保存する。</summary>
    public static void RenderToPng(string source, string pngPath, double widthPoints, double heightPoints, double pixelsPerPoint = 1.0)
    {
        using var renderer = Render(source, widthPoints, heightPoints, pixelsPerPoint);
        renderer.SavePng(pngPath);
    }

    /// <summary>PostScript を実行して SVG ファイルに保存する。</summary>
    public static void RenderToSvg(string source, string svgPath, double widthPoints, double heightPoints)
    {
        using var renderer = RenderInto(CreateVector(widthPoints, heightPoints), source);
        renderer.SaveSvg(svgPath);
    }

    private static SkiaRenderer RenderInto(SkiaRenderer renderer, string source)
    {
        try
        {
            using var interp = new PsInterpreter(renderer);
            interp.Execute(source);
            return renderer;
        }
        catch
        {
            renderer.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (recorder is not null)
        {
            recorder.EndRecording()?.Dispose();
            recorder.Dispose();
        }
        else
        {
            canvas.Dispose();
            bitmap!.Dispose();
        }
    }

    private void ApplyClip(GraphicsState gs)
    {
        if (gs.ClipPath is not null)
        {
            canvas.ClipPath(gs.ClipPath, SKClipOperation.Intersect, antialias: true);
        }
    }
}
