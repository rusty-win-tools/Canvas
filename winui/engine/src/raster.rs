use anyhow::{Context, Result, ensure};
use emath::{Pos2, Rect};
use image::{Rgba, RgbaImage, imageops};
use rusty_canvas_engine::{
    document::{Annotation, Area, Document, Transform},
    pixels::{self, MAX_SIDE, Shape},
};
use serde::Deserialize;

#[derive(Deserialize, PartialEq)]
#[serde(rename_all = "lowercase")]
enum Tool {
    Pen,
    Box,
    Arrow,
    Text,
    Cover,
    Crop,
}

#[derive(Deserialize)]
pub struct Mark {
    tool: Tool,
    points: Vec<[f32; 2]>,
    color: [u8; 3],
    size: u32,
    text: String,
}

enum Prepared {
    Paint(Annotation),
    Cover(Area),
    Crop(Area),
}

fn cover(image: &mut RgbaImage, area: Area, origin: Area) {
    for y in area.y.max(origin.y)..(area.y + area.h).min(origin.y + origin.h) {
        for x in area.x.max(origin.x)..(area.x + area.w).min(origin.x + origin.w) {
            image[(x - origin.x, y - origin.y)] = Rgba([15, 19, 29, 255]);
        }
    }
}

impl Mark {
    fn prepare(self, (w, h): (u32, u32)) -> Result<Prepared> {
        ensure!(
            (1..=65_536).contains(&self.points.len()),
            "Invalid stroke length."
        );
        ensure!(
            self.points
                .iter()
                .all(|&[x, y]| (0.0..=w as f32).contains(&x) && (0.0..=h as f32).contains(&y)),
            "Draw inside the image."
        );
        let start = Pos2::from(self.points[0]);
        let end = Pos2::from(self.points[self.points.len() - 1]);
        if matches!(self.tool, Tool::Box | Tool::Cover | Tool::Crop) {
            ensure!(
                start.x != end.x && start.y != end.y,
                "Drag a rectangle over the image."
            );
        }
        let annotation = match self.tool {
            Tool::Cover | Tool::Crop => {
                let area = Area::clipped(Rect::from_two_pos(start, end), (w, h))
                    .context("Select an area on the image.")?;
                return Ok(if self.tool == Tool::Crop {
                    Prepared::Crop(area)
                } else {
                    Prepared::Cover(area)
                });
            }
            Tool::Text => {
                ensure!(
                    (8..=200).contains(&self.size),
                    "Text height must be 8–200 pixels."
                );
                ensure!(
                    !self.text.trim().is_empty()
                        && self.text.chars().count() <= 180
                        && !self.text.contains(char::is_control),
                    "Enter one line of up to 180 characters."
                );
                Annotation::Label {
                    at: end,
                    height: self.size as f32,
                    rgb: self.color,
                    text: self.text,
                }
            }
            tool => {
                ensure!(
                    (1..=100).contains(&self.size),
                    "Ink width must be 1–100 pixels."
                );
                let shape = match tool {
                    Tool::Box => Shape::Box,
                    Tool::Arrow => {
                        ensure!(start != end, "Drag to draw an arrow.");
                        Shape::Arrow
                    }
                    _ => Shape::Pen,
                };
                let mut ink = pixels::Mark::new(shape, self.size as f32, self.color, start);
                let mut length = 0.;
                for pair in self.points.windows(2) {
                    let next = Pos2::from(pair[1]);
                    length += Pos2::from(pair[0]).distance(next);
                    ensure!(
                        length <= 250_000.,
                        "Release the pen and begin a new stroke."
                    );
                    ink.extend(next);
                }
                Annotation::Ink(ink)
            }
        };
        Ok(Prepared::Paint(annotation))
    }

    pub fn preview(self, doc: &Document, viewport: Option<Area>) -> Result<RgbaImage> {
        let (w, h) = doc.image.dimensions();
        let action = self.prepare((w, h))?;
        let bounds = viewport.unwrap_or(Area { x: 0, y: 0, w, h });
        let mut image = bounds.capture(&doc.image);
        match action {
            Prepared::Paint(annotation) => {
                if let Some(patch) = doc.preview(&annotation) {
                    let region = patch.area.context("Missing preview bounds.")?;
                    // Replace rather than overlay: the patch already includes the source alpha.
                    imageops::replace(
                        &mut image,
                        &patch.image.0,
                        i64::from(region.x) - i64::from(bounds.x),
                        i64::from(region.y) - i64::from(bounds.y),
                    );
                }
            }
            Prepared::Cover(area) => cover(&mut image, area, bounds),
            Prepared::Crop(_) => anyhow::bail!("Use the crop guide to select a region."),
        }
        Ok(image)
    }

    pub fn apply(self, doc: &mut Document) -> Result<()> {
        let (w, h) = doc.image.dimensions();
        match self.prepare((w, h))? {
            Prepared::Paint(annotation) => {
                doc.paint(&annotation)
                    .context("Place the mark inside the image.")?;
            }
            Prepared::Crop(area) => {
                doc.transform(Transform::Crop(area), MAX_SIDE)?;
            }
            Prepared::Cover(area) => {
                // Keep the original as one reversible step.
                doc.transform(Transform::Resize(w, h), MAX_SIDE)?;
                cover(&mut doc.image, area, Area { x: 0, y: 0, w, h });
            }
        }
        Ok(())
    }
}
