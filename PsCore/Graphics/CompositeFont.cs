using PsCore.Types;

namespace PsCore.Graphics;

/// <summary>
/// 合成フォント（Type 0、FMapType 9）の中身: 文字コード → CID の CMap と、子の CIDFont（/FDepVector。CMap の usefont で選ぶが、ふつうは 1 つ）。
/// <see cref="Dict"/> は Type 0 のフォント辞書（<c>get</c> などで読む辞書の元）。
/// </summary>
public sealed record CompositeFont(CMap CMap, IReadOnlyList<CidFont> Descendants, PsDict Dict);
