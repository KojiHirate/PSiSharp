namespace PsCore.Lexer;

/// <summary>
/// 二進トークンのシステム名の表（番号 → 名前）。0〜225 は PLRM の付録 F、256 以降は Ghostscript の拡張。
/// Ghostscript 10.07 の Resource/Init/gs_btokn.ps から機械的に作った（null は未定義の番号）。
/// </summary>
internal static class SystemNames
{
    public static readonly string?[] Names =
    [
        "abs", "add", "aload", "anchorsearch", "and", "arc", "arcn", "arct",   // 0
        "arcto", "array", "ashow", "astore", "awidthshow", "begin", "bind", "bitshift",   // 8
        "ceiling", "charpath", "clear", "cleartomark", "clip", "clippath", "closepath", "concat",   // 16
        "concatmatrix", "copy", "count", "counttomark", "currentcmykcolor", "currentdash", "currentdict", "currentfile",   // 24
        "currentfont", "currentgray", "currentgstate", "currenthsbcolor", "currentlinecap", "currentlinejoin", "currentlinewidth", "currentmatrix",   // 32
        "currentpoint", "currentrgbcolor", "currentshared", "curveto", "cvi", "cvlit", "cvn", "cvr",   // 40
        "cvrs", "cvs", "cvx", "def", "defineusername", "dict", "div", "dtransform",   // 48
        "dup", "end", "eoclip", "eofill", "eoviewclip", "eq", "exch", "exec",   // 56
        "exit", "file", "fill", "findfont", "flattenpath", "floor", "flush", "flushfile",   // 64
        "for", "forall", "ge", "get", "getinterval", "grestore", "gsave", "gstate",   // 72
        "gt", "identmatrix", "idiv", "idtransform", "if", "ifelse", "image", "imagemask",   // 80
        "index", "ineofill", "infill", "initviewclip", "inueofill", "inufill", "invertmatrix", "itransform",   // 88
        "known", "le", "length", "lineto", "load", "loop", "lt", "makefont",   // 96
        "matrix", "maxlength", "mod", "moveto", "mul", "ne", "neg", "newpath",   // 104
        "not", "null", "or", "pathbbox", "pathforall", "pop", "print", "printobject",   // 112
        "put", "putinterval", "rcurveto", "read", "readhexstring", "readline", "readstring", "rectclip",   // 120
        "rectfill", "rectstroke", "rectviewclip", "repeat", "restore", "rlineto", "rmoveto", "roll",   // 128
        "rotate", "round", "save", "scale", "scalefont", "search", "selectfont", "setbbox",   // 136
        "setcachedevice", "setcachedevice2", "setcharwidth", "setcmykcolor", "setdash", "setfont", "setgray", "setgstate",   // 144
        "sethsbcolor", "setlinecap", "setlinejoin", "setlinewidth", "setmatrix", "setrgbcolor", "setshared", "shareddict",   // 152
        "show", "showpage", "stop", "stopped", "store", "string", "stringwidth", "stroke",   // 160
        "strokepath", "sub", "systemdict", "token", "transform", "translate", "truncate", "type",   // 168
        "uappend", "ucache", "ueofill", "ufill", "undef", "upath", "userdict", "ustroke",   // 176
        "viewclip", "viewclippath", "where", "widthshow", "write", "writehexstring", "writeobject", "writestring",   // 184
        "wtranslation", "xor", "xshow", "xyshow", "yshow", "FontDirectory", "SharedFontDirectory", "Courier",   // 192
        "Courier-Bold", "Courier-BoldOblique", "Courier-Oblique", "Helvetica", "Helvetica-Bold", "Helvetica-BoldOblique", "Helvetica-Oblique", "Symbol",   // 200
        "Times-Bold", "Times-BoldItalic", "Times-Italic", "Times-Roman", "execuserobject", "currentcolor", "currentcolorspace", "currentglobal",   // 208
        "execform", "filter", "findresource", "globaldict", "makepattern", "setcolor", "setcolorspace", "setglobal",   // 216
        "setpagedevice", "setpattern", null, null, null, null, null, null,   // 224
        null, null, null, null, null, null, null, null,   // 232
        null, null, null, null, null, null, null, null,   // 240
        null, null, null, null, null, null, null, null,   // 248
        "=", "==", "ISOLatin1Encoding", "StandardEncoding", "[", "]", "atan", "banddevice",   // 256
        "bytesavailable", "cachestatus", "closefile", "colorimage", "condition", "copypage", "cos", "countdictstack",   // 264
        "countexecstack", "cshow", "currentblackgeneration", "currentcacheparams", "currentcolorscreen", "currentcolortransfer", "currentcontext", "currentflat",   // 272
        "currenthalftone", "currenthalftonephase", "currentmiterlimit", "currentobjectformat", "currentpacking", "currentscreen", "currentstrokeadjust", "currenttransfer",   // 280
        "currentundercolorremoval", "defaultmatrix", "definefont", "deletefile", "detach", "deviceinfo", "dictstack", "echo",   // 288
        "erasepage", "errordict", "execstack", "executeonly", "exp", "false", "filenameforall", "fileposition",   // 296
        "fork", "framedevice", "grestoreall", "handleerror", "initclip", "initgraphics", "initmatrix", "instroke",   // 304
        "inustroke", "join", "kshow", "ln", "lock", "log", "mark", "monitor",   // 312
        "noaccess", "notify", "nulldevice", "packedarray", "quit", "rand", "rcheck", "readonly",   // 320
        "realtime", "renamefile", "renderbands", "resetfile", "reversepath", "rootfont", "rrand", "run",   // 328
        "scheck", "setblackgeneration", "setcachelimit", "setcacheparams", "setcolorscreen", "setcolortransfer", "setfileposition", "setflat",   // 336
        "sethalftone", "sethalftonephase", "setmiterlimit", "setobjectformat", "setpacking", "setscreen", "setstrokeadjust", "settransfer",   // 344
        "setucacheparams", "setundercolorremoval", "sin", "sqrt", "srand", "stack", "status", "statusdict",   // 352
        "true", "ucachestatus", "undefinefont", "usertime", "ustrokepath", "version", "vmreclaim", "vmstatus",   // 360
        "wait", "wcheck", "xcheck", "yield", "defineuserobject", "undefineuserobject", "UserObjects", "cleardictstack",   // 368
        "A", "B", "C", "D", "E", "F", "G", "H",   // 376
        "I", "J", "K", "L", "M", "N", "O", "P",   // 384
        "Q", "R", "S", "T", "U", "V", "W", "X",   // 392
        "Y", "Z", "a", "b", "c", "d", "e", "f",   // 400
        "g", "h", "i", "j", "k", "l", "m", "n",   // 408
        "o", "p", "q", "r", "s", "t", "u", "v",   // 416
        "w", "x", "y", "z", "setvmthreshold", "<<", ">>", "currentcolorrendering",   // 424
        "currentdevparams", "currentoverprint", "currentpagedevice", "currentsystemparams", "currentuserparams", "defineresource", "findencoding", "gcheck",   // 432
        "glyphshow", "languagelevel", "product", "pstack", "resourceforall", "resourcestatus", "revision", "serialnumber",   // 440
        "setcolorrendering", "setdevparams", "setoverprint", "setsystemparams", "setuserparams", "startjob", "undefineresource", "GlobalFontDirectory",   // 448
        "ASCII85Decode", "ASCII85Encode", "ASCIIHexDecode", "ASCIIHexEncode", "CCITTFaxDecode", "CCITTFaxEncode", "DCTDecode", "DCTEncode",   // 456
        "LZWDecode", "LZWEncode", "NullEncode", "RunLengthDecode", "RunLengthEncode", "SubFileDecode", "CIEBasedA", "CIEBasedABC",   // 464
        "DeviceCMYK", "DeviceGray", "DeviceRGB", "Indexed", "Pattern", "Separation", "CIEBasedDEF", "CIEBasedDEFG",   // 472
        "DeviceN",   // 480
    ];
}
