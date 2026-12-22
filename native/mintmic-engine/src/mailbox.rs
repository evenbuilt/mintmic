//! Hands the newest value to the audio thread without locks, and brings old ones back to be freed elsewhere.

use std::ptr::null_mut;
use std::sync::atomic::{AtomicPtr, Ordering::AcqRel};

pub struct Mailbox<T> {
    new: AtomicPtr<T>,
    used: AtomicPtr<T>,
}

impl<T> Default for Mailbox<T> {
    fn default() -> Self {
        Mailbox { new: AtomicPtr::new(null_mut()), used: AtomicPtr::new(null_mut()) }
    }
}

fn free<T>(p: *mut T) {
    if !p.is_null() {
        // SAFETY: every pointer in a mailbox came from Box::into_raw, and swapping it out made it ours alone.
        drop(unsafe { Box::from_raw(p) });
    }
}

impl<T: Copy> Mailbox<T> {
    /// Replaces whatever hasn't been picked up yet. Not for the audio thread.
    pub fn post(&self, value: T) {
        free(self.used.swap(null_mut(), AcqRel));
        free(self.new.swap(Box::into_raw(Box::new(value)), AcqRel));
    }

    /// The newest value, once. Never allocates or frees. One taker only.
    pub fn take(&self) -> Option<T> {
        let p = self.new.swap(null_mut(), AcqRel);
        if p.is_null() {
            return None;
        }
        // SAFETY: as in `free`; it's only read here.
        let value = unsafe { *p };
        // If a post slipped in between two takes there's still one here. Losing a few hundred bytes, very rarely,
        // beats freeing memory on the audio thread.
        let _lost = self.used.swap(p, AcqRel);
        Some(value)
    }
}

impl<T> Drop for Mailbox<T> {
    fn drop(&mut self) {
        free(self.new.swap(null_mut(), AcqRel));
        free(self.used.swap(null_mut(), AcqRel));
    }
}
