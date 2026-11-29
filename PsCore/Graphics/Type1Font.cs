using PsCore.Engine;
using PsCore.Filters;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Graphics;

/// <summary>
/// 埋め込み Type 1 フォント（<c>/FontType 1</c> で <c>/CharStrings</c> と <c>/Private</c> を持つフォント辞書）の字形。
/// 字形の命令列（charstring、Adobe Type 1 Font Format 6 章）を解釈してパス（グリフ空間、ふつう 1000 単位、Y 上向き）と字送りにする。
/// <list type="bullet">
/// <item>命令列は鍵 4330 で復号し、先頭の <c>/lenIV</c>（既定 4、−1 なら暗号化なし）バイトを捨てる。</item>
/// <item>対応する命令: hsbw sbw rmoveto hmoveto vmoveto rlineto hlineto vlineto rrcurveto vhcurveto hvcurveto closepath endchar
/// callsubr return div seac setcurrentpoint callothersubr pop。ヒント（hstem vstem hstem3 vstem3 dotsection）は無視する。</item>
/// <item>callothersubr: 0〜2 は Flex（7 点から 2 本の曲線を作る）、3 はヒントの置き換え（引数をそのまま返す）。それ以外は引数をそのまま返す。</item>
/// <item>seac: アクセント付きの文字を、StandardEncoding の基の文字とアクセントを重ねて作る。</item>
/// </list>
/// 字形は名前ごとに覚えておく。無い名前は <c>/.notdef</c> の字形にする。
/// </summary>
public sealed class Type1Font : OutlineFont
{
    private const int MaxSubrDepth = 10;
    private readonly PsDict charStrings;
    private readonly PsArray? subrs;
    private readonly int lenIV;
    private readonly Dictionary<string, Glyph?> cache = [];

    private Type1Font(PsDict fontDict, PsDict charStrings, PsArray? subrs, int lenIV) : base(fontDict)
    {
        this.charStrings = charStrings;
        this.subrs = subrs;
        this.lenIV = lenIV;
    }

    /// <summary>フォント辞書が埋め込み Type 1 フォントなら読む（<c>/CharStrings</c> と <c>/Private</c> が辞書であること）。</summary>
    public static Type1Font? From(PsDict fontDict)
    {
        if (!fontDict.TryGet("CharStrings", out var cs) || cs is not PsDict charStrings
            || !fontDict.TryGet("Private", out var p) || p is not PsDict privateDict)
        {
            return null;
        }

        var subrs = privateDict.TryGet("Subrs", out var s) ? s as PsArray : null;
        var lenIV = privateDict.TryGet("lenIV", out var l) && l is PsInt n ? n.Value : 4;
        return new Type1Font(fontDict, charStrings, subrs, lenIV);
    }

    /// <summary>名前の字形（無ければ .notdef の字形、それも無ければ null）。</summary>
    public override Glyph? GetGlyph(string name)
    {
        if (cache.TryGetValue(name, out var glyph))
        {
            return glyph;
        }

        cache[name] = null;   // 解釈中（seac が自分を参照しても終わるように）
        glyph = charStrings.TryGet(name, out var data) && data is PsString program
            ? Interpret(Decrypt(program), SubrCode, this, depth: 0)
            : name == GlyphNames.NotDef ? null : GetGlyph(GlyphNames.NotDef);
        cache[name] = glyph;
        return glyph;
    }

    public bool HasGlyph(string name) => charStrings.ContainsKey(PsName.Literal(name));

    private byte[] Decrypt(PsString program) =>
        lenIV < 0 ? program.ToArray() : Type1Crypt.Decrypt(program.AsSpan(), Type1Crypt.CharStringKey, lenIV);

    private byte[]? SubrCode(int index) =>
        subrs is not null && index >= 0 && index < subrs.Length && subrs[index] is PsString subr ? Decrypt(subr) : null;

    /// <summary>
    /// 復号済みの命令列を解釈する（CIDFontType 0 の字形でも使う）。<paramref name="subr"/> は番号 → 復号済みのサブルーチン（無ければ null）。
    /// <paramref name="seacFont"/> は seac の基の文字とアクセントを名前で引くフォント（null なら seac は基の文字もアクセントも描かない）。
    /// </summary>
    internal static Glyph Interpret(byte[] code, Func<int, byte[]?> subr, Type1Font? seacFont, int depth)
    {
        var state = new State();
        var callStack = new Stack<(byte[] Code, int Position)>();
        var pc = 0;
        while (true)
        {
            if (pc >= code.Length)
            {
                if (callStack.Count == 0)
                {
                    break;
                }

                (code, pc) = callStack.Pop();   // return が無くても戻る
                continue;
            }

            var v = code[pc++];
            if (v >= 32)
            {
                state.Push(v switch
                {
                    <= 246 => v - 139,
                    <= 250 => (v - 247) * 256 + Next() + 108,
                    <= 254 => -(v - 251) * 256 - Next() - 108,
                    _ => ReadInt32(),
                });
                continue;
            }

            if (v == 12)
            {
                if (Escape(state, Next()))
                {
                    break;
                }

                continue;
            }

            switch (v)
            {
                case 13:   // hsbw: sbx wx
                    state.Hsbw(state.Arg(0), 0, state.Arg(1), 0);
                    break;
                case 21:   // rmoveto
                    state.RMoveTo(state.Arg(0), state.Arg(1));
                    break;
                case 22:   // hmoveto
                    state.RMoveTo(state.Arg(0), 0);
                    break;
                case 4:    // vmoveto
                    state.RMoveTo(0, state.Arg(0));
                    break;
                case 5:    // rlineto
                    state.RLineTo(state.Arg(0), state.Arg(1));
                    break;
                case 6:    // hlineto
                    state.RLineTo(state.Arg(0), 0);
                    break;
                case 7:    // vlineto
                    state.RLineTo(0, state.Arg(0));
                    break;
                case 8:    // rrcurveto
                    state.RCurveTo(state.Arg(0), state.Arg(1), state.Arg(2), state.Arg(3), state.Arg(4), state.Arg(5));
                    break;
                case 30:   // vhcurveto: dy1 dx2 dy2 dx3
                    state.RCurveTo(0, state.Arg(0), state.Arg(1), state.Arg(2), state.Arg(3), 0);
                    break;
                case 31:   // hvcurveto: dx1 dx2 dy2 dy3
                    state.RCurveTo(state.Arg(0), 0, state.Arg(1), state.Arg(2), 0, state.Arg(3));
                    break;
                case 9:    // closepath
                    state.ClosePath();
                    break;
                case 10:   // callsubr
                {
                    var index = (int)state.Pop();
                    if (subr(index) is not { } subrCode || callStack.Count >= MaxSubrDepth)
                    {
                        throw new PsException("invalidfont", detail: $"invalid Type 1 subroutine {index}");
                    }

                    callStack.Push((code, pc));
                    (code, pc) = (subrCode, 0);
                    continue;   // 引数を残したまま呼ぶ
                }

                case 11:   // return
                    if (callStack.Count > 0)
                    {
                        (code, pc) = callStack.Pop();
                    }

                    continue;
                case 14:   // endchar
                    return state.Finish();
                case 1 or 3:   // hstem / vstem（ヒント）
                    break;
                default:
                    throw new PsException("invalidfont", detail: $"unknown Type 1 charstring command {v}");
            }

            state.Clear();
        }

        return state.Finish();

        int Next() => pc < code.Length ? code[pc++] : throw new PsException("invalidfont", detail: "truncated Type 1 charstring");

        int ReadInt32()
        {
            var value = 0;
            for (var k = 0; k < 4; k++)
            {
                value = (value << 8) | Next();
            }

            return value;
        }

        // 12 で始まる命令。endchar と同じく終わるなら true
        bool Escape(State s, int op)
        {
            switch (op)
            {
                case 0 or 1 or 2:   // dotsection / vstem3 / hstem3（ヒント）
                    break;
                case 6:             // seac: asb adx ady bchar achar
                    s.Seac(seacFont, s.Arg(0), s.Arg(1), s.Arg(2), (int)s.Arg(3), (int)s.Arg(4), depth);
                    return true;
                case 7:             // sbw: sbx sby wx wy
                    s.Hsbw(s.Arg(0), s.Arg(1), s.Arg(2), s.Arg(3));
                    break;
                case 12:            // div
                {
                    var b = s.Pop();
                    var a = s.Pop();
                    s.Push(b == 0 ? 0 : a / b);
                    return false;   // 結果を残す
                }

                case 16:            // callothersubr: args… n othersubr#
                    s.CallOtherSubr();
                    return false;
                case 17:            // pop: PostScript のスタックから 1 つ戻す
                    s.Push(s.PopPostScript());
                    return false;
                case 33:            // setcurrentpoint
                    s.SetCurrentPoint(s.Arg(0), s.Arg(1));
                    break;
                default:
                    throw new PsException("invalidfont", detail: $"unknown Type 1 charstring command 12 {op}");
            }

            s.Clear();
            return false;
        }
    }

    /// <summary>命令列の解釈の状態（引数のスタック・現在の点・パス・Flex）。</summary>
    private sealed class State
    {
        private readonly List<double> stack = [];
        private readonly Stack<double> postScriptStack = new();
        private readonly SKPathBuilder path = new();
        private readonly List<SKPoint> flexPoints = [];
        private double x;
        private double y;
        private double sideBearingX;
        private double advanceX;
        private double advanceY;
        private bool flexing;
        private bool open;
        private SKPath? accent;

        public void Push(double value) => stack.Add(value);

        public double Pop()
        {
            if (stack.Count == 0)
            {
                throw new PsException("invalidfont", detail: "Type 1 charstring stack underflow");
            }

            var value = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            return value;
        }

        public double Arg(int index) => index < stack.Count ? stack[index] : throw new PsException("invalidfont", detail: "Type 1 charstring stack underflow");

        public void Clear() => stack.Clear();

        public double PopPostScript() => postScriptStack.Count > 0 ? postScriptStack.Pop() : 0;

        public void Hsbw(double sbx, double sby, double wx, double wy)
        {
            (sideBearingX, x, y) = (sbx, sbx, sby);
            (advanceX, advanceY) = (wx, wy);
        }

        public void RMoveTo(double dx, double dy)
        {
            x += dx;
            y += dy;
            if (flexing)
            {
                return;   // Flex の点は callothersubr 2 で記録する
            }

            path.MoveTo((float)x, (float)y);
            open = true;
        }

        public void RLineTo(double dx, double dy)
        {
            EnsureOpen();
            x += dx;
            y += dy;
            path.LineTo((float)x, (float)y);
        }

        public void RCurveTo(double dx1, double dy1, double dx2, double dy2, double dx3, double dy3)
        {
            EnsureOpen();
            var (x1, y1) = (x + dx1, y + dy1);
            var (x2, y2) = (x1 + dx2, y1 + dy2);
            (x, y) = (x2 + dx3, y2 + dy3);
            path.CubicTo((float)x1, (float)y1, (float)x2, (float)y2, (float)x, (float)y);
        }

        public void ClosePath()
        {
            if (open)
            {
                path.Close();
                open = false;
            }
        }

        public void SetCurrentPoint(double newX, double newY) => (x, y) = (newX, newY);

        // moveto 無しで線を引き始めた場合（hsbw の位置から）
        private void EnsureOpen()
        {
            if (!open)
            {
                path.MoveTo((float)x, (float)y);
                open = true;
            }
        }

        /// <summary>callothersubr: 0 = Flex の終わり、1 = Flex の始まり、2 = Flex の点、3 = ヒントの置き換え。結果は pop で戻す。</summary>
        public void CallOtherSubr()
        {
            var number = (int)Pop();
            var count = (int)Pop();
            var args = new double[Math.Max(0, count)];
            for (var k = args.Length - 1; k >= 0; k--)
            {
                args[k] = Pop();
            }

            switch (number)
            {
                case 1:
                    flexing = true;
                    flexPoints.Clear();
                    break;
                case 2:
                    flexPoints.Add(new SKPoint((float)x, (float)y));
                    break;
                case 0 when flexPoints.Count >= 7:
                {
                    // 1 点目は基準点。2〜7 点目で 2 本の曲線
                    flexing = false;
                    EnsureOpen();
                    var p = flexPoints;
                    path.CubicTo(p[1], p[2], p[3]);
                    path.CubicTo(p[4], p[5], p[6]);
                    (x, y) = (p[6].X, p[6].Y);
                    postScriptStack.Push(y);   // pop pop setcurrentpoint で x y の順に戻る
                    postScriptStack.Push(x);
                    return;
                }

                case 0:
                    flexing = false;
                    postScriptStack.Push(y);
                    postScriptStack.Push(x);
                    return;
            }

            // 3（ヒントの置き換え）とその他: 引数をそのまま返す（pop で先頭から）
            for (var k = args.Length - 1; k >= 0; k--)
            {
                postScriptStack.Push(args[k]);
            }
        }

        /// <summary>seac: 基の文字（そのまま）とアクセント（(sbx + adx − asb, ady) だけずらす）を重ねる。</summary>
        public void Seac(Type1Font? font, double asb, double adx, double ady, int bchar, int achar, int depth)
        {
            if (depth > 2 || font is null)
            {
                return;
            }

            var standard = GlyphNames.StandardEncoding;
            var baseGlyph = font.GetGlyph(standard[bchar & 0xFF]);
            var accentGlyph = font.GetGlyph(standard[achar & 0xFF]);
            if (baseGlyph is not null)
            {
                path.AddPath(baseGlyph.Path);
            }

            if (accentGlyph is not null)
            {
                accent = new SKPath(accentGlyph.Path);
                accent.Transform(SKMatrix.CreateTranslation((float)(sideBearingX + adx - asb), (float)ady));
            }
        }

        public Glyph Finish()
        {
            var result = path.Detach();
            if (accent is not null)
            {
                using var builder = new SKPathBuilder(result);
                builder.AddPath(accent);
                result.Dispose();
                accent.Dispose();
                result = builder.Detach();
            }

            return new Glyph(result, advanceX, advanceY) { SideBearingX = sideBearingX };
        }
    }
}
