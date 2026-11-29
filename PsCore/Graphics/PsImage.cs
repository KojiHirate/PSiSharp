using PsCore.Engine;
using SkiaSharp;

namespace PsCore.Graphics;

/// <summary>
/// 画像の仕様（<c>image</c> / <c>colorimage</c> / <c>imagemask</c> のオペランドや画像辞書から作る）。
/// </summary>
/// <param name="Width">幅（サンプル数）。</param>
/// <param name="Height">高さ（行数）。</param>
/// <param name="BitsPerComponent">1 成分あたりのビット数（1, 2, 4, 8, 12）。</param>
/// <param name="Components">色成分の数（1 = グレー、3 = RGB、4 = CMYK。マスクは 1）。</param>
/// <param name="Decode">サンプル値（0..2^bits−1）を成分の値に対応付ける [min0 max0 min1 max1 ...]。</param>
/// <param name="ImageMatrix">ユーザー空間 → 画像空間の行列（PLRM）。画像空間はサンプル 1 つが 1 単位、行は y の正方向。</param>
/// <param name="MultipleSources">成分ごとに別のデータソースから読むか（false なら成分が交互に並ぶ 1 つのデータ）。</param>
/// <param name="Interpolate">拡大時に補間するか（既定は補間しない＝最近傍）。</param>
/// <param name="IsMask">ステンシルマスク（<c>imagemask</c>）か。デコード後の値が 0 のサンプルを現在の色で塗る。</param>
public sealed record ImageSpec(
    int Width,
    int Height,
    int BitsPerComponent,
    int Components,
    double[] Decode,
    SKMatrix ImageMatrix,
    bool MultipleSources,
    bool Interpolate,
    bool IsMask)
{
    /// <summary>色空間（画像辞書の形式で現在の色空間を使う場合。null なら成分数の同じ装置色空間）。</summary>
    public ColorSpace? Space { get; init; }

    /// <summary>
    /// ImageType 4 の /MaskColor を範囲にしたもの [min0 max0 min1 max1 ...]（サンプルの生の値。全成分が範囲内の画素は塗らない）。
    /// null なら色で透明にしない。
    /// </summary>
    public int[]? MaskColor { get; init; }

    /// <summary>データソースの数。</summary>
    public int SourceCount => MultipleSources ? Components : 1;

    /// <summary>1 つのデータソースから読む 1 行のバイト数（各行はバイト境界から始まる）。</summary>
    public int RowBytesPerSource => (Width * (MultipleSources ? 1 : Components) * BitsPerComponent + 7) / 8;

    /// <summary>1 つのデータソースから読む総バイト数。</summary>
    public int BytesPerSource => RowBytesPerSource * Height;

    /// <summary>成分ごとの既定の Decode（[0 1] の繰り返し。マスクの極性は呼び出し側で決める）。</summary>
    public static double[] DefaultDecode(int components) =>
        Enumerable.Range(0, components).SelectMany(_ => new[] { 0.0, 1.0 }).ToArray();

    /// <summary>仕様の検査。不正なら rangecheck / undefinedresult。</summary>
    public void Validate()
    {
        if (Width <= 0 || Height <= 0)
        {
            throw PsException.RangeCheck("image width and height must be positive");
        }

        if (BitsPerComponent is not (1 or 2 or 4 or 8 or 12))
        {
            throw PsException.RangeCheck($"unsupported BitsPerComponent {BitsPerComponent} (1, 2, 4, 8, 12)");
        }

        if (IsMask && BitsPerComponent != 1)
        {
            throw PsException.RangeCheck("imagemask requires 1 bit per sample");
        }

        if (Space is null ? Components is not (1 or 3 or 4) : Components != Space.Components)
        {
            throw PsException.RangeCheck($"unsupported number of color components {Components} (1, 3, 4)");
        }

        if (Decode.Length != Components * 2)
        {
            throw PsException.RangeCheck("Decode must have 2 entries per color component");
        }

        if (!ImageMatrix.TryInvert(out _))
        {
            throw PsException.UndefinedResult();
        }
    }

    /// <summary>
    /// データ（ソースごとのバイト列）をビットマップにする。足りないデータはサンプル値 0 とみなす。
    /// マスクは塗る画素を <paramref name="maskColor"/>、塗らない画素を透明にする。
    /// </summary>
    public SKBitmap CreateBitmap(IReadOnlyList<byte[]> sources, SKColor maskColor)
    {
        var bitmap = new SKBitmap(Width, Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        bitmap.Pixels = CreatePixels(sources, maskColor);
        return bitmap;
    }

    /// <summary>画素の色（行ごと、上の行から。<see cref="CreateBitmap"/> と同じ規則）。</summary>
    public SKColor[] CreatePixels(IReadOnlyList<byte[]> sources, SKColor maskColor)
    {
        var pixels = new SKColor[Width * Height];
        var maxValue = (1 << BitsPerComponent) - 1;
        Span<double> values = stackalloc double[Components];
        var masked = MaskColor;

        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                for (var c = 0; c < Components; c++)
                {
                    // 成分が交互に並ぶ場合は 1 行の中で (x * 成分数 + c) 番目のサンプル、別ソースなら x 番目
                    var (data, sampleIndex) = MultipleSources ? (sources[c], x) : (sources[0], x * Components + c);
                    var raw = ReadSample(data, y * RowBytesPerSource, sampleIndex);
                    values[c] = Decode[c * 2] + raw * (Decode[c * 2 + 1] - Decode[c * 2]) / maxValue;
                    if (masked is not null && (raw < masked[c * 2] || raw > masked[c * 2 + 1]))
                    {
                        masked = null;   // この画素は範囲の外の成分がある
                    }
                }

                var keyed = masked is not null;
                masked = MaskColor;
                pixels[y * Width + x] = keyed
                    ? SKColors.Transparent
                    : IsMask
                    ? values[0] < 0.5 ? maskColor : SKColors.Transparent
                    : ToColor(values);
            }
        }

        return pixels;
    }

    /// <summary>1 成分のサンプルを Decode で値にしたもの（ImageType 3 のマスクの判定に使う）。</summary>
    public double DecodedSample(IReadOnlyList<byte[]> sources, int x, int y, int c)
    {
        var (data, sampleIndex) = MultipleSources ? (sources[c], x) : (sources[0], x * Components + c);
        var raw = ReadSample(data, y * RowBytesPerSource, sampleIndex);
        return Decode[c * 2] + raw * (Decode[c * 2 + 1] - Decode[c * 2]) / ((1 << BitsPerComponent) - 1);
    }

    private int ReadSample(byte[] data, int rowStart, int sampleIndex)
    {
        var bitOffset = sampleIndex * BitsPerComponent;
        var value = 0;
        for (var b = 0; b < BitsPerComponent; b++)
        {
            var bit = bitOffset + b;
            var index = rowStart + bit / 8;
            var set = index < data.Length && (data[index] & (0x80 >> (bit % 8))) != 0;
            value = (value << 1) | (set ? 1 : 0);
        }

        return value;
    }

    private SKColor ToColor(ReadOnlySpan<double> v) => Space?.ToColor(v) ?? Components switch
    {
        1 => Gray(v[0]),
        3 => new SKColor(ToByte(v[0]), ToByte(v[1]), ToByte(v[2])),
        // CMYK → RGB は setcmykcolor と同じ PLRM の単純変換
        _ => new SKColor(ToByte(1 - Math.Min(1, v[0] + v[3])), ToByte(1 - Math.Min(1, v[1] + v[3])), ToByte(1 - Math.Min(1, v[2] + v[3]))),
    };

    private static SKColor Gray(double g) => new(ToByte(g), ToByte(g), ToByte(g));

    private static byte ToByte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
}
