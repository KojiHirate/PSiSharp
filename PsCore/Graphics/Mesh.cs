using PsCore.Engine;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Graphics;

/// <summary>メッシュの頂点: 位置（シェーディング空間）と色の値（色成分、または /Function がある場合はパラメータ t 1 つ）。</summary>
public readonly record struct MeshVertex(SKPoint Position, double[] Values);

/// <summary>
/// 三角形。<see cref="Subdivide"/> が true なら描画時に細かく分割する
/// （値を線形に補間してから色に変換するため。/Function や CMYK の色は値に対して線形でない）。
/// </summary>
public readonly record struct MeshTriangle(MeshVertex A, MeshVertex B, MeshVertex C, bool Subdivide);

/// <summary>
/// メッシュシェーディング（ShadingType 4〜7）のデータを読み、三角形の列にする。
/// <list type="bullet">
/// <item>4: 自由形式の三角形（頂点ごとのフラグ 0 = 新しい三角形、1 = 前の三角形の (b, c) と、2 = (a, c) と組む）</item>
/// <item>5: 格子（<c>/VerticesPerRow</c> 個ずつの行。隣り合う 2 行の四角形を 2 つの三角形に分ける）</item>
/// <item>6: Coons パッチ（境界の 12 制御点 + 4 隅の色。PDF の式で内部の 4 点を求めてテンソル積パッチとして扱う）</item>
/// <item>7: テンソル積パッチ（16 制御点 + 4 隅の色）</item>
/// </list>
/// パッチのフラグ 1〜3 は前のパッチの辺を共有する。パッチは <see cref="PatchResolution"/> × <see cref="PatchResolution"/> の三角形に分割する。
/// <c>/DataSource</c> は数値の配列（そのまま使う）か、文字列・ファイル（<c>/BitsPerCoordinate</c> などでビット単位に詰めたデータを
/// <c>/Decode</c> で値に変換。三角形・格子は頂点ごと、パッチはパッチごとにバイト境界に揃える）。
/// </summary>
public static class Mesh
{
    /// <summary>パッチ 1 つを分割する格子の数（各方向）。</summary>
    public const int PatchResolution = 16;

    // Coons / テンソル積パッチの境界 12 点の並び（PDF の順）と内部 4 点の並び。(i, j) は (u 方向, v 方向) の添字
    private static readonly (int I, int J)[] Boundary =
        [(0, 0), (0, 1), (0, 2), (0, 3), (1, 3), (2, 3), (3, 3), (3, 2), (3, 1), (3, 0), (2, 0), (1, 0)];

    private static readonly (int I, int J)[] Interior = [(1, 1), (1, 2), (2, 2), (2, 1)];

    public static List<MeshTriangle> Read(PsDict dict, int type, int components, bool hasFunction)
    {
        var valueCount = hasFunction ? 1 : components;
        var reader = MeshReader.Create(dict, type, valueCount);
        var subdivide = hasFunction || components == 4;
        return type switch
        {
            4 => ReadFreeForm(reader, subdivide),
            5 => ReadLattice(reader, DictReader.Int(dict, "VerticesPerRow"), subdivide),
            _ => ReadPatches(reader, tensor: type == 7),
        };
    }

    private static List<MeshTriangle> ReadFreeForm(MeshReader reader, bool subdivide)
    {
        var triangles = new List<MeshTriangle>();
        MeshVertex a = default, b = default, c = default;
        var hasPrevious = false;
        while (reader.CanReadVertex(withFlag: true))
        {
            var flag = reader.ReadFlag();
            var v = reader.ReadVertex();
            reader.AlignVertex();
            if (flag == 0 || !hasPrevious)
            {
                if (!reader.CanReadVertex(withFlag: true))
                {
                    break;
                }

                reader.ReadFlag();
                var v2 = reader.ReadVertex();
                reader.AlignVertex();
                if (!reader.CanReadVertex(withFlag: true))
                {
                    break;
                }

                reader.ReadFlag();
                var v3 = reader.ReadVertex();
                reader.AlignVertex();
                (a, b, c) = (v, v2, v3);
                hasPrevious = true;
            }
            else
            {
                (a, b, c) = flag switch
                {
                    1 => (b, c, v),
                    2 => (a, c, v),
                    _ => throw PsException.RangeCheck($"invalid free-form triangle flag {flag}"),
                };
            }

            triangles.Add(new MeshTriangle(a, b, c, subdivide));
        }

        return triangles;
    }

    private static List<MeshTriangle> ReadLattice(MeshReader reader, int verticesPerRow, bool subdivide)
    {
        if (verticesPerRow < 2)
        {
            throw PsException.RangeCheck("/VerticesPerRow must be at least 2");
        }

        var vertices = new List<MeshVertex>();
        while (reader.CanReadVertex(withFlag: false))
        {
            vertices.Add(reader.ReadVertex());
            reader.AlignVertex();
        }

        var rows = vertices.Count / verticesPerRow;
        var triangles = new List<MeshTriangle>();
        for (var r = 0; r + 1 < rows; r++)
        {
            for (var k = 0; k + 1 < verticesPerRow; k++)
            {
                var v00 = vertices[r * verticesPerRow + k];
                var v01 = vertices[r * verticesPerRow + k + 1];
                var v10 = vertices[(r + 1) * verticesPerRow + k];
                var v11 = vertices[(r + 1) * verticesPerRow + k + 1];
                triangles.Add(new MeshTriangle(v00, v01, v10, subdivide));
                triangles.Add(new MeshTriangle(v01, v11, v10, subdivide));
            }
        }

        return triangles;
    }

    private static List<MeshTriangle> ReadPatches(MeshReader reader, bool tensor)
    {
        var triangles = new List<MeshTriangle>();
        SKPoint[,]? previous = null;
        double[][]? previousColors = null;   // c00, c03, c33, c30
        while (reader.CanReadPatch(tensor))
        {
            var flag = reader.ReadFlag();
            var points = new SKPoint[4, 4];
            var colors = new double[4][];
            int first;
            if (flag == 0 || previous is null)
            {
                first = 0;
            }
            else
            {
                // 共有する辺（前のパッチの境界の続く 4 点）を新しいパッチの最初の辺にする
                var start = flag switch
                {
                    1 => 3,
                    2 => 6,
                    3 => 9,
                    _ => throw PsException.RangeCheck($"invalid patch flag {flag}"),
                };
                for (var k = 0; k < 4; k++)
                {
                    var (i, j) = Boundary[(start + k) % 12];
                    var (ni, nj) = Boundary[k];
                    points[ni, nj] = previous[i, j];
                }

                colors[0] = previousColors![flag];
                colors[1] = previousColors[(flag + 1) % 4];
                first = 4;
            }

            for (var k = first; k < 12; k++)
            {
                var (i, j) = Boundary[k];
                points[i, j] = reader.ReadPoint();
            }

            if (tensor)
            {
                foreach (var (i, j) in Interior)
                {
                    points[i, j] = reader.ReadPoint();
                }
            }
            else
            {
                CoonsInterior(points);
            }

            for (var k = first == 0 ? 0 : 2; k < 4; k++)
            {
                colors[k] = reader.ReadValues();
            }

            reader.AlignPatch();
            Tessellate(points, colors, triangles);
            (previous, previousColors) = (points, colors);
        }

        return triangles;
    }

    /// <summary>Coons パッチの内部 4 点（PDF 1.7 の式。Coons パッチをテンソル積パッチとして表す）。</summary>
    private static void CoonsInterior(SKPoint[,] p)
    {
        static SKPoint Combine(SKPoint corner, SKPoint a, SKPoint b, SKPoint c, SKPoint d, SKPoint e, SKPoint f, SKPoint opposite) =>
            new(
                (-4 * corner.X + 6 * (a.X + b.X) - 2 * (c.X + d.X) + 3 * (e.X + f.X) - opposite.X) / 9,
                (-4 * corner.Y + 6 * (a.Y + b.Y) - 2 * (c.Y + d.Y) + 3 * (e.Y + f.Y) - opposite.Y) / 9);

        p[1, 1] = Combine(p[0, 0], p[0, 1], p[1, 0], p[0, 3], p[3, 0], p[3, 1], p[1, 3], p[3, 3]);
        p[1, 2] = Combine(p[0, 3], p[0, 2], p[1, 3], p[0, 0], p[3, 3], p[3, 2], p[1, 0], p[3, 0]);
        p[2, 1] = Combine(p[3, 0], p[3, 1], p[2, 0], p[3, 3], p[0, 0], p[0, 1], p[2, 3], p[0, 3]);
        p[2, 2] = Combine(p[3, 3], p[3, 2], p[2, 3], p[3, 0], p[0, 3], p[0, 2], p[2, 0], p[0, 0]);
    }

    /// <summary>テンソル積パッチを格子状の三角形に分割する。色の値は 4 隅から双線形に補間する。</summary>
    private static void Tessellate(SKPoint[,] p, double[][] colors, List<MeshTriangle> triangles)
    {
        const int n = PatchResolution;
        var grid = new MeshVertex[n + 1, n + 1];
        for (var a = 0; a <= n; a++)
        {
            var u = a / (double)n;
            for (var b = 0; b <= n; b++)
            {
                var v = b / (double)n;
                grid[a, b] = new MeshVertex(Surface(p, u, v), Bilinear(colors, u, v));
            }
        }

        for (var a = 0; a < n; a++)
        {
            for (var b = 0; b < n; b++)
            {
                triangles.Add(new MeshTriangle(grid[a, b], grid[a + 1, b], grid[a, b + 1], false));
                triangles.Add(new MeshTriangle(grid[a + 1, b], grid[a + 1, b + 1], grid[a, b + 1], false));
            }
        }
    }

    private static SKPoint Surface(SKPoint[,] p, double u, double v)
    {
        Span<double> bu = stackalloc double[4];
        Span<double> bv = stackalloc double[4];
        Bernstein(u, bu);
        Bernstein(v, bv);
        double x = 0, y = 0;
        for (var i = 0; i < 4; i++)
        {
            for (var j = 0; j < 4; j++)
            {
                var w = bu[i] * bv[j];
                x += w * p[i, j].X;
                y += w * p[i, j].Y;
            }
        }

        return new SKPoint((float)x, (float)y);
    }

    private static void Bernstein(double t, Span<double> b)
    {
        var s = 1 - t;
        b[0] = s * s * s;
        b[1] = 3 * t * s * s;
        b[2] = 3 * t * t * s;
        b[3] = t * t * t;
    }

    // 隅の色: c00 (u=0, v=0), c03 (0, 1), c33 (1, 1), c30 (1, 0)
    private static double[] Bilinear(double[][] c, double u, double v) =>
        Enumerable.Range(0, c[0].Length)
            .Select(k => (1 - u) * (1 - v) * c[0][k] + (1 - u) * v * c[1][k] + u * v * c[2][k] + u * (1 - v) * c[3][k])
            .ToArray();

    /// <summary>三角形を値の線形補間で n × n に分割する（/Function や CMYK の色を正しく補間するため）。</summary>
    public static IEnumerable<MeshTriangle> SubdivideTriangle(MeshTriangle t, int n)
    {
        MeshVertex At(int i, int j)
        {
            double wb = i / (double)n, wc = j / (double)n, wa = 1 - wb - wc;
            var position = new SKPoint(
                (float)(wa * t.A.Position.X + wb * t.B.Position.X + wc * t.C.Position.X),
                (float)(wa * t.A.Position.Y + wb * t.B.Position.Y + wc * t.C.Position.Y));
            var values = t.A.Values.Select((_, k) => wa * t.A.Values[k] + wb * t.B.Values[k] + wc * t.C.Values[k]).ToArray();
            return new MeshVertex(position, values);
        }

        for (var i = 0; i < n; i++)
        {
            for (var j = 0; i + j < n; j++)
            {
                yield return new MeshTriangle(At(i, j), At(i + 1, j), At(i, j + 1), false);
                if (i + j + 1 < n)
                {
                    yield return new MeshTriangle(At(i + 1, j), At(i + 1, j + 1), At(i, j + 1), false);
                }
            }
        }
    }

    /// <summary>メッシュのデータの読み取り（数値の配列、またはビット単位に詰めたバイト列）。</summary>
    private sealed class MeshReader
    {
        private readonly double[]? numbers;
        private readonly byte[]? bytes;
        private readonly int bitsPerCoordinate;
        private readonly int bitsPerComponent;
        private readonly int bitsPerFlag;
        private readonly double[] decode;
        private readonly int valueCount;
        private int numberIndex;
        private long bitPosition;

        private MeshReader(double[]? numbers, byte[]? bytes, int bitsPerCoordinate, int bitsPerComponent, int bitsPerFlag, double[] decode, int valueCount)
        {
            this.numbers = numbers;
            this.bytes = bytes;
            this.bitsPerCoordinate = bitsPerCoordinate;
            this.bitsPerComponent = bitsPerComponent;
            this.bitsPerFlag = bitsPerFlag;
            this.decode = decode;
            this.valueCount = valueCount;
        }

        public static MeshReader Create(PsDict dict, int type, int valueCount)
        {
            var source = DictReader.Get<PsObject>(dict, "DataSource");
            if (source is PsArray { IsExecutable: false } array)
            {
                var values = array.Items.Select(o => o switch
                {
                    PsInt n => (double)n.Value,
                    PsReal r => r.Value,
                    _ => throw PsException.TypeCheck("an array /DataSource must contain numbers"),
                }).ToArray();
                return new MeshReader(values, null, 0, 0, 0, [], valueCount);
            }

            byte[] data = source switch
            {
                PsString s => s.ToArray(),
                PsFile f => ReadAll(f),
                _ => throw PsException.TypeCheck("/DataSource must be an array, a string or a file"),
            };

            var coordinateBits = DictReader.Int(dict, "BitsPerCoordinate");
            var componentBits = DictReader.Int(dict, "BitsPerComponent");
            var flagBits = type is 4 or 6 or 7 ? DictReader.Int(dict, "BitsPerFlag") : 0;
            if (coordinateBits is not (1 or 2 or 4 or 8 or 12 or 16 or 24 or 32))
            {
                throw PsException.RangeCheck($"unsupported BitsPerCoordinate {coordinateBits}");
            }

            if (componentBits is not (1 or 2 or 4 or 8 or 12 or 16))
            {
                throw PsException.RangeCheck($"unsupported BitsPerComponent {componentBits}");
            }

            if (type != 5 && flagBits is not (2 or 4 or 8))
            {
                throw PsException.RangeCheck($"unsupported BitsPerFlag {flagBits}");
            }

            var decode = DictReader.Numbers(dict, "Decode");
            if (decode.Length != 4 + 2 * valueCount)
            {
                throw PsException.RangeCheck($"/Decode must have {4 + 2 * valueCount} numbers");
            }

            return new MeshReader(null, data, coordinateBits, componentBits, flagBits, decode, valueCount);
        }

        private static byte[] ReadAll(PsFile file)
        {
            var output = new List<byte>();
            var buffer = new byte[4096];
            int count;
            while ((count = file.ReadBytes(buffer)) > 0)
            {
                output.AddRange(buffer.AsSpan(0, count));
            }

            return [.. output];
        }

        private int VertexBits(bool withFlag) => (withFlag ? bitsPerFlag : 0) + 2 * bitsPerCoordinate + valueCount * bitsPerComponent;

        public bool CanReadVertex(bool withFlag) => numbers is not null
            ? numberIndex + (withFlag ? 1 : 0) + 2 + valueCount <= numbers.Length
            : bitPosition + VertexBits(withFlag) <= bytes!.Length * 8L;

        public bool CanReadPatch(bool tensor)
        {
            // 最小のパッチ（辺を共有: 8 点 + 2 色、テンソル積は + 4 点）が読めるか
            var points = tensor ? 12 : 8;
            return numbers is not null
                ? numberIndex + 1 + 2 * points + 2 * valueCount <= numbers.Length
                : bitPosition + bitsPerFlag + points * 2L * bitsPerCoordinate + 2L * valueCount * bitsPerComponent <= bytes!.Length * 8L;
        }

        public int ReadFlag() => numbers is not null ? (int)numbers[numberIndex++] : (int)ReadBits(bitsPerFlag);

        public SKPoint ReadPoint()
        {
            if (numbers is not null)
            {
                return new SKPoint((float)Next(), (float)Next());
            }

            var x = Decode(ReadBits(bitsPerCoordinate), bitsPerCoordinate, decode[0], decode[1]);
            var y = Decode(ReadBits(bitsPerCoordinate), bitsPerCoordinate, decode[2], decode[3]);
            return new SKPoint((float)x, (float)y);
        }

        public double[] ReadValues()
        {
            var values = new double[valueCount];
            for (var k = 0; k < valueCount; k++)
            {
                values[k] = numbers is not null
                    ? Next()
                    : Decode(ReadBits(bitsPerComponent), bitsPerComponent, decode[4 + 2 * k], decode[5 + 2 * k]);
            }

            return values;
        }

        public MeshVertex ReadVertex() => new(ReadPoint(), ReadValues());

        /// <summary>三角形・格子: 各頂点はバイト境界から始まる。</summary>
        public void AlignVertex() => Align();

        /// <summary>パッチ: 各パッチはバイト境界から始まる。</summary>
        public void AlignPatch() => Align();

        private void Align()
        {
            if (bytes is not null)
            {
                bitPosition = (bitPosition + 7) / 8 * 8;
            }
        }

        private double Next() => numberIndex < numbers!.Length ? numbers[numberIndex++] : throw PsException.RangeCheck("mesh data ended unexpectedly");

        private ulong ReadBits(int count)
        {
            ulong value = 0;
            for (var k = 0; k < count; k++)
            {
                var index = (int)(bitPosition / 8);
                var bit = index < bytes!.Length && (bytes[index] & (0x80 >> (int)(bitPosition % 8))) != 0;
                value = (value << 1) | (bit ? 1UL : 0UL);
                bitPosition++;
            }

            return value;
        }

        private static double Decode(ulong raw, int bits, double min, double max) =>
            min + raw * (max - min) / (Math.Pow(2, bits) - 1);
    }
}
