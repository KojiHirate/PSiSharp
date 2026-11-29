// スタートメニューなどから引数なしで起動されたときは、使い方を出してキーを待つ（ウィンドウがすぐ閉じないように）
if (PsCli.StartMenuLaunch.HandleIfLaunchedFromShell(args))
{
    return PsCli.Converter.ExitOk;
}

return PsCli.Converter.Run(args, Console.Out, Console.Error, Console.IsInputRedirected ? Console.OpenStandardInput() : null);
