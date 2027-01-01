<p align="center"><img src="docs/images/banner.svg" width="100%" alt="Rusty Canvas: Edit images and annotate screenshots"></p>
<h1 align="center"><img src="docs/images/icon.svg" width="40" height="40" align="middle" alt=""> Rusty Canvas</h1>
<p align="center">
  <a href="https://github.com/rusty-win-tools/Canvas/actions/workflows/windows.yml"><img src="https://github.com/rusty-win-tools/Canvas/actions/workflows/windows.yml/badge.svg?branch=main" alt="Windows CI and release"></a>
  <a href="https://github.com/rusty-win-tools/Canvas/actions/workflows/security.yml"><img src="https://github.com/rusty-win-tools/Canvas/actions/workflows/security.yml/badge.svg?branch=main" alt="Repository security"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT license"></a>
</p>
<p align="center"><a href="#windows-downloads">Install</a> &middot; <a href="#export-a-matching-set-of-product-shots">How to use it</a> &middot; <a href="#build">Build</a> &middot; <a href="https://github.com/rusty-win-tools/Canvas/blob/main/docs/images/icon.ico?raw=true">Windows icon</a></p>

Annotate screenshots offline, cover sensitive details and export a matching set of PNGs. Paste a snip from the Windows clipboard or drop an image into the editor.

## Windows downloads

Choose the download that matches **Settings > System > About > System type**. No GitHub account is required.

| Your PC | Installer | Portable |
| --- | --- | --- |
| Intel or AMD (x64) | [Install x64](https://github.com/rusty-win-tools/Canvas/releases/latest/download/Canvas-windows-x64.msi) | [x64 ZIP](https://github.com/rusty-win-tools/Canvas/releases/latest/download/Canvas-windows-x64.zip) |
| Windows on Arm (ARM64) | [Install ARM64](https://github.com/rusty-win-tools/Canvas/releases/latest/download/Canvas-windows-arm64.msi) | [ARM64 ZIP](https://github.com/rusty-win-tools/Canvas/releases/latest/download/Canvas-windows-arm64.zip) |

- **Installer:** Close the app before updating. Run the MSI, then open **Rusty Canvas** from Start. It installs for your account only. Uninstall in **Settings > Apps** without removing your data or portable copies.
- **Portable:** Extract the **entire ZIP** into a new folder and run `Canvas.exe`. Keep `rusty-canvas-engine.exe`, the runtime, resources and subfolders together.

Both formats contain the WinUI 3 app, its local Rust engine, .NET and the Windows App SDK.
`Canvas.exe` alone is not a portable copy. To check the download in PowerShell, run
`Get-FileHash .\Canvas-windows-x64.msi -Algorithm SHA256`, replacing the filename with your MSI or ZIP.
Compare the hash with the entry in [SHA256SUMS.txt](https://github.com/rusty-win-tools/Canvas/releases/latest/download/SHA256SUMS.txt) from the same release.

## Export a matching set of product shots

1. Open **Product shots** (`Ctrl+E`). An empty set takes a snapshot of the current editor image, including committed annotations. Use **Add files** or drop images to add more. Dropping several files anywhere opens this workspace without replacing the editor document. **Use editor** adds one in-memory snapshot; remove that item first to capture newer edits.
2. Choose an exact PNG size: Wide 1600 × 900, Full HD 1920 × 1080, Link card 1200 × 630, Square 1080 × 1080 or Portrait 1080 × 1350. Set minimum padding, a solid or two-color gradient, drop shadow, and a bare, line or title frame. Choose an accent and add a short product name to the title frame. Each shot is centered and scaled to fit without stretching; small sources may be enlarged.
3. **Auto-trim border** finds the bounds of pixels that differ from the corner matte, ignoring hidden colors in transparent pixels. Tolerance is per channel, from 0 to 32. A blank image or disagreeing corners keep the full image. Check the crop and toggle trimming off if it removes intended margins. For a custom crop, use the editor first.
4. **Keep style** stores one reusable style, including the brand label, for the next launch. **Recall** restores it; **Reset** restores working defaults. Changing the style updates the whole set and resets all reviews. Covers are per screenshot, not part of the saved style.
5. Use the shot selector or **Alt+Left / Alt+Right** to inspect each preview. Zoom with the wheel or **1:1**, pan with Space+drag or middle drag. Drag over private content to cover it with opaque pixels. **Cover top** and **Cover bottom** hide 10% of the cropped screenshot. **Ctrl+Z** removes the last cover. Covers are applied in source space before resizing; changing a cover resets that shot's checks.
6. Check both privacy reminders **on each preview** after inspecting names, email, avatars, notifications, paths, tabs, URLs and keys. This is a manual review, not OCR or automated detection. Include the title and all exposed edges in your review. **Export** (`Ctrl+S` here) becomes available once every shot is checked. Choose a fresh folder and confirm.

Canvas writes opaque flattened PNG copies named `Shot-001.png`, `Shot-002.png`, etc. in list order. Names do not reveal source filenames. A collision found in preflight blocks the batch. Each output is staged, verified against the reviewed source and rendered pixel fingerprints, and published without replacing existing files. Changed inputs require a reload and another review. A late collision, other error or **Stop** can leave a partial set; see the result summary. Up to 100 shots and 32 covers per shot. Closing discards the set and reviews. **The editor remains separate:** product covers do not redact the editor image, ordinary Save as or clipboard copies.

## Annotate and share

1. Open or drop a PNG, JPEG, BMP or WebP, paste a bitmap from the Windows clipboard, or start a white 1280 × 720 image. Canvas edits screenshots; it does not capture the desktop. You can take a snip with **Win+Shift+S** and paste it.
2. Choose **Pen**, **Arrow** or **Box** and drag. Swatches, custom color and width apply to the next mark. For **Text**, enter one line, set its pixel height, then click or drag to place it. Release to commit; undo to replace it.
3. **Crop** by dragging over what to keep and pressing **Enter** or **Apply crop**. **Rotate** turns the complete image 90° either way. **Resize** accepts pixel dimensions and can keep the original proportions.
4. **Copy** puts the full flattened bitmap on the clipboard. **Save as** uses the final `.png`, `.jpg` or `.jpeg` extension. PNG preserves transparency; JPEG is lossy and composites transparency on white. The checkerboard, crop guides, zoom and pan are never exported.

| Shortcut | Action |
| --- | --- |
| Ctrl+O / Ctrl+V / Ctrl+N | Open / paste image / new white image |
| P / A / R / T / C / H | Pen / arrow / box / text / crop / pan |
| Wheel / Space+drag / middle drag | Zoom at pointer / pan / pan |
| Ctrl++ / Ctrl+− / Ctrl+0 / Ctrl+1 | Zoom in / out / fit / actual pixels |
| Ctrl+R / Esc | Resize / cancel the current gesture or crop |
| Ctrl+Z / Ctrl+Y or Ctrl+Shift+Z | Undo / redo |
| Ctrl+C / Ctrl+S | Copy bitmap / save as |
| Ctrl+E | Product shots; Ctrl+O adds files there |
| Ctrl+B | Collapse or expand the tool rail |

Right-click the image for view, transform and export actions. Leave text-entry fields to use image shortcuts.

## Safeguards and limits

- The preview and committed marks use the same source-pixel rasterizer. Work is flattened as you go; there are no editable layers or project files. Undo retains up to 128 changes or 256 MiB of previous pixel regions in memory.
- Saving suggests a separate name, asks before replacement and stages the encoded file in the destination folder before publishing it. Opening another image or closing with unsaved changes asks for confirmation. Copying does not mark work saved. There is no autosave or crash recovery.
- Up to 24 megapixels and 8192 pixels per side, subject to the graphics driver's texture limit. Images are converted to 8-bit RGBA; animation, source metadata and color profiles are not preserved. Text uses the bundled Ubuntu Light font, with limited script support and no complex shaping.
- No upload service, telemetry, capture service or clipboard monitoring. Clipboard access is user-initiated. The suite shell keeps appearance preferences and a single-instance lock under `%LOCALAPPDATA%\Rusty\Canvas.WinUI`. **Keep style** writes `product-style-v1.json` there; image paths, masks and review fingerprints are kept in memory only.

## App updates

**App updates > Check for updates** compares this copy with the latest stable release on GitHub.
Turn on **Check automatically** for daily checks while the app is open and an in-app notice for each new version.
Checks are optional and off by default. They request only this app's public release address, never upload
your files or install anything. Check preferences and results are saved locally.

## Worksets and offline guide

Open **Worksets** from the sidebar or press **Ctrl+Alt+J**. Search page names,
saved worksets and the built-in guide. Press Enter to open the first matching page.
Choose **Build**, add pages in the order you use them, rearrange the steps and
save a named workset. Reopen it under **Saved** and choose a step to go there.
Press **Ctrl+Alt+J** again to pick up at the next step. A step changes the view;
it never automatically runs a command. Up to 24 worksets are stored locally in
`worksets.txt` alongside appearance settings.

To reuse inputs, drop them into the app first. **Attach last drop** adds up to
64 local paths to a draft. Saving records the paths in plain text, not the files
or unsaved changes. Review the list and use **Open inputs in this view** to send
it through the normal drop handler. Existing format and item limits still apply.
Removing a workset never removes source files.

From Hub or a shortcut, `Canvas.exe --handoff "C:\Example\input"` routes local
paths through the same import flow at startup. Use supported input types only.

## WinUI 3 and local builds

The Windows downloads use WinUI 3 and a local Rust engine. Settings and
Worksets live in `%LOCALAPPDATA%\Rusty\Canvas.WinUI`, separate from the classic app.

For a framework-dependent build, use the .NET 10 SDK, Windows App Runtime 2, stable Rust
for MSVC, Visual C++ tools and the Windows SDK:

```powershell
dotnet build .\winui\RustyCanvas.csproj -c Release -r win-x64 -p:Platform=x64
cargo test --locked --release --manifest-path .\winui\engine\Cargo.toml
```

Open `Canvas.exe` in the build output. Keep `rusty-canvas-engine.exe` and
the other output files beside it. Press **Ctrl+Alt+J** for Worksets and help.

For a self-contained build, run `.\release.ps1` from the repository root.
It checks the Rust engine, publishes the WinUI project and verifies the ZIP
under `dist`. The root Cargo project also contains the classic interface.
GitHub Actions builds x64 and ARM64, checks the installers against the ZIPs,
and publishes both formats and checksums only for the PR merge at the tip of `main`.

## Build

Use stable Rust with the matching Windows MSVC target, Visual C++ build tools and Windows SDK. Run `.\release.ps1` from this folder, or `.\release.ps1 -Architecture arm64` with the ARM64 tools installed. Run `cargo test --locked` for the focused tests. Dependencies include the vendored `pulse_ui` (eframe/egui), `image`, `arboard`, `ab_glyph`, `epaint_default_fonts`, `rfd`, `tempfile`, Serde/JSON for styles and `blake3` for matching reviewed pixels. The GUI uses the OpenGL renderer.

### Build the Windows installer

From the repository root in PowerShell 7.3 or later, with the .NET 10 SDK:

```powershell
.\release.ps1 -Architecture x64
.\installer\build.ps1 -Architecture x64
```

Use `arm64` in both commands for Windows on Arm. The installer script restores WiX 5.0.2
in a temporary folder and checks every installed file against the ZIP before writing
the MSI to `dist`.
