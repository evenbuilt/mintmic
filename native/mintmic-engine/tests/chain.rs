use engine::chain::*;
use engine::drift::*;
use mintmic_voice::Params;
use std::alloc::{GlobalAlloc, Layout, System};
use std::cell::Cell;

/// Counts what the current thread asks the heap for.
struct Counting;
thread_local!(static COUNT: Cell<usize> = const { Cell::new(0) });
unsafe impl GlobalAlloc for Counting {
    unsafe fn alloc(&self, l: Layout) -> *mut u8 { COUNT.with(|c| c.set(c.get() + 1)); System.alloc(l) }
    unsafe fn dealloc(&self, p: *mut u8, l: Layout) { COUNT.with(|c| c.set(c.get() + 1)); System.dealloc(p, l) }
}
#[global_allocator]
static HEAP: Counting = Counting;

fn hex(p: Params) -> String { p.to_chunk().iter().map(|b| format!("{b:02x}")).collect() }

fn full() -> Settings {
    let gate = hex(Params { gate_on: true, gate_threshold_db: -45.0, ..Params::default() });
    let voice = hex(Params { deess_on: true, comp_on: true, limit_on: true, ..Params::default() });
    Settings::parse(&format!("on clean=hp:80:0:0.707 clean=pk:60:-12:16 clean=pk:120:-12:16 noise=0.6:30:1 gate={gate} \
        tone=pk:3500:3:0.9 tone=ls:200:2:0.707 tone=hs:8000:-2:0.707 gain=12 voice={voice}")).unwrap()
}

fn sine(hz: f64, level: f32, frame: usize) -> [f32; FRAME] {
    std::array::from_fn(|i| ((frame * FRAME + i) as f64 * hz / RATE as f64 * std::f64::consts::TAU).sin() as f32 * level)
}

fn db(x: &[f32]) -> f64 { 10.0 * (x.iter().map(|v| (*v as f64).powi(2)).sum::<f64>() / x.len() as f64 + 1e-20).log10() }

#[test]
fn never_touches_the_heap_while_running() {
    let mut chain = Chain::new(Settings::default());
    let mut steer = Steering::new();
    let mut res = Resampler::new();
    let mut out = [0f32; FRAME + 16];
    let variants = [full(), Settings::default(), Settings { noise: None, ..full() }, Settings { gain_db: 3.0, ..full() }];
    Chain::warm_up();
    let before = COUNT.with(|c| c.get());
    for f in 0..2000 {
        if f % 37 == 0 { chain.set(variants[f / 37 % 4]); }
        let mut x = sine(220.0, 0.2, f);
        chain.process(&mut x);
        res.process(&x, steer.speed(100.0), &mut out);
    }
    assert_eq!(COUNT.with(|c| c.get()) - before, 0);
}

#[test]
fn reads_settings_and_refuses_anything_else() {
    let s = full();
    assert!(s.on && s.noise == Some(Noise { threshold: 0.6, hold: 30, mix: 1.0, deep_db: 0.0 }) && s.gain_db == 12.0);
    for bad in ["run=calc.exe", "gain=nan", "gain=", "clean=pk:1:2", "clean=pk:1:2:3:4", "tone=zz:1:2:3", "gate=00", "noise=1:2", "é=1", "on on=1"] {
        assert!(Settings::parse(bad).is_err(), "{bad}");
    }
    assert!(Settings::parse(&"tone=pk:1000:1:1 ".repeat(MAX_BANDS + 1)).is_err());
    assert_eq!(Settings::parse("gain=1e9").unwrap().gain_db, 60.0);
}

#[test]
fn off_is_the_mic_itself() {
    let mut chain = Chain::new(Settings::default());
    for f in 0..50 {
        let x = sine(300.0, 0.3, f);
        let mut y = x;
        chain.process(&mut y);
        assert_eq!(x, y);
    }
    assert_eq!(chain.latency(), 0);
}

#[test]
fn filters_and_level_do_what_they_say() {
    let run = |set: &str, hz: f64| {
        let mut chain = Chain::new(Settings::parse(set).unwrap());
        let (mut a, mut b) = (Vec::new(), Vec::new());
        for f in 0..200 {
            let mut x = sine(hz, 0.05, f);
            if f >= 100 { a.extend(x) }
            chain.process(&mut x);
            if f >= 100 { b.extend(x) }
        }
        db(&b) - db(&a)
    };
    assert!((run("on gain=6", 1000.0) - 6.0).abs() < 0.05);
    assert!((run("on tone=pk:3000:-9:1", 3000.0) + 9.0).abs() < 0.05);
    assert!(run("on clean=hp:100:0:0.707", 25.0) < -23.0);
    assert!((run("on tone=ls:200:6:0.707", 50.0) - 6.0).abs() < 0.3);
    assert!((run("on tone=hs:4000:6:0.707", 15000.0) - 6.0).abs() < 0.3);
}

/// The steepest bend between neighbouring samples. A click bends far more than the sound around it.
fn bend(x: &[f32]) -> f32 { x.windows(3).map(|w| (w[0] - 2.0 * w[1] + w[2]).abs()).fold(0.0, f32::max) }

#[test]
fn no_change_clicks() {
    let off = hex(Params::default());
    let limiter = hex(Params { limit_on: true, limit_ceiling_db: -12.0, ..Params::default() });
    let louder = hex(Params { volume_db: 6.0, ..Params::default() });
    let states = [
        format!("on gate={off} voice={off}"), "off".into(), format!("on voice={louder}"), format!("on voice={limiter}"),
        "on gain=6".into(), "on gain=6 clean=hp:120:0:0.707".into(), "on tone=ls:300:-12:0.707".into(),
        "on noise=0:0:0".into(), "on noise=0:0:0 gain=-6".into(), "on".into(),
    ];
    let mut chain = Chain::new(Settings::default());
    let mut all = Vec::new();
    for f in 0..states.len() * 40 {
        if f % 40 == 0 { chain.set(Settings::parse(&states[f / 40]).unwrap()); }
        let mut x = sine(220.0, 0.25, f);
        chain.process(&mut x);
        all.extend(x);
    }
    // A pure 220 Hz tone at the loudest level used here, plus a little room.
    let steady = 0.5 * (std::f32::consts::TAU * 220.0 / RATE as f32).powi(2);
    let (at, worst) = all.chunks(FRAME).enumerate().map(|(i, c)| (i, bend(c))).fold((0, 0.0), |a, b| if b.1 > a.1 { b } else { a });
    assert!(worst < steady * 3.0, "bend {worst} in frame {at}, state {}; steady {steady}", states[at / 40]);
}

#[test]
fn removes_noise_and_reports_its_delay() {
    let mut seed = 1u32;
    let mut noise = || { seed = seed.wrapping_mul(1664525).wrapping_add(1013904223); (seed >> 8) as f32 / (1 << 24) as f32 - 0.5 };
    let mut chain = Chain::new(Settings::parse("on noise=0.6:20:1").unwrap());
    let (mut before, mut after) = (0.0, 0.0);
    for f in 0..300 {
        let mut x = [0f32; FRAME];
        x.iter_mut().for_each(|v| *v = noise() * 0.02);
        if f > 200 { before += db(&x); }
        chain.process(&mut x);
        if f > 200 { after += db(&x); }
    }
    assert!(before - after > 99.0 * 25.0, "only {} dB", (before - after) / 99.0);

    // Where a pulse comes out is the delay the engine reports. With mix 0 the pulse itself goes through untouched.
    let mut chain = Chain::new(Settings::parse("on noise=0:0:0").unwrap());
    let mut out = Vec::new();
    for f in 0..10 {
        let mut x = [0f32; FRAME];
        if f == 4 { x[100] = 0.5; }
        chain.process(&mut x);
        out.extend(x);
    }
    let peak = out.iter().enumerate().max_by(|a, b| a.1.abs().total_cmp(&b.1.abs())).unwrap().0;
    assert_eq!(peak - (4 * FRAME + 100), chain.latency());
}

#[test]
fn cleaned_and_untouched_sound_line_up() {
    // Mixing the two only works if the network's sound is late by exactly one frame.
    let voice = |i: usize| (1..12).map(|h| (i as f64 * 130.0 * h as f64 / RATE as f64 * std::f64::consts::TAU).sin() / h as f64).sum::<f64>() as f32
        * 0.1 * (1.0 + (i as f32 / RATE as f32 * 5.0 * std::f32::consts::TAU).sin());
    let mut chain = Chain::new(Settings::parse("on noise=0:0:1").unwrap());
    let (mut x, mut y) = (Vec::new(), Vec::new());
    for f in 0..200 {
        let mut b: [f32; FRAME] = std::array::from_fn(|i| voice(f * FRAME + i));
        x.extend(b);
        chain.process(&mut b);
        y.extend(b);
    }
    let fits = |lag: usize| (40_000..90_000).map(|i| (x[i - lag] * y[i]) as f64).sum::<f64>();
    let best = (300..800).max_by(|a, b| fits(*a).total_cmp(&fits(*b))).unwrap();
    assert!(best.abs_diff(chain.latency()) <= 12, "lines up at {best}, reported {}", chain.latency());
}

#[test]
fn broken_samples_do_no_lasting_harm() {
    let mut chain = Chain::new(full());
    let mut x = [f32::NAN; FRAME];
    chain.process(&mut x);
    x = [f32::INFINITY; FRAME];
    chain.process(&mut x);
    for f in 0..100 {
        x = sine(200.0, 0.1, f);
        chain.process(&mut x);
        assert!(x.iter().all(|v| v.is_finite() && v.abs() <= 1.0));
    }
}

#[test]
fn resampler_is_clean() {
    for (hz, limit) in [(100.0, -90.0), (1000.0, -90.0), (8000.0, -75.0)] {
        let speed = 1.0007;
        let mut r = Resampler::new();
        let (mut out, mut buf) = (Vec::new(), [0f32; FRAME + 16]);
        for f in 0..200 {
            let n = r.process(&sine(hz, 0.5, f), speed, &mut buf);
            out.extend_from_slice(&buf[..n]);
        }
        assert!((out.len() as f64 * speed - 96_000.0).abs() < 2.0);
        // Take the tone out where it should be; what's left is error.
        let w = hz * speed / RATE as f64 * std::f64::consts::TAU;
        let part = &out[4800..4800 + 48_000];
        let (mut ss, mut sc, mut cc, mut xs, mut xc) = (0.0, 0.0, 0.0, 0.0, 0.0);
        for (i, v) in part.iter().enumerate() {
            let (s, c) = (w * i as f64).sin_cos();
            ss += s * s; sc += s * c; cc += c * c; xs += *v as f64 * s; xc += *v as f64 * c;
        }
        let d = ss * cc - sc * sc;
        let (s, c) = ((xs * cc - xc * sc) / d, (xc * ss - xs * sc) / d);
        let rest: Vec<f32> = part.iter().enumerate().map(|(i, v)| (*v as f64 - s * (w * i as f64).sin() - c * (w * i as f64).cos()) as f32).collect();
        assert!((s.hypot(c) - 0.5).abs() < 0.002, "{hz} Hz comes out at {}", s.hypot(c));
        assert!(db(&rest) < limit, "{hz} Hz: error {} dB", db(&rest));
    }
}

/// Two clocks 0.03% apart (three times what real devices do), an output that gulps 480 at a time, and wake-ups up to 1.5 ms late.
#[test]
fn queue_stays_short_with_clocks_apart() {
    for ppm in [-300.0, 0.0, 300.0] {
        let (mut steer, mut r, mut buf) = (Steering::new(), Resampler::new(), [0f32; FRAME + 16]);
        let period = 0.01;
        let (mut next_pull, mut last_pull) = (0.004, -0.006);
        let mut queued = 480.0 + steer.target();
        let (mut dry, mut most, mut seed) = (0, 0f64, 7u32);
        for f in 0..60_000usize {
            seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
            let now = f as f64 * 0.01 * (1.0 + ppm * 1e-6) + (seed >> 16) as f64 / 65536.0 * 0.0015;
            while next_pull <= now {
                if queued < 480.0 { dry += 1; queued = 0.0; steer.ran_dry() } else { queued -= 480.0; }
                last_pull = next_pull;
                next_pull += period;
            }
            let level = queued - 480.0 * (now - last_pull) / period;
            let n = r.process(&[0.0; FRAME], steer.speed(level), &mut buf);
            queued += n as f64;
            if f > 6000 { most = most.max(level); }
        }
        assert!(dry <= 2, "{ppm} ppm: ran dry {dry} times");
        assert!(most < 480.0, "{ppm} ppm: up to {} ms waiting", most / 48.0);
    }
}

#[test]
#[cfg(not(feature = "studio"))]
fn studio_noise_removal_is_refused_where_it_is_not_built_in() {
    assert!(Settings::parse("on deep=24").is_err());
}
