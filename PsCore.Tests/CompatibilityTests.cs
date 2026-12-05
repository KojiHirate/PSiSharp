using PsCore.Graphics;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>
/// 実際のファイル（アプリケーションやプリンタドライバの出力）がよく使う周辺のオペレータ:
/// bind・数値の丸めなど・行列・現在の値・アクセス属性・ページデバイス・statusdict・ハーフトーンなど・VM / パラメータ・リソース。
/// </summary>
public class CompatibilityTests
{
    // ---- 1. 基本オペレータ ----

    [Theory]
    [InlineData("3.7 floor", "3.0")]
    [InlineData("-3.2 floor", "-4.0")]
    [InlineData("3 floor", "3")]                  // 整数はそのまま
    [InlineData("3.2 ceiling", "4.0")]
    [InlineData("3.5 round", "4.0")]
    [InlineData("-3.5 round", "-3.0")]            // .5 は大きい方へ
    [InlineData("-3.7 truncate", "-3.0")]
    [InlineData("2 3 exp", "8.0")]
    [InlineData("9 0.5 exp", "3.0")]
    [InlineData("100 log", "2.0")]
    [InlineData("1 ln", "0.0")]
    [InlineData("1 3 bitshift", "8")]
    [InlineData("-8 -1 bitshift", "2147483644")]  // 右は論理シフト
    [InlineData("1 40 bitshift", "0")]
    public void Numbers(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Fact]
    public void BindReplacesOperatorNames()
    {
        Assert.Equal("{--add-- 1 --mul--}", Ps.Eval("{ add 1 mul } bind"));
        // 入れ子のプロシージャも。オペレータでない名前（ユーザーの定義）はそのまま
        Assert.Equal("{--dup-- {--pop-- myproc} --if--}", Ps.Eval("/myproc { } def { dup { pop myproc } if } bind"));
        // bind した後に add を定義し直しても影響しない
        Assert.Equal("3", Ps.Eval("/p { 1 2 add } bind def /add { mul } def p"));
        // 自分自身を含むプロシージャでも終わる
        Assert.Equal("true", Ps.Eval("/p { add 0 } def /p load 1 /p load put /p load bind pop true"));
    }

    [Theory]
    [InlineData("1 2 matrix transform", "1.0 2.0")]
    [InlineData("10 20 [2 0 0 3 5 7] transform", "25.0 67.0")]
    [InlineData("25 67 [2 0 0 3 5 7] itransform", "10.0 20.0")]
    [InlineData("10 20 [2 0 0 3 5 7] dtransform", "20.0 60.0")]
    [InlineData("20 60 [2 0 0 3 5 7] idtransform", "10.0 20.0")]
    [InlineData("[2 0 0 4 6 8] matrix invertmatrix", "[0.5 0.0 0.0 0.25 -3.0 -2.0]")]
    [InlineData("[1 2 3 4 5 6] identmatrix", "[1.0 0.0 0.0 1.0 0.0 0.0]")]
    public void Matrices(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Fact]
    public void TransformUsesCtmAndDefaultMatrix()
    {
        // 既定のページ（US Letter 612 × 792）: ユーザー空間 (0, 0) はデバイスの左下 (0, 792)
        Assert.Equal("0.0 792.0", Ps.Eval("0 0 transform"));
        Assert.Equal("10.0 782.0", Ps.Eval("10 10 transform"));
        Assert.Equal("10.0 10.0", Ps.Eval("10 10 transform itransform"));
        Assert.Equal("[1.0 0.0 0.0 -1.0 0.0 792.0]", Ps.Eval("matrix defaultmatrix"));
        Assert.Equal("10.0 782.0", Ps.Eval("100 100 translate 2 2 scale initmatrix 10 10 transform"));
        Ps.Error("1 1 [0 0 0 0 0 0] itransform", "undefinedresult", "itransform");
        Ps.Error("[0 0 0 0 0 0] matrix invertmatrix", "undefinedresult", "invertmatrix");
    }

    [Theory]
    [InlineData("0.25 setgray currentgray", "0.25")]
    [InlineData("1 0 0 setrgbcolor currentgray", "0.3")]
    [InlineData("0.2 0.4 0.6 setrgbcolor currentrgbcolor", "0.2 0.4 0.6")]
    [InlineData("0.5 setgray currentrgbcolor", "0.5 0.5 0.5")]
    [InlineData("0.1 0.2 0.3 0.4 setcmykcolor currentcmykcolor", "0.1 0.2 0.3 0.4")]
    [InlineData("0.25 setgray currentcmykcolor", "0.0 0.0 0.0 0.75")]
    [InlineData("1 0 0 setrgbcolor currentcmykcolor", "0.0 1.0 1.0 0.0")]
    [InlineData("1 setlinecap 2 setlinejoin currentlinecap currentlinejoin", "1 2")]
    [InlineData("0.5 setflat currentflat true setstrokeadjust currentstrokeadjust true setoverprint currentoverprint", "0.5 true true")]
    [InlineData("gsave 50 setflat grestore currentflat", "1.0")]
    public void CurrentValues(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Fact]
    public void HsbColor()
    {
        using var r = SkiaRenderer.Render("0.3333333 1 1 sethsbcolor 0 0 10 10 rectfill", 10, 10);
        Assert.Equal(new SKColor(0, 255, 0), r.Bitmap.GetPixel(5, 5));
        Assert.Equal("0.0 1.0 1.0", Ps.Eval("1 0 0 setrgbcolor currenthsbcolor"));
        Assert.Equal("true", Ps.Eval("0.6 0.5 0.8 sethsbcolor currenthsbcolor 0.8 sub abs 1e-9 lt 3 1 roll 0.5 sub abs 1e-9 lt 3 1 roll 0.6 sub abs 1e-9 lt and and"));
    }

    [Theory]
    [InlineData("[1 2] readonly", "[1 2]")]
    [InlineData("(abc) executeonly", "(abc)")]
    [InlineData("1 dict noaccess type", "dicttype")]
    [InlineData("[1] rcheck (x) wcheck", "true true")]
    [InlineData("1 2 3 3 packedarray", "[1 2 3]")]
    [InlineData("true setpacking currentpacking false setpacking currentpacking", "true false")]
    public void AccessAndPacking(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    // ---- 2. 何もしなくてよいが無いと止まるもの ----

    [Fact]
    public void PageDevice()
    {
        Assert.Equal("[612.0 792.0]", Ps.Eval("currentpagedevice /PageSize get"));
        Assert.Equal("[595 842] 1", Ps.Eval("<< /PageSize [595 842] /NumCopies 1 >> setpagedevice currentpagedevice dup /PageSize get exch /NumCopies get"));
        // setpagedevice は initgraphics する
        Assert.Equal("[1.0 0.0 0.0 -1.0 0.0 792.0]", Ps.Eval("2 2 scale << >> setpagedevice matrix currentmatrix"));
        Ps.Error("<< /PageSize [1] >> setpagedevice", "rangecheck", "setpagedevice");
    }

    [Theory]
    [InlineData("version", "(3011)")]
    [InlineData("languagelevel", "3")]
    [InlineData("product", "(PSiSharp)")]
    [InlineData("revision serialnumber", "1 0")]
    [InlineData("realtime type usertime type", "integertype integertype")]
    [InlineData("statusdict /product get", "(PSiSharp)")]
    [InlineData("statusdict begin 30 setjobtimeout 0 setpapertray waittimeout end", "0")]
    [InlineData("statusdict begin a4 end currentpagedevice /PageSize get", "[595 842]")]
    [InlineData("statusdict /setduplexmode known", "true")]
    [InlineData("statusdict begin 20 string printername end", "(PSiSharp)")]
    [InlineData("serverdict begin 0 exitserver end count", "0")]
    [InlineData("true (pass) startjob", "false")]
    public void ProductInformation(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Theory]
    // version / languagelevel / product / revision は systemdict の値（Ghostscript と同じ）。serialnumber はオペレータ
    [InlineData("systemdict /languagelevel get dup type exch 2 ge", "integertype true")]
    [InlineData("systemdict /version get type systemdict /product get type systemdict /revision get type", "stringtype stringtype integertype")]
    [InlineData("/languagelevel load /languagelevel where pop systemdict eq", "3 true")]
    [InlineData("systemdict /serialnumber get type", "operatortype")]
    // Acrobat の出力（Adobe CoolType）の書き方
    [InlineData("/Level2? systemdict /languagelevel known dup { pop systemdict /languagelevel get 2 ge } if def Level2?", "true")]
    public void ProductInformationIsStoredAsValues(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Theory]
    // Generic カテゴリをひな形にして独自のカテゴリを作る（Acrobat の出力: [/CSA /Gradient /Procedure] { ... } forall）
    [InlineData("/Generic /Category resourcestatus", "0 -1 true")]
    [InlineData("""
        [/CSA /Gradient] { /Generic /Category findresource dup length dict copy /Category defineresource pop } forall
        /a 5 /CSA defineresource pop /a /CSA findresource /Gradient /Category resourcestatus
        """, "5 0 -1 true")]
    [InlineData("""
        /Generic /Category findresource dup length dict copy dup /InstanceType /dicttype put /MyCat exch /Category defineresource pop
        /x << /v 1 >> /MyCat defineresource pop /x /MyCat findresource /v get
        """, "1")]
    [InlineData("(Gen*) { } 20 string /Category resourceforall count", "(Generic) 1")]
    public void GenericCategoryDefinesNewCategories(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Theory]
    // PLRM の標準のパラメータ（値は Ghostscript の既定）。Acrobat の出力は無いとエラーになる読み方をする
    [InlineData("currentsystemparams /MaxPatternCache get", "100000")]
    [InlineData("currentuserparams /MaxPatternItem get", "20000")]
    [InlineData("<< /MaxPatternItem currentsystemparams /MaxPatternCache get >> setuserparams currentuserparams /MaxPatternItem get", "100000")]
    [InlineData("currentsystemparams /RealFormat get currentuserparams /IdiomRecognition get", "(IEEE) true")]
    public void StandardParametersHaveDefaults(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Theory]
    [InlineData("currentscreen pop pop", "60")]
    [InlineData("100 30 { pop } setscreen currentscreen pop", "100 30")]
    [InlineData("{ 1 exch sub } settransfer currenttransfer", "{1 exch sub}")]
    [InlineData("{ } { } { } { } setcolortransfer currentcolortransfer count", "{} {} {} {} 4")]
    [InlineData("currenthalftone /HalftoneType get", "1")]
    [InlineData("<< /HalftoneType 3 >> sethalftone currenthalftone /HalftoneType get", "3")]
    [InlineData("{ } setblackgeneration { pop 0 } setundercolorremoval currentblackgeneration currentundercolorremoval", "{} {pop 0}")]
    [InlineData("<< /ColorRenderingType 1 >> setcolorrendering currentcolorrendering /ColorRenderingType get", "1")]
    public void HalftoneAndTransfer(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Theory]
    [InlineData("true setglobal currentglobal false setglobal currentglobal", "true false")]
    [InlineData("1 gcheck [1] gcheck", "true false")]
    [InlineData("systemdict gcheck", "true")]
    [InlineData("0 vmreclaim 100000 setvmthreshold count", "0")]
    [InlineData("shareddict globaldict eq SharedFontDirectory FontDirectory eq", "true true")]
    [InlineData("<< /MaxOpStack 1000 >> setuserparams currentuserparams /MaxOpStack get", "1000")]
    [InlineData("<< /BuildTime 1 >> setsystemparams currentsystemparams /BuildTime get", "1")]
    [InlineData("(%disk0%) << /Writeable false >> setdevparams (%disk0%) currentdevparams /Writeable get", "false")]
    [InlineData("mark 1000 setucacheparams count", "0")]
    [InlineData("ucachestatus counttomark", "-mark- 0 0 0 0 0 5")]
    [InlineData("1183615869 internaldict type", "dicttype")]
    [InlineData("false echo prompt 0 0 10 10 setbbox count", "0")]
    public void VmAndParameters(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Fact]
    public void InternalDictPasswordIsChecked()
    {
        Ps.Error("12345 internaldict", "invalidaccess", "internaldict");
    }

    [Theory]
    [InlineData("/StandardEncoding /Encoding findresource StandardEncoding eq", "true")]
    [InlineData("/MyProcs << /x 1 >> /ProcSet defineresource pop /MyProcs /ProcSet findresource /x get", "1")]
    [InlineData("/MyProcs /ProcSet resourcestatus", "false")]
    [InlineData("/P 5 /ProcSet defineresource pop /P /ProcSet resourcestatus", "0 -1 true")]
    [InlineData("/P 5 /ProcSet defineresource pop /P /ProcSet undefineresource /P /ProcSet resourcestatus", "false")]
    [InlineData("/Helvetica /Font findresource /FontName get", "/Helvetica")]
    [InlineData("/MyFont /Helvetica findfont /Font defineresource pop /MyFont findfont /FontName get", "/MyFont")]
    [InlineData("/Font /Category resourcestatus", "0 -1 true")]
    [InlineData("[ (*Encoding) { dup length string copy } 50 string /Encoding resourceforall ]", "[(ISOLatin1Encoding) (StandardEncoding)]")]
    [InlineData("/A1 1 /Form defineresource pop /B1 2 /Form defineresource pop [ (A*) { dup length string copy } 10 string /Form resourceforall ]", "[(A1)]")]
    public void Resources(string source, string expected)
    {
        Assert.Equal(expected, Ps.Eval(source));
    }

    [Theory]
    [InlineData("/Nope /ProcSet findresource", "undefinedresource", "findresource")]
    [InlineData("/E 5 /Encoding defineresource", "typecheck", "defineresource")]
    [InlineData("/F 5 /Font defineresource", "typecheck", "defineresource")]
    [InlineData("/X 5 findresource", "typecheck", "findresource")]
    [InlineData("[1] 5 setscreen", "stackunderflow", "setscreen")]
    [InlineData("1 2 3 setscreen", "typecheck", "setscreen")]
    public void Errors(string source, string error, string op)
    {
        Ps.Error(source, error, op);
    }

    /// <summary>プリンタドライバが出力するような前置き（bind・statusdict・setpagedevice・リソース・setscreen など）がそのまま通る。</summary>
    [Fact]
    public void DriverStylePrologRuns()
    {
        using var r = SkiaRenderer.Render("""
            %!PS-Adobe-3.0
            /languagelevel where { pop languagelevel } { 1 } ifelse 2 ge {
              /mysetup { << /PageSize [612 792] >> setpagedevice } bind def
            } { /mysetup { } def } ifelse
            userdict /PSDrv 50 dict dup begin put
            /bd { bind def } bind def
            /F { findfont exch scalefont setfont } bd
            /M { moveto } bd /L { lineto } bd /S { stroke } bd
            /RF { rectfill } bd
            /ProcSetName /ProcSet resourcestatus { pop pop } { /ProcSetName 1 dict /ProcSet defineresource pop } ifelse
            end
            statusdict begin 0 setjobtimeout end
            mysetup
            PSDrv begin
            60 45 { dup mul exch dup mul add 1 exch sub } setscreen
            { } settransfer
            true setstrokeadjust
            0.2 0.4 0.8 setrgbcolor 10 10 50 50 RF
            0 setgray 2 setlinewidth 10 80 M 90 80 L S
            12 /Helvetica F 10 90 M (OK) show
            end
            showpage
            """, 100, 100);
        // /PageSize [612 792] で Letter のページになる（y はページの高さ 792 から数える）
        Assert.Equal((612, 792), (r.Bitmap.Width, r.Bitmap.Height));
        Assert.Equal(new SKColor(51, 102, 204), r.Bitmap.GetPixel(30, 792 - 40));
        Assert.Equal(new SKColor(0, 0, 0), r.Bitmap.GetPixel(50, 792 - 80));
    }
}
