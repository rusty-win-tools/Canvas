use anyhow::{Context, Result, anyhow, bail, ensure};
use emath::{Rect, pos2};
use rusty_canvas_engine::{
    document::Document,
    product::{self, Layout, MAX_MASKS, MAX_SHOTS, Progress, Proof, Report, Shot, Source, Style},
};
use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    path::PathBuf,
    sync::Arc,
    thread::{self, JoinHandle},
};

#[derive(Deserialize)]
#[serde(tag = "cmd", rename_all = "snake_case")]
enum Command {
    Init,
    Add {
        paths: Vec<PathBuf>,
    },
    Snapshot,
    Select {
        index: usize,
    },
    Remove,
    Clear,
    Configure {
        style: Style,
    },
    Reset,
    Keep,
    Recall,
    Cover {
        token: u64,
        rect: [f32; 4],
    },
    Band {
        token: u64,
        bottom: bool,
    },
    UndoCover,
    Reload,
    Review {
        token: u64,
        private: bool,
        edges: bool,
    },
    Publish {
        folder: PathBuf,
    },
    Poll,
    Stop,
}

struct Batch {
    progress: Arc<Progress>,
    worker: JoinHandle<Result<Report>>,
}

#[derive(Default)]
pub struct Studio {
    shots: Vec<Shot>,
    selected: usize,
    style: Style,
    kept: Option<Style>,
    proof: Option<(Proof, Layout)>,
    token: u64,
    dirty: bool,
    batch: Option<Batch>,
}

impl Drop for Studio {
    fn drop(&mut self) {
        if let Some(batch) = self.batch.take() {
            batch.progress.stop();
            let _ = batch.worker.join();
        }
    }
}

impl Studio {
    fn state(&self) -> Value {
        let names = self
            .shots
            .iter()
            .map(|s| json!({"name":s.source.name(),"reviewed":s.approval.is_some()}))
            .collect::<Vec<_>>();
        let count = self.shots.iter().filter(|s| s.approval.is_some()).count();
        let selected = self.shots.get(self.selected);
        let (w, h) = self.style.size.dimensions();
        json!({
            "shots":names,"selected":self.selected,"checked":count,"dirty":self.dirty,"running":false,
            "snapshot": self.shots.iter().any(|s| matches!(s.source, Source::Editor(..))),
            "ready": self.proof.is_some() && count == self.shots.len(),
            "masks": selected.map_or(0, |s| s.masks.len()),"token":self.token,
            "style":self.style,"kept":self.kept.is_some(),"width":w,"height":h,
        })
    }

    fn render(&mut self) -> Result<Value> {
        self.proof = None;
        self.token += 1;
        let Some(shot) = self.shots.get_mut(self.selected) else {
            return Ok(self.state());
        };
        let rendered = (|| {
            let _source = match &shot.source {
                Source::File(path) => Some(super::lock_image(path)?),
                Source::Editor(..) => None,
            };
            product::render(shot, &self.style)
        })();
        let render = match rendered {
            Ok(result) => result,
            Err(error) => {
                shot.approval = None;
                let mut state = self.state();
                state["error"] = json!(format!("{error:#}"));
                return Ok(state);
            }
        };
        shot.original = Some(render.proof.original);
        if shot.approval != Some(render.proof) {
            shot.approval = None;
        }
        let crop = render.layout.crop;
        let picture = render.layout.picture;
        self.proof = Some((render.proof, render.layout));
        let mut state = self.state();
        state["source"] = json!(render.layout.source);
        state["crop"] = json!([crop.x, crop.y, crop.w, crop.h]);
        state["picture"] = json!([picture.x, picture.y, picture.w, picture.h]);
        state["image"] = json!(super::preview(&render.image)?);
        Ok(state)
    }

    fn current(&self, token: u64) -> Result<(Proof, Layout)> {
        ensure!(
            self.token == token,
            "The preview changed. Review the current image again."
        );
        self.proof.context("Preview the current image first.")
    }

    fn restyle(&mut self, style: Style) -> Result<()> {
        ensure!(
            style.padding <= 180
                && style.tolerance <= 32
                && style.brand.chars().count() <= 32
                && !style.brand.contains(char::is_control),
            "Check the product style and use a one-line title up to 32 characters."
        );
        if style != self.style {
            self.style = style;
            for shot in &mut self.shots {
                shot.approval = None;
            }
            self.dirty = !self.shots.is_empty();
        }
        Ok(())
    }

    fn selected(&mut self) -> Result<&mut Shot> {
        self.shots
            .get_mut(self.selected)
            .context("Add screenshots first.")
    }

    fn add(&mut self, paths: Vec<PathBuf>) -> Result<usize> {
        ensure!(
            !paths.is_empty() && paths.len() <= MAX_SHOTS,
            "Select 1–100 screenshots."
        );
        let before = self.shots.len();
        let mut added = Vec::<Shot>::new();
        let mut skipped = 0;
        for path in paths {
            if self.shots.iter().chain(added.iter()).any(|shot| matches!(&shot.source,Source::File(p) if p.as_os_str().eq_ignore_ascii_case(path.as_os_str()))) {
                super::lock_image(&path)?;
                skipped += 1;
                continue;
            }
            ensure!(
                before + added.len() < MAX_SHOTS,
                "A set can contain up to 100 shots."
            );
            let image =
                super::open(&path).with_context(|| format!("Cannot add {}", path.display()))?;
            let mut shot = Shot::new(Source::File(path));
            // Bind the first review to the selected pixels, not a later replacement.
            shot.original = Some(
                blake3::Hasher::new()
                    .update(&image.width().to_le_bytes())
                    .update(&image.height().to_le_bytes())
                    .update(image.as_raw())
                    .finalize(),
            );
            added.push(shot);
        }
        if !added.is_empty() {
            self.selected = before;
            self.shots.append(&mut added);
            self.dirty = true;
        }
        Ok(skipped)
    }

    fn publish(&mut self, folder: PathBuf) -> Result<Value> {
        ensure!(
            self.proof.is_some() && self.shots.iter().all(|shot| shot.approval.is_some()),
            "Check both privacy reminders on every preview first."
        );
        super::output_folder(&folder)?;
        let shots = self.shots.clone();
        let style = self.style.clone();
        let progress = Arc::<Progress>::default();
        let worker_progress = progress.clone();
        let worker = thread::Builder::new()
            .name("Canvas product set".into())
            .spawn(move || {
                let _sources = shots
                    .iter()
                    .filter_map(|shot| match &shot.source {
                        Source::File(path) => Some(super::lock_image(path).with_context(|| {
                            format!("Check {} before exporting.", shot.source.name())
                        })),
                        Source::Editor(..) => None,
                    })
                    .collect::<Result<Vec<_>>>()?;
                product::publish(&shots, &style, &folder, &worker_progress)
            })?;
        self.batch = Some(Batch { progress, worker });
        Ok(json!({"running":true,"position":1}))
    }

    fn finish(&mut self) -> Result<Value> {
        let batch = self.batch.take().context("No export running.")?;
        let report = batch
            .worker
            .join()
            .map_err(|_| anyhow!("Export stopped unexpectedly."))??;
        for (index, _) in &report.errors {
            self.shots[*index].approval = None;
        }
        self.dirty = report.done != self.shots.len();
        let mut state = self.render()?;
        state["report"] = json!({"folder":report.folder,"done":report.done,"stopped":report.stopped,
            "issues":report.errors.into_iter().map(|(i,msg)|format!("{} · {msg}",product::output_name(i))).collect::<Vec<_>>()});
        Ok(state)
    }

    pub fn handle(&mut self, request: &Value, editor: Option<&Document>) -> Result<Value> {
        use Command::*;
        let command = serde_json::from_value(request.clone())?;
        if let Some(batch) = self.batch.as_ref() {
            ensure!(
                matches!(command, Poll | Stop),
                "Wait for the current export or stop it."
            );
            if matches!(command, Stop) {
                batch.progress.stop();
            }
            if batch.worker.is_finished() {
                return self.finish();
            }
            return Ok(json!({"running":true,"position":batch.progress.current()}));
        }
        let mut skipped = 0;
        match command {
            Init => {
                let path = crate::data_dir()?.join("product-style-v1.json");
                self.kept = Style::load(&path)?;
                if let Some(kept) = self.kept.clone() {
                    self.restyle(kept)?;
                }
            }
            Add { paths } => skipped = self.add(paths)?,
            Snapshot => {
                let doc = editor.context("Open an image in Editor first.")?;
                ensure!(
                    self.shots.len() < MAX_SHOTS,
                    "A set can contain up to 100 shots."
                );
                ensure!(
                    !self
                        .shots
                        .iter()
                        .any(|shot| matches!(shot.source, Source::Editor(..))),
                    "Remove the previous editor snapshot first."
                );
                self.selected = self.shots.len();
                self.shots.push(Shot::new(Source::Editor(
                    doc.name.clone(),
                    Arc::new(doc.image.clone()),
                )));
                self.dirty = true;
            }
            Select { index } => {
                ensure!(index < self.shots.len(), "Choose a shot.");
                self.selected = index;
            }
            Remove => {
                self.selected()?;
                self.shots.remove(self.selected);
                self.selected = self.selected.min(self.shots.len().saturating_sub(1));
                self.dirty = !self.shots.is_empty();
            }
            Clear => {
                self.selected = 0;
                self.shots.clear();
                self.dirty = false;
            }
            Configure { style } => self.restyle(style)?,
            Reset => self.restyle(Style::default())?,
            Keep => {
                self.style
                    .save(&crate::data_dir()?.join("product-style-v1.json"))?;
                self.kept = Some(self.style.clone());
                return Ok(self.state());
            }
            Recall => self.restyle(self.kept.clone().context("No saved style yet.")?)?,
            Reload => {
                let shot = self.selected()?;
                if let Source::File(path) = &shot.source {
                    super::open(path)?;
                }
                shot.masks.clear();
                shot.original = None;
                shot.approval = None;
                self.dirty = true;
            }
            Cover { token, .. } | Band { token, .. } => {
                let (_, layout) = self.current(token)?;
                let area = match command {
                    Cover {
                        rect: [x, y, r, b], ..
                    } => layout
                        .mask(Rect::from_two_pos(pos2(x, y), pos2(r, b)))
                        .context("Drag over the screenshot, not the frame.")?,
                    Band { bottom, .. } => layout.band(bottom),
                    _ => unreachable!(),
                };
                let shot = self.selected()?;
                ensure!(
                    shot.masks.len() < MAX_MASKS,
                    "Limit of 32 covers per screenshot."
                );
                shot.masks.push(area);
                shot.approval = None;
                self.dirty = true;
            }
            UndoCover => {
                let shot = self.selected()?;
                shot.masks.pop().context("No covers on this screenshot.")?;
                shot.approval = None;
                self.dirty = true;
            }
            Review {
                token,
                private,
                edges,
            } => {
                let (proof, _) = self.current(token)?;
                let approval = (private && edges).then_some(proof);
                if self.selected()?.approval != approval {
                    self.selected()?.approval = approval;
                    self.dirty = true;
                }
                return Ok(self.state());
            }
            Publish { folder } => return self.publish(folder),
            Poll | Stop => bail!("No export running."),
        }
        let mut state = self.render()?;
        state["skipped"] = json!(skipped);
        Ok(state)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use image::{Rgba, RgbaImage};
    use std::fs;

    fn command(studio: &mut Studio, request: Value) -> Result<Value> {
        studio.handle(&request, None)
    }

    fn approve(studio: &mut Studio, index: usize) -> Result<()> {
        let state = command(studio, json!({"cmd":"select","index":index}))?;
        command(
            studio,
            json!({"cmd":"review","token":state["token"],"private":true,"edges":true}),
        )?;
        Ok(())
    }

    #[test]
    fn batch_verifies_reviewed_pixels_and_preflights_all_names() -> Result<()> {
        let folder = tempfile::tempdir_in(env!("CARGO_MANIFEST_DIR"))?;
        let a = folder.path().join("a.png");
        let b = folder.path().join("b.png");
        let mut image = RgbaImage::from_pixel(120, 80, Rgba([240, 245, 250, 255]));
        image.put_pixel(10, 8, Rgba([14, 25, 240, 255]));
        image.put_pixel(99, 68, Rgba([14, 25, 240, 255]));
        image.save(&a)?;
        image.save(&b)?;
        let mut studio = Studio::default();
        let mut state = command(&mut studio, json!({"cmd":"add","paths":[a,b,a]}))?;
        assert_eq!(state["skipped"], 1);
        assert_eq!(state["crop"], json!([10, 8, 90, 61]));
        state = command(
            &mut studio,
            json!({"cmd":"cover","token":state["token"],"rect":[780.,420.,850.,480.]}),
        )?;
        assert_eq!(state["masks"], 1);
        approve(&mut studio, 0)?;
        approve(&mut studio, 1)?;
        let mut style = json!(studio.style);
        style["size"] = json!("Link");
        style["brand"] = json!("Fixture");
        let state = command(&mut studio, json!({"cmd":"configure","style":style}))?;
        assert_eq!(state["checked"], 0);
        approve(&mut studio, 0)?;
        approve(&mut studio, 1)?;
        let first = folder.path().join("Shot-001.png");
        let last = folder.path().join("Shot-002.png");
        fs::write(&last, b"existing")?;
        studio.publish(folder.path().into())?;
        assert!(studio.finish().is_err());
        assert!(!first.exists());
        assert_eq!(fs::read(&last)?, b"existing");
        fs::remove_file(&last)?;
        image.put_pixel(66, 32, Rgba([30, 40, 50, 240]));
        image.save(&b)?;
        studio.publish(folder.path().into())?;
        let result = studio.finish()?;
        assert_eq!(result["report"]["done"], 1);
        assert_eq!(result["checked"], 1);
        assert!(!last.exists());
        let pixels = super::super::open(&first)?;
        assert_eq!(pixels.dimensions(), (1200, 630));
        assert!(pixels.pixels().all(|px| px[3] == 255));
        assert_eq!(pixels[(610, 330)], Rgba([15, 19, 29, 255]));
        Ok(())
    }

    #[test]
    fn rejected_selection_is_atomic_and_style_excludes_sources() -> Result<()> {
        let dir = tempfile::tempdir_in(env!("CARGO_MANIFEST_DIR"))?;
        let valid = dir.path().join("sensitive-name.png");
        RgbaImage::new(30, 20).save(&valid)?;
        let bad = dir.path().join("bad.png");
        fs::write(&bad, b"malformed")?;
        let mut studio = Studio::default();
        assert!(studio.add(vec![valid.clone(), bad]).is_err());
        assert!(studio.shots.is_empty());
        studio.add(vec![valid])?;
        let file = dir.path().join("style.json");
        studio.style.save(&file)?;
        assert_eq!(Style::load(&file)?.as_ref(), Some(&studio.style));
        assert!(!fs::read_to_string(file)?.contains("sensitive-name"));
        Ok(())
    }
}
