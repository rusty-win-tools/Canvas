#[path = "raster.rs"]
mod raster;
#[path = "studio.rs"]
mod studio;

use anyhow::{Context, Result, ensure};
use base64::{Engine as _, engine::general_purpose::STANDARD};
use image::{
    ExtendedColorType, ImageFormat, ImageReader, Rgba, RgbaImage, codecs::jpeg::JpegEncoder,
};
use rusty_canvas_engine::{
    document::{self, Area, Document, Transform},
    pixels::{self, MAX_SIDE},
};
use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    fs::{File, Metadata},
    io::BufReader,
    os::windows::fs::{MetadataExt, OpenOptionsExt},
    path::{Component, Path, PathBuf},
};
use windows_sys::Win32::{
    Storage::FileSystem::{
        FILE_ATTRIBUTE_OFFLINE, FILE_ATTRIBUTE_REPARSE_POINT, FILE_SHARE_READ, GetDriveTypeW,
    },
    System::WindowsProgramming::DRIVE_REMOTE,
};

#[derive(Deserialize)]
#[serde(tag = "op", rename_all = "snake_case")]
enum Request {
    Open {
        path: PathBuf,
    },
    Paste,
    Blank,
    Mark {
        mark: raster::Mark,
    },
    PreviewMark {
        mark: raster::Mark,
        viewport: Option<[u32; 4]>,
    },
    Rotate {
        right: bool,
    },
    Resize {
        width: u32,
        height: u32,
    },
    Undo,
    Redo,
    Copy,
    Save {
        folder: PathBuf,
        name: String,
        jpeg: bool,
    },
    Detail {
        x: u32,
        y: u32,
        width: u32,
        height: u32,
    },
}

fn local_metadata(path: &Path) -> Result<Metadata> {
    ensure!(
        crate::store::local(path) && !path.components().any(|c| c == Component::ParentDir),
        "Choose a full path on a local drive."
    );
    let drive = [u16::from(path.as_os_str().as_encoded_bytes()[0]), 58, 92, 0];
    ensure!(
        unsafe { GetDriveTypeW(drive.as_ptr()) } != DRIVE_REMOTE,
        "Choose a local drive."
    );
    let mut selected = None;
    for part in path.ancestors().collect::<Vec<_>>().into_iter().rev() {
        let meta = part
            .symlink_metadata()
            .context("Cannot open the selected location")?;
        ensure!(
            meta.file_attributes() & (FILE_ATTRIBUTE_OFFLINE | FILE_ATTRIBUTE_REPARSE_POINT) == 0,
            "Choose local files and folders, not links or online-only placeholders."
        );
        selected = Some(meta);
    }
    selected.context("Choose a file or folder.")
}

fn output_folder(folder: &Path) -> Result<()> {
    ensure!(local_metadata(folder)?.is_dir(), "Choose an output folder.");
    Ok(())
}

fn lock_image(path: &Path) -> Result<BufReader<File>> {
    let expected = match path
        .extension()
        .unwrap_or_default()
        .to_string_lossy()
        .to_ascii_lowercase()
        .as_str()
    {
        "jpg" | "jpeg" => ImageFormat::Jpeg,
        "png" => ImageFormat::Png,
        "bmp" => ImageFormat::Bmp,
        "webp" => ImageFormat::WebP,
        _ => anyhow::bail!("Choose a local PNG, JPEG, BMP or WebP file."),
    };
    ensure!(
        local_metadata(path)?.is_file(),
        "Select a regular image file."
    );
    let file = File::options()
        .read(true)
        .share_mode(FILE_SHARE_READ)
        .open(path)
        .context("Cannot open the selected image")?;
    let meta = file.metadata()?;
    ensure!(
        meta.is_file() && (1..=256 << 20).contains(&meta.len()),
        "Select a nonempty image file up to 256 MiB."
    );
    let mut reader = BufReader::new(file);
    ensure!(
        ImageReader::new(&mut reader)
            .with_guessed_format()?
            .format()
            == Some(expected),
        "The image does not match its file extension."
    );
    Ok(reader)
}

fn open(path: &Path) -> Result<RgbaImage> {
    pixels::decode(lock_image(path)?, MAX_SIDE)
}

fn detail_area(image: &RgbaImage, [x, y, w, h]: [u32; 4]) -> Result<Area> {
    ensure!(
        (1..=2048).contains(&w)
            && (1..=2048).contains(&h)
            && x.saturating_add(w) <= image.width()
            && y.saturating_add(h) <= image.height(),
        "Choose an area inside the image."
    );
    Ok(Area { x, y, w, h })
}

fn paste() -> Result<RgbaImage> {
    let data = arboard::Clipboard::new()?
        .get_image()
        .context("Copy a bitmap to the clipboard first")?;
    let (w, h) = (data.width.try_into()?, data.height.try_into()?);
    pixels::check_size((w, h), MAX_SIDE)?;
    ensure!(
        data.bytes.len() == data.width * data.height * 4,
        "Invalid clipboard image."
    );
    RgbaImage::from_raw(w, h, data.bytes.into_owned()).context("Invalid clipboard image")
}

fn preview(image: &RgbaImage) -> Result<String> {
    let mut bytes = Vec::new();
    let side = image.width().max(image.height());
    if side > 2048 {
        let scale = |n: u32| ((n * 2048 + side / 2) / side).max(1);
        pixels::png(
            &mut bytes,
            &document::resize(image, scale(image.width()), scale(image.height())),
        )?;
    } else {
        pixels::png(&mut bytes, image)?;
    }
    Ok(STANDARD.encode(bytes))
}

fn publish(folder: &Path, stem: &str, image: &RgbaImage, jpeg: bool) -> Result<PathBuf> {
    let stem = stem.trim();
    let (stem, extension) = match stem.rsplit_once('.') {
        Some((name, ext))
            if ["png", "jpg", "jpeg"]
                .iter()
                .any(|e| ext.eq_ignore_ascii_case(e)) =>
        {
            (name, ext)
        }
        _ => (stem, if jpeg { "jpg" } else { "png" }),
    };
    let device = stem
        .split('.')
        .next()
        .unwrap_or_default()
        .trim_end()
        .to_ascii_uppercase();
    ensure!(
        !stem.is_empty()
            && stem.encode_utf16().count() <= 180
            && !stem.ends_with('.')
            && !matches!(
                device.as_str(),
                "CON" | "PRN" | "AUX" | "NUL" | "CONIN$" | "CONOUT$"
            )
            && !["COM", "LPT"]
                .iter()
                .any(
                    |prefix| device.strip_prefix(prefix).is_some_and(|suffix| matches!(
                        suffix,
                        "1" | "2" | "3" | "4" | "5" | "6" | "7" | "8" | "9" | "¹" | "²" | "³"
                    ))
                )
            && !stem.contains(['\\', '/', ':', '*', '?', '"', '<', '>', '|'])
            && !stem.contains(char::is_control),
        "Choose a valid file name, not a path."
    );
    output_folder(folder)?;
    let path = folder.join(format!("{stem}.{extension}"));
    ensure!(
        !path.try_exists()?,
        "That file already exists. Choose a new name or folder."
    );
    pixels::save(&path, false, |out| {
        if !extension.eq_ignore_ascii_case("png") {
            let mut rgb = Vec::with_capacity(image.as_raw().len() / 4 * 3);
            for pixel in image.pixels() {
                for &c in &pixel.0[..3] {
                    rgb.push(
                        (255 - ((255 - u32::from(c)) * u32::from(pixel[3]) + 127) / 255) as u8,
                    );
                }
            }
            JpegEncoder::new_with_quality(out, 94).encode(
                &rgb,
                image.width(),
                image.height(),
                ExtendedColorType::Rgb8,
            )?;
        } else {
            pixels::png(out, image)?;
        }
        Ok(())
    })
    .context("Could not publish a new file; nothing was replaced")?;
    Ok(path)
}

#[derive(Default)]
pub struct Engine {
    current: Option<Document>,
    studio: studio::Studio,
}

impl Engine {
    fn frame(&self) -> Result<&Document> {
        self.current
            .as_ref()
            .context("Open, paste or create an image first.")
    }

    fn load(&mut self, image: RgbaImage, name: String, saved: bool) {
        self.current = Some(Document::new(image, name, saved));
    }

    fn edit(&mut self) -> Result<&mut Document> {
        self.current
            .as_mut()
            .context("Open, paste or create an image first.")
    }

    pub fn handle(&mut self, request: &Value) -> Result<Value> {
        use Request::*;
        if request["op"] == "studio" {
            return self.studio.handle(request, self.current.as_ref());
        }
        match serde_json::from_value(request.clone())? {
            Open { path } => self.load(
                open(&path)?,
                path.file_name()
                    .context("Select a file")?
                    .to_string_lossy()
                    .into_owned(),
                true,
            ),
            Blank => self.load(
                RgbaImage::from_pixel(1280, 720, Rgba([255; 4])),
                "Untitled".into(),
                true,
            ),
            Paste => self.load(paste()?, "Clipboard".into(), false),
            Mark { mark } => mark.apply(self.edit()?)?,
            PreviewMark { mark, viewport } => {
                let doc = self.frame()?;
                let area = viewport
                    .map(|rect| detail_area(&doc.image, rect))
                    .transpose()?;
                let image = mark.preview(doc, area)?;
                return Ok(json!({"image":preview(&image)?}));
            }
            Resize { width, height } => {
                self.edit()?
                    .transform(Transform::Resize(width, height), MAX_SIDE)?;
            }
            Rotate { right } => {
                self.edit()?.transform(
                    if right {
                        Transform::Right
                    } else {
                        Transform::Left
                    },
                    MAX_SIDE,
                )?;
            }
            Undo => {
                self.edit()?.undo().context("Nothing to undo.")?;
            }
            Redo => {
                self.edit()?.redo().context("Nothing to redo.")?;
            }
            Copy => {
                let image = &self.frame()?.image;
                arboard::Clipboard::new()?.set_image(arboard::ImageData {
                    width: image.width() as usize,
                    height: image.height() as usize,
                    bytes: image.as_raw().as_slice().into(),
                })?;
                return Ok(json!(true));
            }
            Save { folder, name, jpeg } => {
                let frame = self.edit()?;
                let path = publish(&folder, &name, &frame.image, jpeg)?;
                frame.saved(
                    path.file_name()
                        .context("Missing output name")?
                        .to_string_lossy()
                        .into_owned(),
                );
                return Ok(json!({ "path": path }));
            }
            Detail {
                x,
                y,
                width,
                height,
            } => {
                let image = &self.frame()?.image;
                let tile = detail_area(image, [x, y, width, height])?.capture(image);
                return Ok(json!({"image":preview(&tile)?}));
            }
        }
        let frame = self.frame()?;
        let status = frame.status();
        Ok(json!({
            "image": preview(&frame.image)?, "name": status.name,
            "width": frame.image.width(), "height": frame.image.height(),
            "dirty": status.dirty, "undo":status.undo, "redo":status.redo
        }))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn fixture() -> Engine {
        let mut engine = Engine::default();
        engine.load(
            RgbaImage::from_fn(9, 6, |x, y| Rgba([x as u8, y as u8, 123, 93])),
            "fixture".into(),
            true,
        );
        engine
    }

    fn mark(tool: &str) -> Value {
        json!({"op":"mark", "mark":{"tool":tool,"points":[[7.8,4.2],[2.2,1.1]],"color":[240,10,90],"size":2,"text":""}})
    }

    #[test]
    fn fractional_cover_crop_undo_and_branch_use_source_pixels() -> Result<()> {
        let mut engine = fixture();
        engine.handle(&mark("cover"))?;
        let image = &engine.frame()?.image;
        assert_eq!(image[(7, 4)], Rgba([15, 19, 29, 255]));
        assert_eq!(image[(1, 1)][3], 93);
        engine.handle(&mark("crop"))?;
        assert_eq!(engine.frame()?.image.dimensions(), (6, 4));
        assert!(
            engine
                .handle(&json!({"op":"resize","width":8192,"height":8192}))
                .is_err()
        );
        engine.handle(&json!({"op":"undo"}))?;
        assert_eq!(engine.handle(&json!({"op":"undo"}))?["dirty"], false);
        assert_eq!(engine.frame()?.image[(7, 4)], Rgba([7, 4, 123, 93]));
        engine.handle(&json!({"op":"redo"}))?;
        assert_eq!(engine.handle(&mark("arrow"))?["redo"], false);
        Ok(())
    }

    #[test]
    fn preview_and_png_match_and_exports_never_overwrite() -> Result<()> {
        let folder = tempfile::tempdir_in(env!("CARGO_MANIFEST_DIR"))?;
        let mut engine = fixture();
        let preview = engine.handle(&mark("pen"))?;
        let save = json!({"op":"save","folder":folder.path(),"name":"edited","jpeg":false});
        engine.handle(&save)?;
        let path = folder.path().join("edited.png");
        assert_eq!(
            std::fs::read(&path)?,
            STANDARD.decode(preview["image"].as_str().unwrap())?
        );
        engine.handle(&mark("box"))?;
        assert!(engine.handle(&save).is_err());
        assert!(publish(folder.path(), r"..\escape", &engine.frame()?.image, false).is_err());
        engine.handle(&json!({"op":"undo"}))?;
        assert_eq!(open(&path)?, engine.frame()?.image);
        Ok(())
    }

    #[test]
    fn live_marks_match_commit_and_zoom_tiles_without_changing_history() -> Result<()> {
        for tool in ["pen", "arrow", "box", "text", "cover"] {
            let mut engine = Engine::default();
            let source = RgbaImage::from_pixel(112, 74, Rgba([70, 91, 112, 67]));
            engine.load(source.clone(), "source".into(), true);
            let ink = json!({
                "tool":tool,"points":[[1.25,0.5],[39.5,27.25]],
                "color":[244,56,78],"size":22,"text":"Preview"
            });
            let whole = engine.handle(&json!({"op":"preview_mark","mark":ink}))?;
            let tile =
                engine.handle(&json!({"op":"preview_mark","mark":ink,"viewport":[20,14,46,34]}))?;
            assert_eq!(engine.frame()?.image, source);
            assert!(!engine.frame()?.status().dirty);
            assert!(!engine.frame()?.status().undo);
            let commit = engine.handle(&json!({"op":"mark","mark":ink}))?;
            assert_eq!(commit["image"], whole["image"]);
            let detail =
                engine.handle(&json!({"op":"detail","x":20,"y":14,"width":46,"height":34}))?;
            assert_eq!(detail["image"], tile["image"]);
            engine.handle(&json!({"op":"undo"}))?;
            assert_eq!(engine.frame()?.image, source);
        }
        Ok(())
    }

    #[test]
    fn mismatched_input_preserves_the_draft_and_jpeg_alias_flattens_on_white() -> Result<()> {
        let folder = tempfile::tempdir_in(env!("CARGO_MANIFEST_DIR"))?;
        let mut engine = Engine::default();
        let source = RgbaImage::from_pixel(40, 20, Rgba([212, 80, 32, 0]));
        let file = folder.path().join("source.png");
        let mislabeled = folder.path().join("wrong.jpg");
        source.save(&file)?;
        std::fs::copy(&file, &mislabeled)?;
        engine.load(source.clone(), "draft".into(), false);
        assert!(
            engine
                .handle(&json!({"op":"open","path":mislabeled}))
                .is_err()
        );
        assert_eq!(engine.frame()?.image, source);
        assert!(engine.frame()?.status().dirty);
        let path = publish(folder.path(), "matte.jpeg", &source, false)?;
        assert_eq!(path, folder.path().join("matte.jpeg"));
        assert!(
            open(&path)?
                .pixels()
                .all(|p| p.0.iter().all(|&value| value >= 253))
        );
        assert!(publish(folder.path(), "source.png", &source, true).is_err());
        assert_eq!(open(&file)?, source);
        Ok(())
    }

    #[test]
    fn editor_snapshot_is_independent_and_requires_both_checks() -> Result<()> {
        let folder = tempfile::tempdir_in(env!("CARGO_MANIFEST_DIR"))?;
        let mut engine = fixture();
        let original = engine.handle(&json!({"op":"studio","cmd":"snapshot"}))?;
        let save = json!({"op":"studio","cmd":"publish","folder":folder.path()});
        let mut review = json!({"op":"studio","cmd":"review","token":original["token"],"private":true,"edges":false});
        engine.handle(&review)?;
        assert!(engine.handle(&save).is_err());
        review["edges"] = json!(true);
        assert_eq!(engine.handle(&review)?["ready"], true);
        engine.handle(&mark("cover"))?;
        let unchanged = engine.handle(&json!({"op":"studio","cmd":"select","index":0}))?;
        assert_eq!(unchanged["image"], original["image"]);
        let covered = engine.handle(
            &json!({"op":"studio","cmd":"band","token":unchanged["token"],"bottom":true}),
        )?;
        assert_ne!(covered["image"], original["image"]);
        assert!(engine.handle(&review).is_err());
        assert!(engine.handle(&save).is_err());
        Ok(())
    }
}
