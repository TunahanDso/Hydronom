//! HYD-H04: Virtual device layer (`#![no_std]`, zero allocation).
//! Separates sensor capture timestamp from host/executor read timestamp, preserves per-channel
//! sequence numbers, calibration (scale + bias), and fault states.
//! Missing or faulted samples NEVER collapse into a fake zero reading.

use crate::handshake::FIXED_ID_LEN;
use crate::measurement::{MeasurementKind, MeasurementSample, MeasurementUnit};
use crate::portable::MeasurementSource;

pub const MAX_VIRTUAL_CHANNELS: usize = 8;
pub const VIRTUAL_QUEUE_CAP: usize = 32;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ChannelFault {
    None,
    Dropout,
    Stuck,
    OutOfRange,
    NonFinite,
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct ChannelCalibration {
    pub scale: [f64; 3],
    pub bias: [f64; 3],
    pub min_valid: [f64; 3],
    pub max_valid: [f64; 3],
}

impl ChannelCalibration {
    pub const fn identity(min_valid: f64, max_valid: f64) -> Self {
        Self {
            scale: [1.0; 3],
            bias: [0.0; 3],
            min_valid: [min_valid; 3],
            max_valid: [max_valid; 3],
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct CalibratedReading {
    pub channel_index: usize,
    pub sensor_id: [u8; FIXED_ID_LEN],
    pub sequence: u64,
    pub capture_time_us: u64,
    pub read_time_us: u64,
    pub age_us: u64,
    pub calibrated_values: [f64; 3],
    pub kind: MeasurementKind,
    pub unit: MeasurementUnit,
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub enum ChannelReadResult {
    Sample(CalibratedReading),
    Missing,
    Faulted(ChannelFault),
    ClockSkewInvalid,
}

#[derive(Debug, Clone, Copy)]
struct VirtualChannelState {
    configured: bool,
    sensor_id: [u8; FIXED_ID_LEN],
    kind: MeasurementKind,
    unit: MeasurementUnit,
    mount_revision: u32,
    calibration: ChannelCalibration,
    sequence: u64,
    fault: ChannelFault,
    has_sample: bool,
    last_capture_time_us: u64,
    last_raw_values: [f64; 3],
    last_calibrated_values: [f64; 3],
    last_uncertainty: [f64; 3],
    last_quality: u8,
}

impl VirtualChannelState {
    const fn empty() -> Self {
        Self {
            configured: false,
            sensor_id: [0u8; FIXED_ID_LEN],
            kind: MeasurementKind::Imu,
            unit: MeasurementUnit::MetersPerSecondSquared,
            mount_revision: 1,
            calibration: ChannelCalibration::identity(-1.0e9, 1.0e9),
            sequence: 0,
            fault: ChannelFault::None,
            has_sample: false,
            last_capture_time_us: 0,
            last_raw_values: [0.0; 3],
            last_calibrated_values: [0.0; 3],
            last_uncertainty: [0.0; 3],
            last_quality: 0,
        }
    }
}

/// Deterministic, fixed-capacity multi-rate virtual sensor bank.
pub struct VirtualDeviceBank {
    channels: [VirtualChannelState; MAX_VIRTUAL_CHANNELS],
    queue: [Option<MeasurementSample>; VIRTUAL_QUEUE_CAP],
    q_head: usize,
    q_len: usize,
    dropped_queue_samples: u64,
}

impl VirtualDeviceBank {
    pub const fn new() -> Self {
        Self {
            channels: [VirtualChannelState::empty(); MAX_VIRTUAL_CHANNELS],
            queue: [None; VIRTUAL_QUEUE_CAP],
            q_head: 0,
            q_len: 0,
            dropped_queue_samples: 0,
        }
    }

    pub const fn dropped_queue_samples(&self) -> u64 {
        self.dropped_queue_samples
    }

    pub fn configure_channel(
        &mut self,
        index: usize,
        sensor_id: [u8; FIXED_ID_LEN],
        kind: MeasurementKind,
        unit: MeasurementUnit,
        mount_revision: u32,
        calibration: ChannelCalibration,
    ) -> bool {
        if index >= MAX_VIRTUAL_CHANNELS {
            return false;
        }
        let ch = &mut self.channels[index];
        *ch = VirtualChannelState::empty();
        ch.configured = true;
        ch.sensor_id = sensor_id;
        ch.kind = kind;
        ch.unit = unit;
        ch.mount_revision = mount_revision;
        ch.calibration = calibration;
        true
    }

    pub fn set_channel_fault(&mut self, index: usize, fault: ChannelFault) -> bool {
        if index >= MAX_VIRTUAL_CHANNELS || !self.channels[index].configured {
            return false;
        }
        self.channels[index].fault = fault;
        true
    }

    /// Ingests a raw simulated sample captured at `capture_time_us` (separate from when it will be read).
    /// Returns the assigned monotonic per-channel sequence, or `None` if rejected/faulted.
    pub fn ingest_simulation_sample(
        &mut self,
        index: usize,
        capture_time_us: u64,
        raw_values: [f64; 3],
        uncertainty_std: [f64; 3],
        quality_0_100: u8,
    ) -> Result<u64, ChannelFault> {
        if index >= MAX_VIRTUAL_CHANNELS || !self.channels[index].configured {
            return Err(ChannelFault::Dropout);
        }
        let ch = &mut self.channels[index];

        // Non-finite check first
        for i in 0..3 {
            if !raw_values[i].is_finite() || !uncertainty_std[i].is_finite() || uncertainty_std[i] < 0.0 {
                ch.fault = ChannelFault::NonFinite;
                return Err(ChannelFault::NonFinite);
            }
        }
        if ch.fault == ChannelFault::Dropout {
            return Err(ChannelFault::Dropout);
        }
        // Reject regressed capture timestamp on the same channel
        if ch.has_sample && capture_time_us < ch.last_capture_time_us {
            return Err(ChannelFault::OutOfRange);
        }

        // If Stuck fault is active, preserve previous raw values instead of overwriting
        let effective_raw = if ch.fault == ChannelFault::Stuck && ch.has_sample {
            ch.last_raw_values
        } else {
            raw_values
        };

        let mut cal = [0.0f64; 3];
        for i in 0..3 {
            cal[i] = effective_raw[i] * ch.calibration.scale[i] + ch.calibration.bias[i];
            if cal[i] < ch.calibration.min_valid[i] || cal[i] > ch.calibration.max_valid[i] {
                ch.fault = ChannelFault::OutOfRange;
                return Err(ChannelFault::OutOfRange);
            }
        }

        ch.sequence = ch.sequence.saturating_add(1);
        ch.has_sample = true;
        ch.last_capture_time_us = capture_time_us;
        ch.last_raw_values = effective_raw;
        ch.last_calibrated_values = cal;
        ch.last_uncertainty = uncertainty_std;
        ch.last_quality = if quality_0_100 > 100 { 100 } else { quality_0_100 };

        let sample = MeasurementSample {
            sensor_id: ch.sensor_id,
            measurement_id: ch.sequence,
            kind: ch.kind,
            unit: ch.unit,
            source_domain: 2, // SimulationEstimated / Virtual
            mount_revision: ch.mount_revision,
            local_capture_counter_us: capture_time_us,
            converted_utc_ticks: 0,
            values: cal,
            uncertainty_std,
            quality_0_100: ch.last_quality,
        };

        let seq = ch.sequence;
        if self.q_len < VIRTUAL_QUEUE_CAP {
            let tail = (self.q_head + self.q_len) % VIRTUAL_QUEUE_CAP;
            self.queue[tail] = Some(sample);
            self.q_len += 1;
        } else {
            self.dropped_queue_samples = self.dropped_queue_samples.saturating_add(1);
        }
        Ok(seq)
    }

    /// Reads the latest sample from channel `index` at `read_time_us`.
    /// Missing or faulted channels NEVER return a fabricated zero reading!
    pub fn read_channel(&self, index: usize, read_time_us: u64) -> ChannelReadResult {
        if index >= MAX_VIRTUAL_CHANNELS || !self.channels[index].configured {
            return ChannelReadResult::Missing;
        }
        let ch = &self.channels[index];
        if ch.fault != ChannelFault::None {
            return ChannelReadResult::Faulted(ch.fault);
        }
        if !ch.has_sample {
            return ChannelReadResult::Missing;
        }
        if read_time_us < ch.last_capture_time_us {
            return ChannelReadResult::ClockSkewInvalid;
        }
        ChannelReadResult::Sample(CalibratedReading {
            channel_index: index,
            sensor_id: ch.sensor_id,
            sequence: ch.sequence,
            capture_time_us: ch.last_capture_time_us,
            read_time_us,
            age_us: read_time_us - ch.last_capture_time_us,
            calibrated_values: ch.last_calibrated_values,
            kind: ch.kind,
            unit: ch.unit,
        })
    }
}

impl MeasurementSource for VirtualDeviceBank {
    fn poll_measurement(&mut self) -> Option<MeasurementSample> {
        if self.q_len == 0 {
            return None;
        }
        let item = self.queue[self.q_head].take();
        self.q_head = (self.q_head + 1) % VIRTUAL_QUEUE_CAP;
        self.q_len -= 1;
        item
    }
}
