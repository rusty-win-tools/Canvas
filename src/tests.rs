use crate::{
    document::{Annotation, Area, Document, Transform},
    pixels::{self, Mark, Shape},
    worker::{FileType, encode},
};
use image::{Rgba, RgbaImage};
use pulse_ui::egui::{Rect, pos2};
use std::io::Cursor;

#[test]
fn reversed_fractional_crop_rotation_and_history_preserve_pixels() {
    let src = RgbaImage::from_fn(5, 4, |x, y| Rgba([x as u8, y as u8, 128, 90]));
    let mut doc = Document::new(src.clone(), "snap".into(), true);
    assert!(
        Area::clipped(
            Rect::from_two_pos(pos2(2.5, 1.), pos2(2.5, 3.)),
            src.dimensions()
        )
        .is_none()
    );
    let area = Area::clipped(
        Rect::from_two_pos(pos2(8., 2.8), pos2(1.2, 1.1)),
        src.dimensions(),
    )
    .unwrap();
    doc.transform(Transform::Crop(area), 8192).unwrap();
    doc.transform(Transform::Right, 8192).unwrap();
    assert_eq!(doc.image.dimensions(), (2, 4));
    assert_eq!(doc.image[(0, 0)], src[(1, 2)]);
    assert_eq!(doc.image[(1, 3)], src[(4, 1)]);
    doc.saved("cropped.png".into());
    doc.undo().unwrap();
    assert!(doc.status().dirty);
    doc.redo().unwrap();
    assert!(!doc.status().dirty);
    doc.undo().unwrap();
    doc.undo().unwrap();
    assert_eq!(doc.image, src);
    doc.transform(Transform::Left, 8192).unwrap();
    assert!(!doc.status().redo);
    assert!(doc.status().dirty);
}

#[test]
fn resize_filters_alpha_and_rejects_invalid_edits_without_losing_work() {
    let mut src = RgbaImage::from_pixel(2, 1, Rgba([255, 0, 0, 255]));
    src[(1, 0)] = Rgba([0, 255, 0, 0]);
    let mut doc = Document::new(src.clone(), "alpha".into(), true);
    doc.transform(Transform::Resize(3, 1), 8192).unwrap();
    let mid = doc.image[(1, 0)];
    assert_eq!(mid[0], 255);
    assert_eq!(mid[1], 0);
    assert!((127..=128).contains(&mid[3]));
    assert!(doc.transform(Transform::Resize(0, 8), 8192).is_err());
    assert!(doc.transform(Transform::Resize(8192, 8192), 8192).is_err());
    assert_eq!(doc.image.dimensions(), (3, 1));
    doc.undo().unwrap();
    assert_eq!(doc.image, src);
}

#[test]
fn preview_undo_and_png_export_share_clipped_ink_and_text_pixels() {
    let empty = RgbaImage::from_pixel(160, 90, Rgba([5, 6, 7, 0]));
    let mut doc = Document::new(empty.clone(), "blank".into(), true);
    let mut annotations = vec![Annotation::Label {
        at: pos2(83., 62.),
        height: 32.,
        rgb: [0, 36, 255],
        text: "Review".into(),
    }];
    for shape in [Shape::Arrow, Shape::Box, Shape::Pen] {
        let mut mark = Mark::new(shape, 4., [255, 48, 60], pos2(0., 0.));
        mark.extend(pos2(110., 48.));
        annotations.push(Annotation::Ink(mark));
    }
    for annotation in &annotations {
        let before = doc.image.clone();
        let preview = doc.preview(annotation).unwrap();
        assert_eq!(doc.image, before);
        let update = doc.paint(annotation).unwrap();
        assert_eq!(preview.area, update.area);
        assert_eq!(preview.image, update.image);
        let area = update.area.unwrap();
        let actual =
            image::imageops::crop_imm(&doc.image, area.x, area.y, area.w, area.h).to_image();
        assert_eq!(pixels::texture(&actual), preview.image);
    }
    assert!(doc.image[(0, 0)][3] > 0);
    assert!(doc.image[(110, 0)][3] > 0);
    assert!(doc.image.pixels().any(|p| p[2] == 255 && p[3] > 0));
    let mut bytes = Vec::new();
    encode(&mut bytes, &doc.image, FileType::Png).unwrap();
    assert_eq!(pixels::decode(Cursor::new(bytes), 8192).unwrap(), doc.image);
    for _ in annotations {
        doc.undo().unwrap();
    }
    assert_eq!(doc.image, empty);
}

#[test]
fn jpeg_composites_transparent_pixels_on_white() {
    let src = RgbaImage::from_pixel(16, 8, Rgba([207, 0, 50, 0]));
    let mut bytes = Vec::new();
    encode(&mut bytes, &src, FileType::Jpeg).unwrap();
    let decoded = pixels::decode(Cursor::new(bytes), 8192).unwrap();
    assert_eq!(decoded.dimensions(), src.dimensions());
    assert!(decoded.pixels().all(|p| p.0.iter().all(|&v| v >= 253)));
}

#[test]
fn zoomed_pointer_gesture_is_committed_in_source_coordinates() {
    use crate::{
        Action,
        document::Update,
        view::{Surface, Tools},
        worker::Job,
    };
    use pulse_ui::egui::{
        CentralPanel, Context, Event, Frame, Modifiers, PointerButton, Pos2, RawInput, vec2,
    };

    let ctx = Context::default();
    let mut surface = Surface::default();
    let mut tools = Tools::default();
    surface.update(
        &ctx,
        Update {
            area: None,
            image: pixels::texture(&RgbaImage::new(100, 80)),
        },
    );
    surface.camera.actual();
    surface.camera.zoom_by(2., vec2(20., -8.));
    let mut run = |events| {
        let mut action = None;
        let input = RawInput {
            screen_rect: Some(Rect::from_min_size(Pos2::ZERO, vec2(300., 240.))),
            events,
            ..RawInput::default()
        };
        let _ = ctx.run(input, |ctx| {
            CentralPanel::default().frame(Frame::NONE).show(ctx, |ui| {
                action = surface.show(
                    ui,
                    pulse_ui::Palette::new(false, "Canvas"),
                    &mut tools,
                    true,
                );
            });
        });
        action
    };
    let button = |pos, pressed| Event::PointerButton {
        pos,
        pressed,
        button: PointerButton::Primary,
        modifiers: Modifiers::NONE,
    };
    let (start, end) = (pos2(50., 68.), pos2(130., 108.));
    run(vec![Event::PointerMoved(start)]);
    let preview = run(vec![button(start, true)]);
    assert!(matches!(preview, Some(Action::Job(Job::Preview(Some(_))))));
    let action = run(vec![Event::PointerMoved(end), button(end, false)]);
    let Some(Action::Job(Job::Paint(Annotation::Ink(mark)))) = action else {
        panic!("the pointer drag didn't commit ink");
    };
    assert_eq!(mark.points, [[10., 10.], [50., 30.]]);
}
