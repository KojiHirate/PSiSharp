using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Operators;

/// <summary>
/// フォーム（繰り返し使う図形の定義）: <c>execform</c>。
/// <para>
/// <c>form execform</c> は <c>gsave</c> → /Matrix を CTM に連結 → /BBox（フォームの空間）でクリップ → フォーム辞書を積んで
/// /PaintProc を実行 → <c>grestore</c>。PLRM ではフォームの描画結果をキャッシュしてよいが、キャッシュはせず毎回描く。
/// 初めて使うときに辞書に /Implementation を加える（PLRM。Ghostscript と同じ）。
/// 辞書の検査（/FormType 1・/BBox・/Matrix・/PaintProc）は Ghostscript と同じく、無い・FormType が 1 でなければ undefined。
/// </para>
/// </summary>
public static class FormOps
{
    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("execform", 1, ExecForm);
    }

    private static void ExecForm(PsInterpreter i)
    {
        var form = i.Operands.Peek<PsDict>();
        if (!form.TryGet("FormType", out var type) || type is not PsInt { Value: 1 })
        {
            throw new PsException("undefined", detail: "the form must have /FormType 1");
        }

        var bbox = Numbers(form, "BBox", 4);
        var matrix = form.TryGet("Matrix", out var m) ? m as PsArray : null;
        if (matrix is null)
        {
            throw new PsException(m is null ? "undefined" : "typecheck", detail: "the form must have a /Matrix array");
        }

        GraphicsOps.ToMatrix(matrix);   // 6 つの数か（rangecheck / typecheck）
        if (!form.TryGet("PaintProc", out var paintProc))
        {
            throw new PsException("undefined", detail: "the form must have /PaintProc");
        }

        i.Operands.Pop();
        if (!form.ContainsKey("Implementation"))
        {
            form.Put("Implementation", PsNull.Instance);
        }

        // gsave  Matrix concat  x y w h rectclip  form PaintProc exec  grestore（オペレータは systemdict のもの）
        var (llx, lly) = (Math.Min(bbox[0], bbox[2]), Math.Min(bbox[1], bbox[3]));
        var (width, height) = (Math.Abs(bbox[2] - bbox[0]), Math.Abs(bbox[3] - bbox[1]));
        var system = i.Dictionaries.SystemDict;
        PsObject Op(string name) => system.TryGet(name, out var op) ? op : throw new PsException("undefined", name);
        var procedure = new PsArray(
        [
            Op("gsave"),
            matrix with { IsExecutable = false }, Op("concat"),
            new PsReal(llx), new PsReal(lly), new PsReal(width), new PsReal(height), Op("rectclip"),
            form, paintProc, Op("exec"),
            Op("grestore"),
        ])
        { IsExecutable = true };
        i.ExecuteDirect(procedure);
    }

    /// <summary>辞書の数値の配列（無ければ undefined、配列でなければ typecheck、数が違えば rangecheck）。</summary>
    private static double[] Numbers(PsDict dict, string key, int count)
    {
        if (!dict.TryGet(key, out var value))
        {
            throw new PsException("undefined", detail: $"the form must have /{key}");
        }

        if (value is not PsArray array)
        {
            throw PsException.TypeCheck($"/{key} must be an array");
        }

        if (array.Length != count)
        {
            throw PsException.RangeCheck($"/{key} must have {count} numbers");
        }

        return [.. array.Items.Select(o => o switch
        {
            PsInt n => n.Value,
            PsReal r => r.Value,
            _ => throw PsException.TypeCheck($"/{key} must contain numbers"),
        })];
    }
}
