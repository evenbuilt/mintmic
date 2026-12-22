//! The audio thread: waits for the mic, runs the chain, writes to the virtual mic. Nothing else happens on it.

use crate::chain::{Chain, Settings, FRAME, RATE};
use crate::drift::{Resampler, Steering};
use crate::mailbox::Mailbox;
use std::sync::atomic::{AtomicBool, AtomicU32, AtomicU64, Ordering::Relaxed};
use windows::core::{w, Error, Result, HSTRING};
use windows::Win32::Foundation::{CloseHandle, HANDLE, WAIT_EVENT, WAIT_FAILED, WAIT_OBJECT_0};
use windows::Win32::Media::Audio::*;
use windows::Win32::Media::KernelStreaming::WAVE_FORMAT_EXTENSIBLE;
use windows::Win32::Media::Multimedia::KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;
use windows::Win32::System::Com::{CoCreateInstance, CoInitializeEx, CoTaskMemFree, CoUninitialize, CLSCTX_ALL, COINIT_MULTITHREADED};
use windows::Win32::System::Performance::{QueryPerformanceCounter, QueryPerformanceFrequency};
use windows::Win32::System::Threading::{
    AvRevertMmThreadCharacteristics, AvSetMmThreadCharacteristicsW, CreateEventW, WaitForMultipleObjects,
};

/// What the audio thread shares with the rest. Numbers only, all lock-free.
#[derive(Default)]
pub struct Shared {
    pub settings: Mailbox<Settings>,
    pub stop: AtomicBool,
    pub running: AtomicBool,
    /// Runs everything but writes silence, for testing on a real device.
    pub quiet: AtomicBool,
    pub mic_rate: AtomicU32,
    pub mic_channels: AtomicU32,
    pub out_rate: AtomicU32,
    pub frames: AtomicU64,
    /// Times the virtual mic had to wait for us, and times Windows lost mic sound before we got it.
    pub dry: AtomicU32,
    pub lost: AtomicU32,
    /// f32 bits: delay we add in ms, longest time spent on one frame in ms, and peaks since the last look.
    pub delay_ms: AtomicU32,
    pub busiest_ms: AtomicU32,
    pub in_peak: AtomicU32,
    pub out_peak: AtomicU32,
}

fn raise(a: &AtomicU32, v: f32) {
    // Only this thread raises it; a reader resetting it at the same moment costs one reading.
    if v > f32::from_bits(a.load(Relaxed)) {
        a.store(v.to_bits(), Relaxed);
    }
}

/// Which of the two devices a problem is about.
#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Side { Mic, Output }

#[derive(Debug)]
pub enum Fault {
    Device(Side, Error),
    /// The device is there but no sound comes from it any more.
    Stalled,
}

trait At<T> { fn at(self, side: Side) -> std::result::Result<T, Fault>; }
impl<T> At<T> for Result<T> {
    fn at(self, side: Side) -> std::result::Result<T, Fault> { self.map_err(|e| Fault::Device(side, e)) }
}

struct Event(HANDLE);
impl Event {
    fn new() -> Result<Event> { Ok(Event(unsafe { CreateEventW(None, false, false, None)? })) }
}
impl Drop for Event {
    fn drop(&mut self) { let _ = unsafe { CloseHandle(self.0) }; }
}

struct Com;
impl Com {
    fn start() -> Result<Com> { unsafe { CoInitializeEx(None, COINIT_MULTITHREADED).ok()? }; Ok(Com) }
}
impl Drop for Com {
    fn drop(&mut self) { unsafe { CoUninitialize() } }
}

/// Asks Windows to treat this thread like the audio engine's own.
struct Realtime(Option<HANDLE>);
impl Realtime {
    fn start() -> Realtime {
        let mut task = 0;
        Realtime(unsafe { AvSetMmThreadCharacteristicsW(w!("Pro Audio"), &mut task) }.ok())
    }
}
impl Drop for Realtime {
    fn drop(&mut self) {
        if let Some(h) = self.0 { let _ = unsafe { AvRevertMmThreadCharacteristics(h) }; }
    }
}

struct Device { client: IAudioClient, event: Event, channels: usize, period: f64 }

impl Drop for Device {
    fn drop(&mut self) { let _ = unsafe { self.client.Stop() }; }
}

const MAX_CHANNELS: usize = 8;

/// Opens a device in shared mode at 48 kHz float, whatever it runs at itself. Returns its own rate too.
unsafe fn open(all: &IMMDeviceEnumerator, id: &str, buffer_ms: i64) -> Result<(Device, u32)> {
    let device = all.GetDevice(&HSTRING::from(id))?;
    let client: IAudioClient = device.Activate(CLSCTX_ALL, None)?;
    let mix = client.GetMixFormat()?;
    let own = std::ptr::read_unaligned(mix);
    let mut mask = 0;
    if own.wFormatTag == WAVE_FORMAT_EXTENSIBLE as u16 && own.cbSize >= 22 {
        mask = std::ptr::read_unaligned(mix as *const WAVEFORMATEXTENSIBLE).dwChannelMask;
    }
    CoTaskMemFree(Some(mix as *const _));

    let channels = own.nChannels.clamp(1, MAX_CHANNELS as u16);
    if channels != own.nChannels { mask = 0 }
    let align = channels * 4;
    let format = WAVEFORMATEXTENSIBLE {
        Format: WAVEFORMATEX {
            wFormatTag: WAVE_FORMAT_EXTENSIBLE as u16, nChannels: channels, nSamplesPerSec: RATE,
            nAvgBytesPerSec: RATE * align as u32, nBlockAlign: align, wBitsPerSample: 32, cbSize: 22,
        },
        Samples: WAVEFORMATEXTENSIBLE_0 { wValidBitsPerSample: 32 },
        dwChannelMask: mask,
        SubFormat: KSDATAFORMAT_SUBTYPE_IEEE_FLOAT,
    };
    client.Initialize(
        AUDCLNT_SHAREMODE_SHARED,
        AUDCLNT_STREAMFLAGS_EVENTCALLBACK | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,
        buffer_ms * 10_000, 0, &format as *const _ as *const WAVEFORMATEX, None,
    )?;
    let event = Event::new()?;
    client.SetEventHandle(event.0)?;
    let mut period = 0;
    client.GetDevicePeriod(Some(&mut period), None)?;
    Ok((Device { client, event, channels: channels as usize, period: period as f64 / 1e7 * RATE as f64 }, own.nSamplesPerSec))
}

/// Mixes channels to mono. Ones that are practically dead are left out so they don't halve the level, as is common
/// on audio interfaces with the mic on input 1. Channels come and go gradually.
struct Mono { energy: [f32; MAX_CHANNELS], weight: [f32; MAX_CHANNELS], fresh: bool }

impl Mono {
    fn new() -> Self { Mono { energy: [0.0; MAX_CHANNELS], weight: [0.0; MAX_CHANNELS], fresh: true } }

    fn mix(&mut self, x: &[f32], channels: usize, mut each: impl FnMut(f32)) {
        if channels == 1 {
            x.iter().for_each(|s| each(*s));
            return;
        }
        let frames = (x.len() / channels).max(1) as f32;
        let mut now = [0f32; MAX_CHANNELS];
        for f in x.chunks_exact(channels) {
            for (e, s) in now.iter_mut().zip(f) { *e += s * s / frames }
        }
        for (e, n) in self.energy.iter_mut().zip(now) {
            *e = if self.fresh { n } else { *e + (n - *e) * 0.02 };
        }
        let strongest = self.energy[..channels].iter().fold(0f32, |a, b| a.max(*b));
        let alive = |e: f32| e >= strongest * 0.01;
        let count = self.energy[..channels].iter().filter(|e| alive(**e)).count().max(1) as f32;
        let mut step = [0f32; MAX_CHANNELS];
        for c in 0..channels {
            let want = if alive(self.energy[c]) { 1.0 / count } else { 0.0 };
            if self.fresh { self.weight[c] = want } else { step[c] = (want - self.weight[c]) * 0.2 / frames }
        }
        self.fresh = strongest == 0.0;
        for f in x.chunks_exact(channels) {
            let mut sum = 0.0;
            for c in 0..channels {
                self.weight[c] += step[c];
                sum += f[c] * self.weight[c];
            }
            each(sum);
        }
    }
}

fn now() -> i64 {
    let mut t = 0;
    let _ = unsafe { QueryPerformanceCounter(&mut t) };
    t
}

fn peak(x: &[f32]) -> f32 { x.iter().fold(0.0, |a, b| a.max(b.abs())) }

/// How much can be waiting to be processed: far more than the capture buffer ever holds at once.
const INBOX: usize = FRAME * 24;
/// This long without a single packet means the device is gone, even if Windows doesn't say so.
const PATIENCE: u32 = 10;

/// Runs until asked to stop or a device goes away.
pub fn run(mic: &str, output: &str, first: Settings, shared: &Shared) -> std::result::Result<(), Fault> {
    let _com = Com::start().at(Side::Mic)?;
    unsafe {
        let all: IMMDeviceEnumerator = CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_ALL).at(Side::Mic)?;
        let (input, mic_rate) = open(&all, mic, 60).at(Side::Mic)?;
        let (out, out_rate) = open(&all, output, 120).at(Side::Output)?;
        let capture: IAudioCaptureClient = input.client.GetService().at(Side::Mic)?;
        let render: IAudioRenderClient = out.client.GetService().at(Side::Output)?;
        let room = out.client.GetBufferSize().at(Side::Output)?;

        // The devices are there. Everything that allocates happens now, before the first sound.
        let mut chain = Chain::new(first);
        Chain::warm_up();
        let mut resampler = Resampler::new();
        let mut steer = Steering::new();
        let mut mono = Mono::new();
        let mut inbox = vec![0f32; INBOX].into_boxed_slice();
        let mut waiting = 0;
        let mut played = [0f32; FRAME + 16];

        let mut frequency = 0;
        let _ = QueryPerformanceFrequency(&mut frequency);
        let per_tick = RATE as f64 / frequency as f64;

        shared.mic_rate.store(mic_rate, Relaxed);
        shared.mic_channels.store(input.channels as u32, Relaxed);
        shared.out_rate.store(out_rate, Relaxed);
        let _realtime = Realtime::start();
        let silence = |frames: u32| -> Result<()> {
            render.GetBuffer(frames)?;
            render.ReleaseBuffer(frames, AUDCLNT_BUFFERFLAGS_SILENT.0 as u32)
        };
        silence(out.period as u32).at(Side::Output)?;
        out.client.Start().at(Side::Output)?;
        input.client.Start().at(Side::Mic)?;
        shared.running.store(true, Relaxed);

        // The output first: it says when the queue was last emptied by one period.
        let events = [out.event.0, input.event.0];
        let (mut pulled, mut left, mut flowing, mut idle) = (now(), 0u32, false, 0);

        while !shared.stop.load(Relaxed) {
            match WaitForMultipleObjects(&events, false, 200) {
                WAIT_OBJECT_0 => {
                    pulled = now();
                    if flowing && (left as f64) < out.period - 1.0 {
                        shared.dry.fetch_add(1, Relaxed);
                        steer.ran_dry();
                        flowing = false;
                    }
                    left = out.client.GetCurrentPadding().at(Side::Output)?;
                    continue;
                }
                e if e == WAIT_EVENT(WAIT_OBJECT_0.0 + 1) => idle = 0,
                WAIT_FAILED => return Err(Fault::Device(Side::Mic, Error::from_thread())),
                _ => {
                    // Also notices a device that was removed while it was quiet.
                    input.client.GetCurrentPadding().at(Side::Mic)?;
                    out.client.GetCurrentPadding().at(Side::Output)?;
                    idle += 1;
                    if idle >= PATIENCE { return Err(Fault::Stalled) }
                    continue;
                }
            }
            let started = now();
            if let Some(s) = shared.settings.take() { chain.set(s) }

            while capture.GetNextPacketSize().at(Side::Mic)? > 0 {
                let (mut data, mut frames, mut flags) = (std::ptr::null_mut(), 0, 0);
                capture.GetBuffer(&mut data, &mut frames, &mut flags, None, None).at(Side::Mic)?;
                let n = (frames as usize).min(INBOX - waiting);
                if flags & AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY.0 as u32 != 0 && flowing || n < frames as usize {
                    shared.lost.fetch_add(1, Relaxed);
                }
                if flags & AUDCLNT_BUFFERFLAGS_SILENT.0 as u32 != 0 || data.is_null() {
                    inbox[waiting..waiting + n].fill(0.0);
                    waiting += n;
                } else {
                    let x = std::slice::from_raw_parts(data as *const f32, n * input.channels);
                    mono.mix(x, input.channels, |s| { inbox[waiting] = s; waiting += 1; });
                }
                capture.ReleaseBuffer(frames).at(Side::Mic)?;
            }
            if waiting < FRAME { continue }

            // The queue as if it drained evenly, plus what is about to go in beyond one frame.
            left = out.client.GetCurrentPadding().at(Side::Output)?;
            let since = ((now() - pulled) as f64 * per_tick).clamp(0.0, out.period * 1.5);
            let mut level = left as f64 - since + (waiting - FRAME) as f64;
            if !flowing || level > steer.target() + 0.030 * RATE as f64 {
                if level < steer.target() {
                    let fill = ((steer.target() - level) as u32).min(room - left);
                    silence(fill).at(Side::Output)?;
                    left += fill;
                } else if flowing {
                    // Far too much piled up, after the PC froze for a moment: skip ahead.
                    let skip = ((level - steer.target()) as usize / FRAME * FRAME).min(waiting - FRAME);
                    inbox.copy_within(skip..waiting, 0);
                    waiting -= skip;
                    shared.lost.fetch_add(1, Relaxed);
                }
                steer.settle();
                level = steer.target();
                flowing = true;
            }
            let speed = steer.speed(level);

            let whole = waiting / FRAME;
            for f in 0..whole {
                let mut x: [f32; FRAME] = inbox[f * FRAME..(f + 1) * FRAME].try_into().unwrap_or([0.0; FRAME]);
                raise(&shared.in_peak, peak(&x));
                chain.process(&mut x);
                raise(&shared.out_peak, peak(&x));
                let n = resampler.process(&x, speed, &mut played).min((room - left) as usize);
                if n == 0 { continue }
                let target = render.GetBuffer(n as u32).at(Side::Output)? as *mut f32;
                let to = std::slice::from_raw_parts_mut(target, n * out.channels);
                for (all, s) in to.chunks_exact_mut(out.channels).zip(&played) {
                    // Left and right get the voice; further channels stay silent.
                    for (c, o) in all.iter_mut().enumerate() { *o = if c < 2 { *s } else { 0.0 } }
                }
                let flags = if shared.quiet.load(Relaxed) { AUDCLNT_BUFFERFLAGS_SILENT.0 as u32 } else { 0 };
                render.ReleaseBuffer(n as u32, flags).at(Side::Output)?;
                left += n as u32;
            }
            inbox.copy_within(whole * FRAME..waiting, 0);
            waiting -= whole * FRAME;

            // From the moment the mic's packet was there: the stages, the queue, and the packet itself playing out.
            let delay = chain.latency() as f64 + Resampler::DELAY as f64 + steer.level() + FRAME as f64;
            shared.delay_ms.store((delay as f32 * 1000.0 / RATE as f32).to_bits(), Relaxed);
            shared.frames.fetch_add(whole as u64, Relaxed);
            raise(&shared.busiest_ms, ((now() - started) as f64 * per_tick / RATE as f64 * 1000.0) as f32);
        }
        Ok(())
    }
}
