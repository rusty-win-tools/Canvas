#[path = r"..\..\..\src\document.rs"]
pub mod document;
#[path = r"..\..\..\src\pixels.rs"]
pub mod pixels;
#[path = r"..\..\..\src\product.rs"]
pub mod product;

// The original raster modules need geometry and an RGBA buffer, not the classic GUI.
extern crate self as pulse_ui;
pub mod egui {
    pub use emath::{Pos2, Rect, pos2, vec2};

    pub struct ColorImage(pub image::RgbaImage);

    impl ColorImage {
        pub fn from_rgba_unmultiplied([w, h]: [usize; 2], data: &[u8]) -> Self {
            Self(
                image::RgbaImage::from_raw(w as u32, h as u32, data.to_vec()).expect("RGBA pixels"),
            )
        }
    }
}
