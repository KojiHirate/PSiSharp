using SkiaSharp;

namespace PsCore.Graphics;

/// <summary>
/// ImageType 3（ステンシルマスク付きの画像）: マスクで塗らない画素を透明にした 1 枚のビットマップにする（PNG・SVG・PDF で同じように描ける）。
/// <para>
/// マスクの値（/Decode を通した値）が 0 の所を塗り、1 の所は塗らない（<c>imagemask</c> と同じ極性。Decode [0 1] ではサンプル 0 が塗る。
/// /MaskDict に /Decode が無いときは Ghostscript と同じく [1 0]＝サンプル 1 が塗る）。
/// 画像とマスクは大きさが違ってよい。マスクは画像の /ImageMatrix を大きさの比で縮めた位置に置く（/MaskDict の /ImageMatrix は使わない。
/// Ghostscript と同じ）。細かい方に合わせた格子（幅・高さはそれぞれ大きい方）で、画素の中心が画像・マスクのどの画素に当たるかを調べて合成する。
/// </para>
/// <para>データの並び（/InterleaveType）:</para>
/// <list type="bullet">
/// <item>1: 1 つのデータソースで、画素ごとにマスクのサンプルが色の成分の前に来る（マスクの大きさとビット数は画像と同じ）。</item>
/// <item>2: 1 つのデータソースで、行のまとまりごと（マスクの方が高ければマスク n 行のあとに画像 1 行、低ければマスク 1 行のあとに画像 n 行）。</item>
/// <item>3: マスクと画像が別のデータソース。</item>
/// </list>
/// </summary>
public static class MaskedImage
{
    /// <summary>
    /// InterleaveType 1 のデータを、マスク（1 成分）と画像（<paramref name="image"/> の成分）の別々のデータに分ける。
    /// </summary>
    public static (byte[] Mask, byte[] Image) SplitBySample(byte[] data, ImageSpec image)
    {
        var bits = image.BitsPerComponent;
        var perPixel = image.Components + 1;
        var rowBytes = (image.Width * perPixel * bits + 7) / 8;
        var maskRowBytes = (image.Width * bits + 7) / 8;
        var mask = new byte[maskRowBytes * image.Height];
        var pixels = new byte[image.RowBytesPerSource * image.Height];
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var source = y * rowBytes * 8 + x * perPixel * bits;
                CopyBits(data, source, mask, y * maskRowBytes * 8 + x * bits, bits);
                CopyBits(data, source + bits, pixels, y * image.RowBytesPerSource * 8 + x * image.Components * bits, image.Components * bits);
            }
        }

        return (mask, pixels);
    }

    /// <summary>InterleaveType 2 のデータを、マスクと画像の別々のデータに分ける（行のまとまりごとに並んでいる）。</summary>
    public static (byte[] Mask, byte[] Image) SplitByRow(byte[] data, ImageSpec image, ImageSpec mask)
    {
        var maskOut = new byte[mask.BytesPerSource];
        var imageOut = new byte[image.BytesPerSource];
        var position = 0;
        var (maskRow, imageRow) = (0, 0);

        void Take(byte[] target, int row, int rowBytes)
        {
            var count = Math.Max(0, Math.Min(rowBytes, data.Length - position));
            Array.Copy(data, position, target, row * rowBytes, count);
            position += rowBytes;
        }

        if (mask.Height >= image.Height)
        {
            var ratio = mask.Height / image.Height;
            for (var y = 0; y < image.Height; y++)
            {
                for (var k = 0; k < ratio; k++)
                {
                    Take(maskOut, maskRow++, mask.RowBytesPerSource);
                }

                Take(imageOut, imageRow++, image.RowBytesPerSource);
            }
        }
        else
        {
            var ratio = image.Height / mask.Height;
            for (var y = 0; y < mask.Height; y++)
            {
                Take(maskOut, maskRow++, mask.RowBytesPerSource);
                for (var k = 0; k < ratio; k++)
                {
                    Take(imageOut, imageRow++, image.RowBytesPerSource);
                }
            }
        }

        return (maskOut, imageOut);
    }

    /// <summary>
    /// 画像とマスクを合成したビットマップと、その /ImageMatrix に当たる行列（ユーザー空間 → ビットマップの画素）。
    /// </summary>
    public static (SKBitmap Bitmap, SKMatrix ImageMatrix) Compose(
        ImageSpec image, IReadOnlyList<byte[]> imageData, ImageSpec mask, byte[] maskData)
    {
        var colors = image.CreatePixels(imageData, SKColors.Transparent);
        var width = Math.Max(image.Width, mask.Width);
        var height = Math.Max(image.Height, mask.Height);
        var (sx, sy) = ((double)width / image.Width, (double)height / image.Height);

        // 画像の空間 → マスクの空間: マスクは画像の /ImageMatrix を大きさの比で縮めたもので置く（/MaskDict の /ImageMatrix は使わない。
        // Ghostscript と同じ。画像を上下反転して置けばマスクも同じ向きになる）
        var imageToMask = SKMatrix.CreateScale((float)mask.Width / image.Width, (float)mask.Height / image.Height);
        byte[][] maskSources = [maskData];

        var pixels = new SKColor[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                // 合成した格子の画素の中心 → 画像の空間の点
                var px = (x + 0.5) / sx;
                var py = (y + 0.5) / sy;
                var at = imageToMask.MapPoint((float)px, (float)py);
                var mx = Math.Clamp((int)Math.Floor(at.X), 0, mask.Width - 1);
                var my = Math.Clamp((int)Math.Floor(at.Y), 0, mask.Height - 1);
                if (mask.DecodedSample(maskSources, mx, my, 0) >= 0.5)
                {
                    continue;   // マスクの値 1 は塗らない（透明のまま）
                }

                var ix = Math.Min((int)px, image.Width - 1);
                var iy = Math.Min((int)py, image.Height - 1);
                pixels[y * width + x] = colors[iy * image.Width + ix];
            }
        }

        var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul) { Pixels = pixels };
        // ビットマップの画素 = 画像の空間 × (sx, sy)
        return (bitmap, SKMatrix.CreateScale((float)sx, (float)sy).PreConcat(image.ImageMatrix));
    }

    private static void CopyBits(byte[] source, int sourceBit, byte[] target, int targetBit, int count)
    {
        for (var k = 0; k < count; k++)
        {
            var s = sourceBit + k;
            var set = s / 8 < source.Length && (source[s / 8] & (0x80 >> (s % 8))) != 0;
            var t = targetBit + k;
            if (set)
            {
                target[t / 8] |= (byte)(0x80 >> (t % 8));
            }
        }
    }
}
