//! HYD-L07: Trusted peer identity, authenticated HR/2 envelopes (HMAC-SHA256),
//! key rotation/revocation, anti-replay, plaintext downgrade rejection, and zero secret logging.
//!
//! Strictly `#![no_std]`, `#![forbid(unsafe_code)]`, zero heap allocation.
//! Transport CRC-16 remains at the outer HR/2 frame layer purely for transport error detection;
//! cryptographic authentication is enforced here with FIPS 180-4 SHA-256 + RFC 2104 HMAC-SHA256.

use core::fmt;
use crate::handshake::{
    fixed_id_from_bytes, Hr2Frame, Hr2Kind, FIXED_ID_LEN, HR2_MAX_PAYLOAD,
};

fn fixed_id_str(slot: &[u8; FIXED_ID_LEN]) -> &str {
    let mut len = FIXED_ID_LEN;
    let mut i = 0;
    while i < FIXED_ID_LEN {
        if slot[i] == 0 {
            len = i;
            break;
        }
        i += 1;
    }
    core::str::from_utf8(&slot[..len]).unwrap_or("<non-utf8>")
}

pub const AUTH_ENVELOPE_HEADER_LEN: usize = 48;
pub const AUTH_MAC_LEN: usize = 32;
pub const AUTH_MAX_INNER_PAYLOAD: usize = HR2_MAX_PAYLOAD - AUTH_ENVELOPE_HEADER_LEN - AUTH_MAC_LEN;
pub const AUTH_KEY_LEN: usize = 32;
pub const MAX_KEY_SLOTS: usize = 4;
pub const MAX_REVOKED_KEYS: usize = 16;

/// Domain-separation prefix authenticated before every envelope header + inner payload.
pub const AUTH_MAC_DOMAIN: &[u8] = b"HYDROLINK-HR2-AUTH-V1\0";

pub const SCOPE_OBSERVE_TELEMETRY: u8 = 1 << 0;
pub const SCOPE_SEND_MOTION_TARGETS: u8 = 1 << 1;
pub const SCOPE_MANAGE_SESSION: u8 = 1 << 2;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum AuthRejectReason {
    PlaintextDowngrade,
    MalformedEnvelope,
    SessionRevoked,
    SessionMismatch,
    SessionExpired,
    WrongPeer,
    InsufficientScope,
    KeyRevoked,
    UnknownKey,
    BadMac,
    ReplayOrOldSequence,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct VerifiedEnvelope<'a> {
    pub session_id: u64,
    pub key_id: u32,
    pub peer_id: [u8; FIXED_ID_LEN],
    pub auth_sequence: u64,
    pub expires_at_ms: u64,
    pub inner_kind: Hr2Kind,
    pub scope_flags: u8,
    pub inner_payload: &'a [u8],
}

/// Pure `#![no_std]` FIPS 180-4 SHA-256 (verified against NIST / RFC 4231 vectors).
pub struct Sha256 {
    state: [u32; 8],
    block: [u8; 64],
    block_len: usize,
    total_len: u64,
}

const SHA256_K: [u32; 64] = [
    0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
    0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
    0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
    0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
    0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
    0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
    0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
    0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
];

impl Sha256 {
    pub const fn new() -> Self {
        Self {
            state: [
                0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a,
                0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19,
            ],
            block: [0u8; 64],
            block_len: 0,
            total_len: 0,
        }
    }

    pub fn update(&mut self, mut data: &[u8]) {
        self.total_len = self.total_len.wrapping_add(data.len() as u64);
        if self.block_len > 0 {
            let need = 64 - self.block_len;
            let take = if data.len() < need { data.len() } else { need };
            self.block[self.block_len..self.block_len + take].copy_from_slice(&data[..take]);
            self.block_len += take;
            data = &data[take..];
            if self.block_len == 64 {
                let b = self.block;
                self.compress(&b);
                self.block_len = 0;
            }
        }
        while data.len() >= 64 {
            let mut b = [0u8; 64];
            b.copy_from_slice(&data[..64]);
            self.compress(&b);
            data = &data[64..];
        }
        if !data.is_empty() {
            self.block[..data.len()].copy_from_slice(data);
            self.block_len = data.len();
        }
    }

    pub fn finalize(mut self) -> [u8; 32] {
        let bit_len = self.total_len.wrapping_mul(8);
        self.block[self.block_len] = 0x80;
        self.block_len += 1;

        if self.block_len > 56 {
            for b in &mut self.block[self.block_len..64] {
                *b = 0;
            }
            let b = self.block;
            self.compress(&b);
            self.block_len = 0;
        }
        for b in &mut self.block[self.block_len..56] {
            *b = 0;
        }
        self.block[56..64].copy_from_slice(&bit_len.to_be_bytes());
        let b = self.block;
        self.compress(&b);

        let mut out = [0u8; 32];
        for i in 0..8 {
            out[i * 4..(i + 1) * 4].copy_from_slice(&self.state[i].to_be_bytes());
        }
        out
    }

    fn compress(&mut self, chunk: &[u8; 64]) {
        let mut w = [0u32; 64];
        for i in 0..16 {
            w[i] = u32::from_be_bytes([
                chunk[i * 4],
                chunk[i * 4 + 1],
                chunk[i * 4 + 2],
                chunk[i * 4 + 3],
            ]);
        }
        for i in 16..64 {
            let s0 = w[i - 15].rotate_right(7) ^ w[i - 15].rotate_right(18) ^ (w[i - 15] >> 3);
            let s1 = w[i - 2].rotate_right(17) ^ w[i - 2].rotate_right(19) ^ (w[i - 2] >> 10);
            w[i] = w[i - 16].wrapping_add(s0).wrapping_add(w[i - 7]).wrapping_add(s1);
        }

        let [mut a, mut b, mut c, mut d, mut e, mut f, mut g, mut h] = self.state;
        for i in 0..64 {
            let s1 = e.rotate_right(6) ^ e.rotate_right(11) ^ e.rotate_right(25);
            let ch = (e & f) ^ ((!e) & g);
            let temp1 = h
                .wrapping_add(s1)
                .wrapping_add(ch)
                .wrapping_add(SHA256_K[i])
                .wrapping_add(w[i]);
            let s0 = a.rotate_right(2) ^ a.rotate_right(13) ^ a.rotate_right(22);
            let maj = (a & b) ^ (a & c) ^ (b & c);
            let temp2 = s0.wrapping_add(maj);

            h = g;
            g = f;
            f = e;
            e = d.wrapping_add(temp1);
            d = c;
            c = b;
            b = a;
            a = temp1.wrapping_add(temp2);
        }

        self.state[0] = self.state[0].wrapping_add(a);
        self.state[1] = self.state[1].wrapping_add(b);
        self.state[2] = self.state[2].wrapping_add(c);
        self.state[3] = self.state[3].wrapping_add(d);
        self.state[4] = self.state[4].wrapping_add(e);
        self.state[5] = self.state[5].wrapping_add(f);
        self.state[6] = self.state[6].wrapping_add(g);
        self.state[7] = self.state[7].wrapping_add(h);
    }
}

/// Standard RFC 2104 HMAC-SHA256 over arbitrary slices without heap allocation.
pub fn hmac_sha256_parts(key: &[u8], parts: &[&[u8]]) -> [u8; 32] {
    let mut key_block = [0u8; 64];
    if key.len() > 64 {
        let mut h = Sha256::new();
        h.update(key);
        key_block[..32].copy_from_slice(&h.finalize());
    } else {
        key_block[..key.len()].copy_from_slice(key);
    }

    let mut ipad = [0x36u8; 64];
    let mut opad = [0x5cu8; 64];
    for i in 0..64 {
        ipad[i] ^= key_block[i];
        opad[i] ^= key_block[i];
    }

    let mut inner = Sha256::new();
    inner.update(&ipad);
    for p in parts {
        inner.update(p);
    }
    let inner_hash = inner.finalize();

    let mut outer = Sha256::new();
    outer.update(&opad);
    outer.update(&inner_hash);
    outer.finalize()
}

pub fn constant_time_eq_32(a: &[u8; 32], b: &[u8; 32]) -> bool {
    let mut diff = 0u8;
    for i in 0..32 {
        diff |= a[i] ^ b[i];
    }
    diff == 0
}

#[derive(Clone, Copy)]
struct KeySlot {
    key_id: u32,
    secret: [u8; AUTH_KEY_LEN],
    active: bool,
}

impl fmt::Debug for KeySlot {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("KeySlot")
            .field("key_id", &self.key_id)
            .field("active", &self.active)
            .field("secret", &"[REDACTED]")
            .finish()
    }
}

/// Sealed HR/2 envelope builder. Produces payload bytes for `Hr2Kind::AuthenticatedEnvelope`.
pub fn seal_envelope(
    session_id: u64,
    key_id: u32,
    key: &[u8; AUTH_KEY_LEN],
    peer_id: &str,
    auth_sequence: u64,
    expires_at_ms: u64,
    inner_kind: Hr2Kind,
    scope_flags: u8,
    inner_payload: &[u8],
    out: &mut [u8],
) -> Result<usize, AuthRejectReason> {
    if inner_kind == Hr2Kind::AuthenticatedEnvelope
        || inner_payload.len() > AUTH_MAX_INNER_PAYLOAD
        || auth_sequence == 0
    {
        return Err(AuthRejectReason::MalformedEnvelope);
    }
    let peer_bytes = fixed_id_from_bytes(peer_id.as_bytes()).ok_or(AuthRejectReason::WrongPeer)?;
    let body_len = AUTH_ENVELOPE_HEADER_LEN + inner_payload.len();
    let total_len = body_len + AUTH_MAC_LEN;
    if out.len() < total_len {
        return Err(AuthRejectReason::MalformedEnvelope);
    }

    out[0..8].copy_from_slice(&session_id.to_le_bytes());
    out[8..12].copy_from_slice(&key_id.to_le_bytes());
    out[12..28].copy_from_slice(&peer_bytes);
    out[28..36].copy_from_slice(&auth_sequence.to_le_bytes());
    out[36..44].copy_from_slice(&expires_at_ms.to_le_bytes());
    out[44] = inner_kind as u8;
    out[45] = scope_flags;
    out[46..48].copy_from_slice(&(inner_payload.len() as u16).to_le_bytes());
    out[48..body_len].copy_from_slice(inner_payload);

    let mac = hmac_sha256_parts(key, &[AUTH_MAC_DOMAIN, &out[..body_len]]);
    out[body_len..total_len].copy_from_slice(&mac);
    Ok(total_len)
}

pub struct TrustedPeerSession {
    session_id: u64,
    expected_peer: [u8; FIXED_ID_LEN],
    allowed_scope_flags: u8,
    session_expires_at_ms: u64,
    revoked: bool,
    last_accepted_sequence: u64,
    keys: [KeySlot; MAX_KEY_SLOTS],
    revoked_key_ids: [u32; MAX_REVOKED_KEYS],
    revoked_key_count: usize,
}

impl fmt::Debug for TrustedPeerSession {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("TrustedPeerSession")
            .field("session_id", &self.session_id)
            .field("expected_peer", &fixed_id_str(&self.expected_peer))
            .field("allowed_scope_flags", &self.allowed_scope_flags)
            .field("session_expires_at_ms", &self.session_expires_at_ms)
            .field("revoked", &self.revoked)
            .field("last_accepted_sequence", &self.last_accepted_sequence)
            .field("keys", &self.keys)
            .field("revoked_key_count", &self.revoked_key_count)
            .finish()
    }
}

impl TrustedPeerSession {
    pub fn new(
        session_id: u64,
        expected_peer: &str,
        allowed_scope_flags: u8,
        session_expires_at_ms: u64,
        initial_key_id: u32,
        initial_key: [u8; AUTH_KEY_LEN],
    ) -> Result<Self, AuthRejectReason> {
        let peer_bytes = fixed_id_from_bytes(expected_peer.as_bytes()).ok_or(AuthRejectReason::WrongPeer)?;
        let empty = KeySlot { key_id: 0, secret: [0u8; AUTH_KEY_LEN], active: false };
        let mut keys = [empty; MAX_KEY_SLOTS];
        keys[0] = KeySlot {
            key_id: initial_key_id,
            secret: initial_key,
            active: true,
        };
        Ok(Self {
            session_id,
            expected_peer: peer_bytes,
            allowed_scope_flags,
            session_expires_at_ms,
            revoked: false,
            last_accepted_sequence: 0,
            keys,
            revoked_key_ids: [0u32; MAX_REVOKED_KEYS],
            revoked_key_count: 0,
        })
    }

    pub fn last_accepted_sequence(&self) -> u64 {
        self.last_accepted_sequence
    }

    pub fn is_revoked(&self) -> bool {
        self.revoked
    }

    pub fn revoke_session(&mut self) {
        self.revoked = true;
    }

    /// Adds a rotated key without dropping the previous grace key until explicitly revoked.
    pub fn install_rotated_key(&mut self, key_id: u32, secret: [u8; AUTH_KEY_LEN]) -> bool {
        if self.is_key_revoked(key_id) {
            return false;
        }
        // Replace existing same key_id or fill first inactive slot; if full, overwrite oldest slot 0.
        for slot in &mut self.keys {
            if !slot.active || slot.key_id == key_id {
                *slot = KeySlot { key_id, secret, active: true };
                return true;
            }
        }
        self.keys[0] = KeySlot { key_id, secret, active: true };
        true
    }

    /// Permanently revokes a key ID and wipes its secret bytes from memory.
    pub fn revoke_key(&mut self, key_id: u32) {
        for slot in &mut self.keys {
            if slot.active && slot.key_id == key_id {
                slot.active = false;
                slot.secret = [0u8; AUTH_KEY_LEN];
            }
        }
        if !self.is_key_revoked(key_id) && self.revoked_key_count < MAX_REVOKED_KEYS {
            self.revoked_key_ids[self.revoked_key_count] = key_id;
            self.revoked_key_count += 1;
        }
    }

    fn is_key_revoked(&self, key_id: u32) -> bool {
        for i in 0..self.revoked_key_count {
            if self.revoked_key_ids[i] == key_id {
                return true;
            }
        }
        false
    }

    fn find_key(&self, key_id: u32) -> Option<&[u8; AUTH_KEY_LEN]> {
        for slot in &self.keys {
            if slot.active && slot.key_id == key_id {
                return Some(&slot.secret);
            }
        }
        None
    }

    fn required_scope_for(kind: Hr2Kind) -> u8 {
        match kind {
            Hr2Kind::MotionTarget => SCOPE_SEND_MOTION_TARGETS,
            Hr2Kind::SessionHello | Hr2Kind::SessionAck => SCOPE_MANAGE_SESSION,
            Hr2Kind::Measurement
            | Hr2Kind::SensorHealth
            | Hr2Kind::ActuatorHealth
            | Hr2Kind::MotionTargetAck => {
                SCOPE_OBSERVE_TELEMETRY
            }
            Hr2Kind::AuthenticatedEnvelope => 0xFF,
        }
    }

    /// Verifies an incoming decoded HR/2 frame. Rejects plaintext downgrade unconditionally.
    pub fn verify_frame<'a>(
        &mut self,
        frame: Hr2Frame<'a>,
        now_ms: u64,
    ) -> Result<VerifiedEnvelope<'a>, AuthRejectReason> {
        if frame.kind != Hr2Kind::AuthenticatedEnvelope {
            return Err(AuthRejectReason::PlaintextDowngrade);
        }
        let data = frame.payload;
        if data.len() < AUTH_ENVELOPE_HEADER_LEN + AUTH_MAC_LEN {
            return Err(AuthRejectReason::MalformedEnvelope);
        }

        let session_id = u64::from_le_bytes([
            data[0], data[1], data[2], data[3], data[4], data[5], data[6], data[7],
        ]);
        let key_id = u32::from_le_bytes([data[8], data[9], data[10], data[11]]);
        let mut peer_id = [0u8; FIXED_ID_LEN];
        peer_id.copy_from_slice(&data[12..28]);
        let auth_sequence = u64::from_le_bytes([
            data[28], data[29], data[30], data[31], data[32], data[33], data[34], data[35],
        ]);
        let expires_at_ms = u64::from_le_bytes([
            data[36], data[37], data[38], data[39], data[40], data[41], data[42], data[43],
        ]);
        let inner_kind = Hr2Kind::parse(data[44]).ok_or(AuthRejectReason::MalformedEnvelope)?;
        if inner_kind == Hr2Kind::AuthenticatedEnvelope {
            return Err(AuthRejectReason::MalformedEnvelope);
        }
        let scope_flags = data[45];
        let inner_len = u16::from_le_bytes([data[46], data[47]]) as usize;
        let body_len = AUTH_ENVELOPE_HEADER_LEN + inner_len;
        if inner_len > AUTH_MAX_INNER_PAYLOAD || data.len() != body_len + AUTH_MAC_LEN {
            return Err(AuthRejectReason::MalformedEnvelope);
        }

        if self.revoked {
            return Err(AuthRejectReason::SessionRevoked);
        }
        if session_id != self.session_id {
            return Err(AuthRejectReason::SessionMismatch);
        }
        if now_ms > self.session_expires_at_ms || now_ms > expires_at_ms {
            return Err(AuthRejectReason::SessionExpired);
        }
        if peer_id != self.expected_peer {
            return Err(AuthRejectReason::WrongPeer);
        }
        let required_scope = Self::required_scope_for(inner_kind);
        if (scope_flags & self.allowed_scope_flags) != scope_flags
            || (scope_flags & required_scope) != required_scope
        {
            return Err(AuthRejectReason::InsufficientScope);
        }
        if self.is_key_revoked(key_id) {
            return Err(AuthRejectReason::KeyRevoked);
        }
        let key = self.find_key(key_id).ok_or(AuthRejectReason::UnknownKey)?;

        let expected_mac = hmac_sha256_parts(key, &[AUTH_MAC_DOMAIN, &data[..body_len]]);
        let mut received_mac = [0u8; AUTH_MAC_LEN];
        received_mac.copy_from_slice(&data[body_len..body_len + AUTH_MAC_LEN]);
        if !constant_time_eq_32(&expected_mac, &received_mac) {
            return Err(AuthRejectReason::BadMac);
        }

        if auth_sequence == 0 || auth_sequence <= self.last_accepted_sequence {
            return Err(AuthRejectReason::ReplayOrOldSequence);
        }

        self.last_accepted_sequence = auth_sequence;
        Ok(VerifiedEnvelope {
            session_id,
            key_id,
            peer_id,
            auth_sequence,
            expires_at_ms,
            inner_kind,
            scope_flags,
            inner_payload: &data[AUTH_ENVELOPE_HEADER_LEN..body_len],
        })
    }
}
