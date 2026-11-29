using PsCli;
using PsCore.Engine;
using PsCore.Graphics;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Tests;

/// <summary>cidfmap（CIDFont 名 → 実体フォントファイル・代替フォントのリスト）。</summary>
public class CidFontMapTests : IDisposable
{
    private static readonly string WindowsFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
    private static readonly string MsMinchoFile = Path.Combine(WindowsFonts, "msmincho.ttc");
    private static readonly string ArialFile = Path.Combine(WindowsFonts, "arial.ttf");

    private readonly string directory = Directory.CreateTempSubdirectory("psisharp-cidfmap-").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private static string Ps(string path) => path.Replace('\\', '/');

    private static IEnumerable<string?> CandidateNames(CidFontMap map, string name) =>
        Assert.IsType<CidFontAlias>(map.Entries[name]).Candidates.Select(c => c.EntryName);

    // ---- 構文 ----

    [Fact]
    public void ParsesGhostscriptCompatibleEntries()
    {
        var map = CidFontMap.Parse("""
            % comment
            /MS-Mincho << /FileType /TrueType /Path (C:/Windows/Fonts/msmincho.ttc) /SubfontID 1 /CSI [(Japan1) 3] >> ;
            /Ryumin-Light /MS-Mincho ;
            """);

        var file = Assert.IsType<CidFontFile>(map.Entries["MS-Mincho"]);
        Assert.Equal(["C:/Windows/Fonts/msmincho.ttc"], file.Paths);
        Assert.Equal(1, file.SubfontId);
        Assert.Equal("TrueType", file.FileType);
        Assert.Equal("Japan1", file.Ordering);
        Assert.Equal(3, file.Supplement);

        var alias = Assert.IsType<CidFontAlias>(map.Entries["Ryumin-Light"]);
        Assert.Equal([new CidFontCandidate("MS-Mincho", null)], alias.Candidates);
    }

    [Fact]
    public void ParsesAlternativeListsAndPathListsExtension()
    {
        var map = CidFontMap.Parse("""
            /A << /Path [(a.ttf) (b/c.ttf)] >> ;
            /B << /Path (b.ttf) >> ;
            /Ryumin-Medium [ /A /B (MS Mincho) ] ;
            /HeiseiMin-W3 (ＭＳ 明朝) ;
            """);

        Assert.Equal(["a.ttf", "b/c.ttf"], Assert.IsType<CidFontFile>(map.Entries["A"]).Paths);
        Assert.Equal(
            [new CidFontCandidate("A", null), new CidFontCandidate("B", null), new CidFontCandidate(null, "MS Mincho")],
            Assert.IsType<CidFontAlias>(map.Entries["Ryumin-Medium"]).Candidates);
        // 文字列は UTF-8 として解釈する（日本語のファミリー名・パスを書ける）
        Assert.Equal("ＭＳ 明朝", Assert.IsType<CidFontAlias>(map.Entries["HeiseiMin-W3"]).Candidates[0].SystemFamily);
    }

    [Fact]
    public void LaterEntryWinsLikeGhostscript()
    {
        var map = CidFontMap.Parse("/X << /Path (a.ttf) >> ; /X << /Path (b.ttf) >> ;");
        Assert.Equal(["b.ttf"], Assert.IsType<CidFontFile>(map.Entries["X"]).Paths);
    }

    [Theory]
    [InlineData("/A << /Path (a.ttf) >>", "expected ';'")]
    [InlineData("A << /Path (a.ttf) >> ;", "expected /CIDFontName")]
    [InlineData("/A << /FileType /TrueType >> ;", "/Path is required")]
    [InlineData("/A << /Path 5 >> ;", "/Path must be")]
    [InlineData("/A << /Path (a.ttf) /SubfontID -1 >> ;", "/SubfontID")]
    [InlineData("/A [ /B 5 ] ;", "alternatives must be")]
    [InlineData("/A /Undefined ;", "undefined CIDFont name /Undefined")]
    [InlineData("/A /B ;\n/B [ /C ] ;\n/C /A ;", "circular alias")]
    [InlineData("/A << /Path (a.ttf) ;", "unterminated dictionary")]
    [InlineData("/A [ /B ;\n/B (Arial) ;", "unterminated array")]
    [InlineData("/A { } ;", "procedures")]
    [InlineData("/A (unterminated ;", "unterminated string")]
    public void FormatErrorsAreReported(string text, string expectedMessage)
    {
        var ex = Assert.Throws<CidFontMapFormatException>(() => CidFontMap.Parse(text));
        Assert.Contains(expectedMessage, ex.Message);
    }

    [Fact]
    public void FormatErrorsIncludeFileAndLine()
    {
        var path = Path.Combine(directory, "cidfmap");
        File.WriteAllText(path, "% header\n/Good << /Path (a.ttf) >> ;\n\n/Bad /Missing ;\n");
        var ex = Assert.Throws<CidFontMapFormatException>(() => CidFontMap.Load(path));
        Assert.Contains("cidfmap(4)", ex.Message);
    }

    // ---- 解決 ----

    [Fact]
    public void ResolvesFontFileAndFallsThroughMissingCandidates()
    {
        if (!File.Exists(ArialFile))
        {
            return;
        }

        var map = CidFontMap.Parse($"""
            /Missing << /Path [(no/such/file.ttf) (also/missing.ttf)] >> ;
            /Arial-File << /Path ({Ps(ArialFile)}) >> ;
            /Ryumin-Medium [ /Missing /Arial-File ] ;
            """);

        var typeface = map.Resolve("Ryumin-Medium", out var source);
        Assert.NotNull(typeface);
        Assert.Equal("Arial", typeface.FamilyName);
        Assert.Equal(Path.GetFullPath(ArialFile), source);
        Assert.Null(map.Resolve("Missing"));
        Assert.Null(map.Resolve("NotInMap"));
    }

    [Fact]
    public void ResolvesRelativePathsAndEnvironmentVariables()
    {
        if (!File.Exists(ArialFile))
        {
            return;
        }

        // 相対パスは cidfmap のあるディレクトリが基準
        Directory.CreateDirectory(Path.Combine(directory, "fonts"));
        File.Copy(ArialFile, Path.Combine(directory, "fonts", "copy.ttf"));
        var mapPath = Path.Combine(directory, "cidfmap");
        File.WriteAllText(mapPath, "/Rel << /Path (fonts/copy.ttf) >> ;\n/Env << /Path (%PSISHARP_TEST_FONTDIR%/copy.ttf) >> ;\n");

        var map = CidFontMap.Load(mapPath);
        Assert.Equal(Path.Combine(directory, "fonts", "copy.ttf"), map.Resolve("Rel", out var relSource) is not null ? relSource : null);

        Environment.SetEnvironmentVariable("PSISHARP_TEST_FONTDIR", Path.Combine(directory, "fonts"));
        try
        {
            Assert.NotNull(map.Resolve("Env"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PSISHARP_TEST_FONTDIR", null);
        }
    }

    [Fact]
    public void SystemFamilyCandidatesAndSubfontIds()
    {
        var map = CidFontMap.Parse($"""
            /Mincho  << /Path ({Ps(MsMinchoFile)}) /SubfontID 0 >> ;
            /PMincho << /Path ({Ps(MsMinchoFile)}) /SubfontID 1 >> ;
            /ByFamily [ (No Such Family 123) (Arial) ] ;
            """);

        if (SKTypeface.FromFamilyName("Arial").FamilyName == "Arial")
        {
            Assert.Equal("(Arial)", map.Resolve("ByFamily", out var source) is not null ? source : null);
        }

        if (File.Exists(MsMinchoFile))
        {
            // .ttc の何番目のフォントかを SubfontID で選ぶ（0 = ＭＳ 明朝、1 = ＭＳ Ｐ明朝）
            Assert.NotEqual(map.Resolve("Mincho")!.FamilyName, map.Resolve("PMincho")!.FamilyName);
            Assert.EndsWith("#1", map.Resolve("PMincho", out var sub) is not null ? sub : "");
        }
    }

    // ---- findfont からの参照 ----

    [Fact]
    public void FindfontUsesInterpreterCidfmap()
    {
        if (!File.Exists(ArialFile))
        {
            return;
        }

        // CIDFont 名 → 実体フォント（ここでは確認しやすいよう欧文フォントを割り当てる）
        var map = CidFontMap.Parse($"/Ryumin-Medium << /Path ({Ps(ArialFile)}) >> ;");
        using var interp = new PsInterpreter { CidFontMap = map };
        interp.Execute("/Ryumin-Medium-RKSJ-H findfont");
        var font = interp.Operands.Pop<PsFont>();

        Assert.Equal("Arial", font.Typeface.FamilyName);
        Assert.Equal(PsTextEncoding.ShiftJis, font.TextEncoding);   // CMap の解釈は従来どおり
    }

    [Fact]
    public void NamesMissingFromCidfmapFallBackToGuessing()
    {
        using var interp = new PsInterpreter { CidFontMap = CidFontMap.Empty };
        interp.Execute("/Ryumin-Medium-RKSJ-H findfont");
        Assert.NotNull(interp.Operands.Pop<PsFont>().Typeface);
    }

    [Fact]
    public void CidfmapNamesEnableBareHAndVCMaps()
    {
        // 既知の日本語フォント名でなくても、cidfmap に定義された CIDFont 名なら -H / -V を CMap とみなす
        var map = CidFontMap.Parse("/MyMincho [ (Arial) ] ;");
        Assert.Equal(("MyMincho", "V"), FontResolver.SplitCMap("MyMincho-V", map));
        Assert.Equal(1, FontResolver.ResolveWritingMode("MyMincho-V", map));
        Assert.Equal(PsTextEncoding.Jis, FontResolver.ResolveEncoding("MyMincho-H", map));
        Assert.Equal(("Unknown-H", null), FontResolver.SplitCMap("Unknown-H", map));
    }

    // ---- 同梱の cidfmap ----

    [Fact]
    public void BundledCidfmapIsCopiedToOutputAndValid()
    {
        var path = Path.Combine(AppContext.BaseDirectory, CidFontMap.DefaultFileName);
        Assert.True(File.Exists(path), $"{path} should be copied to the output directory");

        var map = CidFontMap.Load(path);
        // 游明朝・游ゴシックを優先し、次に MS 明朝・MS ゴシック
        Assert.Equal(["YuMincho-Regular", "MS-Mincho"], CandidateNames(map, "PSiSharp-Mincho").Take(2));
        Assert.Equal(["YuGothic-Regular", "MS-Gothic"], CandidateNames(map, "PSiSharp-Gothic").Take(2));
        Assert.Equal(["PSiSharp-Mincho"], CandidateNames(map, "Ryumin-Medium"));

        foreach (var name in new[] { "Ryumin-Light", "Ryumin-Medium", "GothicBBB-Medium", "HeiseiMin-W3", "HeiseiKakuGo-W5", "MidashiMin-MA31", "MidashiGo-MB31", "KozMinPr6N-Regular", "KozGoPr6N-Medium" })
        {
            Assert.True(map.Contains(name), $"bundled cidfmap should define /{name}");
        }
    }

    [Fact]
    public void BundledCidfmapResolvesToYuFontsOnWindows()
    {
        var yuMinchoFile = Path.Combine(WindowsFonts, "yumin.ttf");
        var yuGothicFile = Path.Combine(WindowsFonts, "YuGothR.ttc");
        if (!File.Exists(yuMinchoFile) || !File.Exists(yuGothicFile))
        {
            return;
        }

        var map = CidFontMap.Load(Path.Combine(AppContext.BaseDirectory, CidFontMap.DefaultFileName));
        foreach (var name in new[] { "Ryumin-Light", "Ryumin-Medium", "HeiseiMin-W3" })
        {
            Assert.NotNull(map.Resolve(name, out var source));
            Assert.Equal(Path.GetFullPath(yuMinchoFile), source, ignoreCase: true);
        }

        foreach (var name in new[] { "GothicBBB-Medium", "HeiseiKakuGo-W5" })
        {
            Assert.NotNull(map.Resolve(name, out var source));
            Assert.Equal(Path.GetFullPath(yuGothicFile), source, ignoreCase: true);
        }

        // 既定の cidfmap（実行ファイルの隣）が findfont から使われる
        Assert.Equal("Yu Mincho", FontResolver.Resolve("Ryumin-Medium-RKSJ-H").FamilyName);
        Assert.Equal("Yu Gothic", FontResolver.Resolve("GothicBBB-Medium-RKSJ-H").FamilyName);
    }

    [Fact]
    public void MsFontsAreUsedWhenYuFontsAreMissing()
    {
        if (!File.Exists(MsMinchoFile))
        {
            return;
        }

        // 游明朝のファイルが無い環境では、リストの次の MS 明朝が使われる
        var map = CidFontMap.Parse($"""
            /YuMincho-Regular << /Path (no/such/yumin.ttf) >> ;
            /MS-Mincho << /Path ({Ps(MsMinchoFile)}) /SubfontID 0 >> ;
            /PSiSharp-Mincho [ /YuMincho-Regular /MS-Mincho ] ;
            /Ryumin-Medium /PSiSharp-Mincho ;
            """);
        Assert.NotNull(map.Resolve("Ryumin-Medium", out var source));
        Assert.Equal(Path.GetFullPath(MsMinchoFile), source, ignoreCase: true);
    }

    // ---- PsCli ----

    [Fact]
    public void CliAcceptsCidfmapOption()
    {
        var mapPath = Path.Combine(directory, "custom-cidfmap");
        File.WriteAllText(mapPath, "/Ryumin-Medium [ (Arial) /Fallback ] ;\n/Fallback (MS Gothic) ;\n");
        var input = Path.Combine(directory, "in.ps");
        File.WriteAllText(input, "%%BoundingBox: 0 0 100 50\n/Ryumin-Medium-RKSJ-H findfont 20 scalefont setfont 10 20 moveto (AB) show\n");
        var output = Path.Combine(directory, "out.png");

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        Assert.Equal(Converter.ExitOk, Converter.Run([input, output, "--cidfmap", mapPath], stdout, stderr));
        Assert.Equal("", stderr.ToString());
        Assert.True(File.Exists(output));
        Assert.Equal(mapPath, CliOptions.Parse(["a", "b", "--cidfmap=" + mapPath]).CidFontMapPath);
    }

    [Fact]
    public void CliReportsInvalidCidfmap()
    {
        var mapPath = Path.Combine(directory, "bad-cidfmap");
        File.WriteAllText(mapPath, "/A /Nowhere ;\n");
        var input = Path.Combine(directory, "in.ps");
        File.WriteAllText(input, "1 2 add");

        var stderr = new StringWriter();
        Assert.Equal(Converter.ExitUsage, Converter.Run([input, Path.Combine(directory, "o.png"), "--cidfmap", mapPath], new StringWriter(), stderr));
        Assert.Contains("invalid cidfmap", stderr.ToString());
        Assert.Contains("bad-cidfmap(1)", stderr.ToString());
    }
}
