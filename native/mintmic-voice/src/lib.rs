//! MintMic's voice stages, in the order they run: noise gate, de-esser, compressor, volume, limiter.
//!
//! Rules for everything called from `Voice::process`: no allocation, no locks, no files, no panics,
//! and output that is always finite. `vst.rs` lets Equalizer APO run it.

mod dsp;
mod params;
mod vst;

pub use dsp::Voice;
pub use params::{Params, CHUNK_LEN};
