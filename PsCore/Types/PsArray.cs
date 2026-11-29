using PsCore.Engine;

namespace PsCore.Types;

/// <summary>
/// 配列オブジェクト。<c>IsExecutable = true</c> のものはプロシージャ <c>{ ... }</c> を表す。
/// <para>
/// 実体は共有バッファの一部（オフセット + 長さ）で表す。<c>getinterval</c> や <c>copy</c> が返す部分配列は
/// 元の配列とバッファを共有する。等価性（record の既定）は「同じバッファの同じ範囲か」で判定される。
/// </para>
/// <para>
/// 内容の変更は必ずインデクサか <see cref="SetRange"/> で行うこと（save / restore のために変更前の内容を記録する）。
/// </para>
/// </summary>
public sealed record PsArray : PsObject
{
    private readonly PsObject[] buffer;
    private readonly int offset;
    private readonly VmTag? tag;

    public PsArray(PsObject[] items)
        : this(items, 0, items.Length, VirtualMemory.NewTagForCurrent())
    {
    }

    private PsArray(PsObject[] buffer, int offset, int length, VmTag? tag)
    {
        this.buffer = buffer;
        this.offset = offset;
        this.tag = tag;
        Length = length;
    }

    public static PsArray Procedure(params PsObject[] items) => new(items) { IsExecutable = true };

    public int Length { get; }

    /// <summary>VM の情報（インタプリタの外で作られた配列は null）。部分配列は元の配列と同じタグを持つ。</summary>
    public VmTag? Tag => tag;

    /// <summary>この配列の要素（読み取り専用。書き換えはインデクサか <see cref="SetRange"/>）。</summary>
    public IReadOnlyList<PsObject> Items => new ArraySegment<PsObject>(buffer, offset, Length);

    /// <summary>この配列の要素（読み取り専用）。</summary>
    public ReadOnlySpan<PsObject> AsSpan() => buffer.AsSpan(offset, Length);

    public PsObject this[int index]
    {
        get => buffer[offset + CheckIndex(index)];
        set
        {
            var k = offset + CheckIndex(index);
            BeforeWrite();
            buffer[k] = value;
        }
    }

    /// <summary>
    /// <paramref name="index"/> から <paramref name="values"/> を書き込む（<c>putinterval</c> / <c>astore</c> / <c>copy</c>）。
    /// 同じバッファ内の重なったコピーでも正しく書き込む。
    /// </summary>
    public void SetRange(int index, ReadOnlySpan<PsObject> values)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index + values.Length, Length);
        BeforeWrite();
        values.CopyTo(buffer.AsSpan(offset + index, values.Length));
    }

    /// <summary>バッファを共有する部分配列（<c>getinterval</c> 相当）。実行属性は引き継ぐ。</summary>
    public PsArray Subarray(int start, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start + count, Length);
        return new PsArray(buffer, offset + start, count, tag) { IsExecutable = IsExecutable };
    }

    public override string TypeName => "arraytype";

    public override string ToString()
    {
        var body = string.Join(" ", Items.Select(i => i.ToString()));
        return IsExecutable ? "{" + body + "}" : "[" + body + "]";
    }

    // save 中なら変更前のバッファ全体を記録し、restore で戻せるようにする（部分配列は同じバッファを共有する）
    private void BeforeWrite() => tag?.BeforeWrite(() =>
    {
        var snapshot = (PsObject[])buffer.Clone();
        return () => snapshot.CopyTo(buffer, 0);
    });

    private int CheckIndex(int index) =>
        (uint)index < (uint)Length ? index : throw new ArgumentOutOfRangeException(nameof(index));
}
