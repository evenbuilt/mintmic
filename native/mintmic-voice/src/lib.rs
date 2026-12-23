//! MintMic's voice stages, in the order they run: echo reduction, noise gate, de-esser, studio finish around the compressor,
//! vocal effects, volume, limiter.
//!
//! Rules for everything called from `Voice::process`: no allocation, no locks, no files, no panics,
//! and output that is always finite. `vst.rs` lets Equalizer APO run it.

mod dsp;
mod params;
mod studio;
mod vst;

pub use dsp::Voice;
pub use params::{Params, Style, CHUNK_LEN};
