//! HYD-L03: HR/2 measurement, sensor health, deduplication, and bounded chunked scan stream (`no_std`).
//! Mirrors `Hydronom.Contracts.HydroLinkMeasurementV2` byte-for-byte.

use crate::handshake::FIXED_ID_LEN;
use crate::wire::{crc16, FrameStatus};

pub const MEASUREMENT_PAYLOAD_LEN: usize = 104;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum MeasurementKind {
    Imu = 1,
    Gnss = 2,
    Depth = 3,
    Dvl = 4,
    ScanChunk = 5,
    Battery = 6,
}

impl MeasurementKind {
    pub const fn parse(v: u8) -> Option<Self> {
        match v {
            1 => Some(Self::Imu),
            2 => Some(Self::Gnss),
            3 => Some(Self::Depth),
            4 => Some(Self::Dvl),
            5 => Some(Self::ScanChunk),
            6 => Some(Self::Battery),
            _ => None,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum MeasurementUnit {
    Meters = 1,
    MetersPerSecond = 2,
    RadiansPerSecond = 3,
    MetersPerSecondSquared = 4,
    Radians = 5,
    Pascals = 6,
    Volts = 7,
}

impl MeasurementUnit {
    pub const fn parse(v: u8) -> Option<Self> {
        match v {
            1 => Some(Self::Meters),
            2 => Some(Self::MetersPerSecond),
            3 => Some(Self::RadiansPerSecond),
            4 => Some(Self::MetersPerSecondSquared),
            5 => Some(Self::Radians),
            6 => Some(Self::Pascals),
            7 => Some(Self::Volts),
            _ => None,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum SensorOperationalHealth {
    OnlineFresh = 0,
    OnlineStale = 1,
    Degraded = 2,
    Faulted = 3,
    Offline = 4,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum IngestionStatus {
    Accepted,
    RejectedInvalidPayload,
    RejectedDuplicateOrStaleId,
    RejectedCaptureCounterRegressed,
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct MeasurementSample {
    pub sensor_id: [u8; FIXED_ID_LEN],
    pub measurement_id: u64,
    pub kind: MeasurementKind,
    pub unit: MeasurementUnit,
    pub source_domain: u8,
    pub mount_revision: u32,
    pub local_capture_counter_us: u64,
    pub converted_utc_ticks: i64,
    pub values: [f64; 3],
    pub uncertainty_std: [f64; 3],
    pub quality_0_100: u8,
}

fn valid_id(id: &[u8; FIXED_ID_LEN]) -> bool {
    let mut seen_zero = false;
    let mut len = 0usize;
    let mut i = 0;
    while i < FIXED_ID_LEN {
        if id[i] == 0 {
            seen_zero = true;
        } else {
            if seen_zero {
                return false;
            }
            len += 1;
        }
        i += 1;
    }
    len > 0
}

impl MeasurementSample {
    pub fn is_valid(&self) -> bool {
        if !valid_id(&self.sensor_id)
            || self.measurement_id == 0
            || self.source_domain == 0
            || self.source_domain > 4
            || self.quality_0_100 > 100
        {
            return false;
        }
        let mut i = 0;
        while i < 3 {
            if !self.values[i].is_finite()
                || !self.uncertainty_std[i].is_finite()
                || self.uncertainty_std[i] < 0.0
            {
                return false;
            }
            i += 1;
        }
        true
    }

    pub fn encode_payload(&self, out: &mut [u8]) -> Result<usize, FrameStatus> {
        if !self.is_valid() || out.len() < MEASUREMENT_PAYLOAD_LEN {
            return Err(FrameStatus::InvalidPayload);
        }
        out[..MEASUREMENT_PAYLOAD_LEN].fill(0);
        out[0..16].copy_from_slice(&self.sensor_id);
        out[16..24].copy_from_slice(&self.measurement_id.to_le_bytes());
        out[24] = self.kind as u8;
        out[25] = self.unit as u8;
        out[26] = self.source_domain;
        out[27] = self.quality_0_100;
        out[28..32].copy_from_slice(&self.mount_revision.to_le_bytes());
        out[32..40].copy_from_slice(&self.local_capture_counter_us.to_le_bytes());
        out[40..48].copy_from_slice(&self.converted_utc_ticks.to_le_bytes());
        out[48..56].copy_from_slice(&self.values[0].to_le_bytes());
        out[56..64].copy_from_slice(&self.values[1].to_le_bytes());
        out[64..72].copy_from_slice(&self.values[2].to_le_bytes());
        out[72..80].copy_from_slice(&self.uncertainty_std[0].to_le_bytes());
        out[80..88].copy_from_slice(&self.uncertainty_std[1].to_le_bytes());
        out[88..96].copy_from_slice(&self.uncertainty_std[2].to_le_bytes());
        Ok(MEASUREMENT_PAYLOAD_LEN)
    }

    pub fn decode_payload(payload: &[u8]) -> Result<Self, FrameStatus> {
        if payload.len() != MEASUREMENT_PAYLOAD_LEN {
            return Err(FrameStatus::InvalidPayload);
        }
        let mut sensor_id = [0u8; FIXED_ID_LEN];
        sensor_id.copy_from_slice(&payload[0..16]);
        let kind = MeasurementKind::parse(payload[24]).ok_or(FrameStatus::InvalidPayload)?;
        let unit = MeasurementUnit::parse(payload[25]).ok_or(FrameStatus::InvalidPayload)?;

        let sample = Self {
            sensor_id,
            measurement_id: u64::from_le_bytes([
                payload[16], payload[17], payload[18], payload[19],
                payload[20], payload[21], payload[22], payload[23],
            ]),
            kind,
            unit,
            source_domain: payload[26],
            quality_0_100: payload[27],
            mount_revision: u32::from_le_bytes([payload[28], payload[29], payload[30], payload[31]]),
            local_capture_counter_us: u64::from_le_bytes([
                payload[32], payload[33], payload[34], payload[35],
                payload[36], payload[37], payload[38], payload[39],
            ]),
            converted_utc_ticks: i64::from_le_bytes([
                payload[40], payload[41], payload[42], payload[43],
                payload[44], payload[45], payload[46], payload[47],
            ]),
            values: [
                f64::from_le_bytes([payload[48], payload[49], payload[50], payload[51], payload[52], payload[53], payload[54], payload[55]]),
                f64::from_le_bytes([payload[56], payload[57], payload[58], payload[59], payload[60], payload[61], payload[62], payload[63]]),
                f64::from_le_bytes([payload[64], payload[65], payload[66], payload[67], payload[68], payload[69], payload[70], payload[71]]),
            ],
            uncertainty_std: [
                f64::from_le_bytes([payload[72], payload[73], payload[74], payload[75], payload[76], payload[77], payload[78], payload[79]]),
                f64::from_le_bytes([payload[80], payload[81], payload[82], payload[83], payload[84], payload[85], payload[86], payload[87]]),
                f64::from_le_bytes([payload[88], payload[89], payload[90], payload[91], payload[92], payload[93], payload[94], payload[95]]),
            ],
        };
        if !sample.is_valid() {
            return Err(FrameStatus::InvalidPayload);
        }
        Ok(sample)
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct SensorHealthStatus {
    pub is_online: bool,
    pub is_measurement_fresh: bool,
    pub operational_health: SensorOperationalHealth,
    pub measurement_age_us: u64,
}

/// Explicitly distinguishes "sensor online" from "measurement fresh".
pub const fn evaluate_sensor_health(
    is_online: bool,
    now_capture_us: u64,
    last_valid_capture_us: Option<u64>,
    max_fresh_age_us: u64,
    fault_flags: u32,
) -> SensorHealthStatus {
    if !is_online {
        return SensorHealthStatus {
            is_online: false,
            is_measurement_fresh: false,
            operational_health: SensorOperationalHealth::Offline,
            measurement_age_us: u64::MAX,
        };
    }
    if fault_flags != 0 {
        return SensorHealthStatus {
            is_online: true,
            is_measurement_fresh: false,
            operational_health: SensorOperationalHealth::Faulted,
            measurement_age_us: u64::MAX,
        };
    }
    match last_valid_capture_us {
        Some(last) if now_capture_us >= last => {
            let age = now_capture_us - last;
            let fresh = age <= max_fresh_age_us;
            SensorHealthStatus {
                is_online: true,
                is_measurement_fresh: fresh,
                operational_health: if fresh {
                    SensorOperationalHealth::OnlineFresh
                } else {
                    SensorOperationalHealth::OnlineStale
                },
                measurement_age_us: age,
            }
        }
        _ => SensorHealthStatus {
            is_online: true,
            is_measurement_fresh: false,
            operational_health: SensorOperationalHealth::OnlineStale,
            measurement_age_us: u64::MAX,
        },
    }
}

/// Single-sensor fixed-memory deduplicator for `no_std`.
pub struct SensorDeduplicator {
    last_measurement_id: Option<u64>,
    last_capture_us: Option<u64>,
}

impl SensorDeduplicator {
    pub const fn new() -> Self {
        Self {
            last_measurement_id: None,
            last_capture_us: None,
        }
    }

    pub fn try_admit(&mut self, sample: &MeasurementSample) -> IngestionStatus {
        if !sample.is_valid() {
            return IngestionStatus::RejectedInvalidPayload;
        }
        if let Some(prev_id) = self.last_measurement_id {
            if sample.measurement_id <= prev_id {
                return IngestionStatus::RejectedDuplicateOrStaleId;
            }
        }
        if let Some(prev_ts) = self.last_capture_us {
            if sample.local_capture_counter_us < prev_ts {
                return IngestionStatus::RejectedCaptureCounterRegressed;
            }
        }
        self.last_measurement_id = Some(sample.measurement_id);
        self.last_capture_us = Some(sample.local_capture_counter_us);
        IngestionStatus::Accepted
    }
}

/// Bounded zero-allocation scan chunk reassembler (`no_std`, up to 16 chunks of <= 64 bytes each).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ScanAssemblyStatus {
    Incomplete,
    Complete(usize),
    RejectedInvalidChunk,
    RejectedDuplicateChunk,
    RejectedMetadataMismatch,
    RejectedCrcMismatch,
}

pub struct BoundedScanAssembler<const MAX_CHUNKS: usize, const CHUNK_CAP: usize> {
    active_scan_id: u64,
    expected_chunks: u16,
    mount_revision: u32,
    expected_crc: u16,
    received_mask: u32,
    chunk_lens: [usize; MAX_CHUNKS],
    buffers: [[u8; CHUNK_CAP]; MAX_CHUNKS],
}

impl<const MAX_CHUNKS: usize, const CHUNK_CAP: usize> BoundedScanAssembler<MAX_CHUNKS, CHUNK_CAP> {
    pub const fn new() -> Self {
        Self {
            active_scan_id: 0,
            expected_chunks: 0,
            mount_revision: 0,
            expected_crc: 0,
            received_mask: 0,
            chunk_lens: [0; MAX_CHUNKS],
            buffers: [[0; CHUNK_CAP]; MAX_CHUNKS],
        }
    }

    pub fn ingest_chunk(
        &mut self,
        scan_id: u64,
        chunk_index: u16,
        total_chunks: u16,
        mount_revision: u32,
        expected_crc: u16,
        data: &[u8],
        out_complete: &mut [u8],
    ) -> ScanAssemblyStatus {
        let total = total_chunks as usize;
        let idx = chunk_index as usize;
        if scan_id == 0
            || total == 0
            || total > MAX_CHUNKS
            || total > 32
            || idx >= total
            || data.is_empty()
            || data.len() > CHUNK_CAP
        {
            return ScanAssemblyStatus::RejectedInvalidChunk;
        }

        if self.active_scan_id == 0 || scan_id > self.active_scan_id {
            self.active_scan_id = scan_id;
            self.expected_chunks = total_chunks;
            self.mount_revision = mount_revision;
            self.expected_crc = expected_crc;
            self.received_mask = 0;
        } else if scan_id < self.active_scan_id
            || total_chunks != self.expected_chunks
            || mount_revision != self.mount_revision
            || expected_crc != self.expected_crc
        {
            return ScanAssemblyStatus::RejectedMetadataMismatch;
        }

        let bit = 1u32 << idx;
        if (self.received_mask & bit) != 0 {
            return ScanAssemblyStatus::RejectedDuplicateChunk;
        }

        self.buffers[idx][..data.len()].copy_from_slice(data);
        self.chunk_lens[idx] = data.len();
        self.received_mask |= bit;

        let complete_mask = if total == 32 { u32::MAX } else { (1u32 << total) - 1 };
        if self.received_mask != complete_mask {
            return ScanAssemblyStatus::Incomplete;
        }

        let mut total_bytes = 0usize;
        let mut i = 0;
        while i < total {
            total_bytes += self.chunk_lens[i];
            i += 1;
        }
        if out_complete.len() < total_bytes {
            self.active_scan_id = 0;
            return ScanAssemblyStatus::RejectedInvalidChunk;
        }

        let mut offset = 0usize;
        let mut j = 0;
        while j < total {
            let len = self.chunk_lens[j];
            out_complete[offset..offset + len].copy_from_slice(&self.buffers[j][..len]);
            offset += len;
            j += 1;
        }

        let expected = self.expected_crc;
        self.active_scan_id = 0;
        self.received_mask = 0;

        if crc16(&out_complete[..total_bytes]) != expected {
            return ScanAssemblyStatus::RejectedCrcMismatch;
        }

        ScanAssemblyStatus::Complete(total_bytes)
    }
}
