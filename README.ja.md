# PSiSharp

[English](README.md) | 日本語

C#（.NET 10）と [SkiaSharp](https://github.com/mono/SkiaSharp) で書いた、PostScript のインタープリタとベクターレンダラーです。
PostScript（Level 2 と Level 3 の一部）のプログラムを解釈・実行し、PNG・SVG・PDF に出力します。
Ghostscript などの外部のプログラムは使いません。

```
dotnet run --project PsCli -- samples/sample.ps sample.png
```

![サンプル](samples/sample.png)

## 特徴

- **単独で動く**: .NET と SkiaSharp だけで動き、Windows・macOS・Linux で使えます。
- **出力の形式**: PNG（ラスター）、SVG・PDF（ベクター）です。PDF はページごとの大きさ・回転にも対応し、全ページを 1 つのファイルに書きます。
- **日本語**:
  - 文字コード: Shift_JIS・EUC-JP・JIS・UTF-8・UTF-16 の CMap に対応しています。
  - 縦書き: HarfBuzz による縦書き用字形と縦書きメトリクスで組みます。
  - フォント: Ghostscript と同じ書式の cidfmap で OS のフォントに割り当てます。
- **埋め込みフォント**: Type 1（eexec）、Type 3、Type 42（TrueType）、CFF、CID フォント（CIDFontType 0 / 2）、CMap に対応しています。
- **Ghostscript との互換**:
  - 既定の動作は Ghostscript に合わせています（ページの大きさの決め方、細い線の描き方、PDF の自動回転など）。
  - 実際のプリンタドライバの出力（帳票など）で、Ghostscript と描画結果を比較して確かめています。
- **安全な既定**: PostScript からディスク上のファイルを読み書きすることは、既定ではできません。許可したディレクトリだけで使えます。

## インストール

### Windows（Microsoft Store）

1. Microsoft Store から **PSiSharp** をインストールします（ms-windows-store://pdp/?productid=9P3JWT9XKXPB）。Windows 11（x64）で動きます。
2. コマンドプロンプトか PowerShell を**新しく**開いて、コマンドが使えることを確かめます。

   ```
   psicli --help
   psicli input.ps output.png
   ```

PSiSharp はコマンドラインのツールです。スタートメニューから起動すると、使い方が表示されるだけです。
アンインストールは **設定 → アプリ → インストールされているアプリ** から行います。

### Linux（x64 / arm64）

1. [Releases](../../releases) のページから、`psisharp-linux-x64.tar.gz`（`x86_64` 用）か `psisharp-linux-arm64.tar.gz`（`aarch64` 用）をダウンロードします。どちらが要るかは `uname -m` で分かります。
   自己完結のプログラムなので、.NET を入れる必要はありません。
2. fontconfig とフォントを入れます（日本語には CJK のフォントが要ります）。Debian / Ubuntu の場合:

   ```
   sudo apt install libfontconfig1 fonts-noto-cjk
   ```
   Oracle Linux9 の場合は google-noto-sans-cjk-ttc-fonts google-noto-serif-cjk-ttc-fonts がすでにインストールされています。

3. 展開して `psicli` を実行します。

   ```
   tar -xzf psisharp-linux-x64.tar.gz
   cd psisharp-linux-x64
   ./psicli --help
   ./psicli input.ps output.png
   ```

4. どこからでも `psicli` で使うには、フォルダごとコピーして `PATH` に加えます。ファイルは分けないでください（`psicli` は同じフォルダの `cidfmap` と `.so` のライブラリを使います）。

   ```
   sudo mkdir -p /opt/psisharp
   sudo cp -r psisharp-linux-x64/* /opt/psisharp/
   echo 'export PATH="/opt/psisharp:$PATH"' >> ~/.bashrc
   ```

アンインストールは、フォルダ（例: `/opt/psisharp`）と `PATH` の行を消します。

### macOS など

できあがったパッケージはありません。下の手順でソースからビルドしてください（`dotnet run --project PsCli -- ...`）。
## 必要なもの（ソースからビルドする場合）

- .NET 10 SDK
- Linux では、OS のフォントを探すために `libfontconfig1` とフォントが要ります。日本語を描くなら `fonts-noto-cjk` などを入れてください。

## ビルドとテスト

```
dotnet build PsCore.Tests
dotnet test --project PsCore.Tests
```

Linux 向けに発行する例:

```
dotnet publish PsCli -c Release -r linux-x64 --self-contained false
```

Linux 向けの配布物（`psisharp-linux-x64.tar.gz` と `psisharp-linux-arm64.tar.gz`。自己完結なので Linux に .NET は要らず、`psicli` には実行の権限が付く）は次のコマンドで作ります。

```
dotnet run tools/pack-linux.cs
```

## コマンドラインでの使い方

```
psicli <input.ps> <output.png|output.svg|output.pdf> [オプション]
psicli --help | --license | --license-text
```

コマンドの名前は `psicli`（`PsCli` プロジェクトからできる `psicli.exe`）です。MSIX パッケージ（`PSiSharp.Package`、Windows）を入れると、コマンドプロンプトや PowerShell で `psicli` と打ち込んで使えます。ソースから動かすときは `dotnet run --project PsCli -- ...` です。

出力の形式は、出力ファイルの拡張子で決まります（`.svg` → SVG、`.pdf` → PDF、それ以外 → PNG）。

| オプション | 説明 |
|---|---|
| `--width <pt>` `--height <pt>` | ページの大きさ（1 pt = 1/72 inch）。省略すると DSC コメント（`%%BoundingBox` `%%DocumentMedia` など）やプログラムの `setpagedevice` から決め、どれも無ければ A4 |
| `--dpi <dpi>` | PNG の解像度（既定 72） |
| `--png-filter <フィルター>` | PNG の行のフィルター。`none` `sub` `up` `avg` `paeth` `all` のどれか、または `sub,up` のようにコンマで区切った組み合わせ。`none` にすると書き出しが速くなる。既定は SkiaSharp の既定（`all`） |
| `--png-zlib-level <0-9>` | PNG の zlib の圧縮レベル。1 が最も速く、9 が最も小さい。0 は圧縮しない。既定は SkiaSharp の既定（6） |
| `--orientation <向き>` | 出力を回す（`portrait` `landscape` `seascape` `upside-down`、DSC に従う `auto`）。PDF は指定が無ければ、文字の向きでページごとに自動で回す |
| `--first-page <n>` `--last-page <n>` | 出力するページの範囲 |
| `--pdf-text` | PDF の文字を輪郭ではなく文字のまま書く（使った字だけのフォントを埋め込む。ファイルが小さくなり、文字を検索・コピーできる） |
| `--cidfmap <file>` | 日本語の CIDFont 名と実体のフォントの対応表 |
| `--cmap-dir <dir>` | CMap のファイルを探すディレクトリ（複数可） |
| `--output-encoding <name>` | `print` などが標準出力に書く文字列の文字コード（`shift_jis` `euc-jp` `utf-8` など） |
| `--allow-file-read <dir>` `--allow-file-write <dir>` | PostScript の `file` / `run` などで読み書きできるディレクトリ（複数可） |
| `--license` `--license-text` | ライセンスの一覧と全文を表示する |

オプションの値は `--dpi 300` でも `--dpi=300` でも書けます。オプションは、ファイル名の前にも後にも書けます。

詳しくは `--help` を見てください。

### 複数ページ

出力ファイル名にページ番号の書式を書くと、1 ページごとに 1 ファイルを出力します。書き方は Ghostscript と同じで、`%d` がページ番号、`%04d` は 4 桁になるように 0 で埋めます。

```
dotnet run --project PsCli -- samples/multipage.ps out/page%04d.png     # page0001.png, page0002.png, ...
dotnet run --project PsCli -- document.ps document.pdf                   # PDF は全ページを 1 ファイルに
```

出力ファイル名の `%` そのものは `%%` と書きます（それ以外の `%` はエラーになります）。バッチファイルの中では、どの `%` も 2 つ重ねて書きます（`page%%04d.png`）。ほかのプログラムから、ユーザーが選んだパスを渡して `psicli` を起動するときは、パスの中の `%` を `%%` に置き換えてください。

```csharp
startInfo.ArgumentList.Add(inputPath);
startInfo.ArgumentList.Add(Path.Combine(outputFolder.Replace("%", "%%"), "page%04d.png"));
```

書式が無い PNG・SVG は、全ページを 1 枚に描き重ねて出力します。

### 終了コード

| コード | 意味 |
|---|---|
| 0 | 成功 |
| 1 | 引数の誤り |
| 2 | PostScript のエラー（途中まで描いたページは保存する） |
| 3 | ファイルの入出力のエラー |

## ライブラリとしての使い方

`PsCore` を参照すると、C# から直接使えます。

```csharp
using PsCore.Engine;
using PsCore.Graphics;

// 1 枚の PNG（A4、144 dpi）
using (var renderer = new SkiaRenderer(595, 842, pixelsPerPoint: 2))
using (var interp = new PsInterpreter(renderer))
{
    interp.Execute("/Helvetica findfont 24 scalefont setfont 72 720 moveto (Hello, PostScript!) show");
    renderer.SavePng("hello.png");
}

// showpage ごとに SVG を保存する（ベクター）
using (var renderer = SkiaRenderer.CreateVector(595, 842))
using (var interp = new PsInterpreter(renderer))
{
    interp.PageCompleted += (_, e) => e.Renderer.SaveSvg($"page{e.PageNumber}.svg");
    try
    {
        interp.Execute(File.ReadAllText("document.ps", System.Text.Encoding.Latin1));
    }
    catch (PsException e)
    {
        Console.Error.WriteLine($"{e.ErrorName} in {e.OperatorName}");   // 例: undefined in nosuchop
    }
}
```

- `PsInterpreter.Output` に `print` などの出力先を、`FileAccess` にファイルを使ってよいディレクトリを設定できます。
- PDF は `PdfWriter`（全ページを 1 つの PDF に）か `SkiaRenderer.SavePdf`（1 ページ）で書きます。

## 対応している主な機能

| 分野 | 内容 |
|---|---|
| 言語 | 演算・スタック・辞書・配列・文字列・制御構文、`save` / `restore`、`stopped` と `errordict` のエラー処理、二進トークン・バイナリオブジェクト列 |
| グラフィックス | パス（`arc` `arct` `strokepath` `pathforall` など）、クリップ、破線、ユーザーパス、`gstate` |
| 色 | DeviceGray / RGB / CMYK、Indexed、Separation、DeviceN、CIEBased（A / ABC / DEF / DEFG）、Lab |
| 画像 | `image` `colorimage` `imagemask`（1〜12 ビット、補間）、マスク付きの画像（ImageType 3・4） |
| 塗り | シェーディング（ShadingType 1〜7）、パターン（タイリング・シェーディング）、関数（FunctionType 0 / 2 / 3 / 4） |
| 文字 | `show` 系すべて、`charpath`、`glyphshow`、再エンコード、合成フォント（日本語の CMap）、縦書き |
| フィルタ | ASCIIHex / ASCII85 / RunLength / LZW / Flate / DCT / CCITTFax のデコードとエンコード、SubFileDecode、`eexec` |
| ファイル | `file` `run` `readline` `token` など（許可したディレクトリのみ）、`%stdout` / `%stderr` / `%stdin` |
| 装置 | `setpagedevice`（用紙・向き・余白）、`statusdict`、リソース（`findresource` など） |

## サンプル

`samples/` に、PostScript とその出力（PNG）の例があります。

- `sample.ps`: 図形と文字
- `japanese.ps`: 日本語の横書き・縦書き
- `image.ps`: 画像
- `shading.ps` `mesh.ps` `calculator.ps`: シェーディング
- `pattern.ps`: パターン
- `textshow.ps`: 文字描画の補助オペレータ
- `type3.ps`: Type 3 フォント
- `paths.ps`: パスの補助オペレータ
- `multipage.ps`: 複数ページ

## 制限

- 未対応のもの:
  - FMapType 9 以外の合成フォント
  - TrueType のヒント
  - CCITTFax の非圧縮モード
- ハーフトーン・転送関数・色の変換の辞書（`setcolorrendering`）は、値を記録するだけで描画には使いません。
- フォントのキャッシュはしません。
- `--pdf-text` で文字のまま書けるのは、OS のフォントで描く文字だけです。PostScript に埋め込まれたフォントの文字は輪郭のままです。

## ライセンス

PSiSharp は [Apache License 2.0](LICENSE) で公開しています。

使っている NuGet パッケージ（SkiaSharp・SkiaSharp.HarfBuzz・HarfBuzzSharp と、それぞれのネイティブライブラリのパッケージ）は MIT License です。

ネイティブライブラリには、Skia・HarfBuzz・FreeType・libpng・libjpeg-turbo・libwebp・zlib などの第三者のソフトウェアが含まれています。

- ライセンスの本文と告知: [NOTICE](NOTICE)、[licenses/](licenses/)
- コマンドラインでの表示: `psicli --license`（一覧）、`psicli --license-text`（全文）
