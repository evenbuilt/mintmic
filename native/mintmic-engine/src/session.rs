//! Keeps the audio thread going: opens the devices, and opens them again after they were unplugged, the PC slept,
//! or their format changed.

use crate::chain::Settings;
use crate::stream::{run, Fault, Shared, Side};
use std::sync::atomic::Ordering::Relaxed;
use std::sync::Arc;
use std::thread::JoinHandle;
use std::time::{Duration, Instant};

/// Why there's no sound right now, in words the app knows.
pub fn reason(f: &Fault) -> String {
    let (side, code) = match f {
        Fault::Stalled => return "mic stalled".into(),
        Fault::Device(side, e) => (side, e.code().0 as u32),
    };
    let side = if *side == Side::Mic { "mic" } else { "output" };
    match code {
        0x8889_0004 | 0x8007_0490 | 0x8889_0026 => format!("{side} gone"),
        0x8007_0005 => format!("{side} blocked"),
        0x8889_000A => format!("{side} busy"),
        c => format!("{side} failed {c:08X}"),
    }
}

struct Running { shared: Arc<Shared>, thread: JoinHandle<Result<(), Fault>>, told: bool }

#[derive(Default)]
pub struct Session {
    devices: Option<(String, String)>,
    settings: Settings,
    quiet: bool,
    running: Option<Running>,
    retry: Option<Instant>,
    /// Tries in a row that came to nothing.
    failed: u32,
    last: String,
}

/// Quick at first, for a device that is only changing its format. A mic that stays unplugged costs next to nothing.
fn pause(failed: u32) -> Duration { Duration::from_millis(300 << failed.min(3)) }

impl Session {
    pub fn open(&mut self, mic: &str, output: &str) {
        let devices = Some((mic.to_owned(), output.to_owned()));
        if self.devices == devices { return }
        self.stop();
        self.devices = devices;
        self.last.clear();
    }

    pub fn close(&mut self) {
        self.stop();
        self.devices = None;
        self.last.clear();
    }

    pub fn retry(&mut self) {
        self.failed = 0;
        self.retry = None;
    }

    pub fn sound(&mut self, s: Settings) {
        self.settings = s;
        if let Some(r) = &self.running { r.shared.settings.post(s) }
    }

    pub fn quiet(&mut self, on: bool) {
        self.quiet = on;
        if let Some(r) = &self.running { r.shared.quiet.store(on, Relaxed) }
    }

    pub fn shared(&self) -> Option<&Shared> { self.running.as_ref().filter(|r| r.told).map(|r| &*r.shared) }

    fn stop(&mut self) {
        if let Some(r) = self.running.take() {
            r.shared.stop.store(true, Relaxed);
            let _ = r.thread.join();
        }
        self.retry = None;
    }

    /// Call a few times a second. Returns what changed, if anything.
    pub fn tick(&mut self) -> Option<String> {
        if self.running.as_ref().is_some_and(|r| r.thread.is_finished()) {
            let r = self.running.take()?;
            self.retry = Some(Instant::now() + pause(self.failed));
            self.failed += 1;
            let why = match r.thread.join() {
                Ok(Err(f)) => reason(&f),
                _ => "mic stalled".into(),
            };
            return self.tell(format!("waiting {why}"));
        }
        if let Some(r) = &mut self.running {
            if r.told || !r.shared.running.load(Relaxed) { return None }
            r.told = true;
            self.failed = 0;
            let s = &r.shared;
            let text = format!("running {} {} {}", s.mic_rate.load(Relaxed), s.mic_channels.load(Relaxed), s.out_rate.load(Relaxed));
            return self.tell(text);
        }
        if self.retry.is_some_and(|t| t > Instant::now()) { return None }
        let (mic, output) = self.devices.clone()?;
        let shared = Arc::new(Shared::default());
        shared.quiet.store(self.quiet, Relaxed);
        let (theirs, settings) = (shared.clone(), self.settings);
        let thread = std::thread::Builder::new().name("audio".into()).stack_size(1 << 20)
            .spawn(move || run(&mic, &output, settings, &theirs)).ok()?;
        self.running = Some(Running { shared, thread, told: false });
        None
    }

    fn tell(&mut self, text: String) -> Option<String> {
        if text == self.last { return None }
        self.last.clone_from(&text);
        Some(text)
    }
}

impl Drop for Session {
    fn drop(&mut self) { self.stop() }
}
