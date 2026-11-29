using PsCore.Types;
using SkiaSharp;

namespace PsCore.Graphics;

/// <summary>
/// テキストの計測と描画。
/// <para>
/// 座標系の連鎖は「グリフ空間（Y 上向き）→ FontMatrix → ユーザー空間 → CTM → デバイス」。
/// Skia のグリフは Y 下向きで定義されているため、グリフ空間に入る前にローカルで Y 軸を反転する
/// （CLAUDE.md の座標系ルール: キャンバス全体は Y 上向きの CTM なので、反転しないと文字が上下逆さまになる）。
/// </para>
/// </summary>
public static class TextRenderer
{
    // SKFont は小さすぎるサイズだとメトリクスの精度が落ちるため、この大きさで扱って行列側で 1pt 相当に縮める
    private const float BaseSize = 100f;

    /// <summary>
    /// <c>stringwidth</c>: 文字列を描いたときのカレントポイントの移動量（ユーザー空間）。
    /// 縦書きは 1 文字（テキスト要素）あたり (0, −1 em)（PLRM の既定の縦書きメトリクス）。
    /// </summary>
    public static SKPoint MeasureAdvance(PsFont font, string text)
    {
        if (OwnGlyphs(font, text) is { } run)
        {
            return MeasureRun(font, run);
        }

        if (font.IsVertical)
        {
            // フォントの縦書きメトリクスがあれば HarfBuzz の字送り、無ければ PLRM 既定の 1 文字 1 em
            var advance = VerticalShaper.TryGet(font.Typeface) is { } shaper
                ? shaper.Shape(text).Advance
                : -VerticalLayout.VerticalAdvance * VerticalLayout.TextElements(text).Count();
            return font.FontMatrix.MapVector(0, advance);
        }

        using var skFont = CreateFont(font);
        var width = skFont.MeasureText(text) / BaseSize;
        return font.FontMatrix.MapVector(width, 0);
    }

    /// <summary>
    /// <c>show</c>: デバイス空間の <paramref name="deviceOrigin"/>（カレントポイント）を始点として文字列を描く。
    /// 横書きは始点がベースラインの左端、縦書きは最初の文字の字面の上端中央。
    /// <paramref name="asPaths"/> が true なら文字をグリフの輪郭（パス）として描く（SVG 出力でフォントに依存しないため）。
    /// </summary>
    public static void Draw(SKCanvas canvas, GraphicsState gs, PsFont font, string text, SKPoint deviceOrigin, bool asPaths = false)
    {
        if (OwnGlyphs(font, text) is { } run)
        {
            DrawRun(canvas, gs, font, run, deviceOrigin);
            return;
        }

        using var skFont = CreateFont(font);
        using var paint = new SKPaint { Color = gs.Color, IsAntialias = true, Style = SKPaintStyle.Fill };

        // CTM の線形部分だけを使い、平行移動はデバイス空間のカレントポイントで与える
        var ctm = gs.Ctm;
        var linear = new SKMatrix(ctm.ScaleX, ctm.SkewX, 0, ctm.SkewY, ctm.ScaleY, 0, 0, 0, 1);
        var glyphSpaceToDevice = SKMatrix.CreateTranslation(deviceOrigin.X, deviceOrigin.Y)
            .PreConcat(linear)
            .PreConcat(font.FontMatrix);

        canvas.Save();
        try
        {
            if (gs.ClipPath is not null)
            {
                canvas.ClipPath(gs.ClipPath, SKClipOperation.Intersect, antialias: true);
            }

            if (font.IsVertical && VerticalShaper.TryGet(font.Typeface) is { } shaper)
            {
                DrawShapedVertical(canvas, skFont, paint, shaper.Shape(text), glyphSpaceToDevice, asPaths);
            }
            else if (font.IsVertical)
            {
                DrawVertical(canvas, skFont, paint, text, glyphSpaceToDevice, asPaths);
            }
            else if (asPaths)
            {
                canvas.SetMatrix(glyphSpaceToDevice.PreConcat(FlipY));
                DrawGlyphPaths(canvas, skFont, paint, skFont.GetGlyphs(text), skFont.GetGlyphPositions(text, SKPoint.Empty));
            }
            else
            {
                canvas.SetMatrix(glyphSpaceToDevice.PreConcat(FlipY));
                canvas.DrawText(text, 0, 0, SKTextAlign.Left, skFont, paint);
            }
        }
        finally
        {
            canvas.Restore();
        }
    }

    /// <summary>
    /// <c>charpath</c>: 文字列の輪郭（デバイス空間）を <paramref name="builder"/> に加える。
    /// 置き方は <see cref="Draw"/> と同じ（横書き・HarfBuzz の縦書き・規則ベースの縦書き）。
    /// </summary>
    public static void AppendOutline(SKPathBuilder builder, GraphicsState gs, PsFont font, string text, SKPoint deviceOrigin)
    {
        if (OwnGlyphs(font, text) is { } run)
        {
            using var outline = RunPath(gs, font, run, deviceOrigin);
            builder.AddPath(outline);
            return;
        }

        using var skFont = CreateFont(font);
        var ctm = gs.Ctm;
        var linear = new SKMatrix(ctm.ScaleX, ctm.SkewX, 0, ctm.SkewY, ctm.ScaleY, 0, 0, 0, 1);
        var glyphSpaceToDevice = SKMatrix.CreateTranslation(deviceOrigin.X, deviceOrigin.Y)
            .PreConcat(linear)
            .PreConcat(font.FontMatrix);

        if (font.IsVertical && VerticalShaper.TryGet(font.Typeface) is { } shaper)
        {
            var shaped = shaper.Shape(text);
            var positions = shaped.Origins.Select(p => new SKPoint(p.X * BaseSize, -p.Y * BaseSize)).ToArray();
            AddGlyphOutlines(builder, skFont, shaped.Glyphs, positions, glyphSpaceToDevice.PreConcat(FlipY));
        }
        else if (font.IsVertical)
        {
            var penY = 0f;
            foreach (var element in VerticalLayout.TextElements(text))
            {
                var glyph = VerticalLayout.Classify(element, skFont.ContainsGlyphs);
                var width = skFont.MeasureText(glyph.Text) / BaseSize;
                var matrix = glyphSpaceToDevice
                    .PreConcat(SKMatrix.CreateTranslation(0, penY))
                    .PreConcat(VerticalLayout.GlyphTransform(glyph, width))
                    .PreConcat(FlipY);
                AddGlyphOutlines(builder, skFont, skFont.GetGlyphs(glyph.Text), skFont.GetGlyphPositions(glyph.Text, SKPoint.Empty), matrix);
                penY -= VerticalLayout.VerticalAdvance;
            }
        }
        else
        {
            AddGlyphOutlines(builder, skFont, skFont.GetGlyphs(text), skFont.GetGlyphPositions(text, SKPoint.Empty), glyphSpaceToDevice.PreConcat(FlipY));
        }
    }

    // ---- 埋め込み Type 1 フォント（字形は命令列から作ったパス。グリフ空間は 1000 単位 → FontMatrix × 0.001 でユーザー空間） ----

    /// <summary>Type 1 の文字列（1 文字 = 1 バイト）を Encoding でグリフ名の並びにする。</summary>
    public static IReadOnlyList<string> Type1Names(PsFont font, string text) =>
        text.Select(c => font.Encoding is { } encoding && c < encoding.Length && encoding[c] is PsName name ? name.Name : GlyphNames.NotDef).ToArray();

    /// <summary>
    /// フォント自身の字形で描く文字の 1 つ: 字形（1000 単位の空間）、原点からのずれ（縦書きでは字形の原点 v を引いた位置に置く）、字送り。
    /// </summary>
    private readonly record struct PlacedGlyph(SKPath? Path, double Vx, double Vy, double AdvanceX, double AdvanceY);

    /// <summary>
    /// フォント自身の字形で描くフォント（埋め込み Type 1 / Type 42 / CFF、埋め込みの CIDFont の合成フォント）なら字形の並び、そうでなければ null。
    /// <paramref name="text"/> はバイト列を 1 文字 1 バイトにしたもの（<see cref="Operators.FontOps.DecodeFor"/>）。
    /// </summary>
    private static List<PlacedGlyph>? OwnGlyphs(PsFont font, string text)
    {
        if (font.Composite is { } composite)
        {
            return CompositeGlyphs(font, composite, text);
        }

        return font.Outline is { } outline ? NameGlyphs(outline, Type1Names(font, text)) : null;
    }

    private static List<PlacedGlyph> NameGlyphs(OutlineFont outline, IReadOnlyList<string> names) =>
        names.Select(name => outline.GetGlyph(name) is { } g ? new PlacedGlyph(g.Path, 0, 0, g.AdvanceX, g.AdvanceY) : default).ToList();

    /// <summary>
    /// 合成フォント: CMap で文字を CID にして、子の CIDFont の字形を並べる。横書きは w0、縦書きは原点 v と字送り w1
    /// （<see cref="CidFont.Metrics"/>。既定は PLRM の DW2 = [880 −1000]: v = (字幅 / 2, 880)、w1 = (0, −1000)）。
    /// </summary>
    private static List<PlacedGlyph> CompositeGlyphs(PsFont font, CompositeFont composite, string text)
    {
        var bytes = System.Text.Encoding.Latin1.GetBytes(text);
        var cidFont = composite.Descendants[0];
        var run = new List<PlacedGlyph>();
        foreach (var character in composite.CMap.Decode(bytes))
        {
            // 寸法は CIDFont が決める（既定は PLRM の縦書きメトリクス、/Metrics /Metrics2 /CDevProc で置き換え）
            var g = cidFont.Metrics(character.Cid);
            run.Add(font.IsVertical
                ? new PlacedGlyph(g.Path, g.Vx, g.Vy, g.W1x, g.W1y)
                : new PlacedGlyph(g.Path, 0, 0, g.W0x, g.W0y));
        }

        return run;
    }

    private static SKPoint MeasureRun(PsFont font, List<PlacedGlyph> run)
    {
        double x = run.Sum(g => g.AdvanceX), y = run.Sum(g => g.AdvanceY);
        var m = font.FontMatrix;
        return new SKPoint((float)((m.ScaleX * x + m.SkewX * y) * 0.001), (float)((m.SkewY * x + m.ScaleY * y) * 0.001));
    }

    /// <summary>グリフ名の並びの字送りの合計（ユーザー空間）。</summary>
    public static SKPoint MeasureGlyphNames(PsFont font, OutlineFont type1, IReadOnlyList<string> names) =>
        MeasureRun(font, NameGlyphs(type1, names));

    /// <summary>グリフ名の並びを、デバイス空間の <paramref name="deviceOrigin"/> から現在の色で塗る。</summary>
    public static void DrawGlyphNames(SKCanvas canvas, GraphicsState gs, PsFont font, OutlineFont type1, IReadOnlyList<string> names, SKPoint deviceOrigin) =>
        DrawRun(canvas, gs, font, NameGlyphs(type1, names), deviceOrigin);

    private static void DrawRun(SKCanvas canvas, GraphicsState gs, PsFont font, List<PlacedGlyph> run, SKPoint deviceOrigin)
    {
        using var path = RunPath(gs, font, run, deviceOrigin);
        if (path.IsEmpty)
        {
            return;
        }

        using var paint = new SKPaint { Color = gs.Color, IsAntialias = true, Style = SKPaintStyle.Fill };
        canvas.Save();
        try
        {
            canvas.ResetMatrix();
            if (gs.ClipPath is not null)
            {
                canvas.ClipPath(gs.ClipPath, SKClipOperation.Intersect, antialias: true);
            }

            canvas.DrawPath(path, paint);
        }
        finally
        {
            canvas.Restore();
        }
    }

    /// <summary>字形の並びの輪郭（デバイス空間）。字形は字送りの分ずつずらして並べる。</summary>
    private static SKPath RunPath(GraphicsState gs, PsFont font, List<PlacedGlyph> run, SKPoint deviceOrigin)
    {
        var ctm = gs.Ctm;
        var linear = new SKMatrix(ctm.ScaleX, ctm.SkewX, 0, ctm.SkewY, ctm.ScaleY, 0, 0, 0, 1);
        var glyphSpaceToDevice = SKMatrix.CreateTranslation(deviceOrigin.X, deviceOrigin.Y)
            .PreConcat(linear)
            .PreConcat(font.FontMatrix)
            .PreConcat(SKMatrix.CreateScale(0.001f, 0.001f));

        using var builder = new SKPathBuilder();
        double penX = 0, penY = 0;
        foreach (var glyph in run)
        {
            if (glyph.Path is { } glyphPath)
            {
                using var outline = new SKPath(glyphPath);
                outline.Transform(glyphSpaceToDevice.PreConcat(SKMatrix.CreateTranslation((float)(penX - glyph.Vx), (float)(penY - glyph.Vy))));
                builder.AddPath(outline);
            }

            penX += glyph.AdvanceX;
            penY += glyph.AdvanceY;
        }

        return builder.Detach();
    }

    private static void AddGlyphOutlines(SKPathBuilder builder, SKFont skFont, ReadOnlySpan<ushort> glyphs, ReadOnlySpan<SKPoint> positions, SKMatrix toDevice)
    {
        for (var k = 0; k < glyphs.Length; k++)
        {
            using var outline = skFont.GetGlyphPath(glyphs[k]);
            if (outline is null || outline.IsEmpty)
            {
                continue;   // 空白など輪郭の無いグリフ
            }

            outline.Transform(SKMatrix.CreateTranslation(positions[k].X, positions[k].Y));
            outline.Transform(toDevice);
            builder.AddPath(outline);
        }
    }

    /// <summary>
    /// HarfBuzz で整形した縦書き（縦書き用字形・フォントの縦書きメトリクス）を、グリフ ID と位置で一度に描く。
    /// </summary>
    private static void DrawShapedVertical(SKCanvas canvas, SKFont skFont, SKPaint paint, ShapedVerticalText shaped, SKMatrix glyphSpaceToDevice, bool asPaths)
    {
        if (shaped.Glyphs.Length == 0)
        {
            return;
        }

        // グリフ空間（em、Y 上向き）の原点を、Skia のグリフ座標（BaseSize、Y 下向き）に直す
        var positions = shaped.Origins.Select(p => new SKPoint(p.X * BaseSize, -p.Y * BaseSize)).ToArray();
        if (asPaths)
        {
            canvas.SetMatrix(glyphSpaceToDevice.PreConcat(FlipY));
            DrawGlyphPaths(canvas, skFont, paint, shaped.Glyphs, positions);
            return;
        }

        using var builder = new SKTextBlobBuilder();
        builder.AddPositionedRun(shaped.Glyphs, skFont, positions);
        using var blob = builder.Build();
        if (blob is null)
        {
            return;
        }

        canvas.SetMatrix(glyphSpaceToDevice.PreConcat(FlipY));
        canvas.DrawText(blob, 0, 0, paint);
    }

    /// <summary>
    /// 縦書き（フォントに縦書きメトリクスや縦書き用字形が無い場合の代替）: 1 文字ずつ <see cref="VerticalLayout"/> で
    /// 置き方（正立・表示形・回転・右上寄せ）を決め、1 em ずつ下へ送りながら描く。座標はグリフ空間（1 em = 1、Y 上向き）。
    /// </summary>
    private static void DrawVertical(SKCanvas canvas, SKFont skFont, SKPaint paint, string text, SKMatrix glyphSpaceToDevice, bool asPaths)
    {
        var penY = 0f;
        foreach (var element in VerticalLayout.TextElements(text))
        {
            var glyph = VerticalLayout.Classify(element, skFont.ContainsGlyphs);
            var width = skFont.MeasureText(glyph.Text) / BaseSize;
            var matrix = glyphSpaceToDevice
                .PreConcat(SKMatrix.CreateTranslation(0, penY))
                .PreConcat(VerticalLayout.GlyphTransform(glyph, width))
                .PreConcat(FlipY);

            canvas.SetMatrix(matrix);
            if (asPaths)
            {
                DrawGlyphPaths(canvas, skFont, paint, skFont.GetGlyphs(glyph.Text), skFont.GetGlyphPositions(glyph.Text, SKPoint.Empty));
            }
            else
            {
                canvas.DrawText(glyph.Text, 0, 0, SKTextAlign.Left, skFont, paint);
            }

            penY -= VerticalLayout.VerticalAdvance;
        }
    }

    /// <summary>グリフ ID と位置（Skia のグリフ座標）から、各グリフの輪郭をまとめた 1 つのパスとして塗る。</summary>
    private static void DrawGlyphPaths(SKCanvas canvas, SKFont skFont, SKPaint paint, ReadOnlySpan<ushort> glyphs, ReadOnlySpan<SKPoint> positions)
    {
        using var builder = new SKPathBuilder();
        for (var k = 0; k < glyphs.Length; k++)
        {
            using var outline = skFont.GetGlyphPath(glyphs[k]);
            if (outline is null || outline.IsEmpty)
            {
                continue;   // 空白など輪郭の無いグリフ
            }

            outline.Transform(SKMatrix.CreateTranslation(positions[k].X, positions[k].Y));
            builder.AddPath(outline);
        }

        using var path = builder.Detach();
        if (!path.IsEmpty)
        {
            canvas.DrawPath(path, paint);
        }
    }

    // Skia のグリフ（Y 下向き、BaseSize 単位）→ グリフ空間（Y 上向き、1 em = 1）
    private static readonly SKMatrix FlipY = SKMatrix.CreateScale(1 / BaseSize, -1 / BaseSize);

    private static SKFont CreateFont(PsFont font) => new(font.Typeface, BaseSize)
    {
        Subpixel = true,
        LinearMetrics = true,
        Hinting = SKFontHinting.None,
        Edging = SKFontEdging.Antialias,
    };
}
