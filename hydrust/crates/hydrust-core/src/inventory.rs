//! HYD-AC-06: Hardware-neutral sensor & actuator inventory classifier (`#![no_std]`, zero heap).
//! Strictly separates:
//! - Identified hardware device (bus handshake / WHO_AM_I verified)
//! - Declared channel (board manifest PWM/DSHOT output — NEVER proves a motor is attached!)
//! - Observed physical effect (verified via controlled diagnostic response)
//! - Unknown / silent response (missing response NEVER recorded as confirmed hardware absence!)

pub const MAX_INVENTORY_ITEMS: usize = 16;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum InventoryEvidenceState {
    IdentifiedDevice = 1,
    DeclaredChannelOnly = 2,
    ObservedPhysicalEffect = 3,
    UnknownNoResponse = 4,
    AddressConflict = 5,
    SwappedIdentity = 6,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum MotorPresenceEvidence {
    NotApplicable = 0,
    UnverifiedChannelOnly = 1, // PWM pin exists, NO proof motor/ESC is physically connected!
    ConfirmedByCurrentOrMotion = 2,
    UnknownSilent = 3,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct DiagnosticProbeSample {
    pub component_id: u16,
    pub bus_code: u8,
    pub address: u16,
    pub is_actuator_channel: bool,
    pub responded: bool,
    pub hardware_signature: u32,
    pub observed_motion_or_current: bool,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct InventoryRecord {
    pub component_id: u16,
    pub bus_code: u8,
    pub address: u16,
    pub state: InventoryEvidenceState,
    pub motor_evidence: MotorPresenceEvidence,
    pub hardware_signature: u32,
    pub confidence_permille: u16, // 0..=1000
}

pub struct HardwareInventoryLedger {
    count: usize,
    items: [Option<InventoryRecord>; MAX_INVENTORY_ITEMS],
}

impl HardwareInventoryLedger {
    pub const fn new() -> Self {
        Self {
            count: 0,
            items: [None; MAX_INVENTORY_ITEMS],
        }
    }

    pub const fn len(&self) -> usize {
        self.count
    }

    pub fn get(&self, idx: usize) -> Option<InventoryRecord> {
        if idx < self.count {
            self.items[idx]
        } else {
            None
        }
    }

    /// Records a passive or diagnostic probe result while enforcing HYD-AC-06 epistemic invariants.
    pub fn record_probe(&mut self, sample: DiagnosticProbeSample) -> Option<InventoryRecord> {
        if sample.component_id == 0 {
            return None;
        }

        // Check for bus address collision with a different component_id on the same bus.
        let mut address_collision = false;
        let mut existing_idx: Option<usize> = None;
        let mut i = 0;
        while i < self.count {
            if let Some(rec) = self.items[i] {
                if rec.component_id == sample.component_id {
                    existing_idx = Some(i);
                } else if sample.address != 0 && rec.bus_code == sample.bus_code && rec.address == sample.address {
                    address_collision = true;
                }
            }
            i += 1;
        }

        let (state, motor_evidence, confidence) = if address_collision {
            (
                InventoryEvidenceState::AddressConflict,
                if sample.is_actuator_channel {
                    MotorPresenceEvidence::UnknownSilent
                } else {
                    MotorPresenceEvidence::NotApplicable
                },
                0u16,
            )
        } else if let Some(idx) = existing_idx {
            let prev = self.items[idx].unwrap();
            if sample.responded
                && prev.hardware_signature != 0
                && sample.hardware_signature != 0
                && prev.hardware_signature != sample.hardware_signature
            {
                (
                    InventoryEvidenceState::SwappedIdentity,
                    if sample.is_actuator_channel {
                        MotorPresenceEvidence::UnverifiedChannelOnly
                    } else {
                        MotorPresenceEvidence::NotApplicable
                    },
                    100u16,
                )
            } else {
                Self::classify_single(sample)
            }
        } else {
            Self::classify_single(sample)
        };

        let record = InventoryRecord {
            component_id: sample.component_id,
            bus_code: sample.bus_code,
            address: sample.address,
            state,
            motor_evidence,
            hardware_signature: sample.hardware_signature,
            confidence_permille: confidence,
        };

        if let Some(idx) = existing_idx {
            self.items[idx] = Some(record);
            Some(record)
        } else if self.count < MAX_INVENTORY_ITEMS {
            self.items[self.count] = Some(record);
            self.count += 1;
            Some(record)
        } else {
            None
        }
    }

    fn classify_single(sample: DiagnosticProbeSample) -> (InventoryEvidenceState, MotorPresenceEvidence, u16) {
        if sample.is_actuator_channel {
            if sample.observed_motion_or_current {
                (
                    InventoryEvidenceState::ObservedPhysicalEffect,
                    MotorPresenceEvidence::ConfirmedByCurrentOrMotion,
                    900,
                )
            } else {
                // HYD-AC-06 invariant: PWM channel presence NEVER implies a motor is connected!
                (
                    InventoryEvidenceState::DeclaredChannelOnly,
                    MotorPresenceEvidence::UnverifiedChannelOnly,
                    250,
                )
            }
        } else if sample.responded && sample.hardware_signature != 0 {
            (
                InventoryEvidenceState::IdentifiedDevice,
                MotorPresenceEvidence::NotApplicable,
                950,
            )
        } else {
            // HYD-AC-06 invariant: absence of response is UnknownNoResponse, NEVER confirmed absence!
            (
                InventoryEvidenceState::UnknownNoResponse,
                MotorPresenceEvidence::NotApplicable,
                0,
            )
        }
    }
}
