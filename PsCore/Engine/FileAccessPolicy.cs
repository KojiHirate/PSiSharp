namespace PsCore.Engine;

/// <summary>
/// ディスク上のファイルへのアクセスの許可（Ghostscript の <c>--permit-file-read</c> / <c>--permit-file-write</c> に相当）。
/// 許可したディレクトリ（とその下）のファイルだけを開ける。書き込みを許可したディレクトリは読み取りも許可される。
/// 既定（<see cref="DenyAll"/>）はすべて不許可で、<c>file</c> などは <c>invalidfileaccess</c> になる。
/// </summary>
public sealed class FileAccessPolicy
{
    private readonly string[] readDirectories;
    private readonly string[] writeDirectories;

    public FileAccessPolicy(IEnumerable<string> readDirectories, IEnumerable<string> writeDirectories)
    {
        this.writeDirectories = writeDirectories.Select(Normalize).ToArray();
        this.readDirectories = readDirectories.Select(Normalize).Concat(this.writeDirectories).ToArray();
    }

    /// <summary>すべて不許可。</summary>
    public static FileAccessPolicy DenyAll { get; } = new([], []);

    /// <summary>許可したディレクトリ（読み取り）。</summary>
    public IReadOnlyList<string> ReadDirectories => readDirectories;

    /// <summary>許可したディレクトリ（書き込み）。</summary>
    public IReadOnlyList<string> WriteDirectories => writeDirectories;

    public bool CanRead(string fullPath) => IsUnder(fullPath, readDirectories);

    public bool CanWrite(string fullPath) => IsUnder(fullPath, writeDirectories);

    // ディレクトリの区切りで終わる絶対パス（"C:\data\" が "C:\database" に一致しないように）
    private static string Normalize(string directory)
    {
        var full = Path.GetFullPath(directory);
        return full.EndsWith(Path.DirectorySeparatorChar) ? full : full + Path.DirectorySeparatorChar;
    }

    private static bool IsUnder(string fullPath, string[] directories)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var path = Path.GetFullPath(fullPath);
        return directories.Any(d => path.StartsWith(d, comparison) || (path + Path.DirectorySeparatorChar).Equals(d, comparison));
    }
}
