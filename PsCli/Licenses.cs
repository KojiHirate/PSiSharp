using System.Reflection;

namespace PsCli;

/// <summary>
/// PSiSharp のライセンス（Apache License 2.0）と、NuGet で取得したパッケージのライセンスの表示（--license / --license-text）。
/// 全文は PsCli に埋め込んだリポジトリの LICENSE・NOTICE・licenses/ のファイル。
/// </summary>
public static class Licenses
{
    /// <summary>NuGet のパッケージ 1 つのライセンス情報。</summary>
    public sealed record Package(string Id, string Version, string License, string Copyright, string ProjectUrl);

    /// <summary>
    /// 使っている NuGet のパッケージ（推移的なものも含む。nuspec の license・copyright から）。
    /// パッケージを追加・更新したらここも直す（<c>LicenseTests</c> が deps.json と突き合わせる）。
    /// </summary>
    public static IReadOnlyList<Package> Packages { get; } =
    [
        new("SkiaSharp", "4.157.0", "MIT", "Copyright (c) 2015-2016 Xamarin, Inc. / Copyright (c) 2017-2018 Microsoft Corporation.", "https://github.com/mono/SkiaSharp"),
        new("SkiaSharp.HarfBuzz", "4.157.0", "MIT", "Copyright (c) 2015-2016 Xamarin, Inc. / Copyright (c) 2017-2018 Microsoft Corporation.", "https://github.com/mono/SkiaSharp"),
        new("SkiaSharp.NativeAssets.Win32", "4.157.0", "MIT", "Copyright (c) 2015-2016 Xamarin, Inc. / Copyright (c) 2017-2018 Microsoft Corporation.", "https://github.com/mono/SkiaSharp"),
        new("SkiaSharp.NativeAssets.macOS", "4.157.0", "MIT", "Copyright (c) 2015-2016 Xamarin, Inc. / Copyright (c) 2017-2018 Microsoft Corporation.", "https://github.com/mono/SkiaSharp"),
        new("SkiaSharp.NativeAssets.Linux", "4.157.0", "MIT", "Copyright (c) 2015-2016 Xamarin, Inc. / Copyright (c) 2017-2018 Microsoft Corporation.", "https://github.com/mono/SkiaSharp"),
        new("HarfBuzzSharp", "14.4.0.200", "MIT", "Copyright (c) 2015-2016 Xamarin, Inc. / Copyright (c) 2017-2018 Microsoft Corporation.", "https://github.com/mono/SkiaSharp"),
        new("HarfBuzzSharp.NativeAssets.Win32", "14.4.0.200", "MIT", "Copyright (c) 2015-2016 Xamarin, Inc. / Copyright (c) 2017-2018 Microsoft Corporation.", "https://github.com/mono/SkiaSharp"),
        new("HarfBuzzSharp.NativeAssets.macOS", "14.4.0.200", "MIT", "Copyright (c) 2015-2016 Xamarin, Inc. / Copyright (c) 2017-2018 Microsoft Corporation.", "https://github.com/mono/SkiaSharp"),
        new("HarfBuzzSharp.NativeAssets.Linux", "14.4.0.200", "MIT", "Copyright (c) 2015-2016 Xamarin, Inc. / Copyright (c) 2017-2018 Microsoft Corporation.", "https://github.com/mono/SkiaSharp"),
    ];

    /// <summary>埋め込んだテキスト（LICENSE / NOTICE / SkiaSharp-LICENSE.txt / THIRD-PARTY-NOTICES.txt）。</summary>
    public static string Resource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("PsCli." + name)
                           ?? throw new InvalidOperationException($"license resource '{name}' is missing");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings();
    }

    /// <summary>
    /// ネイティブライブラリ（SkiaSharp / HarfBuzzSharp の NativeAssets）に含まれる第三者のソフトウェアの名前
    /// （THIRD-PARTY-NOTICES.txt の「# 名前」の見出し）。
    /// </summary>
    public static IReadOnlyList<string> ThirdPartyComponents()
    {
        var lines = Resource("THIRD-PARTY-NOTICES.txt").Split(Environment.NewLine);
        var names = new List<string>();
        for (var k = 0; k + 1 < lines.Length; k++)
        {
            if (lines[k].StartsWith("####", StringComparison.Ordinal) && lines[k + 1].StartsWith("# ", StringComparison.Ordinal)
                && !lines[k + 1].StartsWith("# END:", StringComparison.Ordinal))
            {
                names.Add(lines[k + 1][2..].Trim());
            }
        }

        return names;
    }

    /// <summary>--license: PSiSharp のライセンスとパッケージのライセンスの一覧。</summary>
    public static void WriteSummary(TextWriter output)
    {
        var version = typeof(Licenses).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];
        output.WriteLine($"PSiSharp {version}");
        output.WriteLine("Licensed under the Apache License, Version 2.0 (http://www.apache.org/licenses/LICENSE-2.0).");
        output.WriteLine("Distributed on an \"AS IS\" BASIS, WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND.");
        output.WriteLine();
        output.WriteLine("NuGet パッケージ:");
        var idWidth = Packages.Max(p => p.Id.Length);
        var versionWidth = Packages.Max(p => p.Version.Length);
        foreach (var p in Packages)
        {
            output.WriteLine($"  {p.Id.PadRight(idWidth)}  {p.Version.PadRight(versionWidth)}  {p.License}  {p.ProjectUrl}");
        }

        output.WriteLine();
        output.WriteLine($"  著作権: {Packages[0].Copyright}");
        output.WriteLine();
        output.WriteLine("ネイティブライブラリに含まれる第三者のソフトウェア（SkiaSharp / HarfBuzzSharp の THIRD-PARTY-NOTICES）:");
        output.WriteLine("  " + string.Join(", ", ThirdPartyComponents()));
        output.WriteLine();
        output.WriteLine("全文は --license-text で表示する（配布物の LICENSE・NOTICE・licenses/ にも同じ内容がある）。");
    }

    /// <summary>--license-text: ライセンスの全文（PSiSharp の LICENSE と NOTICE、MIT、第三者の告知）。</summary>
    public static void WriteFullText(TextWriter output)
    {
        void Section(string title, string text)
        {
            output.WriteLine(new string('=', 80));
            output.WriteLine(title);
            output.WriteLine(new string('=', 80));
            output.WriteLine();
            output.WriteLine(text.TrimEnd());
            output.WriteLine();
        }

        Section("PSiSharp: NOTICE", Resource("NOTICE"));
        Section("PSiSharp: Apache License, Version 2.0 (LICENSE)", Resource("LICENSE"));
        Section("SkiaSharp / HarfBuzzSharp (" + string.Join(", ", Packages.Select(p => p.Id)) + "): MIT License", Resource("SkiaSharp-LICENSE.txt"));
        Section("Third-party notices of the SkiaSharp / HarfBuzzSharp native libraries", Resource("THIRD-PARTY-NOTICES.txt"));
    }
}
