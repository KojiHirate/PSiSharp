using System.Collections.Concurrent;
using HarfBuzzSharp;
using SkiaSharp;
using Buffer = HarfBuzzSharp.Buffer;

namespace PsCore.Graphics;

/// <summary>
/// HarfBuzz で整形した縦書きの 1 行。座標はグリフ空間（1 em = 1、Y 上向き）で、最初の文字の縦書きの原点が (0, 0)。
/// </summary>
/// <param name="Glyphs">グリフ ID（<c>vert</c> による縦書き用字形への置き換え後）。</param>
/// <param name="Origins">各グリフの横書きの原点（Skia のグリフはここから描く）。</param>
/// <param name="Advance">ペンの縦方向の移動量の合計（下向きなので負）。</param>
public readonly record struct ShapedVerticalText(ushort[] Glyphs, SKPoint[] Origins, float Advance);

/// <summary>
/// HarfBuzz（OpenType の整形エンジン）による縦書きの整形。
/// <para>
/// 上→下方向（TTB）で整形すると、フォントの GSUB <c>vert</c> 機能で括弧・長音・句読点・小書きの仮名などが縦書き用の字形に置き換わり、
/// 字送りと文字の原点はフォントの縦書きメトリクス（<c>vmtx</c> / <c>VORG</c>）で決まる。
/// これは PostScript の CID フォントが W2 / DW2 と縦書き用 CID（<c>-V</c> CMap）で行うことに相当する。
/// </para>
/// <para>
/// 縦書きメトリクスや縦書き用字形を持たないフォントでは <see cref="TryGet"/> が null を返し、
/// 呼び出し側は規則ベースの <see cref="VerticalLayout"/>（PLRM 既定の DW2 = [880 −1000]）を使う。
/// </para>
/// </summary>
public sealed class VerticalShaper
{
    // フォントごとに 1 つ作って使い回す（FontResolver が SKTypeface をキャッシュしているので参照で引ける）
    private static readonly ConcurrentDictionary<SKTypeface, VerticalShaper?> Cache = new(ReferenceEqualityComparer.Instance);

    // vert のみ（-V CMap が縦書き用 CID に置き換えるのと同じ範囲）。vrt2 は欧文まで横倒しにするので使わない
    // （PostScript の -V CMap では半角の欧文は正立のまま）
    private static readonly Feature[] VerticalFeatures = [Feature.Parse("vert")];
    private static readonly Language Japanese = new("ja");

    private readonly Blob blob;
    private readonly Face face;
    private readonly Font font;
    private readonly float unitsPerEm;
    private readonly object gate = new();   // HarfBuzz のフォントオブジェクトを複数スレッドから同時に使わない

    private VerticalShaper(Blob blob, Face face, Font font, int unitsPerEm)
    {
        this.blob = blob;
        this.face = face;
        this.font = font;
        this.unitsPerEm = unitsPerEm;
    }

    /// <summary>このフォントで縦書きの整形ができればその整形器、できなければ null。</summary>
    public static VerticalShaper? TryGet(SKTypeface typeface) => Cache.GetOrAdd(typeface, Create);

    /// <summary>文字列を縦書きで整形する。</summary>
    public ShapedVerticalText Shape(string text)
    {
        lock (gate)
        {
            using var buffer = CreateBuffer(text, Direction.TopToBottom);
            font.Shape(buffer, VerticalFeatures);

            var infos = buffer.GlyphInfos;
            var positions = buffer.GlyphPositions;
            var glyphs = new ushort[infos.Length];
            var origins = new SKPoint[infos.Length];
            int penX = 0, penY = 0;
            for (var k = 0; k < infos.Length; k++)
            {
                glyphs[k] = (ushort)infos[k].Codepoint;
                // HarfBuzz の縦書きの出力は「縦書きの原点にあるペン + オフセット = 横書きの原点」
                origins[k] = new SKPoint((penX + positions[k].XOffset) / unitsPerEm, (penY + positions[k].YOffset) / unitsPerEm);
                penX += positions[k].XAdvance;
                penY += positions[k].YAdvance;
            }

            return new ShapedVerticalText(glyphs, origins, penY / unitsPerEm);
        }
    }

    private static VerticalShaper? Create(SKTypeface typeface)
    {
        if (!HasTable(typeface, "vmtx"))
        {
            return null;
        }

        using var asset = typeface.OpenStream(out var faceIndex);
        if (asset is null || asset.Length <= 0)
        {
            return null;
        }

        var blob = CreateBlob(asset);
        if (blob is null)
        {
            return null;
        }

        var face = new Face(blob, faceIndex);
        var font = new Font(face);
        font.SetFunctionsOpenType();
        var unitsPerEm = typeface.UnitsPerEm > 0 ? typeface.UnitsPerEm : face.UnitsPerEm;
        font.SetScale(unitsPerEm, unitsPerEm);

        var shaper = new VerticalShaper(blob, face, font, unitsPerEm);
        if (shaper.HasVerticalAlternates())
        {
            return shaper;
        }

        font.Dispose();
        face.Dispose();
        blob.Dispose();
        return null;
    }

    /// <summary>
    /// フォントのデータを GC が動かさないメモリ（アンマネージド）に複製して HarfBuzz の Blob にする。HarfBuzz が使い終わったら解放する。
    /// <para>
    /// <c>Blob.FromStream</c> は使わない: マネージドの配列を固定せずにそのアドレスを HarfBuzz に渡すので、メモリが逼迫して
    /// GC が大きなオブジェクトのヒープまで詰め直すと配列が動き、HarfBuzz が壊れたデータ（縦書きの字送りが 0 など）を読む。
    /// </para>
    /// </summary>
    private static Blob? CreateBlob(SKStreamAsset asset)
    {
        var length = asset.Length;
        var memory = System.Runtime.InteropServices.Marshal.AllocHGlobal(length);
        var total = 0;
        var chunk = new byte[64 * 1024];
        while (total < length)
        {
            // Read は要求より少なく返すことがあるので、終わりまで繰り返す
            var read = asset.Read(chunk, Math.Min(chunk.Length, length - total));
            if (read <= 0)
            {
                System.Runtime.InteropServices.Marshal.FreeHGlobal(memory);
                return null;
            }

            System.Runtime.InteropServices.Marshal.Copy(chunk, 0, memory + total, read);
            total += read;
        }

        return new Blob(memory, length, MemoryMode.ReadOnly, () => System.Runtime.InteropServices.Marshal.FreeHGlobal(memory));
    }
    /// <summary>縦書き用字形（GSUB vert）を持つか: 縦書きと横書きで記号のグリフが変わるかで判定する。</summary>
    private bool HasVerticalAlternates()
    {
        const string probe = "ー「」、";
        lock (gate)
        {
            using var vertical = CreateBuffer(probe, Direction.TopToBottom);
            font.Shape(vertical, VerticalFeatures);
            using var horizontal = CreateBuffer(probe, Direction.LeftToRight);
            font.Shape(horizontal);

            var v = vertical.GlyphInfos;
            var h = horizontal.GlyphInfos;
            return v.Length == h.Length && Enumerable.Range(0, v.Length).Any(k => v[k].Codepoint != h[k].Codepoint);
        }
    }

    private static Buffer CreateBuffer(string text, Direction direction)
    {
        var buffer = new Buffer();
        buffer.AddUtf16(text);
        buffer.GuessSegmentProperties();
        buffer.Direction = direction;
        buffer.Language = Japanese;
        return buffer;
    }

    private static bool HasTable(SKTypeface typeface, string tag)
    {
        var value = (uint)(tag[0] << 24 | tag[1] << 16 | tag[2] << 8 | tag[3]);
        return typeface.GetTableTags().Contains(value);
    }
}
