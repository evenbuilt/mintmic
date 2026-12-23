//! Settings, as sent by the app. Every value is checked and clamped here, whatever the sender did.

/// Four bytes of name and version, then twenty-five little-endian f32 values.
pub const CHUNK_LEN: usize = 4 + COUNT * 4;
const MAGIC: &[u8; 4] = b"MMV2";
const COUNT: usize = 25;

/// What kind of voice the finish works on.
#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Style { Speech = 0, Singing = 1, Rap = 2 }

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Params {
    pub gate_on: bool,
    pub gate_threshold_db: f32,
    pub gate_release_ms: f32,
    pub deess_on: bool,
    /// 0 to 1: how far "s" sounds may be pulled down.
    pub deess_amount: f32,
    pub deess_hz: f32,
    pub comp_on: bool,
    pub comp_threshold_db: f32,
    pub comp_ratio: f32,
    pub comp_attack_ms: f32,
    pub comp_release_ms: f32,
    pub comp_makeup_db: f32,
    pub volume_db: f32,
    pub limit_on: bool,
    pub limit_ceiling_db: f32,
    pub echo_on: bool,
    /// 0 to 1: how far a room's tail may be pulled down.
    pub echo_amount: f32,
    pub finish_on: bool,
    /// 0 is natural, 1 is broadcast.
    pub finish_amount: f32,
    /// How loud a level voice is, as RMS.
    pub finish_target_db: f32,
    pub finish_style: Style,
    /// Vocal effects, 0 to 1. At 0 they're off.
    pub reverb: f32,
    pub delay: f32,
    pub delay_ms: f32,
    pub double: f32,
}

impl Default for Params {
    /// Does nothing at all, so a host that never sends settings changes nothing.
    fn default() -> Self {
        Params {
            gate_on: false,
            gate_threshold_db: -50.0,
            gate_release_ms: 200.0,
            deess_on: false,
            deess_amount: 0.5,
            deess_hz: 6500.0,
            comp_on: false,
            comp_threshold_db: -24.0,
            comp_ratio: 3.0,
            comp_attack_ms: 10.0,
            comp_release_ms: 150.0,
            comp_makeup_db: 0.0,
            volume_db: 0.0,
            limit_on: false,
            limit_ceiling_db: -1.0,
            echo_on: false,
            echo_amount: 0.5,
            finish_on: false,
            finish_amount: 0.5,
            finish_target_db: -20.0,
            finish_style: Style::Speech,
            reverb: 0.0,
            delay: 0.0,
            delay_ms: 300.0,
            double: 0.0,
        }
    }
}

impl Params {
    /// `None` if this isn't a settings block at all. Values out of range are pulled back into it.
    pub fn from_chunk(data: &[u8]) -> Option<Params> {
        if data.len() != CHUNK_LEN || &data[..4] != MAGIC {
            return None;
        }
        let mut v = [0f32; COUNT];
        for (i, b) in data[4..].chunks_exact(4).enumerate() {
            v[i] = f32::from_le_bytes([b[0], b[1], b[2], b[3]]);
        }
        let d = Params::default();
        let on = |x: f32| x > 0.5; // false for NaN
        let within = |x: f32, lo: f32, hi: f32, other: f32| if x.is_finite() { x.clamp(lo, hi) } else { other };
        Some(Params {
            gate_on: on(v[0]),
            gate_threshold_db: within(v[1], -80.0, -10.0, d.gate_threshold_db),
            gate_release_ms: within(v[2], 20.0, 2000.0, d.gate_release_ms),
            deess_on: on(v[3]),
            deess_amount: within(v[4], 0.0, 1.0, d.deess_amount),
            deess_hz: within(v[5], 3000.0, 12000.0, d.deess_hz),
            comp_on: on(v[6]),
            comp_threshold_db: within(v[7], -60.0, 0.0, d.comp_threshold_db),
            comp_ratio: within(v[8], 1.0, 20.0, d.comp_ratio),
            comp_attack_ms: within(v[9], 0.5, 200.0, d.comp_attack_ms),
            comp_release_ms: within(v[10], 10.0, 2000.0, d.comp_release_ms),
            comp_makeup_db: within(v[11], 0.0, 24.0, d.comp_makeup_db),
            volume_db: within(v[12], -40.0, 24.0, d.volume_db),
            limit_on: on(v[13]),
            limit_ceiling_db: within(v[14], -24.0, 0.0, d.limit_ceiling_db),
            echo_on: on(v[15]),
            echo_amount: within(v[16], 0.0, 1.0, d.echo_amount),
            finish_on: on(v[17]),
            finish_amount: within(v[18], 0.0, 1.0, d.finish_amount),
            finish_target_db: within(v[19], -40.0, -6.0, d.finish_target_db),
            finish_style: if v[20] == 1.0 { Style::Singing } else if v[20] == 2.0 { Style::Rap } else { Style::Speech },
            reverb: within(v[21], 0.0, 1.0, 0.0),
            delay: within(v[22], 0.0, 1.0, 0.0),
            delay_ms: within(v[23], 40.0, crate::studio::MAX_DELAY_MS, d.delay_ms),
            double: within(v[24], 0.0, 1.0, 0.0),
        })
    }

    pub fn to_chunk(&self) -> [u8; CHUNK_LEN] {
        let f = |b: bool| if b { 1.0 } else { 0.0 };
        let v: [f32; COUNT] = [
            f(self.gate_on), self.gate_threshold_db, self.gate_release_ms,
            f(self.deess_on), self.deess_amount, self.deess_hz,
            f(self.comp_on), self.comp_threshold_db, self.comp_ratio, self.comp_attack_ms,
            self.comp_release_ms, self.comp_makeup_db,
            self.volume_db,
            f(self.limit_on), self.limit_ceiling_db,
            f(self.echo_on), self.echo_amount,
            f(self.finish_on), self.finish_amount, self.finish_target_db, self.finish_style as u8 as f32,
            self.reverb, self.delay, self.delay_ms, self.double,
        ];
        let mut out = [0u8; CHUNK_LEN];
        out[..4].copy_from_slice(MAGIC);
        for (i, x) in v.iter().enumerate() {
            out[4 + i * 4..8 + i * 4].copy_from_slice(&x.to_le_bytes());
        }
        out
    }
}
