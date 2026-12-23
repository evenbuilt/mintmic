//! The voice stages in the order they run:
//! rumble and hum filters, noise removal, echo reduction and gate, EQ and level, then de-esser, studio finish,
//! compressor, vocal effects, volume and limiter.
//! Mono, 48 kHz, 480 samples at a time. Every change of settings fades in.

use mintmic_voice::{Params, Voice, CHUNK_LEN};
use crate::deep::{self, Deep};
use nnnoiseless::DenoiseState;

pub const RATE: u32 = 48_000;
pub const FRAME: usize = DenoiseState::FRAME_SIZE;
pub const MAX_BANDS: usize = 24;

// ------------------------------------------------------------------ settings

#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Shape { HighPass, Bell, LowShelf, HighShelf }

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Band { pub shape: Shape, pub hz: f64, pub gain_db: f64, pub q: f64 }

/// A short list of filters without a heap, so the audio thread can copy it.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Bands { len: usize, all: [Band; MAX_BANDS] }

impl Bands {
    pub const NONE: Bands = Bands { len: 0, all: [Band { shape: Shape::Bell, hz: 1000.0, gain_db: 0.0, q: 1.0 }; MAX_BANDS] };

    fn push(&mut self, b: Band) -> Result<(), String> {
        if self.len == MAX_BANDS {
            return Err("too many filters".into());
        }
        self.all[self.len] = b;
        self.len += 1;
        Ok(())
    }

    fn iter(&self) -> impl Iterator<Item = &Band> { self.all[..self.len].iter() }
}

/// Noise removal. Under the voice threshold the sound is closed after `hold` frames; 0 never closes it.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Noise {
    pub threshold: f32,
    pub hold: u32,
    pub mix: f32,
    /// Above 0, studio noise removal does the work instead and pulls noise down this far at most.
    pub deep_db: f32,
}

impl Noise {
    pub fn is_deep(&self) -> bool { self.deep_db > 0.0 }
    fn late(&self) -> usize { if self.is_deep() { deep::LATE } else { FRAME } }
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Settings {
    /// False passes the mic through untouched.
    pub on: bool,
    pub cleanup: Bands,
    pub noise: Option<Noise>,
    pub gate: Params,
    pub tone: Bands,
    pub gain_db: f64,
    pub voice: Params,
}

impl Default for Settings {
    fn default() -> Self {
        Settings {
            on: false, cleanup: Bands::NONE, noise: None, gate: Params::default(),
            tone: Bands::NONE, gain_db: 0.0, voice: Params::default(),
        }
    }
}

impl Settings {
    /// Reads what the app sends, such as
    /// `on clean=hp:80:0:0.707 noise=0.6:30:1 gate=<hex> tone=pk:3500:2:0.9 gain=12 voice=<hex>`.
    /// Anything unknown is an error, and every number is pulled into a safe range.
    pub fn parse(text: &str) -> Result<Settings, String> {
        let mut s = Settings::default();
        for word in text.split_ascii_whitespace() {
            match word.split_once('=') {
                None if word == "on" => s.on = true,
                None if word == "off" => s.on = false,
                Some(("clean", v)) => s.cleanup.push(band(v)?)?,
                Some(("tone", v)) => s.tone.push(band(v)?)?,
                Some(("gain", v)) => s.gain_db = number(v)?.clamp(-40.0, 60.0),
                Some(("noise", v)) => {
                    let [t, h, m] = numbers(v)?;
                    s.noise = Some(Noise {
                        threshold: t.clamp(0.0, 1.0) as f32,
                        hold: h.clamp(0.0, 500.0) as u32,
                        mix: m.clamp(0.0, 1.0) as f32,
                        deep_db: 0.0,
                    });
                }
                Some(("deep", v)) if Deep::HERE => {
                    s.noise = Some(Noise { threshold: 0.0, hold: 0, mix: 1.0, deep_db: number(v)?.clamp(3.0, 100.0) as f32 });
                }
                Some(("gate", v)) => s.gate = params(v)?,
                Some(("voice", v)) => s.voice = params(v)?,
                _ => return Err(format!("unknown setting {word:?}")),
            }
        }
        Ok(s)
    }
}

fn number(s: &str) -> Result<f64, String> {
    s.parse::<f64>().ok().filter(|v| v.is_finite()).ok_or_else(|| format!("not a number: {s:?}"))
}

fn numbers<const N: usize>(s: &str) -> Result<[f64; N], String> {
    let mut out = [0.0; N];
    let mut parts = s.split(':');
    for o in &mut out {
        *o = number(parts.next().ok_or("too few numbers")?)?;
    }
    if parts.next().is_some() { Err("too many numbers".into()) } else { Ok(out) }
}

fn band(s: &str) -> Result<Band, String> {
    let (kind, rest) = s.split_once(':').ok_or("not a filter")?;
    let shape = match kind {
        "hp" => Shape::HighPass,
        "pk" => Shape::Bell,
        "ls" => Shape::LowShelf,
        "hs" => Shape::HighShelf,
        _ => return Err(format!("unknown filter {kind:?}")),
    };
    let [hz, gain_db, q] = numbers(rest)?;
    Ok(Band { shape, hz: hz.clamp(10.0, 20_000.0), gain_db: gain_db.clamp(-30.0, 30.0), q: q.clamp(0.1, 40.0) })
}

fn params(hex: &str) -> Result<Params, String> {
    let mut data = [0u8; CHUNK_LEN];
    if !hex.is_ascii() || hex.len() != CHUNK_LEN * 2 {
        return Err("settings block has the wrong size".into());
    }
    for (i, b) in data.iter_mut().enumerate() {
        *b = u8::from_str_radix(&hex[i * 2..i * 2 + 2], 16).map_err(|_| "settings block isn't hex")?;
    }
    Params::from_chunk(&data).ok_or_else(|| "not a settings block".into())
}

// ------------------------------------------------------------------ filters

/// RBJ cookbook biquad, the same maths the app draws its curve with.
#[derive(Clone, Copy, Default)]
struct Biquad { b0: f64, b1: f64, b2: f64, a1: f64, a2: f64, z1: f64, z2: f64 }

impl Biquad {
    fn new(b: &Band) -> Biquad {
        let w = 2.0 * std::f64::consts::PI * b.hz / RATE as f64;
        let (sin, cos) = w.sin_cos();
        let alpha = sin / (2.0 * b.q);
        let a = 10f64.powf(b.gain_db / 40.0);
        let r = 2.0 * a.sqrt() * alpha;
        let (b0, b1, b2, a0, a1, a2) = match b.shape {
            Shape::HighPass => ((1.0 + cos) / 2.0, -(1.0 + cos), (1.0 + cos) / 2.0, 1.0 + alpha, -2.0 * cos, 1.0 - alpha),
            Shape::Bell => (1.0 + alpha * a, -2.0 * cos, 1.0 - alpha * a, 1.0 + alpha / a, -2.0 * cos, 1.0 - alpha / a),
            Shape::LowShelf => (
                a * ((a + 1.0) - (a - 1.0) * cos + r), 2.0 * a * ((a - 1.0) - (a + 1.0) * cos), a * ((a + 1.0) - (a - 1.0) * cos - r),
                (a + 1.0) + (a - 1.0) * cos + r, -2.0 * ((a - 1.0) + (a + 1.0) * cos), (a + 1.0) + (a - 1.0) * cos - r,
            ),
            Shape::HighShelf => (
                a * ((a + 1.0) + (a - 1.0) * cos + r), -2.0 * a * ((a - 1.0) + (a + 1.0) * cos), a * ((a + 1.0) + (a - 1.0) * cos - r),
                (a + 1.0) - (a - 1.0) * cos + r, 2.0 * ((a - 1.0) - (a + 1.0) * cos), (a + 1.0) - (a - 1.0) * cos - r,
            ),
        };
        Biquad { b0: b0 / a0, b1: b1 / a0, b2: b2 / a0, a1: a1 / a0, a2: a2 / a0, z1: 0.0, z2: 0.0 }
    }

    fn next(&mut self, x: f64) -> f64 {
        let y = self.b0 * x + self.z1;
        self.z1 = self.b1 * x - self.a1 * y + self.z2;
        self.z2 = self.b2 * x - self.a2 * y;
        // The CPU is slow with numbers this small, and nobody can hear them.
        if self.z1.abs() < 1e-20 { self.z1 = 0.0 }
        if self.z2.abs() < 1e-20 { self.z2 = 0.0 }
        y
    }
}

#[derive(Clone, Copy)]
struct Bank { of: Bands, gain_db: f64, gain: f64, len: usize, all: [Biquad; MAX_BANDS] }

impl Bank {
    fn new(of: Bands, gain_db: f64) -> Bank {
        let mut all = [Biquad::default(); MAX_BANDS];
        for (f, b) in all.iter_mut().zip(of.iter()) {
            *f = Biquad::new(b);
        }
        Bank { of, gain_db, gain: 10f64.powf(gain_db / 20.0), len: of.len, all }
    }

    fn next(&mut self, x: f64) -> f64 {
        self.all[..self.len].iter_mut().fold(x, |v, f| f.next(v)) * self.gain
    }
}

/// Filters that change without a click: the new set runs along silently until it has settled, then fades in.
struct Filters { now: Bank, next: Option<Bank>, at: usize }

const SETTLE: usize = 2 * FRAME;
const FADE: usize = 2 * FRAME;

impl Filters {
    fn new(bands: Bands, gain_db: f64) -> Self { Filters { now: Bank::new(bands, gain_db), next: None, at: 0 } }

    /// False while an earlier change is still fading in; ask again later.
    fn set(&mut self, bands: Bands, gain_db: f64) -> bool {
        if self.next.is_some() {
            return false;
        }
        if self.now.of != bands || self.now.gain_db != gain_db {
            self.next = Some(Bank::new(bands, gain_db));
            self.at = 0;
        }
        true
    }

    fn process(&mut self, x: &mut [f32; FRAME]) {
        let Some(next) = &mut self.next else {
            for s in x.iter_mut() {
                *s = self.now.next(*s as f64) as f32;
            }
            return;
        };
        for s in x.iter_mut() {
            let (a, b) = (self.now.next(*s as f64), next.next(*s as f64));
            let t = (self.at.saturating_sub(SETTLE) as f64 / FADE as f64).min(1.0);
            *s = (a + (b - a) * t) as f32;
            self.at += 1;
        }
        if self.at >= SETTLE + FADE {
            self.now = *next;
            self.next = None;
        }
    }
}

// ------------------------------------------------------------------ noise removal

struct Denoiser {
    state: Box<DenoiseState<'static>>,
    /// The frame before, because the cleaned sound comes out one frame late.
    dry: [f32; FRAME],
    open: f32,
    mix: f32,
    held: u32,
}

impl Denoiser {
    fn new() -> Self {
        Denoiser { state: DenoiseState::new(), dry: [0.0; FRAME], open: 1.0, mix: 1.0, held: 0 }
    }

    fn process(&mut self, x: &mut [f32; FRAME], n: &Noise) {
        const SCALE: f32 = 32768.0;
        let mut input = [0.0; FRAME];
        for (i, s) in input.iter_mut().zip(x.iter()) {
            *i = s * SCALE;
        }
        let mut clean = [0.0; FRAME];
        // The network already heard the frame after the one that comes out, so the start of a word is never cut.
        let voice = self.state.process_frame(&mut clean, &input);
        if voice >= n.threshold {
            self.held = n.hold;
        } else {
            self.held = self.held.saturating_sub(1);
        }
        let open = if n.threshold <= 0.0 || voice >= n.threshold || self.held > 0 { 1.0 } else { 0.0 };
        // Opens within a frame, closes over a few.
        let step = if open > self.open { 1.0 / FRAME as f32 } else { -1.0 / (4 * FRAME) as f32 };
        let glide = (n.mix - self.mix) / FRAME as f32;
        for i in 0..FRAME {
            self.open = if open > self.open { (self.open + step).min(open) } else if open < self.open { (self.open + step).max(open) } else { open };
            self.mix += glide;
            x[i] = ((clean[i] / SCALE) * self.mix + self.dry[i] * (1.0 - self.mix)) * self.open;
        }
        self.mix = n.mix;
        for (d, i) in self.dry.iter_mut().zip(input.iter()) {
            *d = i / SCALE;
        }
    }
}

// ------------------------------------------------------------------ all of it

pub struct Chain {
    now: Settings,
    want: Settings,
    cleanup: Filters,
    noise: Denoiser,
    deep: Deep,
    /// Turning noise removal on or off moves the sound in time, so it happens in a short dip instead of a click.
    dip: Dip,
    gate: Voice,
    tone: Filters,
    voice: Voice,
    ceiling: f32,
    /// 0 is the mic itself, 1 is the finished sound.
    wet: f32,
    /// Frames the stages have run since they were last idle. Until they've caught up nobody hears them.
    awake: u32,
}

const CATCH_UP: u32 = 8;

#[derive(Clone, Copy, PartialEq)]
enum Dip { No, Down, Wait(u8), Up }

/// The last stage always limits, at the very top when the user has the limiter off. That way its delay never changes,
/// and what would otherwise clip in the virtual mic doesn't.
fn last_stage(p: Params, ceiling: f32) -> Params {
    Params { limit_on: true, limit_ceiling_db: ceiling, ..p }
}

fn wanted_ceiling(p: &Params) -> f32 {
    if p.limit_on { p.limit_ceiling_db } else { 0.0 }
}

impl Chain {
    /// Allocates; the audio thread gets a finished one.
    pub fn new(s: Settings) -> Self {
        let ceiling = wanted_ceiling(&s.voice);
        Chain {
            now: s, want: s,
            cleanup: Filters::new(s.cleanup, 0.0),
            noise: Denoiser::new(),
            deep: Deep::new(),
            dip: Dip::No,
            gate: Voice::new(RATE as f32, Params { limit_on: false, ..s.gate }),
            tone: Filters::new(s.tone, s.gain_db),
            voice: Voice::new(RATE as f32, last_stage(s.voice, ceiling)),
            ceiling,
            wet: if s.on { 1.0 } else { 0.0 },
            awake: if s.on { CATCH_UP } else { 0 },
        }
    }

    pub fn set(&mut self, s: Settings) { self.want = s; }

    /// The FFT keeps its tables per thread and makes them on first use. Call this on the audio thread before it matters.
    pub fn warm_up() {
        let mut out = [0.0; FRAME];
        let mut state = DenoiseState::new();
        for f in 0..20 {
            let x: [f32; FRAME] = std::array::from_fn(|i| ((f * FRAME + i) as f32 * 0.03).sin() * 3000.0);
            state.process_frame(&mut out, &x);
        }
    }

    /// How much later the voice comes out, in samples.
    pub fn latency(&self) -> usize {
        if !self.now.on {
            return 0;
        }
        self.voice.latency() + self.now.noise.map_or(0, |n| n.late())
    }

    /// Moves one step towards the wanted settings.
    fn follow(&mut self) {
        let w = self.want;
        self.now.on = w.on;
        if self.cleanup.set(w.cleanup, 0.0) { self.now.cleanup = w.cleanup }
        if self.tone.set(w.tone, w.gain_db) { (self.now.tone, self.now.gain_db) = (w.tone, w.gain_db) }
        if self.now.gate != w.gate {
            self.now.gate = w.gate;
            self.gate.set(Params { limit_on: false, ..w.gate });
        }
        let ceiling = wanted_ceiling(&w.voice);
        if self.now.voice != w.voice || self.ceiling != ceiling {
            self.ceiling += (ceiling - self.ceiling).clamp(-1.0, 1.0);
            self.now.voice = w.voice;
            self.voice.set(last_stage(w.voice, self.ceiling));
        }
        if self.now.noise.map(|n| n.is_deep()) == w.noise.map(|n| n.is_deep()) {
            self.now.noise = w.noise;
        } else if self.dip == Dip::No {
            self.dip = Dip::Down;
        }
    }

    pub fn process(&mut self, x: &mut [f32; FRAME]) {
        for s in x.iter_mut() {
            // A broken sample must not poison the filters for good.
            *s = if s.is_finite() { s.clamp(-8.0, 8.0) } else { 0.0 };
        }
        self.follow();
        let target = if self.now.on { 1.0 } else { 0.0 };
        if self.wet == 0.0 && target == 0.0 {
            self.awake = 0;
            return;
        }
        let dry = *x;
        self.cleanup.process(x);
        if let Some(n) = self.now.noise {
            if n.is_deep() { self.deep.process(x, n.deep_db) } else { self.noise.process(x, &n) }
        }
        match self.dip {
            Dip::No => {}
            Dip::Down => {
                ramp(x, 1.0, 0.0);
                self.dip = Dip::Wait(if self.want.noise.is_some_and(|n| n.is_deep()) { deep::SETTLE } else { 1 });
                self.now.noise = self.want.noise;
                // Whatever it heard before is long gone.
                self.noise.dry = [0.0; FRAME];
                self.noise.open = 1.0;
            }
            // The first cleaned frame is only half there.
            Dip::Wait(left) => {
                *x = [0.0; FRAME];
                self.dip = if left > 1 { Dip::Wait(left - 1) } else { Dip::Up };
            }
            Dip::Up => {
                ramp(x, 0.0, 1.0);
                self.dip = Dip::No;
            }
        }
        self.gate.process(x);
        self.tone.process(x);
        self.voice.process(x);
        if self.awake < CATCH_UP {
            self.awake += 1;
            *x = dry;
        } else if self.wet != target {
            let step = (target - self.wet).signum() / FADE as f32;
            for (s, d) in x.iter_mut().zip(dry) {
                self.wet = (self.wet + step).clamp(0.0, 1.0);
                *s = d + (*s - d) * self.wet;
            }
        }
    }
}

fn ramp(x: &mut [f32; FRAME], from: f32, to: f32) {
    for (i, s) in x.iter_mut().enumerate() {
        *s *= from + (to - from) * (i + 1) as f32 / FRAME as f32;
    }
}
