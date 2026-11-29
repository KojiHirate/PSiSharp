using PsCore.Graphics;

namespace PsCore.Types;

/// <summary>
/// <c>makepattern</c> が作るパターン辞書の <c>/Implementation</c> の値（実装依存のオブジェクト）。
/// 描画に必要な情報（パターン空間・記録したセル・シェーディング）を持つ。
/// </summary>
public sealed record PsPattern(Pattern Pattern) : PsObject
{
    public override string TypeName => "patterntype";
    public override string ToString() => "-pattern-";
}
