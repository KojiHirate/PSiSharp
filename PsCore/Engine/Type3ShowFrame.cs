using System.Diagnostics.CodeAnalysis;
using PsCore.Graphics;
using PsCore.Operators;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Engine;

/// <summary>実行中の Type 3 の文字（<c>setcharwidth</c> / <c>setcachedevice</c> が字送りを書き込む）。</summary>
public sealed class Type3Glyph
{
    /// <summary>字送り（グリフ空間）。BuildChar が設定しなければ null（0 として扱う）。</summary>
    public (double X, double Y)? Width { get; set; }
}

/// <summary>Type 3 フォントの 1 文字: 文字コードとグリフ名（Encoding で引いたもの。BuildGlyph に渡す）。</summary>
public readonly record struct Type3Unit(int Code, PsName Name);

/// <summary>
/// Type 3 フォントの文字を描く・測る実行スタックのフレーム（PLRM 5.7）。1 文字ごとに:
/// <list type="number">
/// <item>gsave し、CTM をカレントポイントを原点とするグリフ空間（フォント行列）にして、パスを空にする</item>
/// <item>フォント辞書と、文字コード（BuildChar）またはグリフ名（BuildGlyph。あれば優先）を積んでプロシージャを実行する</item>
/// <item>プロシージャが <c>setcharwidth</c> / <c>setcachedevice</c> で決めた字送りを受け取り、grestore して進む</item>
/// </list>
/// 測るだけの場合（<c>stringwidth</c> / <c>cshow</c> / <c>charpath</c>）は描画先を捨てる記録に切り替えて実行する（charpath は塗り・線をパスとして集める）。
/// 中断されたとき（エラー・stop）はグラフィックス状態と描画先を戻す。
/// </summary>
public sealed class Type3ShowFrame : ExecFrame
{
    /// <summary>何をするか。</summary>
    public enum Mode
    {
        /// <summary>描いて進む（show / ashow / widthshow / xshow など）。</summary>
        Show,

        /// <summary>
        /// <c>charpath</c>: 描かずに、BuildChar の中の塗り・線をパスとして集めて現在のパスに加え、字送りだけ進む
        /// （<see cref="PathCapture"/>。線の扱いは <c>strokeOutlines</c>）。
        /// </summary>
        CharPath,

        /// <summary>字送りの合計を積む（stringwidth）。</summary>
        StringWidth,

        /// <summary>文字ごとに「コード wx wy」を積んで proc を呼ぶ（cshow）。</summary>
        CShow,
    }

    private readonly PsFont font;
    private readonly PsDict fontDict;
    private readonly Type3Unit[] units;
    private readonly Mode mode;
    private readonly Func<int, (double X, double Y)> extra;
    private readonly Func<int, (double X, double Y)>? displacement;
    private readonly PsArray? procedure;    // cshow / kshow の proc
    private readonly bool kshow;
    private readonly bool strokeOutlines;   // charpath の bool（true なら線を輪郭にする）
    private PathCapture? capture;
    private PathCapture? outerCapture;
    private readonly SKMatrix glyphMatrix;  // グリフ空間 → ユーザー空間（辞書の /FontMatrix に scalefont などをかけたもの）
    private int index;
    private bool inGlyph;
    private int savedDepth;
    private bool measuring;
    private (double X, double Y) total;

    public Type3ShowFrame(
        PsFont font,
        Type3Unit[] units,
        Mode mode,
        Func<int, (double X, double Y)>? extra = null,
        Func<int, (double X, double Y)>? displacement = null,
        PsArray? procedure = null,
        bool kshow = false,
        bool strokeOutlines = false)
    {
        this.strokeOutlines = strokeOutlines;
        this.font = font;
        fontDict = FontOps.ToDict(font);
        this.units = units;
        this.mode = mode;
        this.extra = extra ?? (_ => (0, 0));
        this.displacement = displacement;
        this.procedure = procedure;
        this.kshow = kshow;
        glyphMatrix = font.FontMatrix.PreConcat(SKMatrix.CreateScale(0.001f, 0.001f));
    }

    public override bool YieldsTokens => false;

    public override IEnumerable<PsObject> References => procedure is null ? [fontDict] : [fontDict, procedure];

    /// <summary>文字列を Type 3 の文字の並びにする（1 バイト = 1 文字、名前は Encoding で引く）。</summary>
    public static Type3Unit[] Units(PsFont font, ReadOnlySpan<byte> bytes)
    {
        var units = new Type3Unit[bytes.Length];
        for (var k = 0; k < bytes.Length; k++)
        {
            units[k] = new Type3Unit(bytes[k], NameOf(font, bytes[k]));
        }

        return units;
    }

    public static PsName NameOf(PsFont font, int code) =>
        font.Encoding is { } encoding && code < encoding.Length && encoding[code] is PsName name ? name : PsName.Literal(GlyphNames.NotDef);

    public override bool TryGetNext(PsInterpreter interpreter, [MaybeNullWhen(false)] out PsObject obj)
    {
        while (true)
        {
            if (inGlyph)
            {
                // BuildChar / BuildGlyph が終わった: 字送りを受け取り、状態を戻して進む
                var (dx, dy) = EndGlyph(interpreter, out var outline);
                var k = index++;
                if (outline is not null)
                {
                    // charpath: 集めた輪郭を（BuildChar の前の）現在のパスに加えてから進む
                    interpreter.Graphics.AppendDevicePath(outline);
                    outline.Dispose();
                }

                switch (mode)
                {
                    case Mode.StringWidth:
                        total = (total.X + dx, total.Y + dy);
                        continue;
                    case Mode.CShow:
                        interpreter.Operands.Push(units[k].Code);
                        interpreter.Operands.Push(dx);
                        interpreter.Operands.Push(dy);
                        obj = procedure!;
                        return true;
                }

                var (ex, ey) = displacement?.Invoke(k) ?? (dx + extra(k).X, dy + extra(k).Y);
                interpreter.Graphics.RelativeMoveTo(ex, ey);
                if (kshow && index < units.Length)
                {
                    interpreter.Operands.Push(units[k].Code);
                    interpreter.Operands.Push(units[index].Code);
                    obj = procedure!;
                    return true;
                }

                continue;
            }

            if (index >= units.Length)
            {
                if (mode == Mode.StringWidth)
                {
                    interpreter.Operands.Push(total.X);
                    interpreter.Operands.Push(total.Y);
                }

                obj = null;
                return false;
            }

            obj = BeginGlyph(interpreter, units[index]);
            return true;
        }
    }

    public override void Discard()
    {
        if (inGlyph && Interpreter is { } interpreter)
        {
            EndGlyph(interpreter, out var outline);
            outline?.Dispose();
        }
    }

    private PsInterpreter? Interpreter { get; set; }

    /// <summary>gsave してグリフ空間に入り、BuildGlyph / BuildChar の引数を積んでプロシージャを返す。</summary>
    private PsObject BeginGlyph(PsInterpreter interpreter, Type3Unit unit)
    {
        Interpreter = interpreter;
        // 描く場合はカレントポイントが原点（呼び出し側で確かめてある）。測るだけ（stringwidth）ならカレントポイントは要らない
        var origin = interpreter.Graphics.CurrentPoint ?? interpreter.Graphics.ToDevice(0, 0);
        if (mode == Mode.Show)
        {
            interpreter.CountText(interpreter.Graphics.Ctm, font.FontMatrix, 1);   // PDF の自動回転用
        }

        savedDepth = interpreter.GraphicsSaveDepth;
        interpreter.GSave();
        var gs = interpreter.Graphics;
        var ctm = gs.Ctm;
        var linear = new SKMatrix(ctm.ScaleX, ctm.SkewX, 0, ctm.SkewY, ctm.ScaleY, 0, 0, 0, 1);
        gs.Ctm = SKMatrix.CreateTranslation(origin.X, origin.Y).PreConcat(linear).PreConcat(glyphMatrix);
        gs.NewPath();   // BuildChar はカレントポイントの無い空のパスから始まる

        measuring = mode is not Mode.Show;
        if (measuring)
        {
            interpreter.Renderer.BeginPatternCell(new SKRect(0, 0, 1, 1), captureStencil: false);   // 描いたものは捨てる
        }

        if (mode == Mode.CharPath)
        {
            outerCapture = interpreter.Renderer.PathCapture;
            capture = new PathCapture(strokeOutlines);
            interpreter.Renderer.PathCapture = capture;
        }

        interpreter.Type3Glyphs.Push(new Type3Glyph());
        inGlyph = true;

        interpreter.Operands.Push(fontDict);
        if (fontDict.TryGet("BuildGlyph", out var buildGlyph))
        {
            interpreter.Operands.Push(unit.Name);
            return buildGlyph;
        }

        interpreter.Operands.Push(unit.Code);
        return fontDict.TryGet("BuildChar", out var buildChar)
            ? buildChar
            : throw new PsException("invalidfont", detail: "a Type 3 font needs /BuildGlyph or /BuildChar");
    }

    /// <summary>描画先と状態を戻し、字送りをユーザー空間の移動量にして返す。</summary>
    private (double X, double Y) EndGlyph(PsInterpreter interpreter, out SKPath? outline)
    {
        inGlyph = false;
        outline = null;
        if (capture is not null)
        {
            interpreter.Renderer.PathCapture = outerCapture;
            outline = capture.Detach();
            capture.Dispose();
            capture = null;
        }

        var glyph = interpreter.Type3Glyphs.Count > 0 ? interpreter.Type3Glyphs.Pop() : null;
        if (measuring)
        {
            interpreter.Renderer.EndPatternCell().Picture.Dispose();
            measuring = false;
        }

        interpreter.UnwindGraphics(savedDepth);
        // グリフ空間の字送り → ユーザー空間（単精度の行列の積で 40.0000038 などにならないよう倍精度で計算する）
        var (wx, wy) = glyph?.Width ?? (0, 0);
        var m = font.FontMatrix;
        return ((m.ScaleX * wx + m.SkewX * wy) * 0.001, (m.SkewY * wx + m.ScaleY * wy) * 0.001);
    }
}
