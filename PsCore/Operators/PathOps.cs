using PsCore.Engine;
using PsCore.Graphics;
using PsCore.Lexer;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Operators;

/// <summary>
/// パス構築・描画:
/// newpath currentpoint moveto rmoveto lineto rlineto arc arcn curveto rcurveto closepath
/// stroke fill eofill clip rectfill rectstroke
/// <para>座標オペランドはすべてユーザー空間で、実行時点の CTM でデバイス空間に変換される。</para>
/// </summary>
public static class PathOps
{
    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("newpath", 0, i => i.Graphics.NewPath());
        interp.RegisterOperator("currentpoint", 0, CurrentPoint);
        interp.RegisterOperator("moveto", 2, i => WithNumbers(i, 2, v => i.Graphics.MoveTo(v[0], v[1])));
        interp.RegisterOperator("rmoveto", 2, i => WithNumbers(i, 2, v => i.Graphics.RelativeMoveTo(v[0], v[1])));
        interp.RegisterOperator("lineto", 2, i => WithNumbers(i, 2, v => i.Graphics.LineTo(v[0], v[1])));
        interp.RegisterOperator("rlineto", 2, i => WithNumbers(i, 2, v => i.Graphics.RelativeLineTo(v[0], v[1])));
        interp.RegisterOperator("curveto", 6, i => WithNumbers(i, 6, v => i.Graphics.CurveTo(v[0], v[1], v[2], v[3], v[4], v[5])));
        interp.RegisterOperator("rcurveto", 6, i => WithNumbers(i, 6, v => i.Graphics.RelativeCurveTo(v[0], v[1], v[2], v[3], v[4], v[5])));
        interp.RegisterOperator("arc", 5, i => Arc(i, clockwise: false));
        interp.RegisterOperator("arcn", 5, i => Arc(i, clockwise: true));
        interp.RegisterOperator("closepath", 0, i => i.Graphics.ClosePath());

        interp.RegisterOperator("stroke", 0, Stroke);
        interp.RegisterOperator("fill", 0, i => Fill(i, evenOdd: false));
        interp.RegisterOperator("eofill", 0, i => Fill(i, evenOdd: true));
        interp.RegisterOperator("clip", 0, i => i.Graphics.Clip(evenOdd: false));
        interp.RegisterOperator("eoclip", 0, i => i.Graphics.Clip(evenOdd: true));
        interp.RegisterOperator("initclip", 0, i => i.Graphics.InitClip());
        interp.RegisterOperator("clippath", 0, ClipPath);
        interp.RegisterOperator("rectfill", 1, RectFill);
        interp.RegisterOperator("rectstroke", 1, RectStroke);
        interp.RegisterOperator("rectclip", 1, RectClip);
        interp.RegisterOperator("pathbbox", 0, PathBBox);

        interp.RegisterOperator("arct", 5, i => WithNumbers(i, 5, v => i.Graphics.ArcTo(v[0], v[1], v[2], v[3], v[4])));
        interp.RegisterOperator("arcto", 5, ArcTo);
        interp.RegisterOperator("strokepath", 0, StrokePath);
        interp.RegisterOperator("flattenpath", 0, FlattenPath);
        interp.RegisterOperator("reversepath", 0, ReversePath);
        interp.RegisterOperator("pathforall", 4, PathForall);
    }

    /// <summary><c>x1 y1 x2 y2 r arcto → xt1 yt1 xt2 yt2</c>（arct と同じ円弧を加え、2 つの接点を返す）</summary>
    private static void ArcTo(PsInterpreter i)
    {
        var tangents = (0.0, 0.0, 0.0, 0.0);
        WithNumbers(i, 5, v => tangents = i.Graphics.ArcTo(v[0], v[1], v[2], v[3], v[4]));
        i.Operands.Push(tangents.Item1);
        i.Operands.Push(tangents.Item2);
        i.Operands.Push(tangents.Item3);
        i.Operands.Push(tangents.Item4);
    }

    /// <summary><c>strokepath</c>: 現在のパスを、線描したときに塗られる領域の輪郭で置き換える（<c>strokepath fill</c> は <c>stroke</c> と同じ）。</summary>
    private static void StrokePath(PsInterpreter i)
    {
        var gs = i.Graphics;
        using var path = gs.SnapshotPath();
        using var outline = SkiaRenderer.StrokeOutline(gs, path);
        gs.ReplacePath(outline);
    }

    /// <summary><c>flattenpath</c>: 曲線を折れ線にする（精度は <c>setflat</c> の値。デバイス空間の隔たり）。</summary>
    private static void FlattenPath(PsInterpreter i)
    {
        var gs = i.Graphics;
        using var path = gs.SnapshotPath();
        using var flat = PathTools.Flatten(path, gs.Flatness);
        gs.ReplacePath(flat);
    }

    /// <summary><c>reversepath</c>: 各サブパスの向きを逆にする。</summary>
    private static void ReversePath(PsInterpreter i)
    {
        var gs = i.Graphics;
        using var path = gs.SnapshotPath();
        using var reversed = PathTools.Reverse(path);
        gs.ReplacePath(reversed);
    }

    /// <summary>
    /// <c>move line curve close pathforall</c>: 現在のパスの要素を順に、座標（現在のユーザー空間）を積んでプロシージャを実行する。
    /// 2 次曲線（TrueType の字形の charpath など）は 3 次曲線として渡す。
    /// </summary>
    private static void PathForall(PsInterpreter i)
    {
        var gs = i.Graphics;
        if (!gs.Ctm.TryInvert(out var inverse))
        {
            throw PsException.UndefinedResult();
        }

        using var path = gs.SnapshotPath();
        var elements = PathTools.Elements(path).Select(e => ((int)e.Kind, e.Points.SelectMany(p =>
        {
            var u = inverse.MapPoint(p);
            return new[] { GraphicsOps.ToDouble(u.X), GraphicsOps.ToDouble(u.Y) };
        }).ToArray())).ToList();

        var procedures = i.Operands.PopTop(4);   // move line curve close
        i.Execution.Push(new PathForallFrame(elements, procedures));
    }

    /// <summary><c>clippath</c>: 現在のパスをクリッピングパスで置き換える（クリップ未設定ならページ全体の矩形）。</summary>
    private static void ClipPath(PsInterpreter i)
    {
        var gs = i.Graphics;
        using var clip = gs.ClipPath is { } c ? NormalizeFillArea(c) : i.Renderer.CreatePagePath();
        gs.ReplacePath(clip);
    }

    /// <summary>
    /// 塗りつぶし規則に依存しない形（非ゼロ巻き数でもそのままの領域になる輪郭）に変換する。
    /// <c>eoclip</c> で作ったクリップを <c>clippath fill</c> しても穴が埋まらないようにするため。
    /// </summary>
    private static SKPath NormalizeFillArea(SKPath path) =>
        path.FillType == SKPathFillType.Winding
            ? new SKPath(path)
            : path.ToWinding() ?? new SKPath(path);   // Skia の AsWinding: 同じ領域を巻き数規則で表す輪郭に変換

    /// <summary>
    /// 数値オペランドを読んでから処理を実行する。処理が失敗した場合（nocurrentpoint など）はオペランドをスタックに戻す。
    /// </summary>
    private static void WithNumbers(PsInterpreter i, int count, Action<double[]> action)
    {
        var originals = i.Operands.ToArray()[^Math.Min(count, i.Operands.Count)..];
        var values = i.Operands.PopNumbers(count);
        try
        {
            action(values);
        }
        catch (PsException)
        {
            foreach (var o in originals)
            {
                i.Operands.Push(o);
            }

            throw;
        }
    }

    private static void CurrentPoint(PsInterpreter i)
    {
        var gs = i.Graphics;
        var user = gs.ToUser(gs.RequireCurrentPoint());
        i.Operands.Push((double)user.X);
        i.Operands.Push((double)user.Y);
    }

    /// <summary><c>x y r angle1 angle2 arc|arcn</c></summary>
    private static void Arc(PsInterpreter i, bool clockwise)
    {
        var v = i.Operands.PopNumbers(5);
        i.Graphics.Arc(v[0], v[1], v[2], v[3], v[4], clockwise);
    }

    /// <summary>現在のパスを線描し、パスをクリアする。</summary>
    private static void Stroke(PsInterpreter i)
    {
        var gs = i.Graphics;
        using (var path = gs.SnapshotPath())
        {
            i.Renderer.Stroke(gs, path);
        }

        gs.NewPath();
    }

    /// <summary>現在のパスを塗りつぶし、パスをクリアする。開いたサブパスは暗黙に閉じられる。</summary>
    private static void Fill(PsInterpreter i, bool evenOdd)
    {
        var gs = i.Graphics;
        using (var path = gs.SnapshotPath())
        {
            i.Renderer.Fill(gs, path, evenOdd);
        }

        gs.NewPath();
    }

    /// <summary>
    /// <c>x y width height rectfill</c> または <c>numarray rectfill</c>（4 個ずつの組で複数の矩形）。
    /// 矩形ごとに塗る（負の幅の矩形が重なっても打ち消し合わない）。現在のパスには影響しない。
    /// </summary>
    private static void RectFill(PsInterpreter i)
    {
        var (rects, consumed) = PeekRects(i.Operands, depth: 0);
        i.Operands.Discard(consumed);
        foreach (var r in rects)
        {
            using var path = i.Graphics.CreateRectPath(r.X, r.Y, r.Width, r.Height);
            i.Renderer.Fill(i.Graphics, path, evenOdd: false);
        }
    }

    /// <summary>
    /// <c>x y width height [matrix] rectstroke</c> または <c>numarray [matrix] rectstroke</c>。
    /// 行列を指定すると、矩形のパスは現在の CTM で作り、線幅・破線は「CTM に行列を連結した空間」で解釈する（PLRM）。
    /// 現在のパスには影響しない。
    /// </summary>
    /// <summary>
    /// <c>x y width height rectclip</c> または <c>numarray rectclip</c>: クリッピングパスと矩形（複数なら和集合）の共通部分を
    /// 新しいクリッピングパスにし、現在のパスを空にする（PLRM: newpath 相当）。
    /// 負の幅・高さの矩形は向きを揃えてから合わせる（重なった逆向きの矩形が打ち消し合わないように）。
    /// </summary>
    private static void RectClip(PsInterpreter i)
    {
        var (rects, consumed) = PeekRects(i.Operands, depth: 0);
        i.Operands.Discard(consumed);

        var normalized = rects.Select(r => (
            r.Width < 0 ? r.X + r.Width : r.X,
            r.Height < 0 ? r.Y + r.Height : r.Y,
            Math.Abs(r.Width),
            Math.Abs(r.Height)));
        var gs = i.Graphics;
        gs.ClipTo(gs.CreateRectPath(normalized));
        gs.NewPath();
    }

    /// <summary><c>pathbbox → llx lly urx ury</c>（現在のユーザー空間。曲線の制御点も含む）</summary>
    private static void PathBBox(PsInterpreter i)
    {
        var bounds = i.Graphics.PathBounds();
        i.Operands.Push((double)bounds.Left);
        i.Operands.Push((double)bounds.Top);
        i.Operands.Push((double)bounds.Right);
        i.Operands.Push((double)bounds.Bottom);
    }

    private static void RectStroke(PsInterpreter i)
    {
        var ops = i.Operands;
        var gs = i.Graphics;

        // 6 要素の配列は 4 の倍数にならないので numarray ではなく行列と判断できる
        SKMatrix? matrix = null;
        var depth = 0;
        if (ops.Count >= 2 && ops.Peek(0) is PsArray { Length: 6 } m && ops.Peek(1) is PsArray or PsString or PsInt or PsReal)
        {
            matrix = GraphicsOps.ToMatrix(m);
            depth = 1;
        }

        var (rects, consumed) = PeekRects(ops, depth);
        ops.Discard(consumed + depth);

        using var path = gs.CreateRectPath(rects);
        i.Renderer.Stroke(gs, path, matrix is { } extra ? gs.Ctm.PreConcat(extra) : null);
    }

    /// <summary>
    /// 深さ <paramref name="depth"/> から矩形オペランド（4 個の数値、または要素数が 4 の倍数の数値配列）を読む。
    /// スタックは変更しない。戻り値の <c>Consumed</c> は矩形オペランドが占めるスタック要素数。
    /// </summary>
    private static (List<(double X, double Y, double Width, double Height)> Rects, int Consumed) PeekRects(OperandStack ops, int depth)
    {
        ops.EnsureCount(depth + 1);
        switch (ops.Peek(depth))
        {
            case PsArray array:
                return (ToRects(array.Items.Select(o => o switch
                {
                    PsInt n => (double)n.Value,
                    PsReal r => r.Value,
                    _ => throw PsException.TypeCheck("rectangle array must contain numbers"),
                }).ToArray()), 1);
            case PsString encoded:
                // 符号化数値文字列（149 r count ...）
                return (ToRects(EncodedNumberString.Decode(encoded)), 1);
            case not (PsInt or PsReal):
                // 数値でも配列でもなければ、残りのオペランド数を見る前に typecheck
                throw PsException.TypeCheck("expected numbers or a number array");
            default:
                ops.EnsureCount(depth + 4);
                return ([(ops.PeekNumber(depth + 3), ops.PeekNumber(depth + 2), ops.PeekNumber(depth + 1), ops.PeekNumber(depth))], 4);
        }
    }

    private static List<(double X, double Y, double Width, double Height)> ToRects(double[] values)
    {
        if (values.Length % 4 != 0)
        {
            throw PsException.RangeCheck("the number of rectangle values must be a multiple of 4");
        }

        var rects = new List<(double, double, double, double)>();
        for (var k = 0; k < values.Length; k += 4)
        {
            rects.Add((values[k], values[k + 1], values[k + 2], values[k + 3]));
        }

        return rects;
    }
}
