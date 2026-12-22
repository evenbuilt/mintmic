//! The smallest possible VST 2 effect, written from the published binary layout: one input, one output,
//! settings in one block, no window. Equalizer APO loads it into the Windows audio service, so nothing
//! here may ever crash: every call is guarded, and a failure passes the sound through unchanged.

use crate::{dsp::Voice, params::Params, params::CHUNK_LEN};
use std::ffi::c_void;
use std::panic::{catch_unwind, AssertUnwindSafe};

#[repr(C)]
pub struct Effect {
    magic: i32,
    dispatcher: extern "C" fn(*mut Effect, i32, i32, isize, *mut c_void, f32) -> isize,
    process: extern "C" fn(*mut Effect, *const *const f32, *const *mut f32, i32),
    set_parameter: extern "C" fn(*mut Effect, i32, f32),
    get_parameter: extern "C" fn(*mut Effect, i32) -> f32,
    programs: i32,
    params: i32,
    inputs: i32,
    outputs: i32,
    flags: i32,
    reserved1: isize,
    reserved2: isize,
    initial_delay: i32,
    real_qualities: i32,
    off_qualities: i32,
    io_ratio: f32,
    object: *mut c_void,
    user: *mut c_void,
    unique_id: i32,
    version: i32,
    process_replacing: extern "C" fn(*mut Effect, *const *const f32, *const *mut f32, i32),
    process_double: Option<extern "C" fn(*mut Effect, *const *const f64, *const *mut f64, i32)>,
    future: [u8; 56],
}

struct Plugin {
    voice: Voice,
    /// Handed to the host by "get chunk"; must stay alive until the next call.
    chunk: [u8; CHUNK_LEN],
}

const CLOSE: i32 = 1;
const PROGRAM_NAME: i32 = 5;
const SET_SAMPLE_RATE: i32 = 10;
const MAINS_CHANGED: i32 = 12;
const GET_CHUNK: i32 = 23;
const SET_CHUNK: i32 = 24;
const EFFECT_NAME: i32 = 45;
const VENDOR: i32 = 47;
const PRODUCT: i32 = 48;
const VENDOR_VERSION: i32 = 49;
const VST_VERSION: i32 = 58;

const CAN_REPLACE: i32 = 1 << 4;
const HAS_CHUNKS: i32 = 1 << 5;

const fn id(s: &[u8; 4]) -> i32 {
    i32::from_be_bytes(*s)
}

/// SAFETY: `ptr` must hold at least 24 bytes, the shortest name buffer in VST 2.
unsafe fn write_name(ptr: *mut c_void, name: &[u8]) -> isize {
    if ptr.is_null() {
        return 0;
    }
    std::ptr::copy_nonoverlapping(name.as_ptr(), ptr as *mut u8, name.len());
    *(ptr as *mut u8).add(name.len()) = 0;
    1
}

extern "C" fn dispatcher(e: *mut Effect, op: i32, _index: i32, value: isize, ptr: *mut c_void, opt: f32) -> isize {
    if e.is_null() {
        return 0;
    }
    catch_unwind(AssertUnwindSafe(|| unsafe {
        let object = (*e).object as *mut Plugin;
        if object.is_null() {
            return 0;
        }
        if op == CLOSE {
            (*e).object = std::ptr::null_mut();
            drop(Box::from_raw(object));
            drop(Box::from_raw(e));
            return 1;
        }
        let plugin = &mut *object;
        match op {
            SET_SAMPLE_RATE => {
                plugin.voice = Voice::new(opt, plugin.voice.params());
                (*e).initial_delay = plugin.voice.latency() as i32;
            }
            // Switched on: start fresh, with nothing left over from before.
            MAINS_CHANGED if value != 0 => plugin.voice = Voice::new(plugin.voice.sample_rate(), plugin.voice.params()),
            GET_CHUNK if !ptr.is_null() => {
                plugin.chunk = plugin.voice.params().to_chunk();
                *(ptr as *mut *const u8) = plugin.chunk.as_ptr();
                return CHUNK_LEN as isize;
            }
            SET_CHUNK if !ptr.is_null() && value == CHUNK_LEN as isize => {
                if let Some(p) = Params::from_chunk(std::slice::from_raw_parts(ptr as *const u8, CHUNK_LEN)) {
                    plugin.voice.set(p);
                    (*e).initial_delay = plugin.voice.latency() as i32;
                    return 1;
                }
            }
            PROGRAM_NAME | EFFECT_NAME | PRODUCT => return write_name(ptr, b"MintMic Voice"),
            VENDOR => return write_name(ptr, b"MintMic"),
            VENDOR_VERSION => return 1000,
            VST_VERSION => return 2400,
            _ => {}
        }
        0
    }))
    .unwrap_or(0)
}

extern "C" fn process_replacing(e: *mut Effect, inputs: *const *const f32, outputs: *const *mut f32, frames: i32) {
    if e.is_null() || inputs.is_null() || outputs.is_null() || frames <= 0 {
        return;
    }
    unsafe {
        let (input, output) = (*inputs, *outputs);
        if input.is_null() || output.is_null() {
            return;
        }
        let object = (*e).object as *mut Plugin;
        // One sample at a time through raw pointers: the host may pass the same buffer for both.
        let ok = !object.is_null()
            && catch_unwind(AssertUnwindSafe(|| {
                let voice = &mut (*object).voice;
                for i in 0..frames as usize {
                    *output.add(i) = voice.next(*input.add(i));
                }
            }))
            .is_ok();
        if !ok && input != output as *const f32 {
            std::ptr::copy(input, output, frames as usize);
        }
    }
}

extern "C" fn set_parameter(_: *mut Effect, _: i32, _: f32) {}

extern "C" fn get_parameter(_: *mut Effect, _: i32) -> f32 {
    0.0
}

/// Where a VST 2 host starts.
#[no_mangle]
#[allow(non_snake_case)]
pub extern "C" fn VSTPluginMain(_host: *const c_void) -> *mut Effect {
    catch_unwind(|| {
        let plugin = Box::new(Plugin { voice: Voice::new(48000.0, Params::default()), chunk: [0; CHUNK_LEN] });
        Box::into_raw(Box::new(Effect {
            magic: id(b"VstP"),
            dispatcher,
            process: process_replacing,
            set_parameter,
            get_parameter,
            programs: 1,
            params: 0,
            inputs: 1,
            outputs: 1,
            flags: CAN_REPLACE | HAS_CHUNKS,
            reserved1: 0,
            reserved2: 0,
            initial_delay: 0,
            real_qualities: 0,
            off_qualities: 0,
            io_ratio: 1.0,
            object: Box::into_raw(plugin) as *mut c_void,
            user: std::ptr::null_mut(),
            unique_id: id(b"MMvc"),
            version: 1000,
            process_replacing,
            process_double: None,
            future: [0; 56],
        }))
    })
    .unwrap_or(std::ptr::null_mut())
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Everything a host does, through the same pointers it uses.
    #[test]
    fn works_the_way_a_host_drives_it() {
        assert_eq!(std::mem::size_of::<Effect>(), 192); // the 64-bit layout hosts expect
        let e = VSTPluginMain(std::ptr::null());
        unsafe {
            let call = |op, value, ptr, opt| ((*e).dispatcher)(e, op, 0, value, ptr, opt);
            assert_eq!((*e).magic, 0x56737450);
            call(SET_SAMPLE_RATE, 0, std::ptr::null_mut(), 48000.0);
            let mut chunk = Params { volume_db: 6.0, limit_on: true, ..Params::default() }.to_chunk();
            assert_eq!(call(SET_CHUNK, CHUNK_LEN as isize, chunk.as_mut_ptr() as *mut c_void, 0.0), 1);
            assert_eq!(call(SET_CHUNK, 7, chunk.as_mut_ptr() as *mut c_void, 0.0), 0);
            call(MAINS_CHANGED, 1, std::ptr::null_mut(), 0.0);

            let mut back: *const u8 = std::ptr::null();
            assert_eq!(call(GET_CHUNK, 0, &mut back as *mut _ as *mut c_void, 0.0), CHUNK_LEN as isize);
            assert_eq!(std::slice::from_raw_parts(back, CHUNK_LEN), &chunk);

            // Same buffer for input and output, as Equalizer APO may do.
            let mut x = vec![0.1f32; 480];
            let input = x.as_ptr();
            let output = x.as_mut_ptr();
            ((*e).process_replacing)(e, &input, &output, 480);
            assert!((x[479] - 0.19953).abs() < 1e-3);
            ((*e).process_replacing)(e, std::ptr::null(), &output, 480);
            assert_eq!(call(999, 0, std::ptr::null_mut(), 0.0), 0);
            assert_eq!(call(CLOSE, 0, std::ptr::null_mut(), 0.0), 1);
        }
    }
}
