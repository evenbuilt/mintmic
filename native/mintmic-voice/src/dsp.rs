use crate::params::Params;
use crate::studio::{Echo, Finish, Space};

pub(crate) fn db_to_lin(db: f32) -> f32 {
    10f32.powf(db / 20.0)
}

fn lin_to_db(x: f32) -> f32 {
    20.0 * x.max(1e-9).log10()
}

/// One-pole smoothing factor for a time constant in milliseconds.
pub(crate) fn pole(ms: f32, fs: f32) -> f32 {
    (-1.0 / (ms * 0.001 * fs)).exp()
}

/// The CPU is slow with numbers this small, and nobody can hear them.
pub(crate) fn flush(x: f32) -> f32 {
    if x.abs() < 1e-15 { 0.0 } else { x }
}

/// A gain that glides to its target, so no change can click.
#[derive(Clone, Copy)]
pub(crate) struct Glide {
    pub now: f32,
    pub target: f32,
    k: f32,
}

impl Glide {
    pub fn new(value: f32, ms: f32, fs: f32) -> Self {
        Glide { now: value, target: value, k: 1.0 - pole(ms, fs) }
    }

    pub fn next(&mut self) -> f32 {
        let d = self.target - self.now;
        // Land exactly, so a gain of 1 leaves the sound bit for bit as it was. A slow glide gets too small a step to move
        // at all just before the end; that counts as there too.
        let next = self.now + d * self.k;
        self.now = if d.abs() < 1e-6 || next == self.now { self.target } else { next };
        self.now
    }
}

/// Turns the mic down between sentences. Opens in about a millisecond, waits before closing,
/// and never goes to dead silence, which sounds like a dropped call.
struct Gate {
    level: f32,
    level_k: f32,
    held: u32,
    hold: u32,
    open: bool,
    gain: f32,
    up: f32,
    down: f32,
}

const GATE_FLOOR_DB: f32 = -40.0;
/// It closes this far under where it opens, so a voice right at the threshold doesn't flutter.
const GATE_HYSTERESIS_DB: f32 = 5.0;

impl Gate {
    fn new(fs: f32) -> Self {
        Gate {
            level: 0.0,
            level_k: pole(4.0, fs),
            held: 0,
            hold: (0.12 * fs) as u32,
            open: true,
            gain: 1.0,
            up: 1.0 - pole(0.7, fs),
            down: 0.0,
        }
    }

    fn next(&mut self, x: f32, p: &Params) -> f32 {
        let e = x * x;
        // Rises at once and falls over a few milliseconds.
        self.level = flush(if e > self.level { e } else { self.level_k * self.level + (1.0 - self.level_k) * e });
        if !p.gate_on {
            self.open = true;
        } else {
            let t = db_to_lin(if self.open { p.gate_threshold_db - GATE_HYSTERESIS_DB } else { p.gate_threshold_db });
            if self.level > t * t {
                self.open = true;
                self.held = self.hold;
            } else if self.held > 0 {
                self.held -= 1;
            } else {
                self.open = false;
            }
        }
        let target = if self.open { 1.0 } else { db_to_lin(GATE_FLOOR_DB) };
        let d = target - self.gain;
        self.gain = if d.abs() < 1e-6 { target } else { self.gain + d * if d > 0.0 { self.up } else { self.down } };
        x * self.gain
    }
}

/// Second-order Butterworth high-pass.
#[derive(Default)]
struct HighPass {
    b0: f32, b1: f32, b2: f32, a1: f32, a2: f32,
    z1: f32, z2: f32,
}

impl HighPass {
    fn tune(&mut self, hz: f32, fs: f32) {
        let w = 2.0 * std::f32::consts::PI * hz.min(fs * 0.45) / fs;
        let (sin, cos) = w.sin_cos();
        let alpha = sin * std::f32::consts::FRAC_1_SQRT_2;
        let a0 = 1.0 + alpha;
        self.b0 = (1.0 + cos) / 2.0 / a0;
        self.b1 = -(1.0 + cos) / a0;
        self.b2 = self.b0;
        self.a1 = -2.0 * cos / a0;
        self.a2 = (1.0 - alpha) / a0;
    }

    fn next(&mut self, x: f32) -> f32 {
        let y = self.b0 * x + self.z1;
        self.z1 = flush(self.b1 * x - self.a1 * y + self.z2);
        self.z2 = flush(self.b2 * x - self.a2 * y);
        y
    }
}

/// High shelf whose gain can move every sample without clicking (a trapezoidal state-variable filter).
#[derive(Default)]
struct Shelf {
    g: f32,
    s1: f32,
    s2: f32,
}

impl Shelf {
    fn tune(&mut self, hz: f32, fs: f32) {
        self.g = (std::f32::consts::PI * hz.min(fs * 0.45) / fs).tan();
    }

    /// `gain` is linear, above zero. At 1 the sound passes through exactly.
    fn next(&mut self, x: f32, gain: f32) -> f32 {
        const K: f32 = std::f32::consts::SQRT_2;
        let a = gain.sqrt();
        let g = self.g * a.sqrt();
        let a1 = 1.0 / (1.0 + g * (g + K));
        let a2 = g * a1;
        let v3 = x - self.s2;
        let v1 = a1 * self.s1 + a2 * v3;
        let v2 = self.s2 + a2 * self.s1 + g * a2 * v3;
        self.s1 = flush(2.0 * v1 - self.s1);
        self.s2 = flush(2.0 * v2 - self.s2);
        gain * x + K * (1.0 - a) * a * v1 + (1.0 - gain) * v2
    }
}

/// Pulls down only the hiss of an "s", and only while it sticks out from the rest of the voice.
/// It compares the two instead of using a fixed level, so it works the same for quiet and loud voices.
struct DeEsser {
    split: HighPass,
    shelf: Shelf,
    high: f32,
    full: f32,
    env: f32,
    gain: f32,
    fast: f32,
    slow: f32,
}

const DEESS_MAX_DB: f32 = 15.0;
/// In a vowel the highs are 15 dB or more under the whole voice; in an "s" they are nearly all of it.
const DEESS_STARTS_AT_DB: f32 = -9.0;

impl DeEsser {
    fn new(fs: f32) -> Self {
        DeEsser {
            split: HighPass::default(),
            shelf: Shelf::default(),
            high: 0.0,
            full: 0.0,
            env: pole(4.0, fs),
            gain: 1.0,
            fast: 1.0 - pole(1.5, fs),
            slow: 1.0 - pole(40.0, fs),
        }
    }

    fn next(&mut self, x: f32, p: &Params) -> f32 {
        let h = self.split.next(x);
        self.high = flush(self.env * self.high + (1.0 - self.env) * h * h);
        self.full = flush(self.env * self.full + (1.0 - self.env) * x * x);
        let mut target = 1.0;
        // Under -60 dB there is no voice, only room noise that shouldn't move.
        if p.deess_on && self.full > 1e-6 {
            let sticks_out = 10.0 * (self.high / self.full).max(1e-9).log10() - DEESS_STARTS_AT_DB;
            if sticks_out > 0.0 {
                target = db_to_lin(-(sticks_out * 2.0).min(DEESS_MAX_DB * p.deess_amount));
            }
        }
        let d = target - self.gain;
        let next = self.gain + d * if d < 0.0 { self.fast } else { self.slow };
        self.gain = if d.abs() < 1e-6 || next == self.gain { target } else { next };
        self.shelf.next(x, self.gain)
    }
}

/// Evens out loud and quiet words. Soft knee, worked out in decibels.
struct Compressor {
    reduction: f32,
    makeup: Glide,
    attack: f32,
    release: f32,
    level: f32,
    level_k: f32,
}

const KNEE_DB: f32 = 6.0;

impl Compressor {
    fn new(fs: f32) -> Self {
        Compressor {
            reduction: 0.0,
            makeup: Glide::new(1.0, 20.0, fs),
            attack: 0.0,
            release: 0.0,
            level: 0.0,
            level_k: pole(5.0, fs),
        }
    }

    fn next(&mut self, x: f32, p: &Params) -> f32 {
        let e = x * x;
        self.level = flush(if e > self.level { e } else { self.level_k * self.level + (1.0 - self.level_k) * e });
        let mut want = 0.0;
        if p.comp_on {
            let over = lin_to_db(self.level.sqrt()) - p.comp_threshold_db;
            let slope = 1.0 - 1.0 / p.comp_ratio;
            want = if over <= -KNEE_DB / 2.0 {
                0.0
            } else if over < KNEE_DB / 2.0 {
                slope * (over + KNEE_DB / 2.0).powi(2) / (2.0 * KNEE_DB)
            } else {
                slope * over
            };
        }
        let k = if want > self.reduction { self.attack } else { self.release };
        self.reduction = k * self.reduction + (1.0 - k) * want;
        if self.reduction < 1e-4 {
            self.reduction = 0.0;
        }
        let makeup = self.makeup.next();
        if self.reduction == 0.0 { x * makeup } else { x * db_to_lin(-self.reduction) * makeup }
    }
}

/// Looks 1.5 ms ahead and turns down in time, so nothing ever goes over the ceiling.
struct Limiter {
    ahead: Box<[f32]>,
    /// The gain each of the last few samples needs, smallest first (a sliding-window minimum).
    needs: Box<[(u64, f32)]>,
    head: usize,
    count: usize,
    /// The last few smoothed gains, averaged to turn steps into ramps.
    ramp: Box<[f32]>,
    sum: f64,
    held: f32,
    at: usize,
    t: u64,
    release: f32,
}

const LOOKAHEAD_S: f32 = 0.0015;

impl Limiter {
    fn new(fs: f32) -> Self {
        let n = ((LOOKAHEAD_S * fs).ceil() as usize).max(2);
        Limiter {
            ahead: vec![0.0; n].into_boxed_slice(),
            needs: vec![(0, 1.0); n + 1].into_boxed_slice(),
            head: 0,
            count: 0,
            ramp: vec![1.0; n].into_boxed_slice(),
            sum: n as f64,
            held: 1.0,
            at: 0,
            t: 0,
            release: 1.0 - pole(60.0, fs),
        }
    }

    fn delay(&self) -> usize {
        self.ahead.len() - 1
    }

    fn next(&mut self, x: f32, ceiling: f32) -> f32 {
        let n = self.ahead.len();
        let room = self.needs.len();
        let a = x.abs();
        let need = if a > ceiling { ceiling / a } else { 1.0 };

        // Smallest gain needed by any sample still in the window.
        while self.count > 0 && self.needs[(self.head + self.count - 1) % room].1 >= need {
            self.count -= 1;
        }
        self.needs[(self.head + self.count) % room] = (self.t, need);
        self.count += 1;
        while self.needs[self.head].0 + (n as u64) <= self.t {
            self.head = (self.head + 1) % room;
            self.count -= 1;
        }
        let low = self.needs[self.head].1;
        self.held = if low <= self.held { low } else { self.held + (low - self.held) * self.release };
        if 1.0 - self.held < 1e-6 && low == 1.0 {
            self.held = 1.0;
        }

        self.sum += (self.held - self.ramp[self.at]) as f64;
        self.ramp[self.at] = self.held;
        self.ahead[self.at] = x;
        self.at = (self.at + 1) % n;
        self.t += 1;
        if self.at == 0 {
            // Start the running sum over now and then, so rounding can't build up.
            self.sum = self.ramp.iter().map(|&g| g as f64).sum();
        }
        let gain = (self.sum / n as f64) as f32;
        let out = self.ahead[self.at];
        (if gain >= 1.0 { out } else { out * gain }).clamp(-ceiling, ceiling)
    }
}

/// One mono channel through every stage.
pub struct Voice {
    fs: f32,
    p: Params,
    echo: Echo,
    gate: Gate,
    deess: DeEsser,
    finish: Finish,
    comp: Compressor,
    space: Space,
    volume: Glide,
    limiter: Limiter,
    ceiling: f32,
}

impl Voice {
    /// Allocates, so never call it from the audio thread.
    pub fn new(fs: f32, p: Params) -> Self {
        let fs = if fs.is_finite() { fs.clamp(8000.0, 384000.0) } else { 48000.0 };
        let mut v = Voice {
            fs,
            p,
            echo: Echo::new(fs),
            gate: Gate::new(fs),
            deess: DeEsser::new(fs),
            finish: Finish::new(fs),
            comp: Compressor::new(fs),
            space: Space::new(fs),
            volume: Glide::new(1.0, 20.0, fs),
            limiter: Limiter::new(fs),
            ceiling: 1.0,
        };
        v.set(p);
        // Nothing has played yet, so start at the right gains instead of gliding to them.
        v.volume.now = v.volume.target;
        v.comp.makeup.now = v.comp.makeup.target;
        v.finish.jump();
        v
    }

    /// Changes settings while running. Gains glide; nothing is reset. Doesn't allocate.
    pub fn set(&mut self, p: Params) {
        self.p = p;
        self.gate.down = 1.0 - pole(p.gate_release_ms / 3.0, self.fs);
        self.deess.split.tune(p.deess_hz, self.fs);
        self.deess.shelf.tune(p.deess_hz * 0.75, self.fs);
        self.comp.attack = pole(p.comp_attack_ms, self.fs);
        self.comp.release = pole(p.comp_release_ms, self.fs);
        self.comp.makeup.target = if p.comp_on { db_to_lin(p.comp_makeup_db) } else { 1.0 };
        self.volume.target = db_to_lin(p.volume_db);
        self.ceiling = db_to_lin(p.limit_ceiling_db);
        self.finish.set(&p);
        self.space.set(&p);
    }

    pub fn params(&self) -> Params {
        self.p
    }

    pub fn sample_rate(&self) -> f32 {
        self.fs
    }

    /// Delay in samples.
    pub fn latency(&self) -> usize {
        if self.p.limit_on { self.limiter.delay() } else { 0 }
    }

    pub fn next(&mut self, x: f32) -> f32 {
        // A broken sample from somewhere else must not poison the filters for good.
        let x = if x.is_finite() { x.clamp(-64.0, 64.0) } else { 0.0 };
        let y = self.echo.next(x, &self.p);
        let y = self.gate.next(y, &self.p);
        let y = self.deess.next(y, &self.p);
        let y = self.finish.before(y, &self.p);
        let y = self.comp.next(y, &self.p);
        let y = self.finish.after(y, &self.p);
        let y = self.space.next(y) * self.volume.next();
        if self.p.limit_on { self.limiter.next(y, self.ceiling) } else { y }
    }

    pub fn process(&mut self, samples: &mut [f32]) {
        for s in samples {
            *s = self.next(*s);
        }
    }
}
