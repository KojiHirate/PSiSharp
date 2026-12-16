using System.Buffers.Binary;
using System.IO.Compression;
using PsCli;
using PsCore.Engine;
using PsCore.Graphics;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>PNG の行のフィルターと zlib の圧縮レベル（SkiaRenderer.PngFilter / PngZLibLevel、--png-filter / --png-zlib-level）。</summary>
public sealed class PngEncodingTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("psisharp-png-").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private const string Drawing = """
        0.2 0.6 0.9 setrgbcolor 10 10 80 60 rectfill
        1 0 0 setrgbcolor 4 setlinewidth 0 0 moveto 100 80 lineto stroke
        0 0.5 0 setrgbcolor 50 40 25 0 360 arc fill
        """;

    private static SkiaRenderer Render(SKPngEncoderFilterFlags? filter, int? level)
    {
        var renderer = new SkiaRenderer(100, 80) { PngFilter = filter, PngZLibLevel = level };
        using var interp = new PsInterpreter(renderer);
        interp.Execute(Drawing);
        return renderer;
    }

    /// <summary>PNG の IHDR・IDAT を読み、zlib の見出しと、展開した各行の先頭のフィルターの種類を返す。</summary>
    private static (byte Cmf, byte Flg, byte[] RowFilters) Inspect(byte[] png)
    {
        var width = 0;
        var height = 0;
        var bytesPerPixel = 0;
        using var idat = new MemoryStream();
        for (var p = 8; p < png.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(p));
            var type = System.Text.Encoding.ASCII.GetString(png, p + 4, 4);
            var data = png.AsSpan(p + 8, length);
            if (type == "IHDR")
            {
                width = BinaryPrimitives.ReadInt32BigEndian(data);
                height = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
                Assert.Equal(8, data[8]);   // ビット数
                bytesPerPixel = data[9] switch { 0 => 1, 2 => 3, 4 => 2, 6 => 4, var t => throw new InvalidDataException($"color type {t}") };
            }
            else if (type == "IDAT")
            {
                idat.Write(data);
            }

            p += 12 + length;
        }

        var compressed = idat.ToArray();
        using var inflater = new ZLibStream(new MemoryStream(compressed), CompressionMode.Decompress);
        using var raw = new MemoryStream();
        inflater.CopyTo(raw);
        var bytes = raw.ToArray();
        var stride = 1 + (width * bytesPerPixel);
        Assert.Equal(stride * height, bytes.Length);
        return (compressed[0], compressed[1], [.. Enumerable.Range(0, height).Select(y => bytes[y * stride])]);
    }

    private static SKColor[] Pixels(byte[] png)
    {
        using var bitmap = SKBitmap.Decode(png);
        return bitmap.Pixels;
    }

    [Fact]
    public void DefaultIsSkiaDefault()
    {
        using var unset = Render(null, null);
        using var explicitDefault = Render(SKPngEncoderOptions.Default.FilterFlags, SKPngEncoderOptions.Default.ZLibLevel);
        Assert.Equal(unset.EncodePng(), explicitDefault.EncodePng());   // 指定なし = Skia の既定（全フィルター・レベル 6）
        Assert.Equal((SKPngEncoderFilterFlags.AllFilters, 6), (SKPngEncoderOptions.Default.FilterFlags, SKPngEncoderOptions.Default.ZLibLevel));

        var (_, _, filters) = Inspect(unset.EncodePng());
        Assert.Contains(filters, f => f != 0);   // 既定では行ごとにフィルターを選ぶ
    }

    [Fact]
    public void FilterNoneWritesEveryRowUnfiltered()
    {
        using var defaults = Render(null, null);
        using var none = Render(SKPngEncoderFilterFlags.None, null);
        var png = none.EncodePng();

        var (_, _, filters) = Inspect(png);
        Assert.All(filters, f => Assert.Equal(0, f));
        Assert.Equal(Pixels(defaults.EncodePng()), Pixels(png));   // 絵は同じ
    }

    [Theory]
    [InlineData(SKPngEncoderFilterFlags.Sub, 1)]
    [InlineData(SKPngEncoderFilterFlags.Up, 2)]
    [InlineData(SKPngEncoderFilterFlags.Avg, 3)]
    [InlineData(SKPngEncoderFilterFlags.Paeth, 4)]
    public void SingleFilterIsUsedOnEveryRow(SKPngEncoderFilterFlags filter, int type)
    {
        using var renderer = Render(filter, null);
        var (_, _, filters) = Inspect(renderer.EncodePng());
        Assert.All(filters, f => Assert.Equal(type, f));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(9)]
    public void ZLibLevelIsWrittenInTheHeader(int level)
    {
        using var defaults = Render(null, null);
        using var renderer = Render(null, level);
        var png = renderer.EncodePng();
        var (cmf, flg, _) = Inspect(png);

        // zlib の見出しの FLEVEL（0 = 最速 … 3 = 最大）。zlib はレベル 0〜1 を 0、2〜5 を 1、6 を 2、7〜9 を 3 と書く
        var expected = level switch { <= 1 => 0, <= 5 => 1, 6 => 2, _ => 3 };
        Assert.Equal(0x78, cmf);
        Assert.Equal(expected, flg >> 6);
        Assert.Equal(Pixels(defaults.EncodePng()), Pixels(png));
    }

    [Fact]
    public void LevelZeroStoresWithoutCompression()
    {
        // フィルターなしのほうが小さくなる絵もあるので（単色の多い帳票など）、大小は圧縮しない 0 とだけ比べる
        using var fast = Render(SKPngEncoderFilterFlags.None, 1);
        using var stored = Render(SKPngEncoderFilterFlags.None, 0);
        Assert.True(fast.EncodePng().Length < stored.EncodePng().Length);
        Assert.True(stored.EncodePng().Length > 100 * 80 * 3);
    }

    [Fact]
    public void VectorRendererUsesTheSettings()
    {
        using var renderer = SkiaRenderer.CreateVector(100, 80);
        renderer.PngFilter = SKPngEncoderFilterFlags.None;
        renderer.PngZLibLevel = 1;
        using (var interp = new PsInterpreter(renderer))
        {
            interp.Execute(Drawing);
        }

        var (_, flg, filters) = Inspect(renderer.EncodePng(PageRotation.Clockwise90));
        Assert.All(filters, f => Assert.Equal(0, f));
        Assert.Equal(0, flg >> 6);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10)]
    public void ZLibLevelOutOfRangeIsRejected(int level) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new SkiaRenderer(10, 10).PngZLibLevel = level);

    [Theory]
    [InlineData("none", SKPngEncoderFilterFlags.None)]
    [InlineData("NONE", SKPngEncoderFilterFlags.None)]
    [InlineData("sub", SKPngEncoderFilterFlags.Sub)]
    [InlineData("up", SKPngEncoderFilterFlags.Up)]
    [InlineData("avg", SKPngEncoderFilterFlags.Avg)]
    [InlineData("paeth", SKPngEncoderFilterFlags.Paeth)]
    [InlineData("all", SKPngEncoderFilterFlags.AllFilters)]
    [InlineData("sub, up", SKPngEncoderFilterFlags.Sub | SKPngEncoderFilterFlags.Up)]
    [InlineData("none,paeth", SKPngEncoderFilterFlags.None | SKPngEncoderFilterFlags.Paeth)]
    public void ParsesPngFilter(string value, SKPngEncoderFilterFlags expected)
    {
        Assert.Equal(expected, CliOptions.Parse(["in.ps", "out.png", "--png-filter", value]).PngFilter);
        Assert.Equal(expected, CliOptions.Parse(["in.ps", "out.png", $"--png-filter={value}"]).PngFilter);
    }

    [Fact]
    public void OptionsAreUnsetByDefault()
    {
        var o = CliOptions.Parse(["in.ps", "out.png"]);
        Assert.Null(o.PngFilter);
        Assert.Null(o.PngZLibLevel);
        Assert.Equal(7, CliOptions.Parse(["in.ps", "out.png", "--png-zlib-level", "7"]).PngZLibLevel);
        Assert.Equal(0, CliOptions.Parse(["in.ps", "out.png", "--png-zlib-level=0"]).PngZLibLevel);
    }

    [Theory]
    [InlineData("--png-filter", "")]
    [InlineData("--png-filter", "zip")]
    [InlineData("--png-filter", "none,")]
    [InlineData("--png-zlib-level", "10")]
    [InlineData("--png-zlib-level", "-1")]
    [InlineData("--png-zlib-level", "1.5")]
    [InlineData("--png-zlib-level", "")]
    public void InvalidValuesAreUsageErrors(string name, string value)
    {
        Assert.Throws<CliUsageException>(() => CliOptions.Parse(["in.ps", "out.png", name, value]));
        Assert.Equal(Converter.ExitUsage, Converter.Run(["in.ps", "out.png", $"{name}={value}"], new StringWriter(), new StringWriter()));
    }

    [Fact]
    public void CliWritesPngWithTheOptions()
    {
        var input = Path.Combine(directory, "in.ps");
        File.WriteAllText(input, "%!PS\n" + Drawing + "\nshowpage\n");
        var defaultPath = Path.Combine(directory, "default.png");
        var fastPath = Path.Combine(directory, "fast-%d.png");

        Assert.Equal(0, Converter.Run([input, defaultPath], new StringWriter(), new StringWriter()));
        Assert.Equal(0, Converter.Run([input, fastPath, "--png-filter=none", "--png-zlib-level=1"], new StringWriter(), new StringWriter()));

        var fast = File.ReadAllBytes(Path.Combine(directory, "fast-1.png"));
        var (_, flg, filters) = Inspect(fast);
        Assert.All(filters, f => Assert.Equal(0, f));
        Assert.Equal(0, flg >> 6);
        Assert.Equal(Pixels(File.ReadAllBytes(defaultPath)), Pixels(fast));
        Assert.Contains(Inspect(File.ReadAllBytes(defaultPath)).RowFilters, f => f != 0);
    }

    [Fact]
    public void SvgAndPdfIgnoreTheOptions()
    {
        var input = Path.Combine(directory, "in.ps");
        File.WriteAllText(input, "%!PS\n" + Drawing + "\nshowpage\n");
        foreach (var name in new[] { "out.svg", "out.pdf" })
        {
            var output = Path.Combine(directory, name);
            Assert.Equal(0, Converter.Run([input, output, "--png-filter=none", "--png-zlib-level=9"], new StringWriter(), new StringWriter()));
            Assert.True(new FileInfo(output).Length > 0);
        }
    }
}
