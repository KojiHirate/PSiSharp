using PsCore.Engine;
using PsCore.Graphics;
using PsCore.Lexer;
using PsCore.Types;

namespace PsCore.Operators;

/// <summary>
/// 文字描画の補助: ashow widthshow awidthshow kshow cshow xshow yshow xyshow charpath。
/// 文字列を 1 文字（文字コード）ずつ扱う。欧文フォントは 1 バイト、日本語の CMap 付きフォントは CMap の文字の長さ
/// （<see cref="TextDecoder.SplitCharacters"/>）。字送り・追加の移動量はユーザー空間。
/// </summary>
public static class TextShowOps
{
    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("ashow", 3, AShow);
        interp.RegisterOperator("widthshow", 4, WidthShow);
        interp.RegisterOperator("awidthshow", 6, AWidthShow);
        interp.RegisterOperator("kshow", 2, KShow);
        interp.RegisterOperator("cshow", 2, CShow);
        interp.RegisterOperator("xshow", 2, i => DisplacementShow(i, "xshow", perCharacter: 1, (v, k) => (v[k], 0)));
        interp.RegisterOperator("yshow", 2, i => DisplacementShow(i, "yshow", perCharacter: 1, (v, k) => (0, v[k])));
        interp.RegisterOperator("xyshow", 2, i => DisplacementShow(i, "xyshow", perCharacter: 2, (v, k) => (v[2 * k], v[2 * k + 1])));
        interp.RegisterOperator("charpath", 2, CharPath);
    }

    /// <summary>1 文字: 文字コード（複数バイトは上位バイトから）と描く文字列（.notdef なら空）。</summary>
    internal readonly record struct TextUnit(int Code, string Text);

    internal static TextUnit[] Units(PsFont font, PsString text)
    {
        if (font.Composite is { } composite)
        {
            // 合成フォント: CMap の文字の区切り（文字コードは CMap が読んだもの）
            return composite.CMap.Decode(text.AsSpan())
                .Select(c => new TextUnit(c.Code, FontOps.DecodeFor(font, text.Substring(c.Start, c.Length))))
                .ToArray();
        }

        // Encoding 配列を使う欧文フォントは 1 バイト = 1 文字
        var encoding = font.Encoding is null ? font.TextEncoding : PsTextEncoding.Latin1;
        var bytes = text.AsSpan();
        var split = TextDecoder.SplitCharacters(bytes, encoding);
        var units = new TextUnit[split.Count];
        for (var k = 0; k < units.Length; k++)
        {
            var (start, length) = split[k];
            var code = 0;
            foreach (var b in bytes.Slice(start, length))
            {
                code = (code << 8) | b;
            }

            units[k] = new TextUnit(code, FontOps.DecodeFor(font, text.Substring(start, length)));
        }

        return units;
    }

    /// <summary>Type 3 フォントなら文字ごとに BuildChar を実行するフレームを積んで true（呼び出し側はそこで終える）。</summary>
    private static bool Type3(PsInterpreter i, PsFont font, PsString text, Type3ShowFrame.Mode mode, Func<int, (double X, double Y)> extra)
    {
        if (!font.IsType3)
        {
            return false;
        }

        i.Execution.Push(new Type3ShowFrame(font, Type3ShowFrame.Units(font, text.AsSpan()), mode, extra));
        return true;
    }

    /// <summary>描画の前の共通の検査: 現在のフォントとカレントポイント（無ければ invalidfont / nocurrentpoint）。</summary>
    internal static PsFont RequireFontAndPoint(PsInterpreter i)
    {
        var font = i.Graphics.Font ?? throw new PsException("invalidfont", detail: "no current font (use setfont)");
        i.Graphics.RequireCurrentPoint();
        return font;
    }

    /// <summary>1 文字を描き、普通の字送りに (<paramref name="dx"/>, <paramref name="dy"/>) を足して進む。</summary>
    internal static void ShowUnit(PsInterpreter i, PsFont font, TextUnit unit, double dx = 0, double dy = 0)
    {
        FontOps.DrawText(i, font, unit.Text);
        var advance = TextRenderer.MeasureAdvance(font, unit.Text);
        i.Graphics.RelativeMoveTo(advance.X + dx, advance.Y + dy);
    }

    /// <summary><c>ax ay string ashow</c>: 各文字の後に (ax, ay) を足して進む。</summary>
    private static void AShow(PsInterpreter i)
    {
        var ops = i.Operands;
        var text = ops.Peek<PsString>(0);
        var ay = ops.PeekNumber(1);
        var ax = ops.PeekNumber(2);
        var font = RequireFontAndPoint(i);
        ops.Discard(3);
        if (Type3(i, font, text, Type3ShowFrame.Mode.Show, _ => (ax, ay)))
        {
            return;
        }

        foreach (var unit in Units(font, text))
        {
            ShowUnit(i, font, unit, ax, ay);
        }
    }

    /// <summary><c>cx cy char string widthshow</c>: 文字コードが char の文字の後に (cx, cy) を足して進む（単語間隔の調整）。</summary>
    private static void WidthShow(PsInterpreter i)
    {
        var ops = i.Operands;
        var text = ops.Peek<PsString>(0);
        var target = ops.Peek<PsInt>(1).Value;
        var cy = ops.PeekNumber(2);
        var cx = ops.PeekNumber(3);
        var font = RequireFontAndPoint(i);
        ops.Discard(4);
        var bytes = text.ToArray();
        if (Type3(i, font, text, Type3ShowFrame.Mode.Show, k => bytes[k] == target ? (cx, cy) : (0, 0)))
        {
            return;
        }

        foreach (var unit in Units(font, text))
        {
            var hit = unit.Code == target;
            ShowUnit(i, font, unit, hit ? cx : 0, hit ? cy : 0);
        }
    }

    /// <summary><c>cx cy char ax ay string awidthshow</c>: widthshow と ashow を合わせたもの。</summary>
    private static void AWidthShow(PsInterpreter i)
    {
        var ops = i.Operands;
        var text = ops.Peek<PsString>(0);
        var ay = ops.PeekNumber(1);
        var ax = ops.PeekNumber(2);
        var target = ops.Peek<PsInt>(3).Value;
        var cy = ops.PeekNumber(4);
        var cx = ops.PeekNumber(5);
        var font = RequireFontAndPoint(i);
        ops.Discard(6);
        var bytes = text.ToArray();
        if (Type3(i, font, text, Type3ShowFrame.Mode.Show, k => bytes[k] == target ? (ax + cx, ay + cy) : (ax, ay)))
        {
            return;
        }

        foreach (var unit in Units(font, text))
        {
            var hit = unit.Code == target;
            ShowUnit(i, font, unit, ax + (hit ? cx : 0), ay + (hit ? cy : 0));
        }
    }

    /// <summary>
    /// <c>proc string kshow</c>: 1 文字描くごとに、次の文字があれば「その文字のコード 次の文字のコード」を積んで proc を呼ぶ
    /// （カーニングの調整などに使う）。日本語の CMap 付きフォント（合成フォント）では invalidfont（PLRM）。
    /// </summary>
    private static void KShow(PsInterpreter i)
    {
        var ops = i.Operands;
        var text = ops.Peek<PsString>(0);
        var proc = ops.Peek<PsArray>(1);
        var font = RequireFontAndPoint(i);
        if (font.IsComposite || (font.Encoding is null && font.TextEncoding != PsTextEncoding.Latin1))
        {
            throw new PsException("invalidfont", detail: "kshow cannot be used with a composite font");
        }

        ops.Discard(2);
        if (font.IsType3)
        {
            i.Execution.Push(new Type3ShowFrame(font, Type3ShowFrame.Units(font, text.AsSpan()), Type3ShowFrame.Mode.Show, procedure: proc, kshow: true));
            return;
        }

        i.Execution.Push(new KShowFrame(text, proc));
    }

    /// <summary>
    /// <c>proc string cshow</c>: 文字ごとに「文字コード 字送りの wx wy」を積んで proc を呼ぶ。cshow 自身は描かない
    /// （文字ごとに独自の描き方をする用途。proc の中でカレントポイントや show を使える）。
    /// </summary>
    private static void CShow(PsInterpreter i)
    {
        var ops = i.Operands;
        var text = ops.Peek<PsString>(0);
        var proc = ops.Peek<PsArray>(1);
        var font = i.Graphics.Font ?? throw new PsException("invalidfont", detail: "no current font (use setfont)");
        if (font.IsType3)
        {
            // 字送りを知るために BuildChar を実行する（グリフ空間の原点が要るのでカレントポイントが必要）
            i.Graphics.RequireCurrentPoint();
            ops.Discard(2);
            i.Execution.Push(new Type3ShowFrame(font, Type3ShowFrame.Units(font, text.AsSpan()), Type3ShowFrame.Mode.CShow, procedure: proc));
            return;
        }

        ops.Discard(2);
        i.Execution.Push(new CShowFrame(text, proc));
    }

    /// <summary>
    /// <c>string numarray xshow|yshow|xyshow</c>: 普通の字送りの代わりに、配列（または符号化数値文字列）の値で進む。
    /// xshow は 1 文字につき dx、yshow は dy、xyshow は dx dy。数が足りなければ rangecheck。
    /// </summary>
    private static void DisplacementShow(PsInterpreter i, string name, int perCharacter, Func<double[], int, (double Dx, double Dy)> displacement)
    {
        var ops = i.Operands;
        var values = ops.Peek(0) switch
        {
            PsArray array => array.Items.Select(o => o switch
            {
                PsInt n => (double)n.Value,
                PsReal r => r.Value,
                _ => throw PsException.TypeCheck($"{name}: the displacement array must contain numbers"),
            }).ToArray(),
            PsString encoded => EncodedNumberString.Decode(encoded),
            _ => throw PsException.TypeCheck($"{name}: displacements must be a number array or an encoded number string"),
        };
        var text = ops.Peek<PsString>(1);
        var font = RequireFontAndPoint(i);
        var units = Units(font, text);
        if (values.Length < units.Length * perCharacter)
        {
            throw PsException.RangeCheck($"{name}: {units.Length * perCharacter} displacements are needed for {units.Length} characters");
        }

        ops.Discard(2);
        if (font.IsType3)
        {
            i.Execution.Push(new Type3ShowFrame(font, Type3ShowFrame.Units(font, text.AsSpan()), Type3ShowFrame.Mode.Show, displacement: k => displacement(values, k)));
            return;
        }

        for (var k = 0; k < units.Length; k++)
        {
            FontOps.DrawText(i, font, units[k].Text);
            var (dx, dy) = displacement(values, k);
            i.Graphics.RelativeMoveTo(dx, dy);
        }
    }

    /// <summary>
    /// <c>string bool charpath</c>: 文字の輪郭を現在のパスに加え、カレントポイントを字送りだけ進める（描かない）。
    /// bool（線で描くフォントの輪郭の扱い）は Type 3 フォントの BuildChar の中の stroke で使う（true なら線の輪郭）。ほかのフォントは輪郭で塗るので使わない。
    /// </summary>
    private static void CharPath(PsInterpreter i)
    {
        var ops = i.Operands;
        var strokeOutlines = ops.Peek<PsBool>(0).Value;
        var text = ops.Peek<PsString>(1);
        var font = RequireFontAndPoint(i);
        ops.Discard(2);
        if (font.IsType3)
        {
            // Type 3: BuildChar の中の塗り・線をパスとして集める（線は bool が true なら輪郭にする。Ghostscript と同じ）
            i.Execution.Push(new Type3ShowFrame(font, Type3ShowFrame.Units(font, text.AsSpan()), Type3ShowFrame.Mode.CharPath, strokeOutlines: strokeOutlines));
            return;
        }

        var gs = i.Graphics;
        var decoded = FontOps.DecodeFor(font, text);
        using var builder = new SkiaSharp.SKPathBuilder();
        TextRenderer.AppendOutline(builder, gs, font, decoded, gs.RequireCurrentPoint());
        using var outline = builder.Detach();
        gs.AppendDevicePath(outline);
        var advance = TextRenderer.MeasureAdvance(font, decoded);
        gs.RelativeMoveTo(advance.X, advance.Y);
    }
}
