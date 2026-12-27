//! HR/1 message envelope: independent of transport and CPU byte order.
pub const HEADER_LEN: usize = 10;
pub const MAX_PAYLOAD: usize = 256;
pub const MAX_FRAME: usize = HEADER_LEN + MAX_PAYLOAD + 2;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum Kind { Heartbeat = 1, Status = 2, SensorSample = 3 }
impl Kind {
    fn parse(value: u8) -> Result<Self, Error> {
        match value { 1 => Ok(Self::Heartbeat), 2 => Ok(Self::Status),
            3 => Ok(Self::SensorSample), _ => Err(Error::Kind) }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Error { Length, Magic, Version, Kind, Crc, Payload }

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Frame<'a> { pub kind: Kind, pub sequence: u32, pub payload: &'a [u8] }

pub fn crc16(bytes: &[u8]) -> u16 {
    let mut crc = 0xffffu16;
    for &byte in bytes {
        crc ^= (byte as u16) << 8;
        for _ in 0..8 {
            crc = if crc & 0x8000 != 0 { (crc << 1) ^ 0x1021 } else { crc << 1 };
        }
    }
    crc
}

fn validate_payload(kind: Kind, payload: &[u8]) -> Result<(), Error> {
    if payload.len() > MAX_PAYLOAD || (kind == Kind::Heartbeat && !payload.is_empty()) {
        return Err(Error::Payload);
    }
    Ok(())
}

pub fn encode(frame: Frame<'_>, out: &mut [u8]) -> Result<usize, Error> {
    validate_payload(frame.kind, frame.payload)?;
    let n = HEADER_LEN + frame.payload.len();
    if out.len() < n + 2 { return Err(Error::Length); }
    out[..2].copy_from_slice(b"HR");
    out[2] = 1;
    out[3] = frame.kind as u8;
    out[4..8].copy_from_slice(&frame.sequence.to_le_bytes());
    out[8..10].copy_from_slice(&(frame.payload.len() as u16).to_le_bytes());
    out[HEADER_LEN..n].copy_from_slice(frame.payload);
    let crc = crc16(&out[..n]);
    out[n..n+2].copy_from_slice(&crc.to_le_bytes());
    Ok(n + 2)
}

pub fn decode(input: &[u8]) -> Result<Frame<'_>, Error> {
    if input.len() < HEADER_LEN + 2 { return Err(Error::Length); }
    if &input[..2] != b"HR" { return Err(Error::Magic); }
    if input[2] != 1 { return Err(Error::Version); }
    let kind = Kind::parse(input[3])?;
    let length = u16::from_le_bytes([input[8], input[9]]) as usize;
    if length > MAX_PAYLOAD || input.len() != HEADER_LEN + length + 2 {
        return Err(Error::Length);
    }
    let n = HEADER_LEN + length;
    if crc16(&input[..n]) != u16::from_le_bytes([input[n], input[n+1]]) {
        return Err(Error::Crc);
    }
    let payload = &input[HEADER_LEN..n];
    validate_payload(kind, payload)?;
    Ok(Frame { kind, sequence: u32::from_le_bytes([input[4], input[5], input[6], input[7]]), payload })
}

/// HYD-L01: Explicit framing & fragmentation status so partial buffers are never undefined.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum FrameStatus {
    Complete,
    TruncatedOrFragmented,
    TrailingBytes,
    InvalidMagic,
    UnsupportedVersion,
    UnknownKind,
    InvalidPayload,
    BadCrc,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum NegotiationState {
    Negotiated,
    DiagnosticOnly,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct NegotiationResult {
    pub state: NegotiationState,
    pub negotiated_version: Option<u8>,
    pub allows_motion_targets: bool,
    pub allows_actuation: bool,
}

/// HYD-L01: Negotiates highest mutually supported protocol version (HR/1=1, HR/2=2).
/// Failed negotiation or HR/1-only peer when motion targets are required enters DiagnosticOnly.
pub fn negotiate_version(
    local_supported: &[u8],
    peer_supported: &[u8],
    requires_motion_targets: bool,
) -> NegotiationResult {
    let mut best: Option<u8> = None;
    for &lv in local_supported {
        if lv != 1 && lv != 2 {
            continue;
        }
        if peer_supported.contains(&lv) {
            best = Some(match best {
                Some(prev) if prev >= lv => prev,
                _ => lv,
            });
        }
    }

    match best {
        None => NegotiationResult {
            state: NegotiationState::DiagnosticOnly,
            negotiated_version: None,
            allows_motion_targets: false,
            allows_actuation: false,
        },
        Some(1) => NegotiationResult {
            state: if requires_motion_targets {
                NegotiationState::DiagnosticOnly
            } else {
                NegotiationState::Negotiated
            },
            negotiated_version: Some(1),
            allows_motion_targets: false,
            allows_actuation: false,
        },
        Some(2) => NegotiationResult {
            state: NegotiationState::Negotiated,
            negotiated_version: Some(2),
            allows_motion_targets: true,
            allows_actuation: false,
        },
        _ => NegotiationResult {
            state: NegotiationState::DiagnosticOnly,
            negotiated_version: None,
            allows_motion_targets: false,
            allows_actuation: false,
        },
    }
}

/// HYD-L01: Deterministically classifies any incoming HR/1 buffer including truncated/fragmented inputs.
pub fn classify_hr1_frame(input: &[u8]) -> FrameStatus {
    if input.is_empty() {
        return FrameStatus::TruncatedOrFragmented;
    }
    if input[0] != b'H' || (input.len() >= 2 && input[1] != b'R') {
        return FrameStatus::InvalidMagic;
    }
    if input.len() < HEADER_LEN {
        return FrameStatus::TruncatedOrFragmented;
    }
    if input[2] != 1 {
        return FrameStatus::UnsupportedVersion;
    }
    let kind = match Kind::parse(input[3]) {
        Ok(k) => k,
        Err(_) => return FrameStatus::UnknownKind,
    };
    let declared_len = u16::from_le_bytes([input[8], input[9]]) as usize;
    if declared_len > MAX_PAYLOAD || (kind == Kind::Heartbeat && declared_len != 0) {
        return FrameStatus::InvalidPayload;
    }
    let expected_total = HEADER_LEN + declared_len + 2;
    if input.len() < expected_total {
        return FrameStatus::TruncatedOrFragmented;
    }
    if input.len() > expected_total {
        return FrameStatus::TrailingBytes;
    }
    let n = HEADER_LEN + declared_len;
    if crc16(&input[..n]) != u16::from_le_bytes([input[n], input[n + 1]]) {
        return FrameStatus::BadCrc;
    }
    FrameStatus::Complete
}
