use mintmic_voice::{Params, Voice};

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

fn tone(hz: f32, amp: f32, secs: f32) -> Vec<f32> {
    (0..(secs * FS) as usize).map(|i| amp * (2.0 * std::f32::consts::PI * hz * i as f32 / FS).sin()).collect()
}

fn run(p: Params, x: &[f32]) -> Vec<f32> {
    let mut y = x.to_vec();
    Voice::new(FS, p).process(&mut y);
    y
}

fn db(x: &[f32]) -> f32 {
    10.0 * (x.iter().map(|v| v * v).sum::<f32>() / x.len() as f32 + 1e-20).log10()
}

fn all_on() -> Params {
    Params {
        gate_on: true, deess_on: true, comp_on: true, limit_on: true,
        comp_makeup_db: 6.0, volume_db: 6.0, ..Params::default()
    }
}

#[test]
fn does_nothing_until_told_to() {
    let mut n = Noise(9);
    let x: Vec<f32> = (0..48000).map(|_| n.next() * 0.5).collect();
    assert_eq!(run(Params::default(), &x), x);
}

#[test]
fn nothing_ever_gets_past_the_limiter() {
    let mut n = Noise(3);
    for ceiling in [-12.0f32, -3.0, -1.0, 0.0] {
        let p = Params { limit_on: true, limit_ceiling_db: ceiling, volume_db: 18.0, ..Params::default() };
        let top = 10f32.powf(ceiling / 20.0);
        // Bursts, steps, single spikes and full-scale noise.
        let x: Vec<f32> = (0..96000)
            .map(|i| match (i / 4800) % 4 {
                0 => n.next(),
                1 => if i % 777 == 0 { 4.0 } else { 0.01 },
                2 => if (i / 40) % 2 == 0 { 1.0 } else { -1.0 },
                _ => 0.001 * n.next(),
            })
            .collect();
        let y = run(p, &x);
        assert!(y.iter().all(|v| v.abs() <= top), "went over {ceiling} dB");
    }
}

#[test]
fn limiter_ramps_down_before_a_peak_instead_of_chopping_it() {
    // A quiet tone with one loud burst: the hard clamp at the end must never be what does the work.
    let mut x = tone(300.0, 0.3, 1.0);
    for v in &mut x[20000..24000] { *v *= 10.0; }
    let y = run(Params { limit_on: true, ..Params::default() }, &x);
    let steps = y.windows(2).map(|w| (w[1] - w[0]).abs()).fold(0.0, f32::max);
    // A 300 Hz sine at the ceiling moves 0.035 a sample; chopping or a gain jump would move far more.
    assert!(steps < 0.06, "largest step {steps}");
    assert_eq!(y[5000], x[5000 - Voice::new(FS, Params { limit_on: true, ..Params::default() }).latency()]);
}

#[test]
fn gate_quiets_the_room_and_leaves_the_voice() {
    let p = Params { gate_on: true, gate_threshold_db: -45.0, ..Params::default() };
    let mut x = tone(200.0, 0.1, 1.0);
    x.extend(tone(1000.0, 0.001, 2.0)); // -63 dB of room
    x.extend(tone(200.0, 0.1, 1.0));
    let y = run(p, &x);
    assert!((db(&y[4800..48000]) - db(&x[4800..48000])).abs() < 0.1);
    let room = db(&y[96000..140000]);
    assert!(room < -98.0 && room > -108.0, "room at {room}");
    // The second word: at full level 5 ms after it starts.
    assert!((db(&y[144240..146640]) - db(&x[144240..146640])).abs() < 0.2);
}

#[test]
fn gate_does_not_flutter_on_a_level_near_its_threshold() {
    let p = Params { gate_on: true, gate_threshold_db: -40.0, ..Params::default() };
    // Starts clearly above, then wobbles 3 dB around the threshold.
    let x: Vec<f32> = tone(200.0, 1.0, 3.0).iter().enumerate().map(|(i, v)| {
        let t = i as f32 / FS;
        let level = if t < 0.2 { -30.0 } else { -39.0 + 3.0 * (t * 20.0).sin() };
        v * 10f32.powf(level / 20.0)
    }).collect();
    let y = run(p, &x);
    assert!((db(&y[48000..]) - db(&x[48000..])).abs() < 0.1);
}

#[test]
fn compressor_follows_its_ratio() {
    let p = Params { comp_on: true, comp_threshold_db: -30.0, comp_ratio: 4.0, ..Params::default() };
    let level = |amp: f32| db(&run(p, &tone(1000.0, amp, 1.0))[24000..]);
    // 12 dB more in, both well above the threshold: 3 dB more out.
    let change = level(0.4) - level(0.1);
    assert!((change - 3.0).abs() < 0.3, "changed {change}");
    // Well under the threshold: untouched.
    assert!((level(0.003) - db(&tone(1000.0, 0.003, 1.0))).abs() < 0.05);
}

#[test]
fn deesser_takes_down_hiss_but_not_vowels() {
    let p = Params { deess_on: true, deess_amount: 0.8, ..Params::default() };
    let ess = tone(8000.0, 0.1, 1.0);
    let down = db(&run(p, &ess)[24000..]) - db(&ess[24000..]);
    assert!(down < -9.0 && down > -13.0, "s went down {down}");
    let vowel: Vec<f32> = tone(300.0, 0.2, 1.0).iter().zip(tone(8000.0, 0.01, 1.0)).map(|(a, b)| a + b).collect();
    let off = run(p, &vowel)[24000..].iter().zip(&vowel[24000..]).map(|(a, b)| (a - b).abs()).fold(0.0, f32::max);
    assert!(off < 1e-4, "a vowel changed by {off}");
    // The same at a whisper: it compares, it doesn't use a fixed level.
    let soft: Vec<f32> = ess.iter().map(|v| v * 0.05).collect();
    assert!((db(&run(p, &soft)[24000..]) - db(&soft[24000..]) - down).abs() < 0.5);
}

#[test]
fn changing_settings_while_running_never_clicks() {
    let x = tone(200.0, 0.1, 2.0);
    let mut v = Voice::new(FS, Params::default());
    let mut y = x.clone();
    for (i, s) in y.iter_mut().enumerate() {
        if i == 30000 { v.set(Params { volume_db: 12.0, comp_makeup_db: 6.0, comp_on: true, ..Params::default() }); }
        if i == 60000 { v.set(Params { volume_db: -20.0, ..Params::default() }); }
        *s = v.next(*s);
    }
    // Second difference of a 200 Hz sine at the loudest this gets; a jump in gain would be far above it.
    let bend = y.windows(3).map(|w| (w[2] - 2.0 * w[1] + w[0]).abs()).fold(0.0, f32::max);
    assert!(bend < 0.002, "bend {bend}");
}

#[test]
fn survives_broken_samples_and_every_setting() {
    let mut n = Noise(77);
    for round in 0..200 {
        let mut chunk = all_on().to_chunk();
        for b in chunk[4..].iter_mut() { *b = (n.next() * 128.0) as i8 as u8; } // random bytes: NaN, infinity, anything
        if round % 3 == 0 { chunk = all_on().to_chunk(); }
        let p = Params::from_chunk(&chunk).unwrap();
        let mut v = Voice::new([8000.0, 44100.0, 48000.0, 192000.0, f32::NAN][round % 5], p);
        for i in 0..4000 {
            let x = match i % 500 { 7 => f32::NAN, 8 => f32::INFINITY, 9 => 1e30, 10 => 1e-42, _ => n.next() };
            assert!(v.next(x).is_finite());
        }
        // And it recovers: ordinary sound afterwards still comes out as sound.
        let tail: Vec<f32> = tone(500.0, 0.5, 0.5).iter().map(|&x| v.next(x)).collect();
        assert!(tail[12000..].iter().any(|v| v.abs() > 1e-6));
    }
}

#[test]
fn settings_survive_the_trip_and_junk_is_refused() {
    let p = all_on();
    let c = p.to_chunk();
    assert_eq!(Params::from_chunk(&c), Some(p));
    assert_eq!(Params::from_chunk(&c[..c.len() - 1]), None);
    assert_eq!(Params::from_chunk(&[0; 64]), None);
    let mut far = Params { volume_db: 900.0, comp_ratio: -4.0, ..p }.to_chunk();
    far[4 + 4..4 + 8].copy_from_slice(&f32::NAN.to_le_bytes());
    let q = Params::from_chunk(&far).unwrap();
    assert_eq!((q.volume_db, q.comp_ratio, q.gate_threshold_db), (24.0, 1.0, -50.0));
}

#[test]
fn is_cheap_enough_for_a_live_mic() {
    let x = tone(200.0, 0.3, 10.0);
    let t = std::time::Instant::now();
    let y = run(all_on(), &x);
    let share = t.elapsed().as_secs_f32() / 10.0 * 100.0;
    println!("all stages on: {share:.3}% of one core ({})", y.len());
    if !cfg!(debug_assertions) { assert!(share < 1.0); }
}
