using PsCore.Engine;
using PsCore.Graphics;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Operators;

/// <summary>
/// 画像: image colorimage imagemask。
/// <list type="bullet">
/// <item><c>width height bits matrix datasrc image</c>（グレー）と、Level 2 の画像辞書の形式
/// （<c>/ImageType 1 /Width /Height /BitsPerComponent /Decode /ImageMatrix /DataSource</c>、任意で <c>/MultipleDataSources</c> <c>/Interpolate</c>）。
/// 色空間は扱っていないので、辞書の形式の色成分の数は <c>/Decode</c> の長さ ÷ 2（1 = グレー、3 = RGB、4 = CMYK）で決める。</item>
/// <item><c>width height bits matrix datasrc0 [... datasrcN-1] multi ncomp colorimage</c>（ncomp = 1, 3, 4）。</item>
/// <item>LanguageLevel 3 の ImageType 4（/MaskColor の色の画素を塗らない）と ImageType 3（ステンシルマスク付き。<see cref="MaskedImage"/>）。</item>
/// <item><c>width height polarity matrix datasrc imagemask</c> と辞書の形式（1 ビットのステンシルを現在の色で塗る）。</item>
/// </list>
/// データソースは文字列・プロシージャ・ファイル（<c>currentfile</c>）。データの読み取りと描画は <see cref="ImageFrame"/> が行う。
/// 画像の配置と色は、オペレータを実行した時点のグラフィックス状態に従う。
/// </summary>
public static class ImageOps
{
    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("image", 1, i => Image(i, mask: false));
        interp.RegisterOperator("imagemask", 1, i => Image(i, mask: true));
        interp.RegisterOperator("colorimage", 7, ColorImage);
    }

    private static void Image(PsInterpreter i, bool mask)
    {
        var ops = i.Operands;
        var name = mask ? "imagemask" : "image";
        if (ops.Peek() is PsDict dict)
        {
            var type = Get<PsInt>(dict, "ImageType").Value;
            if (type == 3 && !mask)
            {
                StartMasked(i, dict);
                return;
            }

            if (!(type == 1 || (type == 4 && !mask)))
            {
                throw PsException.RangeCheck(mask ? "imagemask requires ImageType 1" : "ImageType must be 1, 3 or 4");
            }

            var (dictSpec, dictSources) = FromDictionary(dict, mask, mask ? null : CurrentSpace(i), type);
            ops.Pop();
            Start(i, dictSpec, dictSources, name);
            return;
        }

        // 5 オペランドの形式。トップがデータソースでなければ、残りの数を見る前に typecheck
        if (!ImageFrame.IsDataSource(ops.Peek()))
        {
            throw PsException.TypeCheck("expected an image dictionary or a data source (string, procedure or file)");
        }

        ops.EnsureCount(5);
        var width = ops.Peek<PsInt>(4).Value;
        var height = ops.Peek<PsInt>(3).Value;
        double[] decode;
        int bits;
        if (mask)
        {
            // polarity true: 1 のサンプルを塗る（= Decode [1 0]）
            decode = ops.Peek<PsBool>(2).Value ? [1, 0] : [0, 1];
            bits = 1;
        }
        else
        {
            bits = ops.Peek<PsInt>(2).Value;
            decode = [0, 1];
        }

        var spec = new ImageSpec(width, height, bits, 1, decode, GraphicsOps.ToMatrix(ops.Peek<PsArray>(1)), false, false, mask);
        spec.Validate();
        var source = ops.Peek(0);
        ops.Discard(5);
        Start(i, spec, [source], name);
    }

    /// <summary><c>width height bits matrix datasrc0 ... datasrcN-1 multi ncomp colorimage</c></summary>
    private static void ColorImage(PsInterpreter i)
    {
        var ops = i.Operands;
        var components = ops.Peek<PsInt>(0).Value;
        var multiple = ops.Peek<PsBool>(1).Value;
        if (components is not (1 or 3 or 4))
        {
            throw PsException.RangeCheck("ncomp must be 1, 3 or 4");
        }

        var sourceCount = multiple ? components : 1;
        ops.EnsureCount(6 + sourceCount);
        var sources = new PsObject[sourceCount];
        for (var k = 0; k < sourceCount; k++)
        {
            // datasrc0 が一番深い
            sources[k] = ops.Peek(1 + sourceCount - k);
            if (!ImageFrame.IsDataSource(sources[k]))
            {
                throw PsException.TypeCheck("data sources must be strings, procedures or files");
            }
        }

        var matrix = GraphicsOps.ToMatrix(ops.Peek<PsArray>(2 + sourceCount));
        var bits = ops.Peek<PsInt>(3 + sourceCount).Value;
        var height = ops.Peek<PsInt>(4 + sourceCount).Value;
        var width = ops.Peek<PsInt>(5 + sourceCount).Value;
        var spec = new ImageSpec(width, height, bits, components, ImageSpec.DefaultDecode(components), matrix, multiple, false, false);
        spec.Validate();
        ops.Discard(6 + sourceCount);
        Start(i, spec, sources, "colorimage");
    }

    /// <summary>
    /// 画像辞書の形式が使う現在の色空間（装置色空間以外。Pattern 色空間では使わない）。
    /// 装置色空間なら null（従来どおり /Decode の長さで成分数を決める）。
    /// </summary>
    private static ColorSpace? CurrentSpace(PsInterpreter i)
    {
        var gs = i.Graphics;
        var isPattern = gs.ColorSpace is PsName { Name: "Pattern" } || gs.ColorSpace is PsArray { Length: > 0 } a && a[0] is PsName { Name: "Pattern" };
        return isPattern || gs.Space is DeviceColorSpace ? null : gs.Space;
    }

    /// <summary>
    /// Level 2 の画像辞書（ImageType 1）。<paramref name="space"/>（現在の色空間が Indexed・Separation・DeviceN）があり、
    /// 成分数が /Decode と合えばその色空間で色にする。
    /// </summary>
    private static (ImageSpec Spec, PsObject[] Sources) FromDictionary(
        PsDict dict, bool mask, ColorSpace? space, int imageType = 1, bool needsSource = true, bool isMaskDict = false)
    {
        if (Get<PsInt>(dict, "ImageType").Value != imageType)
        {
            throw PsException.RangeCheck($"expected ImageType {imageType}");
        }

        var width = Get<PsInt>(dict, "Width").Value;
        var height = Get<PsInt>(dict, "Height").Value;
        var bits = mask && !dict.ContainsKey("BitsPerComponent") ? 1 : Get<PsInt>(dict, "BitsPerComponent").Value;
        // ImageType 3 のマスク辞書は /Decode を省略できる。省略したときは Ghostscript と同じく [1 0]（サンプル 1 が塗る）。
        // 明示した [0 1] ではサンプル 0 が塗る（imagemask と同じ極性）
        var decodeArray = isMaskDict && !dict.ContainsKey("Decode") ? new PsArray([new PsInt(1), new PsInt(0)]) : Get<PsArray>(dict, "Decode");
        var decode = decodeArray.Items.Select(o => o switch
        {
            PsInt n => (double)n.Value,
            PsReal r => r.Value,
            _ => throw PsException.TypeCheck("Decode must contain numbers"),
        }).ToArray();
        if (decode.Length % 2 != 0)
        {
            throw PsException.RangeCheck("Decode must have an even number of entries");
        }

        var matrix = GraphicsOps.ToMatrix(Get<PsArray>(dict, "ImageMatrix"));
        var multiple = dict.TryGet("MultipleDataSources", out var m) && m is PsBool { Value: true };
        var interpolate = dict.TryGet("Interpolate", out var interp) && interp is PsBool { Value: true };
        var components = decode.Length / 2;

        PsObject[] sources;
        if (!needsSource)
        {
            var noSourceSpec = new ImageSpec(width, height, bits, components, decode, matrix, false, interpolate, false);
            noSourceSpec.Validate();
            return (noSourceSpec, []);
        }

        var dataSource = dict.TryGet("DataSource", out var ds) ? ds : throw new PsException("undefined", detail: "image dictionary has no /DataSource");
        if (!multiple)
        {
            sources = [dataSource];
        }
        else if (dataSource is PsArray { IsExecutable: false } array)
        {
            sources = [.. array.Items];
        }
        else
        {
            throw PsException.TypeCheck("/DataSource must be an array when /MultipleDataSources is true");
        }
        if (multiple && sources.Length != components)
        {
            throw PsException.RangeCheck("/DataSource must have one source per color component");
        }

        if (!sources.All(ImageFrame.IsDataSource))
        {
            throw PsException.TypeCheck("data sources must be strings, procedures or files");
        }

        var spec = new ImageSpec(width, height, bits, components, decode, matrix, multiple, interpolate, mask)
        {
            Space = space is not null && space.Components == components ? space : null,
            MaskColor = imageType == 4 ? MaskColorRanges(dict, components, bits) : null,
        };
        spec.Validate();
        return (spec, sources);
    }

    /// <summary>
    /// ImageType 4 の /MaskColor（成分ごとの値 n 個か、範囲 [min max] の 2n 個。サンプルの生の値）を範囲の並びにする。
    /// </summary>
    private static int[] MaskColorRanges(PsDict dict, int components, int bits)
    {
        var values = Get<PsArray>(dict, "MaskColor").Items.Select(o => o is PsInt n
            ? n.Value
            : throw PsException.TypeCheck("/MaskColor must contain integers")).ToArray();
        if (values.Length == components)
        {
            return [.. values.SelectMany(v => new[] { v, v })];
        }

        return values.Length == components * 2
            ? values
            : throw PsException.RangeCheck("/MaskColor must have 1 or 2 entries per color component");
    }

    /// <summary>
    /// ImageType 3（ステンシルマスク付きの画像。<see cref="MaskedImage"/>）: /DataDict（ImageType 1 の画像）と /MaskDict（マスク）、
    /// /InterleaveType 1（画素ごと）・2（行ごと）・3（別のデータソース）。
    /// </summary>
    private static void StartMasked(PsInterpreter i, PsDict dict)
    {
        var interleave = Get<PsInt>(dict, "InterleaveType").Value;
        if (interleave is not (1 or 2 or 3))
        {
            throw PsException.RangeCheck("/InterleaveType must be 1, 2 or 3");
        }

        var dataDict = Get<PsDict>(dict, "DataDict");
        var maskDict = Get<PsDict>(dict, "MaskDict");
        var (image, imageSources) = FromDictionary(dataDict, false, CurrentSpace(i));
        var (mask, maskSources) = FromDictionary(maskDict, false, null, needsSource: interleave == 3, isMaskDict: true);
        if (mask.Components != 1)
        {
            throw PsException.RangeCheck("/MaskDict must have one component (/Decode of 2 numbers)");
        }

        if (interleave != 3 && image.MultipleSources)
        {
            throw PsException.RangeCheck("/MultipleDataSources must be false unless /InterleaveType is 3");
        }

        switch (interleave)
        {
            case 1 when mask.Width != image.Width || mask.Height != image.Height || mask.BitsPerComponent != image.BitsPerComponent:
                throw PsException.RangeCheck("with /InterleaveType 1 the mask must have the size and bits of the image");
            case 2 or 3 when mask.BitsPerComponent != 1:
                throw PsException.RangeCheck("the mask must have 1 bit per sample");
            case 2 when mask.Width != image.Width || (mask.Height % image.Height != 0 && image.Height % mask.Height != 0):
                throw PsException.RangeCheck("with /InterleaveType 2 the mask must have the width of the image and a multiple of its height");
        }

        i.Operands.Pop();
        var state = i.Graphics.Clone();
        PsObject[] sources;
        int[] counts;
        switch (interleave)
        {
            case 1:
                sources = imageSources;
                counts = [(image.Width * (image.Components + 1) * image.BitsPerComponent + 7) / 8 * image.Height];
                break;
            case 2:
                sources = imageSources;
                counts = [mask.BytesPerSource + image.BytesPerSource];
                break;
            default:
                // マスクを先に読む
                sources = [maskSources[0], .. imageSources];
                counts = [mask.BytesPerSource, .. imageSources.Select(_ => image.BytesPerSource)];
                break;
        }

        i.Execution.Push(new ImageFrame(counts, sources, "image", (interp, data) =>
        {
            try
            {
                var (maskData, imageData) = interleave switch
                {
                    1 => Pair(MaskedImage.SplitBySample(data[0], image)),
                    2 => Pair(MaskedImage.SplitByRow(data[0], image, mask)),
                    _ => (data[0], data.Skip(1).ToArray()),
                };
                var (bitmap, matrix) = MaskedImage.Compose(image, imageData, mask, maskData);
                using (bitmap)
                {
                    interp.Renderer.DrawImage(state, bitmap, matrix, image.Interpolate);
                }
            }
            finally
            {
                state.Dispose();
            }
        }));

        static (byte[], IReadOnlyList<byte[]>) Pair((byte[] Mask, byte[] Image) split) => (split.Mask, [split.Image]);
    }

    private static T Get<T>(PsDict dict, string key) where T : PsObject =>
        dict.TryGet(key, out var value)
            ? value as T ?? throw PsException.TypeCheck($"/{key} has the wrong type")
            : throw new PsException("undefined", detail: $"image dictionary has no /{key}");

    /// <summary>データの読み取りを始める。描画には、実行した時点のグラフィックス状態（CTM・クリップ・色）を使う。</summary>
    private static void Start(PsInterpreter i, ImageSpec spec, PsObject[] sources, string name)
    {
        var state = i.Graphics.Clone();
        i.Execution.Push(new ImageFrame(spec, sources, name, (interp, data) =>
        {
            try
            {
                using var bitmap = spec.CreateBitmap(data, state.Color);
                if (spec.IsMask)
                {
                    // imagemask は現在の色がパターンならステンシルの形をパターンで塗る
                    interp.Renderer.DrawMasked(state, _ => interp.Renderer.DrawImage(state, bitmap, spec.ImageMatrix, spec.Interpolate));
                }
                else
                {
                    interp.Renderer.DrawImage(state, bitmap, spec.ImageMatrix, spec.Interpolate);
                }
            }
            finally
            {
                state.Dispose();
            }
        }));
    }
}
