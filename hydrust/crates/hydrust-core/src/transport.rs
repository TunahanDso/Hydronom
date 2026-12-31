//! HYD-L06: Fixed-memory stream framer & dual-priority bounded queue (`no_std`, zero allocation).
//! Mirrors `Hydronom.Contracts.HydroLinkBoundedStreamFramerV2` and `HydroLinkDualPriorityQueueV2`.

use crate::handshake::{decode_hr2_frame, Hr2Kind, HR2_HEADER_LEN, HR2_VERSION};
use crate::wire::FrameStatus;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ChannelPriority {
    ControlAndSafety,
    BulkTelemetry,
}

pub const fn classify_priority(kind: Hr2Kind) -> ChannelPriority {
    match kind {
        Hr2Kind::SessionHello
        | Hr2Kind::SessionAck
        | Hr2Kind::SensorHealth
        | Hr2Kind::ActuatorHealth
        | Hr2Kind::MotionTarget
        | Hr2Kind::MotionTargetAck
        | Hr2Kind::AuthenticatedEnvelope => ChannelPriority::ControlAndSafety,
        Hr2Kind::Measurement => ChannelPriority::BulkTelemetry,
    }
}

/// Fixed-capacity `no_std` HR/2 stream framer. Handles 1-byte fragments, coalesced packets,
/// oversize rejection, bad-CRC resync, and clean disconnect reset inside compile-time `BUF_CAP`.
pub struct BoundedStreamFramer<const BUF_CAP: usize> {
    buf: [u8; BUF_CAP],
    len: usize,
    max_payload: usize,
    pub completed_frames: u64,
    pub oversize_rejections: u64,
    pub bad_crc_rejections: u64,
    pub resync_bytes_discarded: u64,
}

impl<const BUF_CAP: usize> BoundedStreamFramer<BUF_CAP> {
    pub const fn new(max_payload: usize) -> Option<Self> {
        if max_payload == 0 || BUF_CAP < HR2_HEADER_LEN + max_payload + 2 {
            return None;
        }
        Some(Self {
            buf: [0u8; BUF_CAP],
            len: 0,
            max_payload,
            completed_frames: 0,
            oversize_rejections: 0,
            bad_crc_rejections: 0,
            resync_bytes_discarded: 0,
        })
    }

    pub const fn buffered_len(&self) -> usize {
        self.len
    }

    pub fn reset_on_disconnect(&mut self) {
        self.len = 0;
    }

    /// Feeds arbitrary bytes and invokes `on_frame(kind, seq, payload)` for each complete,
    /// CRC-verified HR/2 frame. Incomplete frames are NEVER emitted.
    pub fn feed<F>(&mut self, incoming: &[u8], mut on_frame: F)
    where
        F: FnMut(Hr2Kind, u32, &[u8]),
    {
        let mut offset = 0usize;
        while offset < incoming.len() {
            if self.len == BUF_CAP {
                self.consume_prefix(1);
                self.resync_bytes_discarded += 1;
            }
            let space = BUF_CAP - self.len;
            let take = if incoming.len() - offset < space {
                incoming.len() - offset
            } else {
                space
            };
            self.buf[self.len..self.len + take].copy_from_slice(&incoming[offset..offset + take]);
            self.len += take;
            offset += take;

            self.drain(&mut on_frame);
        }
    }

    fn drain<F>(&mut self, on_frame: &mut F)
    where
        F: FnMut(Hr2Kind, u32, &[u8]),
    {
        while self.len > 0 {
            if self.buf[0] != b'H' {
                let mut drop = self.len;
                let mut i = 1;
                while i < self.len {
                    if self.buf[i] == b'H' {
                        drop = i;
                        break;
                    }
                    i += 1;
                }
                self.consume_prefix(drop);
                self.resync_bytes_discarded += drop as u64;
                continue;
            }
            if self.len < 2 {
                return;
            }
            if self.buf[1] != b'R' {
                self.consume_prefix(1);
                self.resync_bytes_discarded += 1;
                continue;
            }
            if self.len < HR2_HEADER_LEN {
                return;
            }
            if self.buf[2] != HR2_VERSION || Hr2Kind::parse(self.buf[3]).is_none() {
                self.consume_prefix(2);
                self.resync_bytes_discarded += 2;
                continue;
            }
            let declared_len = u16::from_le_bytes([self.buf[8], self.buf[9]]) as usize;
            if declared_len > self.max_payload {
                self.oversize_rejections += 1;
                self.consume_prefix(2);
                self.resync_bytes_discarded += 2;
                continue;
            }
            let total = HR2_HEADER_LEN + declared_len + 2;
            if self.len < total {
                return;
            }

            match decode_hr2_frame(&self.buf[..total]) {
                Ok(frame) => {
                    on_frame(frame.kind, frame.sequence, frame.payload);
                    self.completed_frames += 1;
                    self.consume_prefix(total);
                }
                Err(status) => {
                    if status == FrameStatus::BadCrc {
                        self.bad_crc_rejections += 1;
                    }
                    self.consume_prefix(2);
                    self.resync_bytes_discarded += 2;
                }
            }
        }
    }

    fn consume_prefix(&mut self, count: usize) {
        if count >= self.len {
            self.len = 0;
            return;
        }
        let rem = self.len - count;
        let mut i = 0;
        while i < rem {
            self.buf[i] = self.buf[i + count];
            i += 1;
        }
        self.len = rem;
    }
}

/// Fixed-capacity dual-priority queue isolating control/safety messages from bulk telemetry floods.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct QueuedMeta {
    pub kind: Hr2Kind,
    pub sequence: u32,
}

pub struct BoundedDualPriorityQueue<const CTRL_CAP: usize, const BULK_CAP: usize> {
    ctrl: [Option<QueuedMeta>; CTRL_CAP],
    ctrl_head: usize,
    ctrl_len: usize,
    bulk: [Option<QueuedMeta>; BULK_CAP],
    bulk_head: usize,
    bulk_len: usize,
    pub control_dropped: u64,
    pub bulk_dropped: u64,
}

impl<const CTRL_CAP: usize, const BULK_CAP: usize> BoundedDualPriorityQueue<CTRL_CAP, BULK_CAP> {
    pub const fn new() -> Self {
        Self {
            ctrl: [None; CTRL_CAP],
            ctrl_head: 0,
            ctrl_len: 0,
            bulk: [None; BULK_CAP],
            bulk_head: 0,
            bulk_len: 0,
            control_dropped: 0,
            bulk_dropped: 0,
        }
    }

    pub fn try_enqueue(&mut self, item: QueuedMeta) -> bool {
        match classify_priority(item.kind) {
            ChannelPriority::ControlAndSafety => {
                if self.ctrl_len >= CTRL_CAP {
                    self.control_dropped += 1;
                    return false;
                }
                let tail = (self.ctrl_head + self.ctrl_len) % CTRL_CAP;
                self.ctrl[tail] = Some(item);
                self.ctrl_len += 1;
                true
            }
            ChannelPriority::BulkTelemetry => {
                if self.bulk_len >= BULK_CAP {
                    self.bulk_dropped += 1;
                    return false;
                }
                let tail = (self.bulk_head + self.bulk_len) % BULK_CAP;
                self.bulk[tail] = Some(item);
                self.bulk_len += 1;
                true
            }
        }
    }

    pub fn try_dequeue(&mut self) -> Option<QueuedMeta> {
        if self.ctrl_len > 0 {
            let item = self.ctrl[self.ctrl_head].take();
            self.ctrl_head = (self.ctrl_head + 1) % CTRL_CAP;
            self.ctrl_len -= 1;
            return item;
        }
        if self.bulk_len > 0 {
            let item = self.bulk[self.bulk_head].take();
            self.bulk_head = (self.bulk_head + 1) % BULK_CAP;
            self.bulk_len -= 1;
            return item;
        }
        None
    }
}
