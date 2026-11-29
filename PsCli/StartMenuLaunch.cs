using System.Runtime.InteropServices;

namespace PsCli;

/// <summary>
/// スタートメニューやエクスプローラーから（引数なしで）起動されたときの扱い。
/// <para>
/// psicli はコマンドラインのツールなので、引数が無いとヘルプを出してすぐ終わる。スタートメニューのタイルから起動すると、
/// そのためだけに開いたウィンドウが一瞬で閉じてしまう（Microsoft Store の審査で「起動しない」と見なされうる）。
/// そこで、引数が無く、コンソールのウィンドウを使っているのが psicli だけ（＝ psicli のために開いたウィンドウ）なら、
/// 使い方を出してキーを押すまで待つ。ターミナルから実行したときはシェルも同じウィンドウを使っているので、これまでどおり。
/// </para>
/// </summary>
public static class StartMenuLaunch
{
    /// <summary>待つ前に出す案内（英語と日本語。ストアの審査は英語で行われることがあるため）。</summary>
    public const string Message = """
        psicli is a command-line tool that converts PostScript to PNG, SVG or PDF.
        Open Command Prompt or PowerShell and type, for example:  psicli input.ps output.png

        psicli は PostScript を PNG・SVG・PDF に変換するコマンドラインのツールです。
        コマンドプロンプトか PowerShell を開いて、例えば次のように入力してください:  psicli input.ps output.png
        """;

    /// <summary>
    /// 使い方を出して待つべきか。引数が無く、標準入力・出力がリダイレクトされておらず、
    /// コンソールのウィンドウを使っているプロセスが自分だけ（<paramref name="consoleProcessCount"/> == 1）のとき。
    /// </summary>
    public static bool ShouldWait(int argumentCount, int consoleProcessCount, bool redirected) =>
        argumentCount == 0 && consoleProcessCount == 1 && !redirected;

    /// <summary>
    /// 必要なら使い方を出してキーを待ち、true を返す（そのときはプログラムを終える）。不要なら何もせず false。
    /// </summary>
    public static bool HandleIfLaunchedFromShell(string[] args)
    {
        var redirected = Console.IsInputRedirected || Console.IsOutputRedirected;
        if (!OperatingSystem.IsWindows() || !ShouldWait(args.Length, ConsoleProcessCount(), redirected))
        {
            return false;
        }

        Console.WriteLine(Message);
        Console.WriteLine();
        Console.WriteLine(CliOptions.Usage);
        Console.WriteLine();
        Console.Write("Press any key to close. / 何かキーを押すと閉じます。");
        Console.ReadKey(intercept: true);
        return true;
    }

    /// <summary>コンソールのウィンドウを使っているプロセスの数（Windows の GetConsoleProcessList）。わからなければ 0。</summary>
    private static int ConsoleProcessCount()
    {
        try
        {
            var list = new uint[16];
            return (int)GetConsoleProcessList(list, (uint)list.Length);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return 0;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetConsoleProcessList(uint[] processList, uint processCount);
}
