using PsCore.Types;

namespace PsCore.Lexer;

public enum PsTokenKind
{
    /// <summary>そのままオブジェクトになるトークン（数値・文字列・名前・<c>[</c> <c>]</c> <c>&lt;&lt;</c> <c>&gt;&gt;</c>）。</summary>
    Object,

    /// <summary><c>//name</c>。走査時に辞書スタックで解決される名前。<see cref="PsToken.Value"/> はリテラル名。</summary>
    ImmediateName,

    /// <summary><c>{</c></summary>
    ProcBegin,

    /// <summary><c>}</c></summary>
    ProcEnd,

    /// <summary>
    /// バイナリオブジェクト列（二進トークン 128〜131）。<see cref="PsToken.Value"/> は最上位の並びの実行可能配列で、
    /// ファイルから読んだときはその場で実行する（PLRM 3.14.6）。
    /// </summary>
    BinarySequence,
}

/// <param name="Kind">トークン種別。</param>
/// <param name="Value"><see cref="PsTokenKind.Object"/> と <see cref="PsTokenKind.ImmediateName"/> の場合の値。</param>
/// <param name="Position">ソース中の開始位置（0 始まりの文字オフセット）。</param>
public readonly record struct PsToken(PsTokenKind Kind, PsObject? Value, int Position);
