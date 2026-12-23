//! Only for the studio build: cargo test --release --features studio
#![cfg(feature = "studio")]
use engine::chain::*;
use std::f64::consts::TAU;

struct Rng(u32);
impl Rng {
    fn next(&mut self) -> f32 {
        self.0 = self.0.wrapping_mul(1664525).wrapping_add(1013904223);
        (self.0 >> 8) as f32 / (1 << 24) as f32 * 2.0 - 1.0
    }
}

fn db(x: &[f32]) -> f64 { 10.0 * (x.iter().map(|v| (*v as f64).powi(2)).sum::<f64>() / x.len() as f64 + 1e-20).log10() }

/// Syllables with a gliding pitch and three formants, 0.3 s on and 0.2 s off.
fn voice(secs: f64) -> Vec<f32> {
    let mut phase = 0.0;
    (0..(secs * RATE as f64) as usize).map(|i| {
        let t = i as f64 / RATE as f64;
        phase += (130.0 + 25.0 * (t * 4.0).sin()) / RATE as f64;
        let at = t % 0.5;
        if at > 0.3 { return 0.0 }
        let f = [500.0 + 250.0 * (t * 7.0).sin(), 1500.0 + 500.0 * (t * 5.0).cos(), 2600.0];
        let v: f64 = (1..32).map(|h| {
            let hz = 130.0 * h as f64;
            let a: f64 = f.iter().zip([1.0, 0.5, 0.25]).map(|(c, g)| g / (1.0 + ((hz - c) / 120.0).powi(2))).sum();
            (a + 0.02) * (TAU * phase * h as f64).sin()
        }).sum();
        (v * (at / 0.3 * std::f64::consts::PI).sin().sqrt() * 0.12) as f32
    }).collect()
}

fn run(chain: &mut Chain, x: &[f32]) -> Vec<f32> {
    x.chunks_exact(FRAME).flat_map(|c| { let mut f: [f32; FRAME] = c.try_into().unwrap(); chain.process(&mut f); f }).collect()
}

#[test]
fn takes_noise_out_keeps_the_voice_and_says_its_true_delay() {
    let clean = voice(6.0);
    let mut n = Rng(3);
    let noisy: Vec<f32> = clean.iter().map(|v| v + n.next() * 0.02).collect();
    let mut chain = Chain::new(Settings::parse("on deep=100").unwrap());
    let y = run(&mut chain, &noisy);
    let from = 2 * RATE as usize;
    // Where it lines up best with the clean voice is the real delay.
    let score = |late: usize| (from..from + 96000).map(|i| y[i + late] as f64 * clean[i] as f64).sum::<f64>();
    let best = (0..4000).step_by(4).max_by(|a, b| score(*a).total_cmp(&score(*b))).unwrap();
    println!("lines up at {best}, says {}", chain.latency());
    assert!(best.abs_diff(chain.latency()) <= 8);
    let late = chain.latency();
    let (mut room, mut left, mut said, mut kept) = (vec![], vec![], vec![], vec![]);
    for i in from..from + 96000 {
        let at = i % 24000;
        if at > 17000 && at < 23000 { room.push(noisy[i]); left.push(y[i + late]) }
        if at > 2000 && at < 12000 { said.push(clean[i]); kept.push(y[i + late]) }
    }
    println!("pauses {:.1} -> {:.1} dB, voice {:.1} -> {:.1} dB", db(&room), db(&left), db(&said), db(&kept));
    assert!(db(&room) - db(&left) > 20.0);
    assert!((db(&said) - db(&kept)).abs() < 3.0);
}

#[test]
fn gentle_leaves_some_of_the_room() {
    let mut n = Rng(8);
    let x: Vec<f32> = voice(5.0).iter().map(|v| v + n.next() * 0.02).collect();
    let rest = |limit: &str| {
        let y = run(&mut Chain::new(Settings::parse(&format!("on deep={limit}")).unwrap()), &x);
        db(&(96000..220000).filter(|i| i % 24000 > 19500 && i % 24000 < 23000).map(|i| y[i]).collect::<Vec<_>>())
    };
    let (gentle, all) = (rest("12"), rest("100"));
    println!("gentle {gentle:.1}, all {all:.1}");
    assert!(gentle > all + 6.0);
}

#[test]
fn going_back_and_forth_never_clicks_or_plays_anything_old() {
    let sounds = ["on deep=100", "on noise=0:20:0.75", "on", "off", "on deep=20"];
    let mut chain = Chain::new(Settings::parse(sounds[0]).unwrap());
    let mut n = Rng(4);
    let loud: Vec<f32> = voice(2.0).iter().map(|v| v + n.next() * 0.001).collect();
    run(&mut chain, &loud);
    for s in sounds.iter().cycle().skip(1).take(10) {
        chain.set(Settings::parse(s).unwrap());
        // Silence comes in: whatever was still inside has to be gone soon.
        let y = run(&mut chain, &vec![0.0; FRAME * 30]);
        assert!(db(&y[FRAME * 15..]) < -70.0, "{s}: {}", db(&y[FRAME * 15..]));
        let y = run(&mut chain, &loud);
        assert!(y.iter().all(|v| v.is_finite() && v.abs() <= 1.0));
    }
}
