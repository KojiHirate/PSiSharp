using System.Text;
using System.Text.RegularExpressions;
using SkiaSharp;

namespace PsCore.Graphics;

/// <summary>
/// PDF の出力（Skia の <see cref="SKDocument.CreatePdf(Stream, SKDocumentPdfMetadata)"/>）。ベクターモードの描画先
/// （<see cref="SkiaRenderer.CreateVector"/>）が記録したページを、1 ページずつ PDF のページとして書き足す（ベクターのまま）。
/// ページの大きさは pt（PDF の 1 単位 = 1 pt）。<see cref="Close"/> で PDF を書き終えて出力先に書く。
/// <para>
/// SkiaSharp は作成日時の時差を誤って書く（日本時間 +09'00' が -15'00' になる）ので、書き終えた PDF の作成日時・更新日時の
/// 時差の部分（いつも 7 文字）を正しい値に置き換える（長さが変わらないので PDF の位置の表は壊れない）。そのために PDF はいったんメモリに作る。
/// </para>
/// </summary>
public sealed partial class PdfWriter : IDisposable
{
    private readonly Stream output;
    private readonly MemoryStream buffer = new();
    private readonly SKDocument document;
    private readonly DateTime created = DateTime.Now;
    private bool closed;

    /// <param name="output">書き込み先（<see cref="Close"/> / <see cref="Dispose"/> で閉じる）。</param>
    /// <param name="title">文書の題名（DSC の %%Title など。無ければ null）。</param>
    /// <param name="author">作成者（DSC の %%For など。無ければ null）。</param>
    public PdfWriter(Stream output, string? title = null, string? author = null)
    {
        this.output = output;
        var metadata = new SKDocumentPdfMetadata
        {
            Creator = "PSiSharp",
            Producer = "PSiSharp (SkiaSharp)",
            Title = title ?? "",
            Author = author ?? "",
            Creation = created,
            Modified = created,
        };
        document = SKDocument.CreatePdf(buffer, metadata)
                   ?? throw new InvalidOperationException("SkiaSharp could not create a PDF document");
    }

    /// <summary>書いたページの数。</summary>
    public int PageCount { get; private set; }

    /// <summary>描画先の現在のページを 1 ページとして書き足す（描画先の内容はそのまま）。</summary>
    public void AddPage(SkiaRenderer renderer, PageRotation rotation = PageRotation.None)
    {
        ObjectDisposedException.ThrowIf(closed, this);
        renderer.WritePdfPage(document, rotation);
        PageCount++;
    }

    /// <summary>PDF を書き終えて出力先に書き、閉じる。</summary>
    public void Close()
    {
        if (closed)
        {
            return;
        }

        closed = true;
        try
        {
            document.Close();
            var bytes = PdfFontOptimizer.Optimize(buffer.ToArray());   // 文字のまま書いたときの埋め込みフォントを使った字だけに
            FixDateOffsets(bytes, TimeZoneInfo.Local.GetUtcOffset(created));
            output.Write(bytes);
        }
        finally
        {
            document.Dispose();
            buffer.Dispose();
            output.Dispose();
        }
    }

    public void Dispose() => Close();

    /// <summary>
    /// 作成日時・更新日時（<c>/CreationDate (D:YYYYMMDDHHmmSS±HH'mm')</c>）の時差を <paramref name="offset"/> にする（同じ 7 文字）。
    /// </summary>
    internal static void FixDateOffsets(byte[] pdf, TimeSpan offset)
    {
        var sign = offset < TimeSpan.Zero ? '-' : '+';
        var abs = offset.Duration();
        var zone = Encoding.ASCII.GetBytes($"{sign}{abs.Hours:00}'{abs.Minutes:00}'");
        var text = Encoding.Latin1.GetString(pdf);
        foreach (Match match in DatePattern().Matches(text))
        {
            zone.CopyTo(pdf, match.Groups["zone"].Index);
        }
    }

    [GeneratedRegex(@"/(?:CreationDate|ModDate)\s*\(D:\d{14}(?<zone>[+\-]\d{2}'\d{2}')\)")]
    private static partial Regex DatePattern();
}
