//! HYD-L02: HR/2 capability & session handshake contract (`no_std`, zero allocation).
//! Mirrors `Hydronom.Contracts.HydroLinkSessionHelloV2` and `HydroLinkHandshakeV2` byte-for-byte.

use crate::wire::{crc16, FrameStatus};

pub const HR2_VERSION: u8 = 2;
pub const HR2_HEADER_LEN: usize = 10;
pub const HR2_MAX_PAYLOAD: usize = 1024;
pub const HR2_MAX_FRAME: usize = HR2_HEADER_LEN + HR2_MAX_PAYLOAD + 2;
pub const SESSION_HELLO_PAYLOAD_LEN: usize = 100;
pub const FIXED_ID_LEN: usize = 16;
pub const PROFILE_DIGEST_LEN: usize = 32;
pub const CURRENT_BOUNDARY_VERSION: u16 = 2;

pub const MODE_DIAGNOSTIC_ONLY: u32 = 1 << 0;
pub const MODE_REFERENCE_SIL: u32 = 1 << 1;
pub const MODE_INTEGRATED_SIL: u32 = 1 << 2;
pub const MODE_HIL: u32 = 1 << 3;
pub const MODE_FIELD: u32 = 1 << 4;

pub const FRAME_MAP: u32 = 1 << 0;
pub const FRAME_ODOM: u32 = 1 << 1;
pub const FRAME_BASE_LINK: u32 = 1 << 2;
pub const FRAME_SENSOR_LINK: u32 = 1 << 3;

pub const FEATURE_MOTION_TARGETS_V2: u32 = 1 << 0;
pub const FEATURE_PROFILE_DIGEST_BINDING: u32 = 1 << 1;
pub const FEATURE_MEASUREMENT_HEALTH_V2: u32 = 1 << 2;
pub const FEATURE_AUTHENTICATED_SESSION: u32 = 1 << 3;
pub const KNOWN_FEATURES_MASK: u32 =
    FEATURE_MOTION_TARGETS_V2
    | FEATURE_PROFILE_DIGEST_BINDING
    | FEATURE_MEASUREMENT_HEALTH_V2
    | FEATURE_AUTHENTICATED_SESSION;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum Hr2Kind {
    SessionHello = 0x10,
    SessionAck = 0x11,
    Measurement = 0x20,
    SensorHealth = 0x21,
    /// Feedback of the actuator electronics: channel count and a mask of the channels that work.
    ActuatorHealth = 0x22,
    MotionTarget = 0x30,
    MotionTargetAck = 0x31,
    AuthenticatedEnvelope = 0x40,
}

impl Hr2Kind {
    pub const fn parse(value: u8) -> Option<Self> {
        match value {
            0x10 => Some(Self::SessionHello),
            0x11 => Some(Self::SessionAck),
            0x20 => Some(Self::Measurement),
            0x21 => Some(Self::SensorHealth),
            0x22 => Some(Self::ActuatorHealth),
            0x30 => Some(Self::MotionTarget),
            0x31 => Some(Self::MotionTargetAck),
            0x40 => Some(Self::AuthenticatedEnvelope),
            _ => None,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Hr2Frame<'a> {
    pub kind: Hr2Kind,
    pub sequence: u32,
    pub payload: &'a [u8],
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct SessionHello {
    pub vehicle_id: [u8; FIXED_ID_LEN],
    pub executor_id: [u8; FIXED_ID_LEN],
    pub profile_digest: [u8; PROFILE_DIGEST_LEN],
    pub session_id: u64,
    pub session_epoch: u64,
    pub supported_modes: u32,
    pub supported_frames: u32,
    pub supported_features: u32,
    pub required_features: u32,
    pub boundary_version: u16,
    pub flags: u16,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum HandshakeStatus {
    Accepted = 0,
    RejectedVehicleMismatch = 1,
    RejectedStaleSession = 2,
    RejectedProfileDigestMismatch = 3,
    RejectedUnknownMandatoryFeature = 4,
    RejectedUnsupportedMandatoryFeature = 5,
    RejectedBoundaryVersionMismatch = 6,
    RejectedNoCommonMode = 7,
    RejectedNoCommonFrame = 8,
    RejectedInvalidIdentity = 9,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct HandshakeDecision {
    pub status: HandshakeStatus,
    pub accepted: bool,
    pub allows_motion_targets: bool,
    pub allows_actuation: bool,
    pub common_modes: u32,
    pub common_frames: u32,
    pub common_features: u32,
    pub accepted_session_id: u64,
    pub accepted_session_epoch: u64,
}

pub fn fixed_id_from_bytes(input: &[u8]) -> Option<[u8; FIXED_ID_LEN]> {
    if input.is_empty() || input.len() > FIXED_ID_LEN {
        return None;
    }
    let mut out = [0u8; FIXED_ID_LEN];
    let mut i = 0;
    while i < input.len() {
        if input[i] == 0 {
            return None;
        }
        out[i] = input[i];
        i += 1;
    }
    Some(out)
}

fn is_valid_fixed_id(slot: &[u8; FIXED_ID_LEN]) -> bool {
    let mut seen_zero = false;
    let mut non_zero_len = 0usize;
    let mut i = 0;
    while i < FIXED_ID_LEN {
        let b = slot[i];
        if b == 0 {
            seen_zero = true;
        } else {
            if seen_zero {
                return false;
            }
            non_zero_len += 1;
        }
        i += 1;
    }
    non_zero_len > 0
}

impl SessionHello {
    pub fn encode_payload(&self, out: &mut [u8]) -> Result<usize, FrameStatus> {
        if out.len() < SESSION_HELLO_PAYLOAD_LEN {
            return Err(FrameStatus::InvalidPayload);
        }
        if !is_valid_fixed_id(&self.vehicle_id) || !is_valid_fixed_id(&self.executor_id) {
            return Err(FrameStatus::InvalidPayload);
        }
        out[0..16].copy_from_slice(&self.vehicle_id);
        out[16..32].copy_from_slice(&self.executor_id);
        out[32..64].copy_from_slice(&self.profile_digest);
        out[64..72].copy_from_slice(&self.session_id.to_le_bytes());
        out[72..80].copy_from_slice(&self.session_epoch.to_le_bytes());
        out[80..84].copy_from_slice(&self.supported_modes.to_le_bytes());
        out[84..88].copy_from_slice(&self.supported_frames.to_le_bytes());
        out[88..92].copy_from_slice(&self.supported_features.to_le_bytes());
        out[92..96].copy_from_slice(&self.required_features.to_le_bytes());
        out[96..98].copy_from_slice(&self.boundary_version.to_le_bytes());
        out[98..100].copy_from_slice(&self.flags.to_le_bytes());
        Ok(SESSION_HELLO_PAYLOAD_LEN)
    }

    pub fn decode_payload(payload: &[u8]) -> Result<Self, FrameStatus> {
        if payload.len() != SESSION_HELLO_PAYLOAD_LEN {
            return Err(FrameStatus::InvalidPayload);
        }
        let mut vehicle_id = [0u8; FIXED_ID_LEN];
        let mut executor_id = [0u8; FIXED_ID_LEN];
        let mut profile_digest = [0u8; PROFILE_DIGEST_LEN];
        vehicle_id.copy_from_slice(&payload[0..16]);
        executor_id.copy_from_slice(&payload[16..32]);
        profile_digest.copy_from_slice(&payload[32..64]);
        if !is_valid_fixed_id(&vehicle_id) || !is_valid_fixed_id(&executor_id) {
            return Err(FrameStatus::InvalidPayload);
        }

        Ok(Self {
            vehicle_id,
            executor_id,
            profile_digest,
            session_id: u64::from_le_bytes([
                payload[64], payload[65], payload[66], payload[67],
                payload[68], payload[69], payload[70], payload[71],
            ]),
            session_epoch: u64::from_le_bytes([
                payload[72], payload[73], payload[74], payload[75],
                payload[76], payload[77], payload[78], payload[79],
            ]),
            supported_modes: u32::from_le_bytes([payload[80], payload[81], payload[82], payload[83]]),
            supported_frames: u32::from_le_bytes([payload[84], payload[85], payload[86], payload[87]]),
            supported_features: u32::from_le_bytes([payload[88], payload[89], payload[90], payload[91]]),
            required_features: u32::from_le_bytes([payload[92], payload[93], payload[94], payload[95]]),
            boundary_version: u16::from_le_bytes([payload[96], payload[97]]),
            flags: u16::from_le_bytes([payload[98], payload[99]]),
        })
    }
}

pub fn encode_hr2_frame(frame: Hr2Frame<'_>, out: &mut [u8]) -> Result<usize, FrameStatus> {
    if frame.payload.len() > HR2_MAX_PAYLOAD {
        return Err(FrameStatus::InvalidPayload);
    }
    let n = HR2_HEADER_LEN + frame.payload.len();
    if out.len() < n + 2 {
        return Err(FrameStatus::TruncatedOrFragmented);
    }
    out[..2].copy_from_slice(b"HR");
    out[2] = HR2_VERSION;
    out[3] = frame.kind as u8;
    out[4..8].copy_from_slice(&frame.sequence.to_le_bytes());
    out[8..10].copy_from_slice(&(frame.payload.len() as u16).to_le_bytes());
    out[HR2_HEADER_LEN..n].copy_from_slice(frame.payload);
    let crc = crc16(&out[..n]);
    out[n..n + 2].copy_from_slice(&crc.to_le_bytes());
    Ok(n + 2)
}

pub fn decode_hr2_frame(input: &[u8]) -> Result<Hr2Frame<'_>, FrameStatus> {
    if input.is_empty() {
        return Err(FrameStatus::TruncatedOrFragmented);
    }
    if input[0] != b'H' || (input.len() >= 2 && input[1] != b'R') {
        return Err(FrameStatus::InvalidMagic);
    }
    if input.len() < HR2_HEADER_LEN {
        return Err(FrameStatus::TruncatedOrFragmented);
    }
    if input[2] != HR2_VERSION {
        return Err(FrameStatus::UnsupportedVersion);
    }
    let kind = Hr2Kind::parse(input[3]).ok_or(FrameStatus::UnknownKind)?;
    let declared_len = u16::from_le_bytes([input[8], input[9]]) as usize;
    if declared_len > HR2_MAX_PAYLOAD {
        return Err(FrameStatus::InvalidPayload);
    }
    let expected_total = HR2_HEADER_LEN + declared_len + 2;
    if input.len() < expected_total {
        return Err(FrameStatus::TruncatedOrFragmented);
    }
    if input.len() > expected_total {
        return Err(FrameStatus::TrailingBytes);
    }
    let n = HR2_HEADER_LEN + declared_len;
    if crc16(&input[..n]) != u16::from_le_bytes([input[n], input[n + 1]]) {
        return Err(FrameStatus::BadCrc);
    }
    Ok(Hr2Frame {
        kind,
        sequence: u32::from_le_bytes([input[4], input[5], input[6], input[7]]),
        payload: &input[HR2_HEADER_LEN..n],
    })
}

const fn reject(status: HandshakeStatus) -> HandshakeDecision {
    HandshakeDecision {
        status,
        accepted: false,
        allows_motion_targets: false,
        allows_actuation: false,
        common_modes: 0,
        common_frames: 0,
        common_features: 0,
        accepted_session_id: 0,
        accepted_session_epoch: 0,
    }
}

/// Evaluates capability and session handshake fail-closed.
/// Connection/handshake alone NEVER sets `allows_actuation = true`.
pub fn evaluate_handshake(
    local: &SessionHello,
    peer: &SessionHello,
    min_session_epoch: u64,
) -> HandshakeDecision {
    if !is_valid_fixed_id(&local.vehicle_id)
        || !is_valid_fixed_id(&peer.vehicle_id)
        || !is_valid_fixed_id(&local.executor_id)
        || !is_valid_fixed_id(&peer.executor_id)
        || local.session_id == 0
        || peer.session_id == 0
    {
        return reject(HandshakeStatus::RejectedInvalidIdentity);
    }

    if local.vehicle_id != peer.vehicle_id {
        return reject(HandshakeStatus::RejectedVehicleMismatch);
    }

    if local.boundary_version != peer.boundary_version {
        return reject(HandshakeStatus::RejectedBoundaryVersionMismatch);
    }

    if peer.session_epoch < min_session_epoch
        || peer.session_epoch < local.session_epoch
        || peer.session_id != local.session_id
    {
        return reject(HandshakeStatus::RejectedStaleSession);
    }

    if local.profile_digest != peer.profile_digest {
        return reject(HandshakeStatus::RejectedProfileDigestMismatch);
    }

    if (peer.required_features & !KNOWN_FEATURES_MASK) != 0
        || (local.required_features & !KNOWN_FEATURES_MASK) != 0
    {
        return reject(HandshakeStatus::RejectedUnknownMandatoryFeature);
    }

    if (peer.required_features & !local.supported_features) != 0
        || (local.required_features & !peer.supported_features) != 0
    {
        return reject(HandshakeStatus::RejectedUnsupportedMandatoryFeature);
    }

    let common_modes = local.supported_modes & peer.supported_modes;
    if common_modes == 0 {
        return reject(HandshakeStatus::RejectedNoCommonMode);
    }

    let common_frames = local.supported_frames & peer.supported_frames;
    if common_frames == 0 {
        return reject(HandshakeStatus::RejectedNoCommonFrame);
    }

    let common_features = (local.supported_features & peer.supported_features) & KNOWN_FEATURES_MASK;
    let allows_motion_targets =
        (common_features & FEATURE_MOTION_TARGETS_V2) != 0
        && (common_modes & !MODE_DIAGNOSTIC_ONLY) != 0;

    HandshakeDecision {
        status: HandshakeStatus::Accepted,
        accepted: true,
        allows_motion_targets,
        allows_actuation: false,
        common_modes,
        common_frames,
        common_features,
        accepted_session_id: peer.session_id,
        accepted_session_epoch: peer.session_epoch,
    }
}
