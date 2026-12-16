# PSiSharp

English | [日本語](README.ja.md)

PSiSharp is a PostScript interpreter and vector renderer written in C# (.NET 10) with [SkiaSharp](https://github.com/mono/SkiaSharp).
It parses and executes PostScript programs (Level 2 and parts of Level 3) and writes the result as PNG, SVG or PDF.
It does not use Ghostscript or any other external program.

```
dotnet run --project PsCli -- samples/sample.ps sample.png
```

![Sample](samples/sample.png)

## Features

- **Standalone**: runs on Windows, macOS and Linux with only .NET and SkiaSharp.
- **Output formats**: PNG (raster), SVG and PDF (vector). PDF output supports per-page sizes and rotation, and writes all pages to one file.
- **Japanese text**:
  - Encodings: CMaps for Shift_JIS, EUC-JP, JIS, UTF-8 and UTF-16.
  - Vertical writing: vertical glyph forms and vertical metrics through HarfBuzz.
  - Fonts: mapped to the OS fonts with a cidfmap in Ghostscript's format.
- **Embedded fonts**: Type 1 (eexec), Type 3, Type 42 (TrueType), CFF, CID-keyed fonts (CIDFontType 0 / 2) and CMaps.
- **Ghostscript compatibility**:
  - The default behavior follows Ghostscript (page size selection, thin lines, PDF auto-rotation and more).
  - Output from real printer drivers (business forms and similar documents) is compared with Ghostscript's rendering.
- **Safe defaults**: PostScript programs cannot read or write files on disk unless you allow specific directories.

## Installation

### Windows (Microsoft Store)

1. Install **PSiSharp** from the Microsoft Store (ms-windows-store://pdp/?productid=9P3JWT9XKXPB). It runs on Windows 11 (x64).
2. Open a **new** Command Prompt or PowerShell window and check that the command works:

   ```
   psicli --help
   psicli input.ps output.png
   ```

PSiSharp is a command-line tool. Starting it from the Start menu only shows how to use it.
To uninstall, use **Settings → Apps → Installed apps**.

### Linux (x64 / arm64)

1. Download `psisharp-linux-x64.tar.gz` (for `x86_64`) or `psisharp-linux-arm64.tar.gz` (for `aarch64`) from the [Releases](../../releases) page. `uname -m` shows which one you need.
   The program is self-contained, so .NET does not need to be installed.
2. Install fontconfig and fonts (Japanese text needs CJK fonts). On Debian / Ubuntu:

   ```
   sudo apt install libfontconfig1 fonts-noto-cjk
   ```
   In Oracle Linux 9, `google-noto-sans-cjk-ttc-fonts` and `google-noto-serif-cjk-ttc-fonts` are already installed.

3. Extract the archive and run `psicli`:

   ```
   tar -xzf psisharp-linux-x64.tar.gz
   cd psisharp-linux-x64
   ./psicli --help
   ./psicli input.ps output.png
   ```

4. To use `psicli` from anywhere, copy the whole folder and add it to `PATH`. Keep the files together: `psicli` needs `cidfmap` and the `.so` libraries next to it.

   ```
   sudo mkdir -p /opt/psisharp
   sudo cp -r psisharp-linux-x64/* /opt/psisharp/
   echo 'export PATH="/opt/psisharp:$PATH"' >> ~/.bashrc
   ```

To uninstall, delete the folder (for example `/opt/psisharp`) and the `PATH` line.

### macOS and other platforms

There is no ready-made package. Build from source as described below (`dotnet run --project PsCli -- ...`).
## Requirements (building from source)

- .NET 10 SDK
- On Linux, `libfontconfig1` and fonts, so that OS fonts can be found. For Japanese text, install fonts such as `fonts-noto-cjk`.

## Build and test

```
dotnet build PsCore.Tests
dotnet test --project PsCore.Tests
```

Publishing for Linux, for example:

```
dotnet publish PsCli -c Release -r linux-x64 --self-contained false
```

To build the Linux release archives (`psisharp-linux-x64.tar.gz` and `psisharp-linux-arm64.tar.gz`: self-contained, so .NET is not needed on the Linux side, with `psicli` marked executable), run:

```
dotnet run tools/pack-linux.cs
```

## Command line

```
psicli <input.ps> <output.png|output.svg|output.pdf> [options]
psicli --help | --license | --license-text
```

The command is `psicli` (`psicli.exe`, built from the `PsCli` project). Installing the MSIX package (`PSiSharp.Package`, Windows) adds `psicli` as a command you can type in Command Prompt or PowerShell. From the source tree, use `dotnet run --project PsCli -- ...`.

The output format is chosen by the extension of the output file: `.svg` gives SVG, `.pdf` gives PDF, anything else gives PNG.

| Option | Description |
|---|---|
| `--width <pt>` `--height <pt>` | Page size (1 pt = 1/72 inch). By default it comes from the DSC comments (`%%BoundingBox`, `%%DocumentMedia` and so on) or from the program's `setpagedevice`, and otherwise A4. |
| `--dpi <dpi>` | PNG resolution (default 72). |
| `--png-filter <filters>` | PNG row filters: `none`, `sub`, `up`, `avg`, `paeth` or `all`, or several separated by commas (such as `sub,up`). `none` makes writing faster. Default: the SkiaSharp default (`all`). |
| `--png-zlib-level <0-9>` | PNG zlib compression level: 1 is fastest, 9 gives the smallest file and 0 stores without compression. Default: the SkiaSharp default (6). |
| `--orientation <orientation>` | Rotates the output: `portrait`, `landscape`, `seascape`, `upside-down`, or `auto` to follow the DSC comments. Without this option, PDF pages are rotated automatically by the direction of their text. |
| `--first-page <n>` `--last-page <n>` | Range of pages to output. |
| `--pdf-text` | Writes PDF text as text instead of outlines, with subset fonts embedded. Files are smaller, and the text can be searched and copied. |
| `--cidfmap <file>` | Map from Japanese CIDFont names to actual font files. |
| `--cmap-dir <dir>` | Directory to search for CMap files (may be repeated). |
| `--output-encoding <name>` | Encoding of the strings that `print` and similar operators write to standard output (`shift_jis`, `euc-jp`, `utf-8` and so on). |
| `--allow-file-read <dir>` `--allow-file-write <dir>` | Directories that PostScript `file`, `run` and similar operators may read or write (may be repeated). |
| `--license` `--license-text` | Shows the list of licenses and their full text. |

An option value can be written as `--dpi 300` or `--dpi=300`. Options may come before or after the file names.

See `--help` for details. The help text is in Japanese.

### Multiple pages

When the output file name contains a page number format, each page is written to its own file. The format is the same as Ghostscript's: `%d` is the page number, and `%04d` pads it with zeros to 4 digits.

```
dotnet run --project PsCli -- samples/multipage.ps out/page%04d.png     # page0001.png, page0002.png, ...
dotnet run --project PsCli -- document.ps document.pdf                   # PDF: all pages in one file
```

Write a literal `%` in the output file name as `%%`; any other `%` is an error. In a batch file, double every `%` (`page%%04d.png`). A program that starts `psicli` with a path chosen by the user should replace `%` with `%%` in that path:

```csharp
startInfo.ArgumentList.Add(inputPath);
startInfo.ArgumentList.Add(Path.Combine(outputFolder.Replace("%", "%%"), "page%04d.png"));
```

Without a page number format, PNG and SVG output draws all pages on top of each other in one image.

### Exit codes

| Code | Meaning |
|---|---|
| 0 | Success |
| 1 | Invalid arguments |
| 2 | PostScript error (pages drawn so far are still saved) |
| 3 | File I/O error |

## Using the library

Reference `PsCore` to use the interpreter directly from C#.

```csharp
using PsCore.Engine;
using PsCore.Graphics;

// One PNG (A4, 144 dpi)
using (var renderer = new SkiaRenderer(595, 842, pixelsPerPoint: 2))
using (var interp = new PsInterpreter(renderer))
{
    interp.Execute("/Helvetica findfont 24 scalefont setfont 72 720 moveto (Hello, PostScript!) show");
    renderer.SavePng("hello.png");
}

// Save an SVG at every showpage (vector)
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
        Console.Error.WriteLine($"{e.ErrorName} in {e.OperatorName}");   // e.g. undefined in nosuchop
    }
}
```

- Set `PsInterpreter.Output` to receive what `print` and similar operators write. Set `PsInterpreter.FileAccess` to the directories that programs may use.
- Write PDF with `PdfWriter` (all pages in one PDF) or `SkiaRenderer.SavePdf` (one page).

## Main supported features

| Area | Contents |
|---|---|
| Language | Arithmetic, stacks, dictionaries, arrays, strings and control flow; `save` / `restore`; error handling with `stopped` and `errordict`; binary tokens and binary object sequences |
| Graphics | Paths (`arc`, `arct`, `strokepath`, `pathforall` and more), clipping, dashes, user paths, `gstate` |
| Color | DeviceGray / RGB / CMYK, Indexed, Separation, DeviceN, CIEBased (A / ABC / DEF / DEFG), Lab |
| Images | `image`, `colorimage`, `imagemask` (1 to 12 bits per component, interpolation), masked images (ImageType 3 and 4) |
| Fills | Shadings (ShadingType 1–7), patterns (tiling and shading), functions (FunctionType 0 / 2 / 3 / 4) |
| Text | All `show` variants, `charpath`, `glyphshow`, re-encoding, composite fonts (Japanese CMaps), vertical writing |
| Filters | Decoding and encoding with ASCIIHex / ASCII85 / RunLength / LZW / Flate / DCT / CCITTFax; SubFileDecode; `eexec` |
| Files | `file`, `run`, `readline`, `token` and more (allowed directories only); `%stdout` / `%stderr` / `%stdin` |
| Device | `setpagedevice` (page size, orientation, margins), `statusdict`, resources (`findresource` and more) |

## Samples

`samples/` contains PostScript programs and their PNG output:

- `sample.ps`: shapes and text
- `japanese.ps`: horizontal and vertical Japanese text
- `image.ps`: images
- `shading.ps`, `mesh.ps`, `calculator.ps`: shadings
- `pattern.ps`: patterns
- `textshow.ps`: text-showing operators
- `type3.ps`: Type 3 fonts
- `paths.ps`: path operators
- `multipage.ps`: multiple pages

## Limitations

- Not supported:
  - Composite fonts other than FMapType 9
  - TrueType hinting
  - CCITTFax uncompressed mode
- Halftones, transfer functions and color rendering dictionaries (`setcolorrendering`) are recorded but not used for drawing.
- Glyphs are not cached.
- `--pdf-text` writes as text only the characters drawn with OS fonts. Characters in fonts embedded in the PostScript program stay as outlines.

## License

PSiSharp is licensed under the [Apache License 2.0](LICENSE).

The NuGet packages it uses (SkiaSharp, SkiaSharp.HarfBuzz, HarfBuzzSharp and their native asset packages) are under the MIT License.

The native libraries include third-party software such as Skia, HarfBuzz, FreeType, libpng, libjpeg-turbo, libwebp and zlib.

- License texts and notices: [NOTICE](NOTICE) and [licenses/](licenses/)
- On the command line: `psicli --license` (list) and `psicli --license-text` (full text)
