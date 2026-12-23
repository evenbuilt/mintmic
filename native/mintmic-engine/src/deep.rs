//! Studio noise removal: DeepFilterNet 3, a much bigger network than RNNoise. Only in the studio build of the engine
//! (`--features studio`), which only people who asked for it run.
//!
//! The one exception to the audio thread's rules: the library allocates while it runs. Measured, a frame of 10 ms
//! takes well under one, and it's never used in Gaming.

use crate::chain::FRAME;

/// How much later the cleaned sound comes out, in samples: one hop for the overlap, two for looking ahead.
pub const LATE: usize = 3 * FRAME;
/// Frames until nothing from before is left in it.
pub const SETTLE: u8 = 5;

#[cfg(feature = "studio")]
pub struct Deep { net: Option<Box<df::tract::DfTract>>, limit: f32, input: ndarray::Array2<f32>, output: ndarray::Array2<f32> }

#[cfg(feature = "studio")]
impl Deep {
    pub const HERE: bool = true;

    /// Loads the network, about a tenth of a second.
    pub fn new() -> Self {
        use df::tract::{DfParams, DfTract, ReduceMask, RuntimeParams};
        // By default it skips parts of the network when it finds the sound clean enough. Those parts then fall behind,
        // and on ordinary mics it dropped words. So all of it always runs.
        let always = RuntimeParams::new(1, 0.0, 100.0, -100.0, 100.0, 100.0, ReduceMask::NONE);
        let net = DfTract::new(DfParams::default(), &always).ok()
            .filter(|n| n.sr == crate::chain::RATE as usize && n.hop_size == FRAME && n.fft_size == 2 * FRAME && n.lookahead == 2);
        Deep { net: net.map(Box::new), limit: 100.0, input: ndarray::Array2::zeros((1, FRAME)), output: ndarray::Array2::zeros((1, FRAME)) }
    }

    /// `limit_db`: how far noise is pulled down at most.
    pub fn process(&mut self, x: &mut [f32; FRAME], limit_db: f32) {
        let Some(net) = &mut self.net else { return };
        if self.limit != limit_db {
            self.limit = limit_db;
            net.set_atten_lim(limit_db);
        }
        for (i, s) in self.input.iter_mut().zip(x.iter()) { *i = *s }
        if net.process(self.input.view(), self.output.view_mut()).is_ok() {
            for (s, o) in x.iter_mut().zip(self.output.iter()) { *s = if o.is_finite() { *o } else { 0.0 } }
        }
    }
}

/// The ordinary engine doesn't have it, and refuses sounds that ask for it.
#[cfg(not(feature = "studio"))]
pub struct Deep;

#[cfg(not(feature = "studio"))]
impl Deep {
    pub const HERE: bool = false;
    pub fn new() -> Self { Deep }
    pub fn process(&mut self, _: &mut [f32; FRAME], _: f32) {}
}
