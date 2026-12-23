//! MintMic's sound engine: real mic -> voice stages -> virtual mic.
//!
//! `chain` is the sound itself and knows nothing about Windows. `drift` keeps two devices with
//! different clocks in step. `stream` is the audio thread, `session` opens and reopens devices around it.
//!
//! Rules for the audio thread: no allocation, no locks, no files, no waiting for anything but audio.

pub mod chain;
pub mod deep;
pub mod drift;
pub mod mailbox;
pub mod session;
pub mod stream;
