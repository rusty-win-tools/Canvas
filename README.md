# Rusty Canvas

![Rusty Canvas](docs/images/banner.svg)

An offline Windows screenshot editor. [Download the latest release](https://github.com/rusty-win-tools/Canvas/releases/latest), extract the ZIP for x64 or ARM64 and run `Canvas.exe`.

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
| Ctrl+B | Collapse or expand the tool rail |

Right-click the image for view, transform and export actions. Leave text-entry fields to use image shortcuts.

## Safeguards and limits

- The preview and committed marks use the same source-pixel rasterizer. Work is flattened as you go; there are no editable layers or project files. Undo retains up to 128 changes or 256 MiB of previous pixel regions in memory.
- Saving suggests a separate name, asks before replacement and stages the encoded file in the destination folder before publishing it. Opening another image or closing with unsaved changes asks for confirmation. Copying does not mark work saved. There is no autosave or crash recovery.
- Up to 24 megapixels and 8192 pixels per side, subject to the graphics driver's texture limit. Images are converted to 8-bit RGBA; animation, source metadata and color profiles are not preserved. Text uses the bundled Ubuntu Light font, with limited script support and no complex shaping.
- No network, telemetry, capture service or clipboard monitoring. Clipboard access is user-initiated. The suite shell keeps appearance preferences and a single-instance lock under `%LOCALAPPDATA%\Canvas`.

## Build

Use stable Rust with the matching Windows MSVC target, Visual C++ build tools and Windows SDK. Run `.\release.ps1` from this folder, or `.\release.ps1 -Architecture arm64` with the ARM64 tools installed. Run `cargo test --locked` for the focused tests. Dependencies include the vendored `pulse_ui` (eframe/egui), `image`, `arboard`, `ab_glyph`, `epaint_default_fonts`, `rfd` and `tempfile`. The GUI uses the OpenGL renderer.
