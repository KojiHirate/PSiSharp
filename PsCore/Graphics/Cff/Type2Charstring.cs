using PsCore.Engine;
using SkiaSharp;

namespace PsCore.Graphics.Cff;

/// <summary>
/// Type 2 の字形の命令列（CFF の charstring、Adobe Technical Note #5177）を解釈してパス（フォントの単位、Y 上向き）と字送りにする。
/// <list type="bullet">
/// <item>パス: rmoveto hmoveto vmoveto rlineto hlineto vlineto rrcurveto hhcurveto vvcurveto hvcurveto vhcurveto rcurveline rlinecurve
/// flex hflex hflex1 flex1 endchar。</item>
/// <item>ヒント（hstem vstem hstemhm vstemhm hintmask cntrmask）は数だけ数えて無視する（hintmask のマスクの長さに要る）。</item>
/// <item>サブルーチン: callsubr / callgsubr（番号に偏り 107 / 1131 / 32768 を足す）と return。</item>
/// <item>算術・記憶の命令（and or not abs add sub div neg eq drop put get ifelse random mul sqrt dup exch index roll）。</item>
/// <item>字送り: 最初にスタックを消費する命令の余分な最初の引数 + nominalWidthX。無ければ defaultWidthX。</item>
/// <item>endchar の 4 つの引数（adx ady bchar achar）は seac と同じアクセント付きの文字（<paramref name="standardGlyph"/> で引く）。</item>
/// </list>
/// </summary>
internal static class Type2Charstring
{
    private const int MaxDepth = 10;

    public sealed record Result(SKPath Path, double Width);

    public static Result Run(byte[] code, byte[][] globalSubrs, CffPrivate priv, Func<int, Result?>? standardGlyph = null)
    {
        var s = new State(globalSubrs, priv, standardGlyph);
        s.Execute(code, 0);
        return s.Finish();
    }

    private static int Bias(int count) => count < 1240 ? 107 : count < 33900 ? 1131 : 32768;

    private sealed class State(byte[][] globalSubrs, CffPrivate priv, Func<int, Result?>? standardGlyph)
    {
        private readonly List<double> stack = [];
        private readonly double[] transient = new double[32];
        private readonly SKPathBuilder path = new();
        private readonly Random random = new(0);
        private double x;
        private double y;
        private int stems;
        private bool widthDone;
        private double width = priv.DefaultWidthX;
        private bool open;
        private bool ended;
        private SKPath? accent;

        public Result Finish()
        {
            Close();
            var result = path.Detach();
            if (accent is not null)
            {
                using var builder = new SKPathBuilder(result);
                builder.AddPath(accent);
                result.Dispose();
                accent.Dispose();
                result = builder.Detach();
            }

            return new Result(result, width);
        }

        private double Arg(int k) => k < stack.Count ? stack[k] : throw new PsException("invalidfont", detail: "Type 2 charstring stack underflow");

        private double Pop()
        {
            if (stack.Count == 0)
            {
                throw new PsException("invalidfont", detail: "Type 2 charstring stack underflow");
            }

            var v = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            return v;
        }

        /// <summary>最初にスタックを消費する命令: 引数が <paramref name="expectedParity"/> の規則より 1 つ多ければ最初が字送り。</summary>
        private void TakeWidth(bool hasExtra)
        {
            if (widthDone)
            {
                return;
            }

            widthDone = true;
            if (hasExtra && stack.Count > 0)
            {
                width = priv.NominalWidthX + stack[0];
                stack.RemoveAt(0);
            }
        }

        public void Execute(byte[] code, int depth)
        {
            if (depth > MaxDepth)
            {
                throw new PsException("invalidfont", detail: "Type 2 subroutines nest too deeply");
            }

            var pc = 0;
            while (pc < code.Length && !ended)
            {
                int b0 = code[pc++];
                if (b0 >= 32 || b0 == 28)
                {
                    stack.Add(b0 switch
                    {
                        28 => (short)((Byte(code, ref pc) << 8) | Byte(code, ref pc)),
                        <= 246 => b0 - 139,
                        <= 250 => (b0 - 247) * 256 + Byte(code, ref pc) + 108,
                        <= 254 => -(b0 - 251) * 256 - Byte(code, ref pc) - 108,
                        _ => ((Byte(code, ref pc) << 24) | (Byte(code, ref pc) << 16) | (Byte(code, ref pc) << 8) | Byte(code, ref pc)) / 65536.0,
                    });
                    continue;
                }

                switch (b0)
                {
                    case 1 or 3 or 18 or 23:   // hstem vstem hstemhm vstemhm
                        TakeWidth(stack.Count % 2 == 1);
                        stems += stack.Count / 2;
                        stack.Clear();
                        break;
                    case 19 or 20:             // hintmask cntrmask（直前の引数は vstem）
                        TakeWidth(stack.Count % 2 == 1);
                        stems += stack.Count / 2;
                        stack.Clear();
                        pc += (stems + 7) / 8;
                        break;
                    case 21:                   // rmoveto
                        TakeWidth(stack.Count > 2);
                        MoveTo(Arg(0), Arg(1));
                        stack.Clear();
                        break;
                    case 22:                   // hmoveto
                        TakeWidth(stack.Count > 1);
                        MoveTo(Arg(0), 0);
                        stack.Clear();
                        break;
                    case 4:                    // vmoveto
                        TakeWidth(stack.Count > 1);
                        MoveTo(0, Arg(0));
                        stack.Clear();
                        break;
                    case 5:                    // rlineto
                        for (var k = 0; k + 1 < stack.Count; k += 2)
                        {
                            LineTo(stack[k], stack[k + 1]);
                        }

                        stack.Clear();
                        break;
                    case 6 or 7:               // hlineto / vlineto（水平と垂直を交互に）
                    {
                        var horizontal = b0 == 6;
                        foreach (var d in stack)
                        {
                            if (horizontal)
                            {
                                LineTo(d, 0);
                            }
                            else
                            {
                                LineTo(0, d);
                            }

                            horizontal = !horizontal;
                        }

                        stack.Clear();
                        break;
                    }

                    case 8:                    // rrcurveto
                        for (var k = 0; k + 5 < stack.Count; k += 6)
                        {
                            CurveTo(stack[k], stack[k + 1], stack[k + 2], stack[k + 3], stack[k + 4], stack[k + 5]);
                        }

                        stack.Clear();
                        break;
                    case 24:                   // rcurveline: 曲線の並びと最後に直線
                    {
                        var k = 0;
                        for (; k + 7 < stack.Count; k += 6)
                        {
                            CurveTo(stack[k], stack[k + 1], stack[k + 2], stack[k + 3], stack[k + 4], stack[k + 5]);
                        }

                        LineTo(Arg(k), Arg(k + 1));
                        stack.Clear();
                        break;
                    }

                    case 25:                   // rlinecurve: 直線の並びと最後に曲線
                    {
                        var k = 0;
                        for (; k + 7 < stack.Count; k += 2)
                        {
                            LineTo(stack[k], stack[k + 1]);
                        }

                        CurveTo(Arg(k), Arg(k + 1), Arg(k + 2), Arg(k + 3), Arg(k + 4), Arg(k + 5));
                        stack.Clear();
                        break;
                    }

                    case 26:                   // vvcurveto: dx1? {dya dxb dyb dyc}+
                    {
                        var k = 0;
                        double dx1 = 0;
                        if (stack.Count % 4 == 1)
                        {
                            dx1 = stack[0];
                            k = 1;
                        }

                        for (; k + 3 < stack.Count; k += 4)
                        {
                            CurveTo(dx1, stack[k], stack[k + 1], stack[k + 2], 0, stack[k + 3]);
                            dx1 = 0;
                        }

                        stack.Clear();
                        break;
                    }

                    case 27:                   // hhcurveto: dy1? {dxa dxb dyb dxc}+
                    {
                        var k = 0;
                        double dy1 = 0;
                        if (stack.Count % 4 == 1)
                        {
                            dy1 = stack[0];
                            k = 1;
                        }

                        for (; k + 3 < stack.Count; k += 4)
                        {
                            CurveTo(stack[k], dy1, stack[k + 1], stack[k + 2], stack[k + 3], 0);
                            dy1 = 0;
                        }

                        stack.Clear();
                        break;
                    }

                    case 30 or 31:             // vhcurveto / hvcurveto（垂直始まりと水平始まりを交互に）
                    {
                        var vertical = b0 == 30;
                        var n = stack.Count;
                        for (var k = 0; k + 3 < n; k += 4)
                        {
                            var last = n - k == 5 ? stack[k + 4] : 0;
                            if (vertical)
                            {
                                CurveTo(0, stack[k], stack[k + 1], stack[k + 2], stack[k + 3], last);
                            }
                            else
                            {
                                CurveTo(stack[k], 0, stack[k + 1], stack[k + 2], last, stack[k + 3]);
                            }

                            vertical = !vertical;
                        }

                        stack.Clear();
                        break;
                    }

                    case 10 or 29:             // callsubr / callgsubr
                    {
                        var subrs = b0 == 10 ? priv.LocalSubrs : globalSubrs;
                        var index = (int)Pop() + Bias(subrs.Length);
                        if (index < 0 || index >= subrs.Length)
                        {
                            throw new PsException("invalidfont", detail: $"invalid Type 2 subroutine {index}");
                        }

                        Execute(subrs[index], depth + 1);
                        break;
                    }

                    case 11:                   // return
                        return;
                    case 14:                   // endchar
                        TakeWidth(stack.Count is 1 or 5);
                        if (stack.Count >= 4)
                        {
                            Seac(stack[0], stack[1], (int)stack[2], (int)stack[3]);
                        }

                        stack.Clear();
                        ended = true;
                        return;
                    case 12:
                        Escape(Byte(code, ref pc));
                        break;
                    default:
                        throw new PsException("invalidfont", detail: $"unknown Type 2 charstring command {b0}");
                }
            }
        }

        private void Escape(int op)
        {
            switch (op)
            {
                case 3: { var b = Pop(); var a = Pop(); stack.Add(a != 0 && b != 0 ? 1 : 0); break; }   // and
                case 4: { var b = Pop(); var a = Pop(); stack.Add(a != 0 || b != 0 ? 1 : 0); break; }   // or
                case 5: stack.Add(Pop() == 0 ? 1 : 0); break;                                             // not
                case 9: stack.Add(Math.Abs(Pop())); break;                                                // abs
                case 10: { var b = Pop(); var a = Pop(); stack.Add(a + b); break; }                       // add
                case 11: { var b = Pop(); var a = Pop(); stack.Add(a - b); break; }                       // sub
                case 12: { var b = Pop(); var a = Pop(); stack.Add(b == 0 ? 0 : a / b); break; }          // div
                case 14: stack.Add(-Pop()); break;                                                        // neg
                case 15: { var b = Pop(); var a = Pop(); stack.Add(a == b ? 1 : 0); break; }              // eq
                case 18: Pop(); break;                                                                    // drop
                case 20: { var i = (int)Pop(); var v = Pop(); if (i is >= 0 and < 32) { transient[i] = v; } break; }   // put
                case 21: { var i = (int)Pop(); stack.Add(i is >= 0 and < 32 ? transient[i] : 0); break; }              // get
                case 22: { var v2 = Pop(); var v1 = Pop(); var s2 = Pop(); var s1 = Pop(); stack.Add(v1 <= v2 ? s1 : s2); break; }   // ifelse
                case 23: stack.Add(random.NextDouble() + double.Epsilon); break;                          // random
                case 24: { var b = Pop(); var a = Pop(); stack.Add(a * b); break; }                       // mul
                case 26: stack.Add(Math.Sqrt(Math.Max(0, Pop()))); break;                                 // sqrt
                case 27: { var a = Pop(); stack.Add(a); stack.Add(a); break; }                            // dup
                case 28: { var b = Pop(); var a = Pop(); stack.Add(b); stack.Add(a); break; }             // exch
                case 29:                                                                                  // index
                {
                    var i = (int)Pop();
                    stack.Add(i < 0 ? stack[^1] : i < stack.Count ? stack[stack.Count - 1 - i] : 0);
                    break;
                }

                case 30:                                                                                  // roll
                {
                    var j = (int)Pop();
                    var n = (int)Pop();
                    if (n > 0 && n <= stack.Count)
                    {
                        var items = stack.GetRange(stack.Count - n, n);
                        stack.RemoveRange(stack.Count - n, n);
                        var shift = ((j % n) + n) % n;
                        stack.AddRange(items.Skip(n - shift).Concat(items.Take(n - shift)));
                    }

                    break;
                }

                case 34:   // hflex: dx1 dx2 dy2 dx3 dx4 dx5 dx6
                    CurveTo(Arg(0), 0, Arg(1), Arg(2), Arg(3), 0);
                    CurveTo(Arg(4), 0, Arg(5), -Arg(2), Arg(6), 0);
                    stack.Clear();
                    break;
                case 35:   // flex: 12 個の座標と fd
                    CurveTo(Arg(0), Arg(1), Arg(2), Arg(3), Arg(4), Arg(5));
                    CurveTo(Arg(6), Arg(7), Arg(8), Arg(9), Arg(10), Arg(11));
                    stack.Clear();
                    break;
                case 36:   // hflex1: dx1 dy1 dx2 dy2 dx3 dx4 dx5 dy5 dx6
                    CurveTo(Arg(0), Arg(1), Arg(2), Arg(3), Arg(4), 0);
                    CurveTo(Arg(5), 0, Arg(6), Arg(7), Arg(8), -(Arg(1) + Arg(3) + Arg(7)));
                    stack.Clear();
                    break;
                case 37:   // flex1: 5 組の dx dy と d6（x と y の動きの大きい方の向きに d6）
                {
                    double dx = 0, dy = 0;
                    for (var k = 0; k < 10; k += 2)
                    {
                        dx += Arg(k);
                        dy += Arg(k + 1);
                    }

                    CurveTo(Arg(0), Arg(1), Arg(2), Arg(3), Arg(4), Arg(5));
                    if (Math.Abs(dx) > Math.Abs(dy))
                    {
                        CurveTo(Arg(6), Arg(7), Arg(8), Arg(9), Arg(10), -dy);
                    }
                    else
                    {
                        CurveTo(Arg(6), Arg(7), Arg(8), Arg(9), -dx, Arg(10));
                    }

                    stack.Clear();
                    break;
                }

                case 0:    // dotsection（廃止。無視）
                    stack.Clear();
                    break;
                default:
                    throw new PsException("invalidfont", detail: $"unknown Type 2 charstring command 12 {op}");
            }
        }

        private static int Byte(byte[] code, ref int pc) =>
            pc < code.Length ? code[pc++] : throw new PsException("invalidfont", detail: "truncated Type 2 charstring");

        private void Close()
        {
            if (open)
            {
                path.Close();
                open = false;
            }
        }

        private void MoveTo(double dx, double dy)
        {
            Close();
            x += dx;
            y += dy;
            path.MoveTo((float)x, (float)y);
            open = true;
        }

        private void EnsureOpen()
        {
            if (!open)
            {
                path.MoveTo((float)x, (float)y);
                open = true;
            }
        }

        private void LineTo(double dx, double dy)
        {
            EnsureOpen();
            x += dx;
            y += dy;
            path.LineTo((float)x, (float)y);
        }

        private void CurveTo(double dx1, double dy1, double dx2, double dy2, double dx3, double dy3)
        {
            EnsureOpen();
            var (x1, y1) = (x + dx1, y + dy1);
            var (x2, y2) = (x1 + dx2, y1 + dy2);
            (x, y) = (x2 + dx3, y2 + dy3);
            path.CubicTo((float)x1, (float)y1, (float)x2, (float)y2, (float)x, (float)y);
        }

        /// <summary>endchar の seac: 基の文字と、(adx, ady) だけずらしたアクセントを重ねる（StandardEncoding のコードで引く）。</summary>
        private void Seac(double adx, double ady, int bchar, int achar)
        {
            Close();
            if (standardGlyph?.Invoke(bchar & 0xFF) is { } baseGlyph)
            {
                path.AddPath(baseGlyph.Path);
            }

            if (standardGlyph?.Invoke(achar & 0xFF) is { } accentGlyph)
            {
                accent = new SKPath(accentGlyph.Path);
                accent.Transform(SKMatrix.CreateTranslation((float)adx, (float)ady));
            }
        }
    }
}
