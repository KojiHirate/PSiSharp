using System.Buffers.Binary;
using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Operators;

/// <summary>
/// 二進の書き出し（PLRM 3.14.6）: setobjectformat currentobjectformat printobject writeobject。
/// <para>
/// オブジェクトの形式（<c>setobjectformat</c>）: 0 = 使わない（既定。printobject / writeobject は undefined。Ghostscript と同じ）、
/// 1 = 上位バイトが先・IEEE の実数、2 = 下位バイトが先・IEEE、3 = 上位バイトが先・処理系の実数、4 = 下位バイトが先・処理系の実数
/// （処理系の実数も IEEE で書く）。
/// </para>
/// <para>
/// <c>printobject</c> / <c>writeobject</c> はオブジェクト 1 つを最上位の並びに持つバイナリオブジェクト列を書く（Ghostscript の書き方: 見出しの種類 = 127 + 形式、
/// 最上位のオブジェクトの 2 バイト目に付け札、配列は幅優先で並べ、文字列と名前の文字はその後ろ）。書けるのは null・整数・実数・名前・真偽値・
/// 文字列・配列・mark だけ（ほかは typecheck）。オブジェクトの数が 65536 を超えれば（自分を含む配列など）limitcheck。
/// </para>
/// </summary>
public static class BinaryOps
{
    private const int MaxObjects = 65536;

    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("setobjectformat", 1, SetObjectFormat);
        interp.RegisterOperator("currentobjectformat", 0, i => i.Operands.Push(i.ObjectFormat));
        interp.RegisterOperator("printobject", 2, PrintObject);
        interp.RegisterOperator("writeobject", 3, WriteObject);
    }

    private static void SetObjectFormat(PsInterpreter i)
    {
        var format = i.Operands.Peek<PsInt>().Value;
        if (format is < 0 or > 4)
        {
            throw PsException.RangeCheck("the object format must be 0 to 4");
        }

        i.Operands.Pop();
        i.ObjectFormat = format;
    }

    /// <summary><c>obj tag printobject</c>: 標準出力に書く。</summary>
    private static void PrintObject(PsInterpreter i)
    {
        var bytes = Encode(i, i.Operands.Peek(1), i.Operands.Peek(0));
        i.Operands.Discard(2);
        i.Output.Write(System.Text.Encoding.Latin1.GetString(bytes));   // バイト列をそのまま（1 バイト = 1 文字）
    }

    /// <summary><c>file obj tag writeobject</c></summary>
    private static void WriteObject(PsInterpreter i)
    {
        var output = i.Operands.Peek<PsFile>(2).Output;
        var bytes = Encode(i, i.Operands.Peek(1), i.Operands.Peek(0));
        i.Operands.Discard(3);
        output.Write(bytes);
    }

    /// <summary>オブジェクトと付け札を検査してバイナリオブジェクト列にする（オペランドはまだ取り除かない）。</summary>
    private static byte[] Encode(PsInterpreter i, PsObject obj, PsObject tagObject)
    {
        var tag = tagObject is PsInt t ? t.Value : throw PsException.TypeCheck("the tag must be an integer");
        if (tag is < 0 or > 255)
        {
            throw PsException.RangeCheck("the tag must be 0 to 255");
        }

        if (i.ObjectFormat == 0)
        {
            throw new PsException("undefined", detail: "binary object output is disabled (use setobjectformat)");
        }

        return Encode(obj, tag, i.ObjectFormat);
    }

    /// <summary>バイナリオブジェクト列を作る（最上位の並びはオブジェクト 1 つ）。</summary>
    internal static byte[] Encode(PsObject obj, int tag, int format)
    {
        var low = format is 2 or 4;

        // 幅優先でオブジェクトを並べる（配列の要素は配列ごとに連続した位置）
        var slots = new List<PsObject> { obj };
        var firstChild = new Dictionary<int, int>();
        for (var k = 0; k < slots.Count; k++)
        {
            Check(slots[k]);
            if (slots[k] is PsArray array)
            {
                firstChild[k] = slots.Count;
                if (slots.Count + array.Length > MaxObjects)
                {
                    throw new PsException("limitcheck", detail: "too many objects to write (a self-referencing array?)");
                }

                slots.AddRange(array.Items);
            }
        }

        // 文字列と名前の文字（オブジェクトの並びの後ろ）
        var text = new List<byte>();
        var textOffset = new Dictionary<int, int>();
        for (var k = 0; k < slots.Count; k++)
        {
            var bytes = slots[k] switch
            {
                PsString s => s.ToArray(),
                PsName n => System.Text.Encoding.Latin1.GetBytes(n.Name),
                _ => null,
            };
            if (bytes is not null)
            {
                textOffset[k] = slots.Count * 8 + text.Count;
                text.AddRange(bytes);
            }
        }

        var bodyLength = slots.Count * 8 + text.Count;
        var shortHeader = bodyLength + 4 <= 0xFFFF;
        var header = shortHeader ? 4 : 8;
        var result = new byte[header + bodyLength];
        result[0] = (byte)(127 + format);
        if (shortHeader)
        {
            result[1] = 1;
            Write16(result.AsSpan(2), header + bodyLength, low);
        }
        else
        {
            result[1] = 0;
            Write16(result.AsSpan(2), 1, low);
            Write32(result.AsSpan(4), header + bodyLength, low);
        }

        for (var k = 0; k < slots.Count; k++)
        {
            var entry = result.AsSpan(header + k * 8, 8);
            var o = slots[k];
            var (type, length, value) = o switch
            {
                PsNull => (0, 0, 0),
                PsInt n => (1, 0, n.Value),
                PsReal r => (2, 0, BitConverter.SingleToInt32Bits((float)r.Value)),
                PsName n => (3, System.Text.Encoding.Latin1.GetByteCount(n.Name), textOffset[k]),
                PsBool b => (4, 0, b.Value ? 1 : 0),
                PsString s => (5, s.Length, textOffset[k]),
                PsArray a => (9, a.Length, firstChild[k] * 8),
                _ => (10, 0, 0),   // mark（Check で型は確かめてある）
            };
            entry[0] = (byte)(type | (o.IsExecutable && o is not PsNull ? 0x80 : 0));
            entry[1] = (byte)(k == 0 ? tag : 0);
            Write16(entry[2..], length, low);
            Write32(entry[4..], value, low);
        }

        text.CopyTo(result, header + slots.Count * 8);
        return result;
    }

    private static void Check(PsObject obj)
    {
        if (obj is not (PsNull or PsInt or PsReal or PsName or PsBool or PsString or PsArray or PsMark))
        {
            throw PsException.TypeCheck($"a {obj.TypeName} cannot be written as a binary object");
        }

        if (obj is PsString { Length: > 0xFFFF } or PsArray { Length: > 0xFFFF })
        {
            throw new PsException("limitcheck", detail: "strings and arrays in a binary object sequence are limited to 65535 elements");
        }
    }

    private static void Write16(Span<byte> span, int value, bool low)
    {
        if (low)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(span, (ushort)value);
        }
        else
        {
            BinaryPrimitives.WriteUInt16BigEndian(span, (ushort)value);
        }
    }

    private static void Write32(Span<byte> span, int value, bool low)
    {
        if (low)
        {
            BinaryPrimitives.WriteInt32LittleEndian(span, value);
        }
        else
        {
            BinaryPrimitives.WriteInt32BigEndian(span, value);
        }
    }
}
