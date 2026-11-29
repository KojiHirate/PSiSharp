using System.Text;
using PsCore.Engine;

namespace PsCore.Types;

/// <summary>
/// 文字列オブジェクト（固定長の可変バイト列）。
/// <para>
/// 実体は共有バッファの一部（オフセット + 長さ）で表す。<c>getinterval</c> / <c>search</c> / <c>token</c> などが返す部分文字列は
/// 元の文字列とバッファを共有し、一方への <c>put</c> はもう一方からも見える（PostScript の composite object のセマンティクス）。
/// 等価性（record の既定）は「同じバッファの同じ範囲か」で判定される。内容の比較は <see cref="PsKeyComparer"/> を使う。
/// </para>
/// <para>
/// PLRM どおり、文字列の内容は save / restore で戻らない（<see cref="Tag"/> は invalidrestore の判定にだけ使う）。
/// </para>
/// </summary>
public sealed record PsString : PsObject
{
    private readonly byte[] buffer;
    private readonly int offset;
    private readonly VmTag? tag;

    public PsString(byte[] data)
        : this(data, 0, data.Length, VirtualMemory.NewTagForCurrent())
    {
    }

    private PsString(byte[] buffer, int offset, int length, VmTag? tag)
    {
        this.buffer = buffer;
        this.offset = offset;
        this.tag = tag;
        Length = length;
    }

    /// <summary>VM の情報（インタプリタの外で作られた文字列は null）。部分文字列は元の文字列と同じタグを持つ。</summary>
    public VmTag? Tag => tag;

    /// <summary>テキストから文字列を作る（<see cref="EncodeText"/> の規則でバイト列にする）。</summary>
    public static PsString FromText(string text) => new(EncodeText(text));

    /// <summary>
    /// テキストを PostScript 文字列のバイト列にする。U+00FF 以下は 1 バイト（Latin-1）、それを超える文字は UTF-8。
    /// Latin-1 で読み込んだソース（PsCli）はすべて U+00FF 以下なので、元ファイルのバイト列（Shift_JIS 等）がそのまま保たれる。
    /// C# の文字列で直接書いた日本語は UTF-8 になるので、<c>-UniJIS-UTF8-H</c> のフォントで表示できる。
    /// </summary>
    public static byte[] EncodeText(string text)
    {
        var bytes = new List<byte>(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            AppendText(bytes, rune);
        }

        return [.. bytes];
    }

    /// <summary><see cref="EncodeText"/> の 1 文字分。</summary>
    public static void AppendText(List<byte> output, Rune rune)
    {
        if (rune.Value <= 0xFF)
        {
            output.Add((byte)rune.Value);
            return;
        }

        Span<byte> utf8 = stackalloc byte[4];
        var length = rune.EncodeToUtf8(utf8);
        for (var k = 0; k < length; k++)
        {
            output.Add(utf8[k]);
        }
    }

    public int Length { get; }

    /// <summary>この文字列が指すバイト列（共有バッファへのビュー）。</summary>
    public Span<byte> AsSpan() => buffer.AsSpan(offset, Length);

    public byte this[int index]
    {
        get => AsSpan()[index];
        set => AsSpan()[index] = value;
    }

    /// <summary>バッファを共有する部分文字列（<c>getinterval</c> 相当）。実行属性は引き継ぐ。</summary>
    public PsString Substring(int start, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start + count, Length);
        return new PsString(buffer, offset + start, count, tag) { IsExecutable = IsExecutable };
    }

    /// <summary>内容のコピー。</summary>
    public byte[] ToArray() => AsSpan().ToArray();

    /// <summary>バイト列を Latin-1 として解釈したテキスト。</summary>
    public string Text => Encoding.Latin1.GetString(AsSpan());

    public override string TypeName => "stringtype";
    public override string ToString() => "(" + Text + ")";
}
