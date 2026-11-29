using System.Collections.Concurrent;
using System.Text;
using PsCore.Lexer;
using PsCore.Types;
using SkiaSharp;

namespace PsCore.Graphics;

/// <summary>cidfmap の書式エラー（行番号付き）。</summary>
public sealed class CidFontMapFormatException(string message) : Exception(message);

/// <summary>cidfmap の 1 エントリ。</summary>
public abstract record CidFontMapEntry(string Name);

/// <summary>
/// 実体のフォントファイル: <c>/Name &lt;&lt; /FileType /TrueType /Path (file) /SubfontID 0 /CSI [(Japan1) 3] &gt;&gt; ;</c>。
/// <see cref="Paths"/> は先頭から順に探し、存在した最初のファイルを使う（<c>/Path</c> に配列を書けるのは PSiSharp の拡張）。
/// </summary>
public sealed record CidFontFile(string Name, IReadOnlyList<string> Paths, int SubfontId, string? FileType, string? Ordering, int? Supplement)
    : CidFontMapEntry(Name);

/// <summary>
/// 別名・代替リスト: <c>/Name /Other ;</c>（Ghostscript 互換）、<c>/Name [/A /B (OS のファミリー名)] ;</c>（PSiSharp の拡張）。
/// 候補を先頭から順に解決し、最初に見つかったフォントを使う。
/// </summary>
public sealed record CidFontAlias(string Name, IReadOnlyList<CidFontCandidate> Candidates) : CidFontMapEntry(Name);

/// <summary>代替候補: cidfmap 内の別の名前（<see cref="EntryName"/>）か、OS のフォントファミリー名（<see cref="SystemFamily"/>）。</summary>
public sealed record CidFontCandidate(string? EntryName, string? SystemFamily)
{
    public override string ToString() => EntryName is not null ? "/" + EntryName : "(" + SystemFamily + ")";
}

/// <summary>
/// cidfmap: CIDFont 名（例: <c>Ryumin-Medium</c>）と実体フォント（ファイルまたは OS のフォント）の対応表。
/// <para>
/// 書式は Ghostscript の <c>Resource/Init/cidfmap</c> と同じ PostScript の構文（字句解析は <see cref="PsLexer"/>）で、
/// 次の 2 つの拡張を加えている: 別名に候補の配列 <c>[/A /B]</c> と OS のファミリー名 <c>(MS Mincho)</c> を書ける、<c>/Path</c> に配列を書ける。
/// パス中の <c>%VAR%</c> は環境変数に展開し、相対パスは cidfmap ファイルのあるディレクトリを基準にする。
/// ファイルはバイト列として読み、文字列（パス・ファミリー名）は UTF-8 として解釈する。
/// </para>
/// </summary>
public sealed class CidFontMap
{
    /// <summary>既定の cidfmap を指定する環境変数。</summary>
    public const string EnvironmentVariable = "PSISHARP_CIDFMAP";

    /// <summary>既定の cidfmap のファイル名（実行ファイルと同じディレクトリに置く）。</summary>
    public const string DefaultFileName = "cidfmap";

    private static readonly Lazy<CidFontMap> DefaultMap = new(LoadDefault);

    // フォントファイルは同じものを複数の名前から参照するので、(パス, サブフォント番号) ごとに 1 回だけ読む
    private static readonly ConcurrentDictionary<(string Path, int Index), SKTypeface?> FileCache = new();

    private readonly Dictionary<string, CidFontMapEntry> entries;
    private readonly string baseDirectory;
    private readonly ConcurrentDictionary<string, (SKTypeface Typeface, string Source)?> resolved = new(StringComparer.Ordinal);

    private CidFontMap(Dictionary<string, CidFontMapEntry> entries, string baseDirectory, string? sourcePath)
    {
        this.entries = entries;
        this.baseDirectory = baseDirectory;
        SourcePath = sourcePath;
    }

    /// <summary>空の対応表（すべての名前が未定義）。</summary>
    public static CidFontMap Empty { get; } = new([], AppContext.BaseDirectory, null);

    /// <summary>
    /// 既定の cidfmap。環境変数 <see cref="EnvironmentVariable"/> のファイル、無ければ実行ファイルと同じディレクトリの
    /// <see cref="DefaultFileName"/>、それも無ければ <see cref="Empty"/>。初回参照時に読み込む。
    /// </summary>
    public static CidFontMap Default => DefaultMap.Value;

    /// <summary>読み込んだファイルのパス（コードから作った場合は null）。</summary>
    public string? SourcePath { get; }

    public IReadOnlyDictionary<string, CidFontMapEntry> Entries => entries;

    public bool Contains(string cidFontName) => entries.ContainsKey(cidFontName);

    public static CidFontMap Load(string path)
    {
        var fullPath = Path.GetFullPath(path);
        return Parse(File.ReadAllBytes(fullPath), Path.GetDirectoryName(fullPath) ?? AppContext.BaseDirectory, fullPath);
    }

    /// <summary>テキストから読み込む（相対パスの基準は <paramref name="baseDirectory"/>、省略時は実行ファイルのディレクトリ）。</summary>
    public static CidFontMap Parse(string text, string? baseDirectory = null) =>
        Parse(Encoding.UTF8.GetBytes(text), baseDirectory ?? AppContext.BaseDirectory, null);

    /// <summary>
    /// CIDFont 名を実体フォントに解決する。見つからなければ null（呼び出し側は名前からの推測に代替する）。
    /// <paramref name="source"/> には使われた実体（ファイルパスまたはファミリー名）が入る。
    /// </summary>
    public SKTypeface? Resolve(string cidFontName, out string? source)
    {
        var result = resolved.GetOrAdd(cidFontName, name => ResolveEntry(name, []));
        source = result?.Source;
        return result?.Typeface;
    }

    public SKTypeface? Resolve(string cidFontName) => Resolve(cidFontName, out _);

    private (SKTypeface, string)? ResolveEntry(string name, HashSet<string> visiting)
    {
        if (!entries.TryGetValue(name, out var entry) || !visiting.Add(name))
        {
            return null;
        }

        try
        {
            switch (entry)
            {
                case CidFontFile file:
                    foreach (var path in file.Paths)
                    {
                        var fullPath = ExpandPath(path);
                        if (File.Exists(fullPath) && LoadFile(fullPath, file.SubfontId) is { } typeface)
                        {
                            return (typeface, file.SubfontId == 0 ? fullPath : $"{fullPath}#{file.SubfontId}");
                        }
                    }

                    return null;
                case CidFontAlias alias:
                    foreach (var candidate in alias.Candidates)
                    {
                        var found = candidate.EntryName is { } entryName
                            ? ResolveEntry(entryName, visiting)
                            : LoadSystemFamily(candidate.SystemFamily!) is { } family ? (family, "(" + candidate.SystemFamily + ")") : null;
                        if (found is not null)
                        {
                            return found;
                        }
                    }

                    return null;
                default:
                    return null;
            }
        }
        finally
        {
            visiting.Remove(name);
        }
    }

    private string ExpandPath(string path)
    {
        var expanded = Environment.ExpandEnvironmentVariables(path);
        return Path.GetFullPath(Path.IsPathRooted(expanded) ? expanded : Path.Combine(baseDirectory, expanded));
    }

    private static SKTypeface? LoadFile(string fullPath, int index) =>
        FileCache.GetOrAdd((fullPath, index), key => SKTypeface.FromFile(key.Path, key.Index));

    private static SKTypeface? LoadSystemFamily(string family)
    {
        var typeface = SKTypeface.FromFamilyName(family);
        // 見つからない場合 Skia は既定フォントを返すので、ファミリー名が一致したものだけ採用する
        return typeface is not null && typeface.FamilyName.Equals(family, StringComparison.OrdinalIgnoreCase) ? typeface : null;
    }

    private static CidFontMap LoadDefault()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return Load(fromEnvironment);
        }

        var besideApp = Path.Combine(AppContext.BaseDirectory, DefaultFileName);
        return File.Exists(besideApp) ? Load(besideApp) : Empty;
    }

    // ---- 構文解析 ----

    private static CidFontMap Parse(byte[] bytes, string baseDirectory, string? sourcePath)
    {
        // PostScript と同じくバイト列として字句解析する（文字列は後で UTF-8 として解釈する）
        var text = Encoding.Latin1.GetString(bytes);
        var parser = new Parser(text, sourcePath);
        var entries = parser.ParseEntries();
        Validate(entries, parser);
        return new CidFontMap(entries, baseDirectory, sourcePath);
    }

    /// <summary>別名の参照先がすべて定義されていて、循環していないことを確認する。</summary>
    private static void Validate(Dictionary<string, CidFontMapEntry> entries, Parser parser)
    {
        foreach (var alias in entries.Values.OfType<CidFontAlias>())
        {
            foreach (var target in alias.Candidates.Select(c => c.EntryName).OfType<string>())
            {
                if (!entries.ContainsKey(target))
                {
                    throw parser.Error($"/{alias.Name} refers to undefined CIDFont name /{target}", alias.Name);
                }
            }
        }

        var state = new Dictionary<string, int>();   // 1 = 探索中, 2 = 完了
        foreach (var name in entries.Keys)
        {
            Visit(name, []);
        }

        void Visit(string name, List<string> path)
        {
            if (state.GetValueOrDefault(name) == 2)
            {
                return;
            }

            path.Add(name);
            if (state.GetValueOrDefault(name) == 1)
            {
                throw parser.Error($"circular alias: {string.Join(" -> ", path.Select(n => "/" + n))}", name);
            }

            state[name] = 1;
            if (entries[name] is CidFontAlias alias)
            {
                foreach (var target in alias.Candidates.Select(c => c.EntryName).OfType<string>())
                {
                    Visit(target, path);
                }
            }

            state[name] = 2;
            path.RemoveAt(path.Count - 1);
        }
    }

    private sealed class Parser(string text, string? sourcePath)
    {
        private readonly PsLexer lexer = new(text);
        private readonly Dictionary<string, int> entryLines = new(StringComparer.Ordinal);

        public Dictionary<string, CidFontMapEntry> ParseEntries()
        {
            var entries = new Dictionary<string, CidFontMapEntry>(StringComparer.Ordinal);
            while (TryNext(out var token, out var position))
            {
                if (token is not PsName { IsExecutable: false } key)
                {
                    throw Error($"expected /CIDFontName but found {token}", position);
                }

                entryLines[key.Name] = LineOf(position);
                var value = ParseValue();
                if (!TryNext(out var terminator, out var terminatorPosition) || terminator is not PsName { IsExecutable: true, Name: ";" })
                {
                    throw Error($"expected ';' after the entry for /{key.Name}", terminatorPosition);
                }

                // 同じ名前は後に書いたものが優先（Ghostscript と同じ）
                entries[key.Name] = ToEntry(key.Name, value, position);
            }

            return entries;
        }

        public CidFontMapFormatException Error(string message, string entryName) =>
            new(Format(message, entryLines.GetValueOrDefault(entryName)));

        private CidFontMapFormatException Error(string message, int position) => new(Format(message, LineOf(position)));

        private string Format(string message, int line) => $"{sourcePath ?? "cidfmap"}({line}): {message}";

        private int LineOf(int position) =>
            1 + text.AsSpan(0, Math.Min(position, text.Length)).Count('\n');

        private bool TryNext(out PsObject token, out int position)
        {
            try
            {
                if (lexer.TryReadToken(out var t))
                {
                    position = t.Position;
                    token = t.Kind switch
                    {
                        PsTokenKind.Object => t.Value!,
                        _ => throw Error("procedures and immediately evaluated names are not allowed in cidfmap", t.Position),
                    };
                    return true;
                }
            }
            catch (Engine.PsException e) when (e.ErrorName == "syntaxerror")
            {
                throw Error(e.Detail ?? "syntax error", lexer.Position);
            }

            position = lexer.Position;
            token = PsNull.Instance;
            return false;
        }

        /// <summary>値: 名前・文字列・数値、<c>[ ... ]</c>（配列）、<c>&lt;&lt; ... &gt;&gt;</c>（辞書）。</summary>
        private object ParseValue()
        {
            if (!TryNext(out var token, out var position))
            {
                throw Error("unexpected end of file", position);
            }

            switch (token)
            {
                case PsName { IsExecutable: true, Name: "<<" }:
                    var dict = new Dictionary<string, object>(StringComparer.Ordinal);
                    while (true)
                    {
                        if (!TryNext(out var k, out var kp))
                        {
                            throw Error("unterminated dictionary", position);
                        }

                        if (k is PsName { IsExecutable: true, Name: ">>" })
                        {
                            return dict;
                        }

                        if (k is PsName { IsExecutable: true, Name: ";" })
                        {
                            throw Error("unterminated dictionary (missing '>>' before ';')", kp);
                        }

                        if (k is not PsName { IsExecutable: false } keyName)
                        {
                            throw Error($"dictionary key must be a /name but found {k}", kp);
                        }

                        dict[keyName.Name] = ParseValue();
                    }
                case PsName { IsExecutable: true, Name: "[" }:
                    var list = new List<object>();
                    while (true)
                    {
                        var next = PeekIsArrayEnd();
                        if (next)
                        {
                            return list;
                        }

                        list.Add(ParseValue());
                    }
                case PsName { IsExecutable: false } or PsString or PsInt or PsReal:
                    return token;
                default:
                    throw Error($"unexpected {token}", position);
            }
        }

        // 配列の終わり "]" なら読み進めて true。そうでなければ読んだトークンを戻せないので、位置を戻して false
        private bool PeekIsArrayEnd()
        {
            var save = lexer.Position;
            if (!TryNext(out var token, out var position))
            {
                throw Error("unterminated array", position);
            }

            if (token is PsName { IsExecutable: true, Name: "]" })
            {
                return true;
            }

            if (token is PsName { IsExecutable: true, Name: ";" })
            {
                throw Error("unterminated array (missing ']' before ';')", position);
            }

            lexer.Seek(save);
            return false;
        }

        private CidFontMapEntry ToEntry(string name, object value, int position)
        {
            switch (value)
            {
                case PsName alias:
                    return new CidFontAlias(name, [new CidFontCandidate(alias.Name, null)]);
                case PsString family:
                    return new CidFontAlias(name, [new CidFontCandidate(null, Utf8(family))]);
                case List<object> candidates:
                    return new CidFontAlias(name, candidates.Select(c => c switch
                    {
                        PsName n => new CidFontCandidate(n.Name, null),
                        PsString s => new CidFontCandidate(null, Utf8(s)),
                        _ => throw Error($"/{name}: alternatives must be /names or (family names)", position),
                    }).ToArray());
                case Dictionary<string, object> dict:
                    var paths = dict.GetValueOrDefault("Path") switch
                    {
                        PsString s => [Utf8(s)],
                        List<object> l when l.Count > 0 && l.All(p => p is PsString) => l.Cast<PsString>().Select(Utf8).ToArray(),
                        null => throw Error($"/{name}: /Path is required", position),
                        _ => throw Error($"/{name}: /Path must be a (string) or an array of strings", position),
                    };
                    var subfont = dict.GetValueOrDefault("SubfontID") switch
                    {
                        null => 0,
                        PsInt { Value: >= 0 } n => n.Value,
                        _ => throw Error($"/{name}: /SubfontID must be a non-negative integer", position),
                    };
                    var fileType = (dict.GetValueOrDefault("FileType") as PsName)?.Name;
                    string? ordering = null;
                    int? supplement = null;
                    if (dict.GetValueOrDefault("CSI") is List<object> { Count: 2 } csi)
                    {
                        ordering = csi[0] is PsString o ? Utf8(o) : null;
                        supplement = csi[1] is PsInt sup ? sup.Value : null;
                    }

                    return new CidFontFile(name, paths, subfont, fileType, ordering, supplement);
                default:
                    throw Error($"/{name}: expected << ... >>, /AliasName, [alternatives] or (family name)", position);
            }
        }

        private static string Utf8(PsString s) => Encoding.UTF8.GetString(s.AsSpan());
    }
}
