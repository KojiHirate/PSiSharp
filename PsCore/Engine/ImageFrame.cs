using System.Diagnostics.CodeAnalysis;
using PsCore.Graphics;
using PsCore.Types;

namespace PsCore.Engine;

/// <summary>
/// 画像データを集めて描画する実行スタックのフレーム（<c>image</c> / <c>colorimage</c> / <c>imagemask</c>）。
/// <para>
/// データソースが文字列・ファイルならその場で読み、プロシージャなら実行スタック上で呼び出して、
/// 戻ってきたら結果の文字列をオペランドスタックから受け取る（C# の再帰を使わずにプロシージャを繰り返し呼ぶため）。
/// 複数のデータソースのプロシージャは順番に呼ぶ（PLRM）。必要な量が集まったら描画してフレームを終える。
/// </para>
/// <list type="bullet">
/// <item>文字列: 必要な量になるまで繰り返し使う。</item>
/// <item>プロシージャ: 呼ぶたびに文字列を 1 つ返す。空文字列はデータの終わり（残りのサンプルは 0）。</item>
/// <item>ファイル（<c>currentfile</c>）: 生のバイト列として読む。</item>
/// </list>
/// </summary>
public sealed class ImageFrame : ExecFrame
{
    private readonly int[] byteCounts;   // ソースごとに読むバイト数
    private readonly PsObject[] sources;
    private readonly string operatorName;
    private readonly Action<PsInterpreter, IReadOnlyList<byte[]>> draw;
    private readonly List<byte>[] data;
    private readonly bool[] ended;
    private int awaitingProcedure = -1;   // 結果を待っているプロシージャのソース番号
    private int nextSource;

    public ImageFrame(ImageSpec spec, PsObject[] sources, string operatorName, Action<PsInterpreter, IReadOnlyList<byte[]>> draw)
        : this([.. sources.Select(_ => spec.BytesPerSource)], sources, operatorName, draw)
    {
    }

    /// <summary>ソースごとに読むバイト数が違う場合（ImageType 3 のマスクと画像のデータなど）。</summary>
    public ImageFrame(int[] byteCounts, PsObject[] sources, string operatorName, Action<PsInterpreter, IReadOnlyList<byte[]>> draw)
    {
        this.byteCounts = byteCounts;
        this.sources = sources;
        this.operatorName = operatorName;
        this.draw = draw;
        data = byteCounts.Select(n => new List<byte>(n)).ToArray();
        ended = new bool[sources.Length];
    }

    public override bool YieldsTokens => false;

    public override IEnumerable<PsObject> References => sources;

    /// <summary>データソースとして使えるオブジェクトか（文字列・プロシージャ・ファイル）。</summary>
    public static bool IsDataSource(PsObject obj) => obj is PsString or PsFile or PsArray { IsExecutable: true };

    public override bool TryGetNext(PsInterpreter interpreter, [MaybeNullWhen(false)] out PsObject obj)
    {
        if (awaitingProcedure >= 0)
        {
            ReceiveProcedureResult(interpreter);
        }

        for (var n = 0; n < sources.Length; n++)
        {
            var k = (nextSource + n) % sources.Length;
            if (ended[k] || data[k].Count >= byteCounts[k])
            {
                continue;
            }

            switch (sources[k])
            {
                case PsString s:
                    FillFromString(k, s);
                    break;
                case PsFile f:
                    FillFromFile(k, f);
                    break;
                default:
                    // プロシージャ: 実行スタックで呼び、戻ってきたら結果を受け取る
                    awaitingProcedure = k;
                    nextSource = (k + 1) % sources.Length;
                    obj = sources[k];
                    return true;
            }
        }

        draw(interpreter, data.Select(d => d.ToArray()).ToArray());
        obj = null;
        return false;
    }

    private void ReceiveProcedureResult(PsInterpreter interpreter)
    {
        var k = awaitingProcedure;
        awaitingProcedure = -1;
        if (interpreter.Operands.Count == 0 || interpreter.Operands.Peek() is not PsString result)
        {
            throw new PsException(
                interpreter.Operands.Count == 0 ? "stackunderflow" : "typecheck",
                operatorName,
                "the image data procedure must return a string");
        }

        interpreter.Operands.Pop();
        if (result.Length == 0)
        {
            ended[k] = true;   // データの終わり
            return;
        }

        Append(k, result.AsSpan());
    }

    private void FillFromString(int k, PsString s)
    {
        if (s.Length == 0)
        {
            ended[k] = true;
            return;
        }

        while (data[k].Count < byteCounts[k])
        {
            Append(k, s.AsSpan());
        }
    }

    private void FillFromFile(int k, PsFile file)
    {
        var buffer = new byte[byteCounts[k] - data[k].Count];
        var count = file.ReadBytes(buffer);
        Append(k, buffer.AsSpan(0, count));
        if (count < buffer.Length)
        {
            ended[k] = true;
        }
    }

    // 必要な量を超えた分は捨てる（プロシージャが大きめの文字列を返しても良い）
    private void Append(int k, ReadOnlySpan<byte> bytes)
    {
        var take = Math.Min(bytes.Length, byteCounts[k] - data[k].Count);
        foreach (var b in bytes[..take])
        {
            data[k].Add(b);
        }
    }
}
