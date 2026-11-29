using System.Text.RegularExpressions;
using System.Xml.Linq;
using PsCli;

namespace PsCore.Tests;

/// <summary>配布に関わる約束: 版の一致、スタートメニューから起動したときの扱い。</summary>
public class ReleaseTests
{
    /// <summary>リポジトリの一番上のフォルダ（PSiSharp.slnx のあるところ）。</summary>
    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "PSiSharp.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new DirectoryNotFoundException("PSiSharp.slnx was not found above the test output");
    }

    [Fact]
    public void ProgramAndPackageVersionsMatch()
    {
        // psicli の版（PsCli.csproj の <Version>）と MSIX の版（Identity の Version の先頭 3 つ）は同じにする
        var root = RepositoryRoot();
        var version = Regex.Match(File.ReadAllText(Path.Combine(root, "PsCli", "PsCli.csproj")), "<Version>([^<]+)</Version>").Groups[1].Value;
        Assert.NotEmpty(version);

        var manifest = Path.Combine(root, "PSiSharp.Package", "Package.appxmanifest");
        if (File.Exists(manifest))
        {
            var identity = XDocument.Load(manifest).Root!.Elements().First(e => e.Name.LocalName == "Identity");
            var packageVersion = new Version((string)identity.Attribute("Version")!);
            Assert.Equal(version, $"{packageVersion.Major}.{packageVersion.Minor}.{packageVersion.Build}");
        }

        // --license の 1 行目に出る版
        using var stdout = new StringWriter();
        Converter.Run(["--license"], stdout, TextWriter.Null);
        Assert.StartsWith($"PSiSharp {version}", stdout.ToString());
    }

    [Theory]
    [InlineData(0, 1, false, true)]    // スタートメニュー・エクスプローラー: ウィンドウを使っているのは psicli だけ
    [InlineData(0, 2, false, false)]   // ターミナルから引数なしで実行: シェルも同じウィンドウを使っている → これまでどおり
    [InlineData(2, 1, false, false)]   // 引数がある
    [InlineData(0, 1, true, false)]    // リダイレクトされている（パイプ・スクリプト）
    [InlineData(0, 0, false, false)]   // わからない（Windows 以外など）
    public void WaitsOnlyWhenLaunchedWithoutATerminal(int arguments, int consoleProcesses, bool redirected, bool expected) =>
        Assert.Equal(expected, StartMenuLaunch.ShouldWait(arguments, consoleProcesses, redirected));

    [Fact]
    public void StartMenuMessageExplainsHowToUseTheCommand()
    {
        Assert.Contains("psicli input.ps output.png", StartMenuLaunch.Message);
        Assert.Contains("command-line tool", StartMenuLaunch.Message);
        Assert.Contains("コマンドラインのツール", StartMenuLaunch.Message);
    }
}
