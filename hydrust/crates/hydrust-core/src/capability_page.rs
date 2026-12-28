//! HYD-AC-05: Bounded HydroLink HR/2 capability page extension (`#![no_std]`, zero heap allocation).
//! Explicitly separates `supported_mask` from `ready_mask`, validates page bounds, rejects unknown
//! schema/oversized payloads, tracks duplicate/out-of-order pages, and NEVER marks missing pages ready.

use crate::wire::FrameStatus;

pub const CAPABILITY_PAGE_SCHEMA_V1: u8 = 1;
pub const MAX_CAPABILITY_PAGES: usize = 8;
pub const MAX_ENTRIES_PER_PAGE: usize = 4;
pub const CAP_ENTRY_WIRE_LEN: usize = 20;
pub const CAP_PAGE_HEADER_LEN: usize = 20;
pub const CAP_PAGE_MAX_WIRE_LEN: usize = CAP_PAGE_HEADER_LEN + MAX_ENTRIES_PER_PAGE * CAP_ENTRY_WIRE_LEN;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum CapabilityProvenance {
    HardwareReported = 1,
    UserDeclared = 2,
    Measured = 3,
    Estimated = 4,
    Unknown = 5,
}

impl CapabilityProvenance {
    pub const fn parse(v: u8) -> Option<Self> {
        match v {
            1 => Some(Self::HardwareReported),
            2 => Some(Self::UserDeclared),
            3 => Some(Self::Measured),
            4 => Some(Self::Estimated),
            5 => Some(Self::Unknown),
            _ => None,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum ComponentHealthCode {
    Unknown = 0,
    Healthy = 1,
    Degraded = 2,
    Faulted = 3,
    NoResponse = 4,
}

impl ComponentHealthCode {
    pub const fn parse(v: u8) -> Option<Self> {
        match v {
            0 => Some(Self::Unknown),
            1 => Some(Self::Healthy),
            2 => Some(Self::Degraded),
            3 => Some(Self::Faulted),
            4 => Some(Self::NoResponse),
            _ => None,
        }
    }
}

/// Compact 20-byte component capability descriptor carried inside a paginated HR/2 capability page.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct CapabilityComponentEntry {
    pub component_id: u16,
    pub kind_code: u8,       // 1=Sensor, 2=ActuatorChannel, 3=BusController, 4=PowerMonitor
    pub bus_code: u8,        // 1=I2C, 2=SPI, 3=CAN, 4=UART, 5=PWM, 6=Virtual
    pub provenance: CapabilityProvenance,
    pub health: ComponentHealthCode,
    pub unit_code: u8,       // SI unit code (0=Unknown, 1=m, 2=rad/s, 3=m/s^2, 4=N, 5=Pa, 6=V)
    pub axis_mask: u8,       // Bitmask of axes (0 when unknown)
    pub rate_hz_x10: u16,    // Sample/update rate in 0.1 Hz units (0 when unknown)
    pub permission_mask: u16,// Bit0=ReadOnly, Bit1=DiagnosticProbe, Bit2=VirtualActuation (never auto-physical!)
    pub flags: u32,          // Bit0=ReadyNow, Bit1=ChannelOnlyUnverifiedLoad, Bit2=AddressCollision
    pub reserved: u32,
}

impl CapabilityComponentEntry {
    pub const EMPTY: Self = Self {
        component_id: 0,
        kind_code: 0,
        bus_code: 0,
        provenance: CapabilityProvenance::Unknown,
        health: ComponentHealthCode::Unknown,
        unit_code: 0,
        axis_mask: 0,
        rate_hz_x10: 0,
        permission_mask: 0,
        flags: 0,
        reserved: 0,
    };

    pub fn encode(&self, out: &mut [u8]) -> Result<usize, FrameStatus> {
        if out.len() < CAP_ENTRY_WIRE_LEN || self.component_id == 0 {
            return Err(FrameStatus::InvalidPayload);
        }
        out[0..2].copy_from_slice(&self.component_id.to_le_bytes());
        out[2] = self.kind_code;
        out[3] = self.bus_code;
        out[4] = self.provenance as u8;
        out[5] = self.health as u8;
        out[6] = self.unit_code;
        out[7] = self.axis_mask;
        out[8..10].copy_from_slice(&self.rate_hz_x10.to_le_bytes());
        out[10..12].copy_from_slice(&self.permission_mask.to_le_bytes());
        out[12..16].copy_from_slice(&self.flags.to_le_bytes());
        out[16..20].copy_from_slice(&self.reserved.to_le_bytes());
        Ok(CAP_ENTRY_WIRE_LEN)
    }

    pub fn decode(data: &[u8]) -> Result<Self, FrameStatus> {
        if data.len() < CAP_ENTRY_WIRE_LEN {
            return Err(FrameStatus::InvalidPayload);
        }
        let component_id = u16::from_le_bytes([data[0], data[1]]);
        if component_id == 0 {
            return Err(FrameStatus::InvalidPayload);
        }
        let provenance = CapabilityProvenance::parse(data[4]).ok_or(FrameStatus::InvalidPayload)?;
        let health = ComponentHealthCode::parse(data[5]).ok_or(FrameStatus::InvalidPayload)?;
        Ok(Self {
            component_id,
            kind_code: data[2],
            bus_code: data[3],
            provenance,
            health,
            unit_code: data[6],
            axis_mask: data[7],
            rate_hz_x10: u16::from_le_bytes([data[8], data[9]]),
            permission_mask: u16::from_le_bytes([data[10], data[11]]),
            flags: u32::from_le_bytes([data[12], data[13], data[14], data[15]]),
            reserved: u32::from_le_bytes([data[16], data[17], data[18], data[19]]),
        })
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct CapabilityPage {
    pub schema_version: u8,
    pub page_index: u8,
    pub total_pages: u8,
    pub entry_count: u8,
    pub supported_features_mask: u64,
    pub ready_features_mask: u64,
    pub entries: [CapabilityComponentEntry; MAX_ENTRIES_PER_PAGE],
}

impl CapabilityPage {
    pub fn is_valid(&self) -> bool {
        if self.schema_version != CAPABILITY_PAGE_SCHEMA_V1 {
            return false;
        }
        if self.total_pages == 0
            || (self.total_pages as usize) > MAX_CAPABILITY_PAGES
            || self.page_index >= self.total_pages
            || (self.entry_count as usize) > MAX_ENTRIES_PER_PAGE
        {
            return false;
        }
        // A feature CANNOT be ready if it is not supported!
        if (self.ready_features_mask & !self.supported_features_mask) != 0 {
            return false;
        }
        let mut i = 0;
        while i < self.entry_count as usize {
            if self.entries[i].component_id == 0 {
                return false;
            }
            i += 1;
        }
        true
    }

    pub fn encode(&self, out: &mut [u8]) -> Result<usize, FrameStatus> {
        if !self.is_valid() {
            return Err(FrameStatus::InvalidPayload);
        }
        let total_len = CAP_PAGE_HEADER_LEN + (self.entry_count as usize) * CAP_ENTRY_WIRE_LEN;
        if out.len() < total_len {
            return Err(FrameStatus::InvalidPayload);
        }
        out[0] = self.schema_version;
        out[1] = self.page_index;
        out[2] = self.total_pages;
        out[3] = self.entry_count;
        out[4..12].copy_from_slice(&self.supported_features_mask.to_le_bytes());
        out[12..20].copy_from_slice(&self.ready_features_mask.to_le_bytes());
        let mut i = 0;
        while i < self.entry_count as usize {
            let off = CAP_PAGE_HEADER_LEN + i * CAP_ENTRY_WIRE_LEN;
            self.entries[i].encode(&mut out[off..off + CAP_ENTRY_WIRE_LEN])?;
            i += 1;
        }
        Ok(total_len)
    }

    pub fn decode(payload: &[u8]) -> Result<Self, FrameStatus> {
        if payload.len() < CAP_PAGE_HEADER_LEN || payload.len() > CAP_PAGE_MAX_WIRE_LEN {
            return Err(FrameStatus::InvalidPayload);
        }
        let schema_version = payload[0];
        let page_index = payload[1];
        let total_pages = payload[2];
        let entry_count = payload[3];
        let expected_len = CAP_PAGE_HEADER_LEN + (entry_count as usize) * CAP_ENTRY_WIRE_LEN;
        if payload.len() != expected_len || (entry_count as usize) > MAX_ENTRIES_PER_PAGE {
            return Err(FrameStatus::InvalidPayload);
        }
        let supported_features_mask = u64::from_le_bytes([
            payload[4], payload[5], payload[6], payload[7],
            payload[8], payload[9], payload[10], payload[11],
        ]);
        let ready_features_mask = u64::from_le_bytes([
            payload[12], payload[13], payload[14], payload[15],
            payload[16], payload[17], payload[18], payload[19],
        ]);
        let mut entries = [CapabilityComponentEntry::EMPTY; MAX_ENTRIES_PER_PAGE];
        let mut i = 0;
        while i < entry_count as usize {
            let off = CAP_PAGE_HEADER_LEN + i * CAP_ENTRY_WIRE_LEN;
            entries[i] = CapabilityComponentEntry::decode(&payload[off..off + CAP_ENTRY_WIRE_LEN])?;
            i += 1;
        }
        let page = Self {
            schema_version,
            page_index,
            total_pages,
            entry_count,
            supported_features_mask,
            ready_features_mask,
            entries,
        };
        if !page.is_valid() {
            return Err(FrameStatus::InvalidPayload);
        }
        Ok(page)
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum PageIngestStatus {
    AcceptedIncomplete,
    AcceptedComplete,
    DuplicateIgnored,
    RejectedConflictingPage,
    RejectedInvalidPage,
}

/// Bounded assembler for multi-page capability announcements.
/// Handles out-of-order arrival and duplicates; NEVER treats missing pages as ready!
pub struct CapabilityPageAssembler {
    expected_total_pages: u8,
    received_mask: u8,
    supported_mask: u64,
    ready_mask: u64,
    pages: [Option<CapabilityPage>; MAX_CAPABILITY_PAGES],
}

impl CapabilityPageAssembler {
    pub const fn new() -> Self {
        Self {
            expected_total_pages: 0,
            received_mask: 0,
            supported_mask: 0,
            ready_mask: 0,
            pages: [None; MAX_CAPABILITY_PAGES],
        }
    }

    pub const fn is_complete(&self) -> bool {
        if self.expected_total_pages == 0 {
            return false;
        }
        let full_mask = if self.expected_total_pages == 8 {
            0xFF
        } else {
            (1u8 << self.expected_total_pages) - 1
        };
        (self.received_mask & full_mask) == full_mask
    }

    /// Returns negotiated ready features intersected with peer's known feature mask ONLY when ALL pages arrived.
    pub const fn ready_features_for_peer(&self, peer_known_mask: u64) -> u64 {
        if !self.is_complete() {
            return 0;
        }
        self.ready_mask & peer_known_mask
    }

    pub const fn supported_features(&self) -> u64 {
        self.supported_mask
    }

    pub fn ingest(&mut self, page: CapabilityPage) -> PageIngestStatus {
        if !page.is_valid() {
            return PageIngestStatus::RejectedInvalidPage;
        }
        if self.expected_total_pages == 0 {
            self.expected_total_pages = page.total_pages;
            self.supported_mask = page.supported_features_mask;
            self.ready_mask = page.ready_features_mask;
        } else if self.expected_total_pages != page.total_pages
            || self.supported_mask != page.supported_features_mask
            || self.ready_mask != page.ready_features_mask
        {
            return PageIngestStatus::RejectedConflictingPage;
        }

        let idx = page.page_index as usize;
        if let Some(existing) = self.pages[idx] {
            if existing == page {
                return PageIngestStatus::DuplicateIgnored;
            }
            return PageIngestStatus::RejectedConflictingPage;
        }

        self.pages[idx] = Some(page);
        self.received_mask |= 1u8 << idx;
        if self.is_complete() {
            PageIngestStatus::AcceptedComplete
        } else {
            PageIngestStatus::AcceptedIncomplete
        }
    }
}
