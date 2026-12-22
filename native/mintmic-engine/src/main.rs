//! Started by the MintMic app, which sends one command per line and reads one message per line.
//!
//!   open <mic id> TAB <output id>    start, and keep starting again whenever a device comes back
//!   sound <settings>                 see chain::Settings::parse
//!   retry                            a device came back, so don't wait to look
//!   close | quit
//!
//! It answers with `ready`, `running <mic Hz> <mic channels> <output Hz>`, `waiting mic|output <why>`,
//! `stats ...` every second while running, and `error <text>`. When the app goes away, so does the engine:
//! the mic must never stay open for nobody.

#![windows_subsystem = "windows"]

use engine::chain::{Chain, Settings, FRAME, RATE};
use engine::session::Session;
use std::io::{BufRead, Read, Write};
use std::sync::atomic::Ordering::Relaxed;
use std::sync::mpsc::{channel, RecvTimeoutError};
use std::time::{Duration, Instant};
use windows::Win32::Foundation::FILETIME;
use windows::Win32::System::Threading::{GetCurrentProcess, GetProcessTimes};

const MAX_LINE: u64 = 16 * 1024;

fn say(text: &str) {
    let mut out = std::io::stdout().lock();
    if writeln!(out, "{text}").and_then(|_| out.flush()).is_err() {
        std::process::exit(0); // nobody is listening any more
    }
}

/// Processor time this process has used, in seconds.
fn used() -> f64 {
    let [mut a, mut b, mut kernel, mut user] = [FILETIME::default(); 4];
    if unsafe { GetProcessTimes(GetCurrentProcess(), &mut a, &mut b, &mut kernel, &mut user) }.is_err() { return 0.0 }
    let s = |t: FILETIME| (((t.dwHighDateTime as u64) << 32) | t.dwLowDateTime as u64) as f64 / 1e7;
    s(kernel) + s(user)
}

fn main() {
    let args: Vec<String> = std::env::args().skip(1).collect();
    let done = match args.iter().map(String::as_str).collect::<Vec<_>>()[..] {
        [] => { serve(); Ok(()) }
        ["--process", ref sound @ ..] => process(&sound.join(" ")),
        ["--bench", ref sound @ ..] => bench(&sound.join(" ")),
        _ => Err("unknown arguments".into()),
    };
    if let Err(e) = done {
        say(&format!("error {e}"));
        std::process::exit(2);
    }
}

fn serve() {
    let (tx, rx) = channel();
    std::thread::spawn(move || {
        let mut input = std::io::stdin().lock();
        loop {
            let mut line = String::new();
            match (&mut input).take(MAX_LINE).read_line(&mut line) {
                Ok(n) if n > 0 => if tx.send(line).is_err() { return },
                _ => return, // the app is gone; dropping `tx` ends the loop below
            }
        }
    });

    let mut session = Session::default();
    let (mut looked, mut cpu) = (Instant::now(), used());
    say("ready");
    loop {
        match rx.recv_timeout(Duration::from_millis(100)) {
            Ok(line) => {
                let line = line.trim_end_matches(['\r', '\n']);
                match line.split_once(' ').unwrap_or((line, "")) {
                    ("open", ids) => match ids.split_once('\t') {
                        Some((mic, output)) => session.open(mic, output),
                        None => say("error open needs two devices"),
                    },
                    ("sound", text) => match Settings::parse(text) {
                        Ok(s) => session.sound(s),
                        Err(e) => say(&format!("error {e}")),
                    },
                    ("quiet", on) => session.quiet(on == "on"),
                    ("retry", _) => session.retry(),
                    ("close", _) => session.close(),
                    ("quit", _) => return,
                    _ => say("error unknown command"),
                }
            }
            Err(RecvTimeoutError::Timeout) => {}
            Err(RecvTimeoutError::Disconnected) => return,
        }
        if let Some(news) = session.tick() { say(&news) }
        let span = looked.elapsed().as_secs_f64();
        if span < 1.0 { continue }
        let total = used();
        if let Some(s) = session.shared() {
            let f = |a: &std::sync::atomic::AtomicU32| f32::from_bits(a.load(Relaxed));
            let fresh = |a: &std::sync::atomic::AtomicU32| f32::from_bits(a.swap(0, Relaxed));
            say(&format!("stats frames={} dry={} lost={} delay={:.1} busiest={:.2} cpu={:.2} in={:.4} out={:.4}",
                s.frames.load(Relaxed), s.dry.load(Relaxed), s.lost.load(Relaxed), f(&s.delay_ms), fresh(&s.busiest_ms),
                (total - cpu) / span * 100.0, fresh(&s.in_peak), fresh(&s.out_peak)));
        }
        (looked, cpu) = (Instant::now(), total);
    }
}

/// Runs a recording (raw 32-bit float, mono, 48 kHz) from standard input through a sound, exactly as the mic would go
/// through it, and writes it to standard output. What comes out lines up with what went in.
fn process(sound: &str) -> Result<(), String> {
    let settings = Settings::parse(sound)?;
    let mut bytes = Vec::new();
    // Ten minutes at most; the app never sends more than a few seconds.
    std::io::stdin().lock().take(600 * RATE as u64 * 4).read_to_end(&mut bytes).map_err(|e| e.to_string())?;
    let x: Vec<f32> = bytes.chunks_exact(4).map(|b| f32::from_le_bytes([b[0], b[1], b[2], b[3]])).collect();
    let mut chain = Chain::new(settings);
    let late = chain.latency();
    let mut out = Vec::with_capacity(bytes.len() + (late + FRAME) * 4);
    let mut at = 0;
    while at < x.len() + late {
        let mut f: [f32; FRAME] = std::array::from_fn(|i| x.get(at + i).copied().unwrap_or(0.0));
        chain.process(&mut f);
        f.iter().for_each(|s| out.extend(s.to_le_bytes()));
        at += FRAME;
    }
    let mut to = std::io::stdout().lock();
    to.write_all(&out[late * 4..(late + x.len()) * 4]).and_then(|_| to.flush()).map_err(|e| e.to_string())
}

/// How long one 10 ms frame takes on this PC.
fn bench(sound: &str) -> Result<(), String> {
    let mut chain = Chain::new(Settings::parse(sound)?);
    let (mut seed, frames) = (1u32, 3000);
    let mut times = Vec::with_capacity(frames);
    for f in 0..frames {
        let mut x: [f32; FRAME] = std::array::from_fn(|i| {
            seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
            let t = (f * FRAME + i) as f32 / RATE as f32;
            ((t * 160.0 * std::f32::consts::TAU).sin() * 0.2 + ((seed >> 8) as f32 / (1 << 24) as f32 - 0.5) * 0.02) * (t * 9.0).sin()
        });
        let start = Instant::now();
        chain.process(&mut x);
        times.push(start.elapsed().as_secs_f64() * 1000.0);
    }
    times.sort_by(f64::total_cmp);
    say(&format!("bench typical={:.3} worst={:.3} core={:.2}%", times[frames / 2], times[frames - 1], times.iter().sum::<f64>() / frames as f64 * 10.0));
    Ok(())
}
