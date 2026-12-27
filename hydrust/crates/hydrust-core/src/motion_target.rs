//! HYD-L04: HR/2 MotionTarget & ACK lifecycle contract (`no_std`, zero allocation).
//! Mirrors `Hydronom.Contracts.HydroLinkMotionTargetV2` byte-for-byte.

use crate::wire::FrameStatus;

pub const MOTION_TARGET_PAYLOAD_LEN: usize = 88;
pub const MAX_LEASE_MS: u32 = 5_000;

pub const AXIS_SURGE: u8 = 1 << 0;
pub const AXIS_SWAY: u8 = 1 << 1;
pub const AXIS_HEAVE: u8 = 1 << 2;
pub const AXIS_ROLL: u8 = 1 << 3;
pub const AXIS_PITCH: u8 = 1 << 4;
pub const AXIS_YAW: u8 = 1 << 5;
pub const AXIS_ALL_6DOF: u8 = AXIS_SURGE | AXIS_SWAY | AXIS_HEAVE | AXIS_ROLL | AXIS_PITCH | AXIS_YAW;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum MotionTargetSemantic {
    NeutralStop = 0,
    BodyVelocity = 1,
    BodyWrench = 2,
    HeadingDepthSpeed = 3,
}

impl MotionTargetSemantic {
    pub const fn parse(v: u8) -> Option<Self> {
        match v {
            0 => Some(Self::NeutralStop),
            1 => Some(Self::BodyVelocity),
            2 => Some(Self::BodyWrench),
            3 => Some(Self::HeadingDepthSpeed),
            _ => None,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum MotionTargetLifecycleState {
    AwaitingAck = 0,
    Accepted = 1,
    Applied = 2,
    Constrained = 3,
    Rejected = 4,
    Expired = 5,
    AckTimeoutUnknown = 6,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum MotionTargetRejectReason {
    None = 0,
    InvalidPayload = 1,
    UnauthorizedAxis = 2,
    ConflictingCommandId = 3,
    StaleSession = 4,
    LocalSafetyVeto = 5,
    InvalidLease = 6,
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct MotionTarget {
    pub command_id: u64,
    pub replaces_command_id: u64,
    pub session_id: u64,
    pub session_epoch: u64,
    pub semantic: MotionTargetSemantic,
    pub reference_frame_mask: u16,
    pub axes_mask: u8,
    pub lease_ms: u32,
    pub values: [f64; 6], // [surge, sway, heave, roll, pitch, yaw]
}

impl MotionTarget {
    pub fn is_valid(&self) -> bool {
        if self.command_id == 0
            || self.session_id == 0
            || self.lease_ms == 0
            || self.lease_ms > MAX_LEASE_MS
        {
            return false;
        }
        // Single valid frame bit among Map(1), Odom(2), BaseLink(4)
        let f = self.reference_frame_mask;
        if f == 0 || (f & (f - 1)) != 0 || (f & !0x0007) != 0 {
            return false;
        }
        if (self.axes_mask & !AXIS_ALL_6DOF) != 0 {
            return false;
        }
        let mut i = 0;
        while i < 6 {
            if !self.values[i].is_finite() {
                return false;
            }
            if ((self.axes_mask & (1u8 << i)) == 0) && self.values[i] != 0.0 {
                return false;
            }
            i += 1;
        }
        true
    }

    pub fn encode_payload(&self, out: &mut [u8]) -> Result<usize, FrameStatus> {
        if !self.is_valid() || out.len() < MOTION_TARGET_PAYLOAD_LEN {
            return Err(FrameStatus::InvalidPayload);
        }
        out[0..8].copy_from_slice(&self.command_id.to_le_bytes());
        out[8..16].copy_from_slice(&self.replaces_command_id.to_le_bytes());
        out[16..24].copy_from_slice(&self.session_id.to_le_bytes());
        out[24..32].copy_from_slice(&self.session_epoch.to_le_bytes());
        out[32] = self.semantic as u8;
        out[33] = self.axes_mask;
        out[34..36].copy_from_slice(&self.reference_frame_mask.to_le_bytes());
        out[36..40].copy_from_slice(&self.lease_ms.to_le_bytes());
        let mut i = 0;
        while i < 6 {
            let off = 40 + (i * 8);
            out[off..off + 8].copy_from_slice(&self.values[i].to_le_bytes());
            i += 1;
        }
        Ok(MOTION_TARGET_PAYLOAD_LEN)
    }

    pub fn decode_payload(payload: &[u8]) -> Result<Self, FrameStatus> {
        if payload.len() != MOTION_TARGET_PAYLOAD_LEN {
            return Err(FrameStatus::InvalidPayload);
        }
        let semantic = MotionTargetSemantic::parse(payload[32]).ok_or(FrameStatus::InvalidPayload)?;
        let mut values = [0.0f64; 6];
        let mut i = 0;
        while i < 6 {
            let off = 40 + (i * 8);
            values[i] = f64::from_le_bytes([
                payload[off], payload[off + 1], payload[off + 2], payload[off + 3],
                payload[off + 4], payload[off + 5], payload[off + 6], payload[off + 7],
            ]);
            i += 1;
        }
        let target = Self {
            command_id: u64::from_le_bytes([
                payload[0], payload[1], payload[2], payload[3],
                payload[4], payload[5], payload[6], payload[7],
            ]),
            replaces_command_id: u64::from_le_bytes([
                payload[8], payload[9], payload[10], payload[11],
                payload[12], payload[13], payload[14], payload[15],
            ]),
            session_id: u64::from_le_bytes([
                payload[16], payload[17], payload[18], payload[19],
                payload[20], payload[21], payload[22], payload[23],
            ]),
            session_epoch: u64::from_le_bytes([
                payload[24], payload[25], payload[26], payload[27],
                payload[28], payload[29], payload[30], payload[31],
            ]),
            semantic,
            axes_mask: payload[33],
            reference_frame_mask: u16::from_le_bytes([payload[34], payload[35]]),
            lease_ms: u32::from_le_bytes([payload[36], payload[37], payload[38], payload[39]]),
            values,
        };
        if !target.is_valid() {
            return Err(FrameStatus::InvalidPayload);
        }
        Ok(target)
    }

    /// Canonical FNV-1a 64-bit digest over wire payload for idempotency vs conflicting-content checks.
    pub fn content_digest_u64(&self) -> u64 {
        let mut buf = [0u8; MOTION_TARGET_PAYLOAD_LEN];
        let _ = self.encode_payload(&mut buf);
        fnv1a64(&buf)
    }
}

pub fn fnv1a64(bytes: &[u8]) -> u64 {
    let mut hash: u64 = 0xcbf29ce484222325;
    for &b in bytes {
        hash ^= b as u64;
        hash = hash.wrapping_mul(0x100000001b3);
    }
    hash
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct MotionTargetAck {
    pub command_id: u64,
    pub state: MotionTargetLifecycleState,
    pub reject_reason: MotionTargetRejectReason,
    pub applied_axes_mask: u8,
    pub is_idempotent_duplicate: bool,
    pub expires_at_ms: u64,
}

#[derive(Debug, Clone, Copy)]
struct LedgerEntry {
    command_id: u64,
    content_digest: u64,
    ack: MotionTargetAck,
}

/// Bounded receiver-side motion-target lifecycle guard (`no_std`).
/// Enforces:
/// - Session/epoch match
/// - Authorized axis mask (zero unauthorized axes)
/// - Idempotency (same command_id + identical content -> not executed twice)
/// - Conflict rejection (same command_id + different content -> Rejected ConflictingCommandId)
/// - Lease expiration (automatically transitions active target to Expired)
pub struct MotionTargetLifecycleGuard<const HISTORY_CAP: usize> {
    expected_session_id: u64,
    expected_session_epoch: u64,
    authorized_axes_mask: u8,
    active_command_id: Option<u64>,
    active_expires_at_ms: u64,
    active_state: MotionTargetLifecycleState,
    history: [Option<LedgerEntry>; HISTORY_CAP],
    history_cursor: usize,
}

impl<const HISTORY_CAP: usize> MotionTargetLifecycleGuard<HISTORY_CAP> {
    pub const fn new(
        expected_session_id: u64,
        expected_session_epoch: u64,
        authorized_axes_mask: u8,
    ) -> Self {
        Self {
            expected_session_id,
            expected_session_epoch,
            authorized_axes_mask: authorized_axes_mask & AXIS_ALL_6DOF,
            active_command_id: None,
            active_expires_at_ms: 0,
            active_state: MotionTargetLifecycleState::Expired,
            history: [None; HISTORY_CAP],
            history_cursor: 0,
        }
    }

    pub fn active_state(&self) -> MotionTargetLifecycleState {
        self.active_state
    }

    pub fn active_command_id(&self) -> Option<u64> {
        self.active_command_id
    }

    pub fn tick(&mut self, now_ms: u64) -> Option<MotionTargetAck> {
        if let Some(cmd_id) = self.active_command_id {
            if now_ms >= self.active_expires_at_ms {
                self.active_command_id = None;
                self.active_state = MotionTargetLifecycleState::Expired;
                return Some(MotionTargetAck {
                    command_id: cmd_id,
                    state: MotionTargetLifecycleState::Expired,
                    reject_reason: MotionTargetRejectReason::None,
                    applied_axes_mask: 0,
                    is_idempotent_duplicate: false,
                    expires_at_ms: self.active_expires_at_ms,
                });
            }
        }
        None
    }

    pub fn process(
        &mut self,
        target: &MotionTarget,
        now_ms: u64,
        local_safety_allows_motion: bool,
        constrained_by_limits: bool,
    ) -> MotionTargetAck {
        self.tick(now_ms);

        if !target.is_valid() {
            return MotionTargetAck {
                command_id: target.command_id,
                state: MotionTargetLifecycleState::Rejected,
                reject_reason: MotionTargetRejectReason::InvalidPayload,
                applied_axes_mask: 0,
                is_idempotent_duplicate: false,
                expires_at_ms: 0,
            };
        }

        let digest = target.content_digest_u64();

        // Check idempotency / conflicting-content ledger FIRST
        let mut i = 0;
        while i < HISTORY_CAP {
            if let Some(entry) = self.history[i] {
                if entry.command_id == target.command_id {
                    if entry.content_digest == digest {
                        let mut dup_ack = entry.ack;
                        dup_ack.is_idempotent_duplicate = true;
                        return dup_ack;
                    } else {
                        return MotionTargetAck {
                            command_id: target.command_id,
                            state: MotionTargetLifecycleState::Rejected,
                            reject_reason: MotionTargetRejectReason::ConflictingCommandId,
                            applied_axes_mask: 0,
                            is_idempotent_duplicate: false,
                            expires_at_ms: 0,
                        };
                    }
                }
            }
            i += 1;
        }

        if target.session_id != self.expected_session_id
            || target.session_epoch != self.expected_session_epoch
        {
            return self.record(target.command_id, digest, MotionTargetAck {
                command_id: target.command_id,
                state: MotionTargetLifecycleState::Rejected,
                reject_reason: MotionTargetRejectReason::StaleSession,
                applied_axes_mask: 0,
                is_idempotent_duplicate: false,
                expires_at_ms: 0,
            });
        }

        if (target.axes_mask & !self.authorized_axes_mask) != 0 {
            return self.record(target.command_id, digest, MotionTargetAck {
                command_id: target.command_id,
                state: MotionTargetLifecycleState::Rejected,
                reject_reason: MotionTargetRejectReason::UnauthorizedAxis,
                applied_axes_mask: 0,
                is_idempotent_duplicate: false,
                expires_at_ms: 0,
            });
        }

        if !local_safety_allows_motion && target.semantic != MotionTargetSemantic::NeutralStop {
            return self.record(target.command_id, digest, MotionTargetAck {
                command_id: target.command_id,
                state: MotionTargetLifecycleState::Rejected,
                reject_reason: MotionTargetRejectReason::LocalSafetyVeto,
                applied_axes_mask: 0,
                is_idempotent_duplicate: false,
                expires_at_ms: 0,
            });
        }

        let expires = now_ms.saturating_add(target.lease_ms as u64);
        let state = if constrained_by_limits {
            MotionTargetLifecycleState::Constrained
        } else {
            MotionTargetLifecycleState::Applied
        };

        self.active_command_id = Some(target.command_id);
        self.active_expires_at_ms = expires;
        self.active_state = state;

        self.record(target.command_id, digest, MotionTargetAck {
            command_id: target.command_id,
            state,
            reject_reason: MotionTargetRejectReason::None,
            applied_axes_mask: target.axes_mask,
            is_idempotent_duplicate: false,
            expires_at_ms: expires,
        })
    }

    fn record(&mut self, command_id: u64, content_digest: u64, ack: MotionTargetAck) -> MotionTargetAck {
        self.history[self.history_cursor] = Some(LedgerEntry { command_id, content_digest, ack });
        self.history_cursor = (self.history_cursor + 1) % HISTORY_CAP;
        ack
    }
}
