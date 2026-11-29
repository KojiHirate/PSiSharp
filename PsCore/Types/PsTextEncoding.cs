namespace PsCore.Types;

/// <summary>
/// フォントが文字列のバイト列をどう文字に解釈するか（PostScript の Type 0 フォントの CMap に相当）。
/// 文字列自体は常にバイト列のまま保持し、<c>show</c> / <c>stringwidth</c> の時点でこの規則で文字に変換する。
/// </summary>
public enum PsTextEncoding
{
    /// <summary>1 バイト = 1 文字（欧文フォント。StandardEncoding の近似）。</summary>
    Latin1,

    /// <summary>Shift_JIS（CMap: <c>RKSJ-H</c>, <c>90ms-RKSJ-H</c> など）。</summary>
    ShiftJis,

    /// <summary>EUC-JP（CMap: <c>EUC-H</c>）。</summary>
    EucJp,

    /// <summary>JIS X 0208 の 2 バイトコードそのもの（CMap: <c>H</c> / <c>V</c>。エスケープシーケンスなし）。</summary>
    Jis,

    /// <summary>UTF-8（CMap: <c>UniJIS-UTF8-H</c>）。</summary>
    Utf8,

    /// <summary>UTF-16 ビッグエンディアン（CMap: <c>UniJIS-UTF16-H</c>, <c>UniJIS-UCS2-H</c>）。</summary>
    Utf16BE,

    /// <summary>UTF-32 ビッグエンディアン（CMap: <c>UniJIS-UTF32-H</c>）。</summary>
    Utf32BE,
}
