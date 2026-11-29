using System.Text.Json;
using PsCli;

namespace PsCore.Tests;

/// <summary>--license / --license-text（PSiSharp の Apache License 2.0 と NuGet パッケージのライセンス）。</summary>
public class LicenseTests
{
    /// <summary>
    /// ライセンスの表（<see cref="Licenses.Packages"/>）が、psicli（PsCli プロジェクト）が実際に使うパッケージ（psicli.deps.json。推移的なものも含む）と
    /// 名前・版まで一致する（パッケージを追加・更新したら表も直すこと）。
    /// </summary>
    [Fact]
    public void PackageTableMatchesDependencies()
    {
        using var deps = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "psicli.deps.json")));
        var packages = deps.RootElement.GetProperty("libraries").EnumerateObject()
            .Where(p => p.Value.GetProperty("type").GetString() == "package")
            .Select(p => p.Name)
            .Order(StringComparer.Ordinal);
        Assert.Equal(packages, Licenses.Packages.Select(p => $"{p.Id}/{p.Version}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void SummaryListsPackagesAndComponents()
    {
        using var stdout = new StringWriter();
        Assert.Equal(Converter.ExitOk, Converter.Run(["--license"], stdout, TextWriter.Null));
        var text = stdout.ToString();
        Assert.Contains("Apache License, Version 2.0", text);
        foreach (var p in Licenses.Packages)
        {
            Assert.Contains(p.Id, text);
        }

        Assert.Contains("HarfBuzz", Licenses.ThirdPartyComponents());
        Assert.Contains("freetype", Licenses.ThirdPartyComponents());
        Assert.DoesNotContain(Licenses.ThirdPartyComponents(), c => c.StartsWith("END:", StringComparison.Ordinal));
        Assert.DoesNotContain("                                 TERMS AND CONDITIONS", text);   // 全文は出さない
    }

    [Fact]
    public void FullTextContainsAllLicenses()
    {
        using var stdout = new StringWriter();
        Assert.Equal(Converter.ExitOk, Converter.Run(["--license-text"], stdout, TextWriter.Null));
        var text = stdout.ToString();
        Assert.Contains("TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION", text);   // Apache 2.0
        Assert.Contains("Permission is hereby granted, free of charge", text);                     // MIT
        Assert.Contains("THIRD-PARTY SOFTWARE NOTICES AND INFORMATION", text);
        Assert.Contains("PSiSharp", Licenses.Resource("NOTICE"));
    }

    [Fact]
    public void OptionsTakeNoValueAndNeedNoFiles()
    {
        Assert.True(CliOptions.Parse(["--license"]).ShowLicense);
        Assert.True(CliOptions.Parse(["--license-text"]).ShowLicenseText);
        Assert.Throws<CliUsageException>(() => CliOptions.Parse(["--license=x"]));
        Assert.Contains("--license", CliOptions.Usage);
    }
}
