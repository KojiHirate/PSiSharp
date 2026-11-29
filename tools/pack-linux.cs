// Linux 向けの配布物（psisharp-linux-<アーキテクチャ>.tar.gz）を作る。
//
//   dotnet run tools/pack-linux.cs                 （linux-x64 と linux-arm64）
//   dotnet run tools/pack-linux.cs -- linux-x64    （指定したものだけ）
//
// PsCli を自己完結・単一ファイルで発行し（.NET を入れていない Linux でも動く）、tar.gz にまとめる。
// Windows の tar はファイルの権限を記録できず、psicli に実行の権限が付かない（展開すると ./psicli が
// "Permission denied" になる）ので、.NET の TarWriter で権限を指定して書く: psicli は 755、ほかのファイルは 644、フォルダは 755。
// 出力先: PsCli/bin/Release/net10.0/publish/（psisharp-linux-x64/ と psisharp-linux-x64.tar.gz など）

using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;

var root = FindRepositoryRoot();
string[] runtimes = args.Length > 0 ? args : ["linux-x64", "linux-arm64"];
var outputRoot = Path.Combine(root, "PsCli", "bin", "Release", "net10.0", "publish");

const UnixFileMode Executable = (UnixFileMode)0b111_101_101;   // 755
const UnixFileMode Regular = (UnixFileMode)0b110_100_100;      // 644

foreach (var runtime in runtimes)
{
    if (!runtime.StartsWith("linux-", StringComparison.Ordinal))
    {
        Console.Error.WriteLine($"error: '{runtime}' is not a Linux runtime identifier (linux-x64, linux-arm64, ...)");
        return 1;
    }

    var name = "psisharp-" + runtime;
    var directory = Path.Combine(outputRoot, name);
    if (Directory.Exists(directory))
    {
        Directory.Delete(directory, recursive: true);
    }

    Console.WriteLine($"== {runtime}: dotnet publish");
    var publish = Process.Start(new ProcessStartInfo("dotnet",
    [
        "publish", Path.Combine(root, "PsCli", "PsCli.csproj"), "-c", "Release", "-r", runtime,
        "--self-contained", "true", "-p:PublishSingleFile=true", "-p:PublishTrimmed=false", "-o", directory, "-nologo", "-v", "q",
    ]))!;
    publish.WaitForExit();
    if (publish.ExitCode != 0)
    {
        Console.Error.WriteLine($"error: dotnet publish failed for {runtime}");
        return publish.ExitCode;
    }

    var archive = Path.Combine(outputRoot, name + ".tar.gz");
    using (var file = File.Create(archive))
    using (var gzip = new GZipStream(file, CompressionLevel.SmallestSize))
    using (var tar = new TarWriter(gzip, TarEntryFormat.Pax))
    {
        tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, name + "/") { Mode = Executable, ModificationTime = DateTimeOffset.Now });
        foreach (var path in Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var entryName = name + "/" + Path.GetRelativePath(directory, path).Replace('\\', '/');
            if (Directory.Exists(path))
            {
                tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, entryName + "/") { Mode = Executable, ModificationTime = Directory.GetLastWriteTime(path) });
                continue;
            }

            using var data = File.OpenRead(path);
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, entryName)
            {
                Mode = Path.GetFileName(path) == "psicli" ? Executable : Regular,
                ModificationTime = File.GetLastWriteTime(path),
                DataStream = data,
            });
        }
    }

    Console.WriteLine($"   {archive} ({new FileInfo(archive).Length:N0} bytes)");
}

return 0;

static string FindRepositoryRoot()
{
    for (var dir = new DirectoryInfo(Environment.CurrentDirectory); dir is not null; dir = dir.Parent)
    {
        if (File.Exists(Path.Combine(dir.FullName, "PSiSharp.slnx")))
        {
            return dir.FullName;
        }
    }

    throw new DirectoryNotFoundException("run this script inside the PSiSharp repository");
}
