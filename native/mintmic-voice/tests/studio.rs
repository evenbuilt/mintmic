use mintmic_voice::{Params, Style, Voice};
use std::f32::consts::TAU;

const FS: f32 = 48000.0;

struct Noise(u32);
impl Noise {
    fn next(&mut self) -> f32 {
        self.0 ^= self.0 << 13;
        self.0 ^= self.0 >> 17;
        self.0 ^= self.0 << 5;
        self.0 as f32 / u32::MAX as f32 * 2.0 - 1.0
    }
}

fn run(p: Params, x: &[f32]) -> Vec<f32> {
    let mut y = x.to_vec();
    Voice::new(FS, p).process(&mut y);
    y
}

fn db(x: &[f32]) -> f32 { 10.0 * (x.iter().map(|v| (v * v) as f64).sum::<f64>() / x.len() as f64 + 1e-20).log10() as f32 }

/// How loud the talking is: the parts within 25 dB of the loudest.
fn talk_db(x: &[f32]) -> f32 {
    let f: Vec<f32> = x.chunks(960).map(db).collect();
    let top = f.iter().fold(-200f32, |a, b| a.max(*b));
    let on: Vec<f32> = f.into_iter().filter(|v| *v > top - 25.0).map(|v| 10f32.powf(v / 10.0)).collect();
    10.0 * (on.iter().sum::<f32>() / on.len() as f32).log10()
}

/// Words: a buzz with a voice's slope, in syllables with pauses. `gain` changes per word.
fn words(secs: f32, amp: f32, gain: impl Fn(usize) -> f32) -> Vec<f32> {
    let (word, on) = ((0.45 * FS) as usize, (0.26 * FS) as usize);
    (0..(secs * FS) as usize).map(|i| {
        let (w, at) = (i / word, i % word);
        if at >= on { return 0.0 }
        let t = i as f32 / FS;
        let env = (std::f32::consts::PI * at as f32 / on as f32).sin().sqrt();
        let v: f32 = (1..30).map(|h| (TAU * 140.0 * h as f32 * t).sin() / (h as f32).powf(1.2)).sum();
        v * env * amp * gain(w)
    }).collect()
}

/// The same in a room: noise that dies away, 60 dB in `rt` seconds.
fn room(x: &[f32], rt: f32, wet: f32) -> Vec<f32> {
    let mut n = Noise(77);
    // Sparse reflections, which is plenty and quick to work out.
    let taps: Vec<(usize, f32)> = (0..500).map(|k| {
        let at = 0.004 + k as f32 / 500.0 * rt;
        ((at * FS) as usize + k % 7, n.next() * wet * 10f32.powf(-3.0 * at / rt))
    }).collect();
    let mut y = x.to_vec();
    for (d, g) in taps { for i in d..x.len() { y[i] += x[i - d] * g } }
    y
}

fn finish(amount: f32, style: Style) -> Params {
    Params {
        finish_on: true, finish_amount: amount, finish_target_db: -20.0, finish_style: style,
        comp_on: true, comp_threshold_db: -18.0, comp_ratio: 3.0, comp_attack_ms: 8.0, comp_release_ms: 120.0,
        limit_on: true, limit_ceiling_db: -1.0, ..Params::default()
    }
}

/// Everything there is, all the way up.
fn everything() -> Params {
    Params { echo_on: true, echo_amount: 1.0, reverb: 1.0, delay: 1.0, double: 1.0, delay_ms: 800.0, deess_on: true, gate_on: true, ..finish(1.0, Style::Speech) }
}

#[test]
fn echo_reduction_shortens_the_tail_and_leaves_the_words() {
    let dry = words(6.0, 0.08, |_| 1.0);
    let wet = room(&dry, 0.6, 0.14);
    let y = run(Params { echo_on: true, echo_amount: 1.0, ..Params::default() }, &wet);
    let (word, on) = ((0.45 * FS) as usize, (0.26 * FS) as usize);
    let part = |v: &[f32], from: usize, to: usize| -> f32 {
        let s: Vec<f32> = (3..13).flat_map(|w| v[w * word + from..w * word + to].to_vec()).collect();
        db(&s)
    };
    let tail = part(&wet, on + 3000, word - 200) - part(&y, on + 3000, word - 200);
    let voice = part(&wet, 1500, on - 2000) - part(&y, 1500, on - 2000);
    println!("tail -{tail:.1} dB, words -{voice:.1} dB");
    assert!(tail > 6.0, "tail only fell by {tail}");
    assert!(voice < 1.0, "the words lost {voice}");
}

#[test]
fn echo_reduction_hardly_touches_a_dry_voice() {
    let x = words(5.0, 0.08, |_| 1.0);
    let y = run(Params { echo_on: true, echo_amount: 1.0, ..Params::default() }, &x);
    let lost = talk_db(&x) - talk_db(&y);
    assert!(lost.abs() < 0.7, "{lost}");
}

#[test]
fn the_finish_brings_quiet_and_loud_talking_together() {
    // Six seconds close to the mic, six leaning back.
    let x = words(12.0, 0.15, |w| if w < 14 { 1.3 } else { 0.55 });
    let y = run(finish(0.6, Style::Speech), &x);
    let s = |v: &[f32], a: f32, b: f32| talk_db(&v[(a * FS) as usize..(b * FS) as usize]);
    let (before, after) = (s(&x, 3.0, 6.0) - s(&x, 9.0, 12.0), s(&y, 3.0, 6.0) - s(&y, 9.0, 12.0));
    println!("{before:.1} dB apart before, {after:.1} after");
    assert!(before > 7.0 && after < 3.0);
}

#[test]
fn the_finish_lands_on_its_level_so_it_never_wins_by_being_louder() {
    for amount in [0.0, 0.5, 1.0] {
        // The app has set the level already, so it comes in a few dB off at most.
        for amp in [0.11, 0.155, 0.22] {
            let x = words(10.0, amp, |_| 1.0);
            let y = run(finish(amount, Style::Speech), &x);
            let level = talk_db(&y[(5.0 * FS) as usize..]);
            println!("amount {amount} in {:.1} out {level:.1}", talk_db(&x));
            assert!((level + 20.0).abs() < 2.5, "amount {amount}, amp {amp}: {level}");
        }
    }
}

#[test]
fn a_singers_dynamics_mostly_stay() {
    let x = words(8.0, 0.09, |w| if w % 8 < 4 { 1.0 } else { 0.6 });
    let spread = |v: &[f32]| {
        let w = (0.45 * FS) as usize;
        let l: Vec<f32> = (8..16).map(|k| talk_db(&v[k * w..(k + 1) * w])).collect();
        l[..4].iter().sum::<f32>() / 4.0 - l[4..].iter().sum::<f32>() / 4.0
    };
    let quiet = Params { comp_on: false, ..finish(0.5, Style::Singing) };
    println!("{:.1} dB before, {:.1} after", spread(&x), spread(&run(quiet, &x)));
    assert!(spread(&run(quiet, &x)) > spread(&x) * 0.7);
}

#[test]
fn a_long_pause_does_not_turn_the_room_up() {
    let mut n = Noise(5);
    let mut x = words(6.0, 0.045, |_| 1.0);
    x.extend(vec![0.0; (12.0 * FS) as usize]);
    for v in &mut x { *v += n.next() * 0.0012 }
    let y = run(finish(1.0, Style::Speech), &x);
    let end = (16.0 * FS) as usize;
    let up = db(&y[end..]) - db(&x[end..]);
    println!("room {up:.1} dB");
    assert!(up < 5.0, "{up}");
}

#[test]
fn colour_adds_overtones_and_nothing_folds_back() {
    let tone = |hz: f32| -> Vec<f32> { (0..96000).map(|i| 0.35 * (TAU * hz * i as f32 / FS).sin()).collect() };
    let p = Params { comp_on: false, limit_on: false, ..finish(1.0, Style::Speech) };
    let at = |y: &[f32], hz: f32| {
        let s = &y[48000..];
        let (a, b) = s.iter().enumerate().fold((0f64, 0f64), |(a, b), (i, v)| {
            let w = (TAU * hz) as f64 * i as f64 / FS as f64;
            (a + *v as f64 * w.cos(), b + *v as f64 * w.sin())
        });
        20.0 * ((a * a + b * b).sqrt() * 2.0 / s.len() as f64 + 1e-12).log10() as f32
    };
    let y = run(p, &tone(400.0));
    let (main, second) = (at(&y, 400.0), at(&y, 800.0));
    println!("second overtone {:.1} dB under", main - second);
    assert!((18.0..45.0).contains(&(main - second)));
    // The third overtone of 9 kHz would fold back to 21 kHz.
    let y = run(p, &tone(9000.0));
    assert!(at(&y, 9000.0) - at(&y, 21000.0) > 50.0);
}

#[test]
fn effects_leave_the_dry_voice_and_ring_out() {
    let mut x = words(1.0, 0.1, |_| 1.0);
    x.extend(vec![0.0; (5.0 * FS) as usize]);
    for p in [Params { reverb: 1.0, ..Params::default() }, Params { delay: 1.0, delay_ms: 300.0, ..Params::default() }, Params { double: 1.0, ..Params::default() }] {
        let y = run(p, &x);
        assert_eq!(y[..200], x[..200], "the first sound is the voice itself");
        let after = db(&y[(1.25 * FS) as usize..(1.6 * FS) as usize]);
        if p.double == 0.0 { assert!((-60.0..-15.0).contains(&after), "tail {after}") }
        let end = db(&y[(5.5 * FS) as usize..]);
        assert!(end < -75.0, "still ringing at {end}");
        let loud = db(&y[..(0.9 * FS) as usize]) - db(&x[..(0.9 * FS) as usize]);
        println!("tail {after:.1}, end {end:.1}, louder by {loud:.1}");
        assert!(loud.abs() < 3.5);
    }
}

#[test]
fn switching_effects_on_never_plays_anything_old() {
    let mut v = Voice::new(FS, Params { delay: 1.0, reverb: 1.0, double: 1.0, ..Params::default() });
    let mut x = words(2.0, 0.2, |_| 1.0);
    v.process(&mut x);
    v.set(Params::default());
    let mut quiet = vec![0.0; 96000];
    v.process(&mut quiet);
    v.set(Params { delay: 1.0, reverb: 1.0, double: 1.0, ..Params::default() });
    let mut after = vec![0.0; 96000];
    v.process(&mut after);
    assert!(after.iter().all(|s| s.abs() < 1e-4));
}

#[test]
fn off_is_bit_for_bit_the_same_even_after_being_on() {
    let mut n = Noise(9);
    let mut v = Voice::new(FS, Params { limit_on: false, ..everything() });
    let mut x: Vec<f32> = (0..48000).map(|_| n.next() * 0.3).collect();
    v.process(&mut x);
    v.set(Params::default());
    let mut settle: Vec<f32> = (0..144000).map(|_| n.next() * 0.3).collect();
    v.process(&mut settle);
    let x: Vec<f32> = (0..4800).map(|_| n.next() * 0.3).collect();
    let mut y = x.clone();
    v.process(&mut y);
    assert!(x == y);
}

#[test]
fn everything_at_once_stays_finite_and_under_the_ceiling_whatever_comes_in() {
    let mut n = Noise(21);
    for p in [everything(), Params { finish_style: Style::Rap, ..everything() }] {
        let x: Vec<f32> = (0..240000).map(|i| match (i / 9600) % 5 {
            0 => n.next(), 1 => 0.0, 2 => if i % 500 == 0 { f32::NAN } else { 8.0 * n.next() }, 3 => 1e-30, _ => 0.02 * n.next(),
        }).collect();
        let y = run(p, &x);
        assert!(y.iter().all(|v| v.is_finite() && v.abs() <= 0.8913), "{p:?}");
    }
}

#[test]
fn changing_everything_while_talking_never_clicks() {
    let x: Vec<f32> = (0..192000).map(|i| 0.1 * (TAU * 220.0 * i as f32 / FS).sin()).collect();
    let mut v = Voice::new(FS, Params { limit_on: true, ..Params::default() });
    let mut y = x.clone();
    for (k, part) in y.chunks_mut(9600).enumerate() {
        v.set(match k % 4 {
            0 => Params { limit_on: true, ..Params::default() },
            1 => finish(1.0, Style::Speech),
            2 => Params { echo_on: true, echo_amount: 1.0, ..finish(0.2, Style::Singing) },
            _ => Params { reverb: 0.5, delay: 0.5, delay_ms: 500.0, double: 0.5, limit_on: true, ..Params::default() },
        });
        v.process(part);
    }
    // A second difference shows a click far more clearly than the tone itself.
    let worst = y.windows(3).map(|w| (w[2] - 2.0 * w[1] + w[0]).abs()).fold(0.0, f32::max);
    println!("worst bend {worst}");
    assert!(worst < 0.004, "{worst}");
}

#[test]
fn how_much_it_costs() {
    let x = words(10.0, 0.1, |_| 1.0);
    for (name, p) in [("nothing", Params::default()), ("finish", finish(0.5, Style::Speech)), ("everything", everything())] {
        let start = std::time::Instant::now();
        run(p, &x);
        println!("{name}: {:.3}% of a core", start.elapsed().as_secs_f32() / 10.0 * 100.0);
    }
}

#[test]
fn pauses_between_words_stay_as_quiet_as_they_were() {
    // Leaning back, so the voice is turned up a lot. The fan behind it must not come along.
    let mut n = Noise(9);
    let mut x = words(12.0, 0.05, |w| if w % 3 == 2 { 0.0 } else { 1.0 });
    for v in &mut x { *v += n.next() * 0.002 }
    let y = run(finish(0.6, Style::Speech), &x);
    let word = (0.45 * FS) as usize;
    // The last part of every pause, and the first sounds of the word after it.
    let part = |v: &[f32], from: f32, to: f32| db(&(3..8).flat_map(|k| {
        let at = (k * 3 + 2) * word;
        v[at + (from * FS) as usize..at + (to * FS) as usize].to_vec()
    }).collect::<Vec<_>>());
    let (pause, start, middle) = (part(&y, 0.3, 0.44) - part(&x, 0.3, 0.44), part(&y, 0.46, 0.49) - part(&x, 0.46, 0.49), part(&y, 0.54, 0.6) - part(&x, 0.54, 0.6));
    println!("pause {pause:.1} dB, start of a word {start:.1} dB, its middle {middle:.1} dB");
    assert!(middle > 3.0 && pause < 1.5, "{pause} {middle}");
    assert!(start > middle - 2.5, "{start} {middle}");
}
