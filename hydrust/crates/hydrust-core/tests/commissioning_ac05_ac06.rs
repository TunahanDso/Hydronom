//! HYD-AC-05 & HYD-AC-06 Rust unit & golden-vector acceptance tests.

use hydrust_core::capability_page::{
    CapabilityComponentEntry, CapabilityPage, CapabilityPageAssembler, CapabilityProvenance,
    ComponentHealthCode, PageIngestStatus, CAPABILITY_PAGE_SCHEMA_V1, CAP_PAGE_MAX_WIRE_LEN,
    MAX_ENTRIES_PER_PAGE,
};
use hydrust_core::inventory::{
    DiagnosticProbeSample, HardwareInventoryLedger, InventoryEvidenceState, MotorPresenceEvidence,
};

#[test]
fn hyd_ac05_golden_capability_page_roundtrip_out_of_order_duplicate_and_legacy_peer_mask() {
    let mut e0 = CapabilityComponentEntry::EMPTY;
    e0.component_id = 101;
    e0.kind_code = 1; // Sensor (IMU)
    e0.bus_code = 1;  // I2C
    e0.provenance = CapabilityProvenance::HardwareReported;
    e0.health = ComponentHealthCode::Healthy;
    e0.unit_code = 2; // rad/s
    e0.axis_mask = 0x3F;
    e0.rate_hz_x10 = 1000; // 100.0 Hz
    e0.permission_mask = 0x03;
    e0.flags = 0x01; // ReadyNow

    let mut e1 = CapabilityComponentEntry::EMPTY;
    e1.component_id = 201;
    e1.kind_code = 2; // ActuatorChannel (PWM)
    e1.bus_code = 5;  // PWM
    e1.provenance = CapabilityProvenance::HardwareReported;
    e1.health = ComponentHealthCode::Unknown;
    e1.unit_code = 4; // N
    e1.axis_mask = 0x00; // Unknown until verified!
    e1.rate_hz_x10 = 500;
    e1.permission_mask = 0x04; // VirtualActuation
    e1.flags = 0x02; // ChannelOnlyUnverifiedLoad

    let page0 = CapabilityPage {
        schema_version: CAPABILITY_PAGE_SCHEMA_V1,
        page_index: 0,
        total_pages: 2,
        entry_count: 1,
        supported_features_mask: 0x000F,
        ready_features_mask: 0x0005,
        entries: [e0, CapabilityComponentEntry::EMPTY, CapabilityComponentEntry::EMPTY, CapabilityComponentEntry::EMPTY],
    };
    let page1 = CapabilityPage {
        schema_version: CAPABILITY_PAGE_SCHEMA_V1,
        page_index: 1,
        total_pages: 2,
        entry_count: 1,
        supported_features_mask: 0x000F,
        ready_features_mask: 0x0005,
        entries: [e1, CapabilityComponentEntry::EMPTY, CapabilityComponentEntry::EMPTY, CapabilityComponentEntry::EMPTY],
    };

    // Binary wire roundtrip
    let mut buf0 = [0u8; CAP_PAGE_MAX_WIRE_LEN];
    let n0 = page0.encode(&mut buf0).expect("page0 encode");
    assert_eq!(n0, 40);
    let dec0 = CapabilityPage::decode(&buf0[..n0]).expect("page0 decode");
    assert_eq!(dec0, page0);

    // Out-of-order ingestion: page1 arrives first -> NOT ready while page0 is missing!
    let mut asm = CapabilityPageAssembler::new();
    assert_eq!(asm.ingest(page1), PageIngestStatus::AcceptedIncomplete);
    assert!(!asm.is_complete());
    assert_eq!(asm.ready_features_for_peer(0xFFFF), 0); // Missing page NEVER marked ready!

    // Duplicate page1 ignored idempotently
    assert_eq!(asm.ingest(page1), PageIngestStatus::DuplicateIgnored);

    // Page0 arrives -> complete!
    assert_eq!(asm.ingest(dec0), PageIngestStatus::AcceptedComplete);
    assert!(asm.is_complete());
    // Legacy peer only knows bit0 -> cannot use unknown feature bit2!
    assert_eq!(asm.ready_features_for_peer(0x0001), 0x0001);
    assert_eq!(asm.ready_features_for_peer(0x000F), 0x0005);

    // Invalid: ready bit not in supported mask MUST be rejected
    let invalid = CapabilityPage {
        ready_features_mask: 0x0010,
        ..page0
    };
    assert!(!invalid.is_valid());
    assert_eq!(asm.ingest(invalid), PageIngestStatus::RejectedInvalidPage);

    // Conflicting page0 with different entry MUST be rejected
    let mut conflict = page0;
    conflict.entries[0].rate_hz_x10 = 500;
    assert_eq!(asm.ingest(conflict), PageIngestStatus::RejectedConflictingPage);
    assert_eq!(MAX_ENTRIES_PER_PAGE, 4);
}

#[test]
fn hyd_ac06_inventory_never_confuses_pwm_with_motor_or_silence_with_absence_and_detects_conflicts() {
    let mut ledger = HardwareInventoryLedger::new();

    // 1. PWM channel without observed current/motion -> DeclaredChannelOnly + UnverifiedChannelOnly
    let pwm = ledger
        .record_probe(DiagnosticProbeSample {
            component_id: 201,
            bus_code: 5,
            address: 1,
            is_actuator_channel: true,
            responded: true,
            hardware_signature: 0,
            observed_motion_or_current: false,
        })
        .unwrap();
    assert_eq!(pwm.state, InventoryEvidenceState::DeclaredChannelOnly);
    assert_eq!(pwm.motor_evidence, MotorPresenceEvidence::UnverifiedChannelOnly);

    // 2. Silent sensor -> UnknownNoResponse (NEVER confirmed absent!)
    let silent = ledger
        .record_probe(DiagnosticProbeSample {
            component_id: 102,
            bus_code: 1,
            address: 0x76,
            is_actuator_channel: false,
            responded: false,
            hardware_signature: 0,
            observed_motion_or_current: false,
        })
        .unwrap();
    assert_eq!(silent.state, InventoryEvidenceState::UnknownNoResponse);

    // 3. Identified IMU on I2C 0x28
    let imu = ledger
        .record_probe(DiagnosticProbeSample {
            component_id: 101,
            bus_code: 1,
            address: 0x28,
            is_actuator_channel: false,
            responded: true,
            hardware_signature: 0xB008_5001,
            observed_motion_or_current: false,
        })
        .unwrap();
    assert_eq!(imu.state, InventoryEvidenceState::IdentifiedDevice);

    // 4. Device swap on component 101 (different hardware signature on same slot) -> SwappedIdentity
    let swapped = ledger
        .record_probe(DiagnosticProbeSample {
            component_id: 101,
            bus_code: 1,
            address: 0x28,
            is_actuator_channel: false,
            responded: true,
            hardware_signature: 0xC000_9999,
            observed_motion_or_current: false,
        })
        .unwrap();
    assert_eq!(swapped.state, InventoryEvidenceState::SwappedIdentity);

    // 5. Address collision on I2C 0x28 by a different component_id -> AddressConflict
    let collision = ledger
        .record_probe(DiagnosticProbeSample {
            component_id: 103,
            bus_code: 1,
            address: 0x28,
            is_actuator_channel: false,
            responded: true,
            hardware_signature: 0xDEAD_0001,
            observed_motion_or_current: false,
        })
        .unwrap();
    assert_eq!(collision.state, InventoryEvidenceState::AddressConflict);
}
