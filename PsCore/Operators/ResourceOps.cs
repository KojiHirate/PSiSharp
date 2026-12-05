using System.Text;
using System.Text.RegularExpressions;
using PsCore.Engine;
using PsCore.Types;

namespace PsCore.Operators;

/// <summary>
/// リソース（LanguageLevel 2）: findresource defineresource undefineresource resourcestatus resourceforall。
/// <list type="bullet">
/// <item>Font: <c>findfont</c> / <c>definefont</c> と同じ（FontDirectory と OS のフォント）。</item>
/// <item>Encoding: 定義したものと StandardEncoding / ISOLatin1Encoding。</item>
/// <item>それ以外のカテゴリ（ProcSet・Form・Pattern・ColorSpace・Halftone・CMap など）: <c>defineresource</c> で定義したものだけ
/// （ディスク上のリソースは探さない）。無ければ undefinedresource。</item>
/// <item>Category: 使えるカテゴリの名前。</item>
/// </list>
/// </summary>
public static class ResourceOps
{
    // 決まったカテゴリ（Category カテゴリの中身）
    private static readonly string[] Categories =
    [
        "Category", "Font", "Encoding", "ProcSet", "Form", "Pattern", "ColorSpace", "Halftone", "ColorRendering", "CIDFont", "CMap",
        "IdiomSet", "InkParams", "TrapParams", "OutputDevice", "ControlLanguage", "Localization", "PDL", "HWOptions",
        "Filter", "ColorSpaceFamily", "Emulator", "IODevice", "ColorRenderingType", "FMapType", "FontType", "FormType",
        "HalftoneType", "ImageType", "PatternType", "FunctionType", "ShadingType", "TrappingType",
        // 新しいカテゴリを作るひな形（PLRM 3.9.2）。Acrobat の出力などは
        // /Generic /Category findresource dup length dict copy /名前 exch /Category defineresource で独自のカテゴリを作る
        "Generic",
    ];

    public static void Register(PsInterpreter interp)
    {
        interp.RegisterOperator("findresource", 2, FindResource);
        interp.RegisterOperator("defineresource", 3, DefineResource);
        interp.RegisterOperator("undefineresource", 2, UndefineResource);
        interp.RegisterOperator("resourcestatus", 2, ResourceStatus);
        interp.RegisterOperator("resourceforall", 4, ResourceForAll);
    }

    private static string CategoryName(PsObject category) => category switch
    {
        PsName n => n.Name,
        PsString s => s.Text,
        _ => throw PsException.TypeCheck("a resource category must be a name"),
    };

    internal static PsDict Instances(PsInterpreter i, string category)
    {
        if (!i.Resources.TryGetValue(category, out var dict))
        {
            dict = new PsDict(16);
            i.Resources[category] = dict;
        }

        return dict;
    }

    private static PsObject Invoke(PsInterpreter i, string operatorName)
    {
        var op = i.Dictionaries.SystemDict.TryGet(operatorName, out var value) && value is PsOperator found
            ? found
            : throw new InvalidOperationException($"systemdict has no operator {operatorName}");
        op.Body(i);
        return i.Operands.Peek();
    }

    /// <summary>リソースを探す（無ければ null）。Font は探さない（findfont が代替フォントを返すため、呼び出し側で扱う）。</summary>
    private static PsObject? Lookup(PsInterpreter i, PsObject key, string category)
    {
        if (Instances(i, category).TryGet(key, out var defined))
        {
            return defined;
        }

        var name = key is PsName n ? n.Name : key is PsString s ? s.Text : null;
        return category switch
        {
            "Encoding" => name switch
            {
                "StandardEncoding" => i.StandardEncoding,
                "ISOLatin1Encoding" => i.IsoLatin1Encoding,
                _ => null,
            },
            "Category" => name is not null && Categories.Contains(name) ? new PsDict(0) : null,
            "CMap" => name is not null ? CidOps.FindCMapDict(i, name) : null,   // Identity-H / V と CMap のディレクトリ
            _ => null,
        };
    }

    /// <summary><c>key category findresource → instance</c></summary>
    private static void FindResource(PsInterpreter i)
    {
        var ops = i.Operands;
        var category = CategoryName(ops.Peek(0));
        var key = ops.Peek(1);
        if (category == "Font" && !Instances(i, category).ContainsKey(key))
        {
            if (key is not (PsName or PsString))
            {
                throw PsException.TypeCheck("a font name must be a name or a string");
            }

            var categoryObject = ops.Pop();
            try
            {
                Invoke(i, "findfont");   // key findfont（代替フォントも返す）
            }
            catch (PsException)
            {
                ops.Push(categoryObject);
                throw;
            }

            return;
        }

        var instance = Lookup(i, key, category) ?? throw new PsException("undefinedresource", detail: $"{key} is not a {category} resource");
        ops.Discard(2);
        ops.Push(instance);
    }

    /// <summary><c>key instance category defineresource → instance</c>（Font は definefont と同じ）</summary>
    private static void DefineResource(PsInterpreter i)
    {
        var ops = i.Operands;
        var category = CategoryName(ops.Peek(0));
        var instance = ops.Peek(1);
        var key = ops.Peek(2);
        if (category == "Font")
        {
            if (instance is not (PsDict or PsFont))
            {
                throw PsException.TypeCheck("a Font resource must be a font dictionary");
            }

            var categoryObject = ops.Pop();
            try
            {
                Invoke(i, "definefont");   // key font definefont → font
            }
            catch (PsException)
            {
                ops.Push(categoryObject);   // エラー時はオペランドを元に戻す
                throw;
            }

            Instances(i, category).Put(key, ops.Peek());
            return;
        }

        if (category == "Encoding" && instance is not PsArray)
        {
            throw PsException.TypeCheck("an Encoding resource must be an array");
        }

        if (category is "CIDFont" or "CMap" && instance is not PsDict)
        {
            throw PsException.TypeCheck($"a {category} resource must be a dictionary");
        }

        if (category == "CIDFont")
        {
            CidOps.CheckCidFont(i, (PsDict)instance);   // 字形を読めることを確かめる（invalidfont）
        }

        ops.Discard(3);
        Instances(i, category).Put(key, instance);
        ops.Push(instance);
    }

    /// <summary><c>key category undefineresource</c>（無くてもエラーにしない）</summary>
    private static void UndefineResource(PsInterpreter i)
    {
        var ops = i.Operands;
        var category = CategoryName(ops.Peek(0));
        var key = ops.Peek(1);
        ops.Discard(2);
        Instances(i, category).Remove(key);
        if (category == "Font")
        {
            i.FontDirectory.Remove(key);
        }
    }

    /// <summary><c>key category resourcestatus → status size true</c> または <c>false</c>（status 0 = 定義済み、size は不明の −1）</summary>
    private static void ResourceStatus(PsInterpreter i)
    {
        var ops = i.Operands;
        var category = CategoryName(ops.Peek(0));
        var key = ops.Peek(1);
        var exists = Lookup(i, key, category) is not null || (category == "Font" && i.FontDirectory.ContainsKey(key));
        ops.Discard(2);
        if (exists)
        {
            ops.Push(0);
            ops.Push(-1);
        }

        ops.Push(exists);
    }

    /// <summary>
    /// <c>template proc scratch category resourceforall</c>: テンプレート（<c>*</c> <c>?</c> を含む名前）に合うインスタンスの名前ごとに、
    /// 名前を文字列にして proc を呼ぶ。scratch より長い名前があれば rangecheck。
    /// </summary>
    private static void ResourceForAll(PsInterpreter i)
    {
        var ops = i.Operands;
        var category = CategoryName(ops.Peek(0));
        var scratch = ops.Peek<PsString>(1);
        var proc = ops.Peek<PsArray>(2);
        var template = ops.Peek<PsString>(3).Text;

        var names = Instances(i, category).Entries.Select(e => e.Key)
            .Concat(category switch
            {
                "Font" => i.FontDirectory.Entries.Select(e => e.Key),
                "Encoding" => [PsName.Literal("StandardEncoding"), PsName.Literal("ISOLatin1Encoding")],
                "Category" => Categories.Select(c => (PsObject)PsName.Literal(c)),
                _ => [],
            })
            .Select(k => k switch { PsName n => n.Name, PsString s => s.Text, _ => null })
            .OfType<string>()
            .Distinct()
            .Where(n => Matches(template, n))
            .Order(StringComparer.Ordinal)
            .Select(n => new PsString(Encoding.Latin1.GetBytes(n)))
            .ToArray();
        if (names.Any(n => n.Length > scratch.Length))
        {
            throw PsException.RangeCheck("a resource name is longer than the scratch string");
        }

        ops.Discard(4);
        i.Execution.Push(new ForallFrame(new PsArray([.. names]), proc));
    }

    private static bool Matches(string template, string name) =>
        Regex.IsMatch(name, "^" + Regex.Escape(template).Replace(@"\*", ".*").Replace(@"\?", ".") + "$");
}
