//! Two devices never run at exactly the same speed. This keeps the queue between them short and steady by playing
//! a hair faster or slower, far too little to hear.

use crate::chain::RATE;

const TAPS: usize = 32;
const PHASES: usize = 256;

/// Windowed-sinc resampler for ratios next to 1.
pub struct Resampler {
    table: Box<[[f32; TAPS]]>,
    /// Written twice, so the last `TAPS` samples are always in one piece.
    history: [f32; TAPS * 2],
    at: usize,
    /// How far the next output lies past the newest sample but `TAPS / 2`, in input samples.
    pos: f64,
}

impl Default for Resampler {
    fn default() -> Self { Self::new() }
}

impl Resampler {
    /// How much later the sound comes out, in samples.
    pub const DELAY: usize = TAPS / 2;

    pub fn new() -> Self {
        let mut table = vec![[0f32; TAPS]; PHASES + 1].into_boxed_slice();
        for (p, row) in table.iter_mut().enumerate() {
            let shift = p as f64 / PHASES as f64;
            let mut sum = 0.0;
            let mut exact = [0f64; TAPS];
            for (i, v) in exact.iter_mut().enumerate() {
                let x = i as f64 - (TAPS / 2 - 1) as f64 - shift;
                let sinc = if x.abs() < 1e-9 { 1.0 } else { (std::f64::consts::PI * x).sin() / (std::f64::consts::PI * x) };
                // Blackman window, centred on the output sample.
                let w = std::f64::consts::PI * x / (TAPS / 2) as f64;
                let window = if x.abs() <= (TAPS / 2) as f64 { 0.42 + 0.5 * w.cos() + 0.08 * (2.0 * w).cos() } else { 0.0 };
                *v = sinc * window;
                sum += *v;
            }
            for (r, v) in row.iter_mut().zip(exact) {
                *r = (v / sum) as f32;
            }
        }
        Resampler { table, history: [0.0; TAPS * 2], at: 0, pos: 0.0 }
    }

    /// Plays `input` at `speed` (1 is unchanged) into `out`. Returns how many samples came out.
    /// Whatever wouldn't fit is dropped, so give it a few more than `input` has.
    pub fn process(&mut self, input: &[f32], speed: f64, out: &mut [f32]) -> usize {
        let mut n = 0;
        for &x in input {
            self.history[self.at] = x;
            self.history[self.at + TAPS] = x;
            self.at = (self.at + 1) % TAPS;
            let last = &self.history[self.at..self.at + TAPS];
            while self.pos < 1.0 {
                if n < out.len() {
                    let p = self.pos * PHASES as f64;
                    let (i, t) = (p as usize, p.fract() as f32);
                    let (a, b) = (&self.table[i], &self.table[i + 1]);
                    let mut sum = 0.0;
                    for k in 0..TAPS {
                        sum += last[k] * (a[k] + (b[k] - a[k]) * t);
                    }
                    out[n] = sum;
                    n += 1;
                }
                self.pos += speed;
            }
            self.pos -= 1.0;
        }
        n
    }
}

/// Decides the speed from how full the queue is.
///
/// The output device takes its samples in gulps, one per period. In between, the queue is treated as if it drained
/// evenly, which turns the staircase into a level that can be held to a fraction of a millisecond.
pub struct Steering {
    level: Option<f64>,
    trend: f64,
    target: f64,
}

/// What stays in the queue when the next frame is written, in samples. Room for Windows to wake us late.
const TARGET: f64 = 0.003 * RATE as f64;
const MOST: f64 = 0.040 * RATE as f64;
/// 0.4% at most: less than a tenth of a semitone.
const LIMIT: f64 = 0.004;

impl Default for Steering {
    fn default() -> Self { Self::new() }
}

impl Steering {
    pub fn new() -> Self { Steering { level: None, trend: 0.0, target: TARGET } }

    pub fn target(&self) -> f64 { self.target }

    /// The queue ran dry: this PC needs a little more room.
    pub fn ran_dry(&mut self) {
        self.target = (self.target + 0.002 * RATE as f64).min(MOST);
        self.level = None;
    }

    /// The queue was just put on target by hand. What was learned about the clocks stays.
    pub fn settle(&mut self) { self.level = Some(self.target) }

    /// Call once per frame of 10 ms with the queue just before writing. Returns the speed to play at.
    pub fn speed(&mut self, queued: f64) -> f64 {
        let level = match self.level {
            // Averages out the few hundred microseconds Windows wakes us early or late.
            Some(l) => l + (queued - l) * 0.05,
            None => queued,
        };
        self.level = Some(level);
        let off = level - self.target;
        // The trend learns the difference between the two clocks, so the queue ends up on target instead of beside it.
        self.trend = (self.trend + off * 1.5e-8).clamp(-LIMIT / 2.0, LIMIT / 2.0);
        1.0 + (off * 6e-6 + self.trend).clamp(-LIMIT, LIMIT)
    }

    /// The level the last few frames settled on.
    pub fn level(&self) -> f64 { self.level.unwrap_or(self.target) }
}
