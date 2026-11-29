using System.Diagnostics.CodeAnalysis;
using PsCore.Lexer;
using PsCore.Types;

namespace PsCore.Engine;

/// <summary>
/// <c>eexec</c> で復号したプログラムを実行するフレーム。実行中はこれが <c>currentfile</c> になる（復号した中身の <c>RD</c> などが読む）。
/// 終わったら（ふつうは中の <c>currentfile closefile</c>）、元のソースの読み取り位置を、復号した部分の読み終えたところに対応する位置へ進める。
/// これで暗号化部分の後ろ（0 の並びと <c>cleartomark</c>）から元のソースの実行が続く。eexec が積んだ systemdict もここで取り除く。
/// </summary>
/// <param name="inner">復号したプログラム（先頭 4 バイトを除いたもの）の字句解析器。</param>
/// <param name="outer">元のソース（currentfile から読んだ場合）。null なら位置を戻さない。</param>
/// <param name="cipherOffsets">暗号化部分の各バイトの、元のソースでの位置（16 進なら最初の桁の位置）。</param>
/// <param name="cipherEnd">暗号化部分の終わりの、元のソースでの位置。</param>
public sealed class EexecFrame(PsLexer inner, PsLexer? outer, int[] cipherOffsets, int cipherEnd) : LexerFrame(inner)
{
    private PsInterpreter? interpreter;
    private bool finished;

    public override bool TryGetNext(PsInterpreter interp, [MaybeNullWhen(false)] out PsObject obj)
    {
        interpreter = interp;
        if (!finished && Lexer.TryReadObject(out obj))
        {
            return true;
        }

        Finish();
        obj = null;
        return false;
    }

    public override void Discard() => Finish();

    /// <summary>
    /// closefile の後にも暗号化された数バイトが残っているので、Type 1 フォントの決まった後書き（0 が 512 個並び、その後に cleartomark）の
    /// 始まりまで進める（実際のインタプリタは復号フィルタの先読みで同じように読み飛ばす）。近くに 0 の並びが無ければそのまま。
    /// </summary>
    internal static int SkipToTrailer(string source, int position)
    {
        const string zeros = "00000000000000000000000000000000";   // 32 個
        var limit = Math.Min(source.Length, position + 4096);
        var found = source.IndexOf(zeros, position, limit - position, StringComparison.Ordinal);
        return found >= 0 ? found : position;
    }

    private void Finish()
    {
        if (finished)
        {
            return;
        }

        finished = true;
        if (outer is not null)
        {
            // 復号した中身の位置 p は、暗号化部分の 4 + p バイト目（先頭 4 バイトは捨てている）
            var consumed = Lexer.ClosedAt ?? Lexer.Position;
            var index = 4 + consumed;
            var resume = index < cipherOffsets.Length ? cipherOffsets[index] : cipherEnd;
            outer.Seek(SkipToTrailer(outer.Source, resume));
        }

        // eexec が積んだ systemdict を取り除く（中のプログラムが begin / end を揃えていれば一番上にある）
        if (interpreter is { } i && i.Dictionaries.Count > 3 && i.Dictionaries.Current == i.Dictionaries.SystemDict)
        {
            i.Dictionaries.End();
        }
    }
}
