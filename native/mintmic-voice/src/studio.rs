//! The stages beyond the basics: echo reduction, studio finish and vocal effects. None of them adds delay to the voice,
//! and each leaves the sound bit for bit as it was while it's off.

use crate::dsp::{db_to_lin, flush, pole, Glide};
use crate::params::{Params, Style};
use std::f32::consts::{PI, TAU};

/// Slow decisions are made this often, in samples. Gains still glide every sample.
const EVERY: u32 = 16;

/// A bell whose gain can move every sample without clicking, and the band it sits on for listening to.
#[derive(Clone, Copy, Default)]
struct Bell { g: f32, q: f32, s1: f32, s2: f32, b1: f32, b2: f32 }

impl Bell {
    fn new(hz: f32, q: f32, fs: f32) -> Self {
        Bell { g: (PI * hz.min(fs * 0.45) / fs).tan(), q, ..Bell::default() }
    }

    /// Only what's in the band.
    fn listen(&mut self, x: f32) -> f32 {
        let k = 1.0 / self.q;
        let a1 = 1.0 / (1.0 + self.g * (self.g + k));
        let v3 = x - self.b2;
        let v1 = a1 * self.b1 + self.g * a1 * v3;
        let v2 = self.b2 + self.g * v1;
        self.b1 = flush(2.0 * v1 - self.b1);
        self.b2 = flush(2.0 * v2 - self.b2);
        v1 * k
    }

    /// `a` is the square root of the linear gain. At 1 the sound passes through exactly.
    fn next(&mut self, x: f32, a: f32) -> f32 {
        let k = 1.0 / (self.q * a);
        let a1 = 1.0 / (1.0 + self.g * (self.g + k));
        let v3 = x - self.s2;
        let v1 = a1 * self.s1 + self.g * a1 * v3;
        let v2 = self.s2 + self.g * v1;
        self.s1 = flush(2.0 * v1 - self.s1);
        self.s2 = flush(2.0 * v2 - self.s2);
        x + k * (a * a - 1.0) * v1
    }
}

// ------------------------------------------------------------------ echo

/// One band of the echo reduction. A room's tail is whatever keeps ringing after the voice in that band has dropped.
#[derive(Clone, Copy, Default)]
struct Tail { bell: Bell, now: f32, peak_db: f32, a: f32, want: f32 }

const TAIL_HZ: [f32; 7] = [140.0, 280.0, 560.0, 1120.0, 2240.0, 4480.0, 8960.0];
/// How fast the memory of the last word fades. Slower than any room, so the tail always falls below it.
const TAIL_FORGETS_DB_S: f32 = 20.0;
const TAIL_STARTS_DB: f32 = 8.0;
const TAIL_MAX_DB: f32 = 14.0;

pub struct Echo { bands: [Tail; TAIL_HZ.len()], rise: f32, fall: f32, open: f32, close: f32, forget: f32, tick: u32 }

impl Echo {
    pub fn new(fs: f32) -> Self {
        Echo {
            bands: TAIL_HZ.map(|hz| Tail { bell: Bell::new(hz, 0.9, fs), now: 0.0, peak_db: -120.0, a: 1.0, want: 1.0 }),
            rise: 1.0 - pole(1.5, fs), fall: 1.0 - pole(10.0, fs),
            // Opens at once so the start of a word is never dulled.
            open: 1.0 - pole(1.5, fs), close: 1.0 - pole(12.0, fs),
            forget: TAIL_FORGETS_DB_S * EVERY as f32 / fs, tick: 0,
        }
    }

    pub fn next(&mut self, x: f32, p: &Params) -> f32 {
        let resting = !p.echo_on && self.bands.iter().all(|b| b.a == 1.0);
        if resting { return x }
        self.tick = (self.tick + 1) % EVERY;
        let mut y = x;
        for b in &mut self.bands {
            let e = b.bell.listen(x);
            let e = e * e;
            b.now = flush(b.now + (e - b.now) * if e > b.now { self.rise } else { self.fall });
            if self.tick == 0 {
                let now = 10.0 * b.now.max(1e-12).log10();
                b.peak_db = now.max(b.peak_db - self.forget);
                let under = b.peak_db - now - TAIL_STARTS_DB;
                b.want = if p.echo_on && under > 0.0 { db_to_lin(-(under * 0.8).min(TAIL_MAX_DB * p.echo_amount) / 2.0) } else { 1.0 };
            }
            let d = b.want - b.a;
            let next = b.a + d * if d > 0.0 { self.open } else { self.close };
            b.a = if d.abs() < 1e-5 || next == b.a { b.want } else { next };
            y = b.bell.next(y, b.a);
        }
        y
    }
}

// ------------------------------------------------------------------ studio finish

/// Cuts one band, only while it sticks out.
struct Tame { bell: Bell, band: f32, k: f32, a: f32, want: f32, glide: f32, over_db: f32, max_db: f32 }

impl Tame {
    fn new(hz: f32, q: f32, ms: f32, over_db: f32, max_db: f32, fs: f32) -> Self {
        Tame { bell: Bell::new(hz, q, fs), band: 0.0, k: 1.0 - pole(ms, fs), a: 1.0, want: 1.0, glide: 1.0 - pole(ms * 0.5, fs), over_db, max_db }
    }

    fn hear(&mut self, x: f32) {
        let b = self.bell.listen(x);
        self.band = flush(self.band + (b * b - self.band) * self.k);
    }

    fn decide(&mut self, against: f32, amount: f32) {
        let over = 10.0 * (self.band.max(1e-12) / against.max(1e-12)).log10() - self.over_db;
        self.want = if over > 0.0 { db_to_lin(-(over * 0.6).min(self.max_db * amount) / 2.0) } else { 1.0 };
    }

    fn next(&mut self, x: f32) -> f32 {
        let d = self.want - self.a;
        let next = self.a + d * self.glide;
        self.a = if d.abs() < 1e-5 || next == self.a { self.want } else { next };
        self.bell.next(x, self.a)
    }
}

/// What a sound engineer does after the EQ: keeps the talker at one level, takes mud and harshness out when they show up,
/// adds a little colour, and hands it over exactly as loud as it came, so "better" never just means "louder".
/// It wraps around the compressor: `before` runs ahead of it, `after` behind it.
pub struct Finish {
    mud: Tame,
    harsh: Tame,
    presence: Bell,
    presence_level: f32,
    presence_k: f32,
    full: f32,
    full_k: f32,
    /// Loudness of the last moment, and of the voice over the last seconds.
    short: f32,
    short_k: f32,
    long: f32,
    long_k: f32,
    ride: Glide,
    rest_k: f32,
    soft: [f32; 2],
    soft_k: f32,
    dc: f32,
    dc_k: f32,
    colour: Glide,
    came: f32,
    went: f32,
    match_k: f32,
    make_up: Glide,
    /// Takes back in the pauses what was turned up for the voice, or the room would come up with it.
    hush: f32,
    hush_in: f32,
    hush_out: f32,
    active: bool,
    tick: u32,
    fs: f32,
}

/// Quieter than this under the target is a pause, not a quiet word.
const PAUSE_DB: f32 = 20.0;

impl Finish {
    pub fn new(fs: f32) -> Self {
        Finish {
            // Mud is judged slowly against the presence of the same voice; harshness at once, against everything.
            mud: Tame::new(320.0, 1.1, 250.0, 13.0, 5.0, fs),
            harsh: Tame::new(3600.0, 1.2, 12.0, -9.0, 6.0, fs),
            presence: Bell::new(2000.0, 0.6, fs),
            presence_level: 0.0, presence_k: 1.0 - pole(250.0, fs),
            full: 0.0, full_k: 1.0 - pole(12.0, fs),
            short: 0.0, short_k: 1.0 - pole(25.0, fs),
            long: 0.0, long_k: 0.0,
            ride: Glide::new(1.0, 120.0, fs), rest_k: 1.0 - pole(4000.0, fs / EVERY as f32),
            soft: [0.0; 2], soft_k: 1.0 - pole(1000.0 / (TAU * 7000.0), fs),
            dc: 0.0, dc_k: 1.0 - pole(1000.0 / (TAU * 30.0), fs),
            colour: Glide::new(0.0, 30.0, fs),
            came: 0.0, went: 0.0, match_k: 1.0 - pole(900.0, fs),
            make_up: Glide::new(1.0, 150.0, fs),
            // Away before the first sound of a word is over, and back slowly enough to leave its end alone.
            hush: 1.0, hush_in: 1.0 - pole(180.0, fs), hush_out: 1.0 - pole(3.0, fs),
            active: false, tick: 0, fs,
        }
    }

    pub fn set(&mut self, p: &Params) {
        // A singer's dynamics are part of the song, so there the level is followed much more slowly.
        let ms = match p.finish_style { Style::Speech => 700.0, Style::Singing => 4000.0, Style::Rap => 500.0 };
        self.long_k = 1.0 - pole(ms, self.fs);
        self.colour.target = if p.finish_on { p.finish_amount } else { 0.0 };
        if !p.finish_on {
            (self.ride.target, self.make_up.target, self.mud.want, self.harsh.want) = (1.0, 1.0, 1.0, 1.0);
        }
    }

    pub fn jump(&mut self) { self.colour.now = self.colour.target }

    fn resting(&self, p: &Params) -> bool {
        !p.finish_on && self.ride.now == 1.0 && self.make_up.now == 1.0 && self.hush == 1.0 && self.colour.now == 0.0 && self.mud.a == 1.0 && self.harsh.a == 1.0
    }

    pub fn before(&mut self, x: f32, p: &Params) -> f32 {
        if self.resting(p) {
            // Next time it starts from what it hears then.
            (self.long, self.came, self.went) = (0.0, 0.0, 0.0);
            return x;
        }
        self.tick = (self.tick + 1) % EVERY;
        self.mud.hear(x);
        self.harsh.hear(x);
        let c = self.presence.listen(x);
        self.presence_level = flush(self.presence_level + (c * c - self.presence_level) * self.presence_k);
        self.full = flush(self.full + (x * x - self.full) * self.full_k);
        self.short = flush(self.short + (x * x - self.short) * self.short_k);

        let target = db_to_lin(p.finish_target_db);
        let floor = target * target * 10f32.powf(-PAUSE_DB / 10.0);
        self.active = self.short > floor;
        if self.active {
            if self.long == 0.0 { self.long = target * target }
            // The moment after a word fades counts far less than the word, or every pause would make the voice seem quieter.
            let weight = if self.short > self.long * 0.08 { 1.0 } else { 0.2 };
            self.long += (x * x - self.long) * self.long_k * weight;
        }
        if self.tick == 0 && p.finish_on {
            if self.active {
                self.mud.decide(self.presence_level, 0.4 + 0.6 * p.finish_amount);
                self.harsh.decide(self.full, 0.4 + 0.6 * p.finish_amount);
                let range = match p.finish_style { Style::Singing => 4.0, _ => 4.0 + 5.0 * p.finish_amount };
                let off = p.finish_target_db - 10.0 * self.long.max(1e-12).log10();
                self.ride.target = db_to_lin(off.clamp(-range, range));
            } else {
                (self.mud.want, self.harsh.want) = (1.0, 1.0);
                // In a long pause the room must not stay turned up.
                self.ride.target += (self.ride.target.min(1.0) - self.ride.target) * self.rest_k;
            }
        }
        let y = self.mud.next(x);
        let y = self.harsh.next(y) * self.ride.next();
        if self.active { self.came = flush(self.came + (y * y - self.came) * self.match_k) }
        y
    }

    pub fn after(&mut self, x: f32, p: &Params) -> f32 {
        if self.resting(p) { return x }
        let amount = self.colour.next();
        let mut y = x;
        if amount > 0.0 {
            // Harmonics only of what's under 7 kHz: theirs stay below the top of the spectrum, so nothing folds back.
            self.soft[0] = flush(self.soft[0] + (x - self.soft[0]) * self.soft_k);
            self.soft[1] = flush(self.soft[1] + (self.soft[0] - self.soft[1]) * self.soft_k);
            let full = 4.0 * db_to_lin(p.finish_target_db); // where the peaks of a level voice are
            let u = (self.soft[1] / full).clamp(-1.5, 1.5);
            let added = (0.14 * u * u - 0.12 * u * u * u) * full * amount;
            self.dc = flush(self.dc + (added - self.dc) * self.dc_k);
            y += added - self.dc;
        }
        if self.active {
            self.went = flush(self.went + (y * y - self.went) * self.match_k);
            if self.tick == 0 && p.finish_on && self.went > 1e-9 {
                self.make_up.target = (self.came / self.went).sqrt().clamp(0.5, 4.0);
            }
        }
        let up = self.make_up.next();
        let want = if self.active || !p.finish_on { 1.0 } else { 1.0 / (self.ride.now * up).max(1.0) };
        let d = want - self.hush;
        let next = self.hush + d * if d > 0.0 { self.hush_out } else { self.hush_in };
        self.hush = if d.abs() < 1e-5 || next == self.hush { want } else { next };
        y * up * self.hush
    }
}

// ------------------------------------------------------------------ vocal effects

/// A delay line that is silent until it has really been filled, so nothing old is ever heard when it's switched on.
struct Line { of: Box<[f32]>, at: usize, filled: usize }

impl Line {
    fn new(len: usize) -> Self { Line { of: vec![0.0; len.max(4)].into_boxed_slice(), at: 0, filled: 0 } }

    fn put(&mut self, x: f32) {
        self.of[self.at] = flush(x);
        self.at = (self.at + 1) % self.of.len();
        self.filled = (self.filled + 1).min(self.of.len());
    }

    fn get(&self, back: usize) -> f32 {
        if back == 0 || back > self.filled { return 0.0 }
        self.of[(self.at + self.of.len() - back) % self.of.len()]
    }

    fn between(&self, back: f32) -> f32 {
        let whole = back as usize;
        let t = back - whole as f32;
        self.get(whole) * (1.0 - t) + self.get(whole + 1) * t
    }
}

const ROOM_MS: [f32; 4] = [31.3, 39.7, 49.1, 58.3];
const PRE_MS: f32 = 22.0;
const ROOM_S: f32 = 1.4;
pub const MAX_DELAY_MS: f32 = 800.0;

/// Reverb, delay and doubling. The dry voice always passes through unchanged; these are only added to it.
pub struct Space {
    past: Line,
    room: [Line; 4],
    keep: [f32; 4],
    damp: [f32; 4],
    damp_k: f32,
    delay: Line,
    delay_soft: f32,
    delay_k: f32,
    thin: f32,
    thin_k: f32,
    deep: f32,
    reverb: Glide,
    echo: Glide,
    double: Glide,
    delay_len: Glide,
    phase: f32,
    fs: f32,
}

impl Space {
    pub fn new(fs: f32) -> Self {
        let n = |ms: f32| (ms * 0.001 * fs) as usize;
        Space {
            past: Line::new(n(60.0)),
            room: ROOM_MS.map(|ms| Line::new(n(ms))),
            // Each line loses 60 dB in the same time, however long it is.
            keep: ROOM_MS.map(|ms| 10f32.powf(-3.0 * ms * 0.001 / ROOM_S)),
            damp: [0.0; 4], damp_k: 1.0 - pole(1000.0 / (TAU * 5000.0), fs),
            delay: Line::new(n(MAX_DELAY_MS) + 4),
            delay_soft: 0.0, delay_k: 1.0 - pole(1000.0 / (TAU * 3800.0), fs),
            thin: 0.0, thin_k: 1.0 - pole(1000.0 / (TAU * 220.0), fs), deep: 0.0,
            reverb: Glide::new(0.0, 40.0, fs), echo: Glide::new(0.0, 40.0, fs), double: Glide::new(0.0, 40.0, fs),
            delay_len: Glide::new(0.3 * fs, 80.0, fs),
            phase: 0.0, fs,
        }
    }

    pub fn set(&mut self, p: &Params) {
        self.reverb.target = p.reverb;
        self.echo.target = p.delay;
        self.double.target = p.double;
        self.delay_len.target = p.delay_ms * 0.001 * self.fs;
        if self.resting() { self.delay_len.now = self.delay_len.target }
    }

    fn resting(&self) -> bool {
        [&self.reverb, &self.echo, &self.double].iter().all(|g| g.now == 0.0 && g.target == 0.0)
    }

    pub fn next(&mut self, x: f32) -> f32 {
        if self.resting() {
            self.past.filled = 0;
            self.delay.filled = 0;
            self.room.iter_mut().for_each(|l| l.filled = 0);
            (self.damp, self.delay_soft) = ([0.0; 4], 0.0);
            return x;
        }
        let (reverb, echo, double) = (self.reverb.next(), self.echo.next(), self.double.next());
        self.past.put(x);
        // The deep end stays dry, or it would turn to mud.
        self.thin = flush(self.thin + (x - self.thin) * self.thin_k);
        let send = x - self.thin;
        let mut y = x;

        if double > 0.0 {
            self.phase = (self.phase + 0.37 / self.fs).fract();
            let ms = 0.001 * self.fs;
            let a = (18.0 + 2.2 * (TAU * self.phase).sin()) * ms;
            let b = (29.0 + 2.8 * (TAU * (self.phase + 0.31)).cos()) * ms;
            y += (self.past.between(a) + self.past.between(b)) * 0.45 * double;
        }

        let len = self.delay_len.next();
        let back = self.delay.between(len.max(2.0));
        self.delay_soft = flush(self.delay_soft + (back - self.delay_soft) * self.delay_k);
        self.delay.put(send + self.delay_soft * 0.35);
        y += self.delay_soft * 0.6 * echo;

        // Four lines that feed each other through a Householder matrix, which neither adds nor loses energy.
        let entry = self.past.get((PRE_MS * 0.001 * self.fs) as usize);
        self.deep = flush(self.deep + (entry - self.deep) * self.thin_k);
        let entry = entry - self.deep;
        let mut out = [0.0; 4];
        for i in 0..4 {
            let l = &self.room[i];
            let v = l.get(l.of.len());
            self.damp[i] = flush(self.damp[i] + (v - self.damp[i]) * self.damp_k);
            out[i] = self.damp[i] * self.keep[i];
        }
        let half = out.iter().sum::<f32>() * 0.5;
        for i in 0..4 { self.room[i].put(entry * 0.5 + out[i] - half) }
        y += (out[0] - out[1] + out[2] - out[3]) * 0.9 * reverb;
        y
    }
}

