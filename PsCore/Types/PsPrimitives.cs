using System.Globalization;

namespace PsCore.Types;

public sealed record PsInt(int Value) : PsObject
{
    public override string TypeName => "integertype";
    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}

public sealed record PsReal(double Value) : PsObject
{
    public override string TypeName => "realtype";

    public override string ToString()
    {
        var s = Value.ToString("R", CultureInfo.InvariantCulture);
        return s.Contains('.') || s.Contains('E') || s.Contains("Infinity") || s.Contains("NaN") ? s : s + ".0";
    }
}

public sealed record PsBool(bool Value) : PsObject
{
    public static readonly PsBool True = new(true);
    public static readonly PsBool False = new(false);

    public static PsBool Of(bool value) => value ? True : False;

    public override string TypeName => "booleantype";
    public override string ToString() => Value ? "true" : "false";
}

public sealed record PsNull : PsObject
{
    public static readonly PsNull Instance = new();

    private PsNull() { }

    public override string TypeName => "nulltype";
    public override string ToString() => "null";
}

public sealed record PsMark : PsObject
{
    public static readonly PsMark Instance = new();

    private PsMark() { }

    public override string TypeName => "marktype";
    public override string ToString() => "-mark-";
}
