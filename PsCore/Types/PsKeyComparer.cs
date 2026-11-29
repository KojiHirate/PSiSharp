namespace PsCore.Types;

/// <summary>
/// 辞書キー用の等価比較。PostScript の <c>eq</c> に準じ、
/// 名前と文字列は内容で、整数と実数は数値で比較し、実行属性は無視する。
/// </summary>
public sealed class PsKeyComparer : IEqualityComparer<PsObject>
{
    public static readonly PsKeyComparer Instance = new();

    private PsKeyComparer() { }

    public bool Equals(PsObject? x, PsObject? y)
    {
        if (ReferenceEquals(x, y))
        {
            return true;
        }

        if (x is null || y is null)
        {
            return false;
        }

        if (TryGetText(x, out var tx) && TryGetText(y, out var ty))
        {
            return string.Equals(tx, ty, StringComparison.Ordinal);
        }

        if (TryGetNumber(x, out var nx) && TryGetNumber(y, out var ny))
        {
            return nx == ny;
        }

        return x.AsLiteral().Equals(y.AsLiteral());
    }

    public int GetHashCode(PsObject obj)
    {
        if (TryGetText(obj, out var text))
        {
            return StringComparer.Ordinal.GetHashCode(text);
        }

        if (TryGetNumber(obj, out var number))
        {
            return number.GetHashCode();
        }

        return obj.AsLiteral().GetHashCode();
    }

    private static bool TryGetText(PsObject obj, out string text)
    {
        switch (obj)
        {
            case PsName n:
                text = n.Name;
                return true;
            case PsString s:
                text = s.Text;
                return true;
            default:
                text = "";
                return false;
        }
    }

    private static bool TryGetNumber(PsObject obj, out double value)
    {
        switch (obj)
        {
            case PsInt i:
                value = i.Value;
                return true;
            case PsReal r:
                value = r.Value;
                return true;
            default:
                value = 0;
                return false;
        }
    }
}
