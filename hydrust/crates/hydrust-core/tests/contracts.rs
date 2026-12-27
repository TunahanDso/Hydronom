use hydrust_core::wire::*;
use hydrust_core::supervision::*;
use hydrust_core::handshake::*;
use hydrust_core::measurement::*;
use hydrust_core::motion_target::*;
use hydrust_core::clock_sync::*;
use hydrust_core::transport::*;

#[test]
fn crc_reference() { assert_eq!(crc16(b"123456789"), 0x29b1); }
#[test]
fn shared_heartbeat_vector() {
    let expected = [0x48, 0x52, 0x01, 0x01, 0x78, 0x56, 0x34, 0x12, 0x00, 0x00, 0xe8, 0xb7];
    let mut out = [0; MAX_FRAME];
    let frame = Frame { kind: Kind::Heartbeat, sequence: 0x12345678, payload: &[] };
    let n = encode(frame, &mut out).unwrap();
    assert_eq!(&out[..n], &expected);
    assert_eq!(decode(&expected).unwrap(), frame);
}
#[test]
fn reject_bad_frames() {
    let mut out = [0; MAX_FRAME];
    let n = encode(Frame { kind: Kind::Status, sequence: 99, payload: b"abc" }, &mut out).unwrap();
    for len in 0..n { assert!(decode(&out[..len]).is_err()); }
    for byte in 0..n {
        let mut damaged = out;
        damaged[byte] ^= 1;
        assert!(decode(&damaged[..n]).is_err());
    }
    assert!(decode(&out[..n+1]).is_err());
}
#[test]
fn bounded_payload() {
    let mut out = [0; MAX_FRAME];
    let p = [42; MAX_PAYLOAD];
    let frame = Frame { kind: Kind::SensorSample, sequence: u32::MAX, payload: &p };
    assert_eq!(encode(frame, &mut out), Ok(MAX_FRAME));
    assert_eq!(decode(&out), Ok(frame));
    assert_eq!(encode(frame, &mut out[..MAX_FRAME-1]), Err(Error::Length));
    assert_eq!(encode(Frame { kind: Kind::Heartbeat, sequence: 1, payload: b"x" }, &mut out), Err(Error::Payload));
}
#[test]
fn starts_safe_and_zero_timestamp_expires() {
    let mut m = LinkMonitor::new(100).unwrap();
    assert_eq!(m.state(), State::AwaitingHeartbeat);
    assert_eq!(m.heartbeat(1, 0), Ok(()));
    m.tick(99); assert_eq!(m.state(), State::Healthy);
    m.tick(100); assert_eq!(m.state(), State::FaultLatched(Fault::Timeout));
    assert_eq!(m.heartbeat(2, 100), Err(ObserveError::Latched));
}
#[test]
fn duplicates_and_reorder_do_not_renew() {
    let mut m = LinkMonitor::new(100).unwrap();
    m.heartbeat(42, 0).unwrap();
    assert_eq!(m.heartbeat(42, 80), Err(ObserveError::StaleSequence));
    assert_eq!(m.heartbeat(41, 90), Err(ObserveError::StaleSequence));
    m.tick(100);
    assert_eq!(m.state(), State::FaultLatched(Fault::Timeout));
}
#[test]
fn wrapping_and_clock_regression() {
    let mut m = LinkMonitor::new(100).unwrap();
    m.heartbeat(u32::MAX, 10).unwrap();
    m.heartbeat(0, 11).unwrap();
    m.tick(9);
    assert_eq!(m.state(), State::FaultLatched(Fault::ClockRegression));
}
#[test]
fn emergency_stop_requires_local_reset_and_new_heartbeat() {
    let mut m = LinkMonitor::new(100).unwrap();
    m.heartbeat(1, 10).unwrap();
    m.trip(Fault::EmergencyStop);
    m.trip(Fault::InvalidFrame);
    assert_eq!(m.state(), State::FaultLatched(Fault::EmergencyStop));
    assert!(m.heartbeat(2, 20).is_err());
    m.reset_local();
    assert_eq!(m.state(), State::AwaitingHeartbeat);
    m.heartbeat(1, 30).unwrap();
    assert_eq!(m.state(), State::Healthy);
}
#[test]
fn deadline_cannot_be_renewed_late() {
    let mut m = LinkMonitor::new(10).unwrap();
    m.heartbeat(1, 0).unwrap();
    assert_eq!(m.heartbeat(2, 10), Err(ObserveError::Latched));
    assert!(LinkMonitor::new(0).is_none());
}

#[test]
fn hyd_l01_version_negotiation_fails_closed_to_diagnostic_only() {
    let incompatible = negotiate_version(&[1, 2], &[99], true);
    assert_eq!(incompatible.state, NegotiationState::DiagnosticOnly);
    assert_eq!(incompatible.negotiated_version, None);
    assert!(!incompatible.allows_motion_targets);
    assert!(!incompatible.allows_actuation);

    let hr1_motion = negotiate_version(&[1, 2], &[1], true);
    assert_eq!(hr1_motion.state, NegotiationState::DiagnosticOnly);
    assert_eq!(hr1_motion.negotiated_version, Some(1));
    assert!(!hr1_motion.allows_motion_targets);

    let hr1_diag = negotiate_version(&[1, 2], &[1], false);
    assert_eq!(hr1_diag.state, NegotiationState::Negotiated);
    assert_eq!(hr1_diag.negotiated_version, Some(1));
    assert!(!hr1_diag.allows_motion_targets);

    let hr2 = negotiate_version(&[1, 2], &[1, 2], true);
    assert_eq!(hr2.state, NegotiationState::Negotiated);
    assert_eq!(hr2.negotiated_version, Some(2));
    assert!(hr2.allows_motion_targets);
    assert!(!hr2.allows_actuation);
}

#[test]
fn hyd_l01_fragmentation_and_legacy_kind_overloading_are_explicitly_classified() {
    let expected = [0x48, 0x52, 0x01, 0x01, 0x78, 0x56, 0x34, 0x12, 0x00, 0x00, 0xe8, 0xb7];
    assert_eq!(classify_hr1_frame(&expected), FrameStatus::Complete);

    for len in 0..expected.len() {
        assert_eq!(classify_hr1_frame(&expected[..len]), FrameStatus::TruncatedOrFragmented);
    }

    let mut trailing = [0u8; 13];
    trailing[..12].copy_from_slice(&expected);
    assert_eq!(classify_hr1_frame(&trailing), FrameStatus::TrailingBytes);

    let mut overloaded_kind = expected;
    overloaded_kind[3] = 4; // Forbidden new kind under HR/1
    assert_eq!(classify_hr1_frame(&overloaded_kind), FrameStatus::UnknownKind);

    let mut v2_frame = expected;
    v2_frame[2] = 2;
    assert_eq!(classify_hr1_frame(&v2_frame), FrameStatus::UnsupportedVersion);

    let mut bad_crc = expected;
    bad_crc[11] ^= 1;
    assert_eq!(classify_hr1_frame(&bad_crc), FrameStatus::BadCrc);
}

const SHARED_PROFILE_DIGEST: [u8; PROFILE_DIGEST_LEN] = [
    0x01, 0x23, 0x45, 0x67, 0x89, 0xab, 0xcd, 0xef,
    0x01, 0x23, 0x45, 0x67, 0x89, 0xab, 0xcd, 0xef,
    0x01, 0x23, 0x45, 0x67, 0x89, 0xab, 0xcd, 0xef,
    0x01, 0x23, 0x45, 0x67, 0x89, 0xab, 0xcd, 0xef,
];

fn nominal_hello(executor: &[u8]) -> SessionHello {
    SessionHello {
        vehicle_id: fixed_id_from_bytes(b"mavera-usv-01").unwrap(),
        executor_id: fixed_id_from_bytes(executor).unwrap(),
        profile_digest: SHARED_PROFILE_DIGEST,
        session_id: 0x0102030405060708,
        session_epoch: 7,
        supported_modes: MODE_DIAGNOSTIC_ONLY | MODE_INTEGRATED_SIL | MODE_HIL,
        supported_frames: FRAME_MAP | FRAME_ODOM | FRAME_BASE_LINK,
        supported_features: FEATURE_MOTION_TARGETS_V2 | FEATURE_PROFILE_DIGEST_BINDING | FEATURE_MEASUREMENT_HEALTH_V2,
        required_features: FEATURE_MOTION_TARGETS_V2 | FEATURE_PROFILE_DIGEST_BINDING,
        boundary_version: CURRENT_BOUNDARY_VERSION,
        flags: 0,
    }
}

#[test]
fn hyd_l02_nominal_handshake_computes_common_capability_and_never_grants_actuation() {
    let host = nominal_hello(b"hydronom-rt");
    let mut peer = nominal_hello(b"hydrust-host");
    peer.supported_modes = MODE_DIAGNOSTIC_ONLY | MODE_INTEGRATED_SIL;
    peer.supported_frames = FRAME_ODOM | FRAME_BASE_LINK;
    peer.supported_features = FEATURE_MOTION_TARGETS_V2 | FEATURE_PROFILE_DIGEST_BINDING;

    let d = evaluate_handshake(&host, &peer, 7);
    assert!(d.accepted);
    assert_eq!(d.status, HandshakeStatus::Accepted);
    assert!(d.allows_motion_targets);
    assert!(!d.allows_actuation);
    assert_eq!(d.common_modes, MODE_DIAGNOSTIC_ONLY | MODE_INTEGRATED_SIL);
    assert_eq!(d.common_frames, FRAME_ODOM | FRAME_BASE_LINK);
    assert_eq!(d.common_features, FEATURE_MOTION_TARGETS_V2 | FEATURE_PROFILE_DIGEST_BINDING);
    assert_eq!(d.accepted_session_id, 0x0102030405060708);
    assert_eq!(d.accepted_session_epoch, 7);
}

#[test]
fn hyd_l02_rejects_wrong_vehicle_stale_session_changed_profile_and_unknown_mandatory_feature() {
    let host = nominal_hello(b"hydronom-rt");
    let base = nominal_hello(b"hydrust-host");

    // 1. Wrong vehicle
    let mut wrong_v = base;
    wrong_v.vehicle_id = fixed_id_from_bytes(b"derun-uuv-01").unwrap();
    let d1 = evaluate_handshake(&host, &wrong_v, 7);
    assert!(!d1.accepted && !d1.allows_motion_targets && d1.status == HandshakeStatus::RejectedVehicleMismatch);

    // 2. Old session epoch
    let mut old_epoch = base;
    old_epoch.session_epoch = 6;
    let d2 = evaluate_handshake(&host, &old_epoch, 7);
    assert!(!d2.accepted && d2.status == HandshakeStatus::RejectedStaleSession);

    // 3. Changed profile digest
    let mut changed_profile = base;
    changed_profile.profile_digest[0] ^= 0xff;
    let d3 = evaluate_handshake(&host, &changed_profile, 7);
    assert!(!d3.accepted && d3.status == HandshakeStatus::RejectedProfileDigestMismatch);

    // 4. Unknown mandatory feature
    let mut unknown_feat = base;
    unknown_feat.required_features = 1u32 << 31;
    let d4 = evaluate_handshake(&host, &unknown_feat, 7);
    assert!(!d4.accepted && d4.status == HandshakeStatus::RejectedUnknownMandatoryFeature);

    // 5. Boundary mismatch
    let mut bad_boundary = base;
    bad_boundary.boundary_version = 3;
    let d5 = evaluate_handshake(&host, &bad_boundary, 7);
    assert!(!d5.accepted && d5.status == HandshakeStatus::RejectedBoundaryVersionMismatch);
}

#[test]
fn hyd_l02_hr2_session_hello_wire_roundtrip_and_crc_check() {
    let hello = nominal_hello(b"hydrust-host");
    let mut payload = [0u8; SESSION_HELLO_PAYLOAD_LEN];
    assert_eq!(hello.encode_payload(&mut payload), Ok(SESSION_HELLO_PAYLOAD_LEN));

    let mut frame_buf = [0u8; 112];
    let n = encode_hr2_frame(
        Hr2Frame { kind: Hr2Kind::SessionHello, sequence: 42, payload: &payload },
        &mut frame_buf,
    ).unwrap();
    assert_eq!(n, 112);

    let decoded_frame = decode_hr2_frame(&frame_buf[..n]).unwrap();
    assert_eq!(decoded_frame.kind, Hr2Kind::SessionHello);
    assert_eq!(decoded_frame.sequence, 42);
    let decoded_hello = SessionHello::decode_payload(decoded_frame.payload).unwrap();
    assert_eq!(decoded_hello, hello);

    // Single-bit corruption -> BadCrc
    frame_buf[50] ^= 1;
    assert_eq!(decode_hr2_frame(&frame_buf[..n]), Err(FrameStatus::BadCrc));
}

#[test]
fn hyd_l03_measurement_roundtrip_dedup_online_stale_and_chunked_scan() {
    let sample = MeasurementSample {
        sensor_id: fixed_id_from_bytes(b"imu_main").unwrap(),
        measurement_id: 101,
        kind: MeasurementKind::Imu,
        unit: MeasurementUnit::RadiansPerSecond,
        source_domain: 1,
        mount_revision: 3,
        local_capture_counter_us: 1_500_000,
        converted_utc_ticks: 0,
        values: [0.01, -0.02, 0.15],
        uncertainty_std: [0.001, 0.001, 0.002],
        quality_0_100: 98,
    };

    let mut payload = [0u8; MEASUREMENT_PAYLOAD_LEN];
    assert_eq!(sample.encode_payload(&mut payload), Ok(MEASUREMENT_PAYLOAD_LEN));
    let decoded = MeasurementSample::decode_payload(&payload).unwrap();
    assert_eq!(decoded, sample);

    // Deduplicator: same measurement cannot enter twice; regressing capture counter rejected
    let mut dedup = SensorDeduplicator::new();
    assert_eq!(dedup.try_admit(&sample), IngestionStatus::Accepted);
    assert_eq!(dedup.try_admit(&sample), IngestionStatus::RejectedDuplicateOrStaleId);
    let mut regressed = sample;
    regressed.measurement_id = 102;
    regressed.local_capture_counter_us = 1_400_000;
    assert_eq!(dedup.try_admit(&regressed), IngestionStatus::RejectedCaptureCounterRegressed);

    // Online-but-stale distinction
    let stale = evaluate_sensor_health(true, 1_500_000, Some(1_000_000), 200_000, 0);
    assert!(stale.is_online && !stale.is_measurement_fresh && stale.operational_health == SensorOperationalHealth::OnlineStale);

    // Partial scan is never valid; only complete CRC-verified scan returns Complete
    let full_scan = [10u8, 20, 30, 40, 50, 60, 70, 80, 90];
    let expected_crc = crc16(&full_scan);
    let mut asm: BoundedScanAssembler<8, 16> = BoundedScanAssembler::new();
    let mut out = [0u8; 32];

    assert_eq!(asm.ingest_chunk(10, 0, 3, 1, expected_crc, &full_scan[0..3], &mut out), ScanAssemblyStatus::Incomplete);
    assert_eq!(asm.ingest_chunk(10, 0, 3, 1, expected_crc, &full_scan[0..3], &mut out), ScanAssemblyStatus::RejectedDuplicateChunk);
    assert_eq!(asm.ingest_chunk(10, 2, 3, 1, expected_crc, &full_scan[6..9], &mut out), ScanAssemblyStatus::Incomplete);
    assert_eq!(asm.ingest_chunk(10, 1, 3, 1, expected_crc, &full_scan[3..6], &mut out), ScanAssemblyStatus::Complete(9));
    assert_eq!(&out[..9], &full_scan);
}

#[test]
fn hyd_l04_motion_target_idempotency_conflict_unauthorized_axis_and_expiry() {
    let target = MotionTarget {
        command_id: 10,
        replaces_command_id: 0,
        session_id: 1001,
        session_epoch: 5,
        semantic: MotionTargetSemantic::BodyVelocity,
        reference_frame_mask: FRAME_BASE_LINK as u16,
        axes_mask: AXIS_SURGE | AXIS_YAW,
        lease_ms: 400,
        values: [1.2, 0.0, 0.0, 0.0, 0.0, 0.25],
    };

    let mut payload = [0u8; MOTION_TARGET_PAYLOAD_LEN];
    assert_eq!(target.encode_payload(&mut payload), Ok(MOTION_TARGET_PAYLOAD_LEN));
    assert_eq!(MotionTarget::decode_payload(&payload), Ok(target));

    let mut guard: MotionTargetLifecycleGuard<16> = MotionTargetLifecycleGuard::new(1001, 5, AXIS_SURGE | AXIS_YAW);

    // 1. Applied
    let ack1 = guard.process(&target, 1000, true, false);
    assert_eq!(ack1.state, MotionTargetLifecycleState::Applied);
    assert!(!ack1.is_idempotent_duplicate);
    assert_eq!(ack1.expires_at_ms, 1400);

    // 2. Same id + identical content -> idempotent duplicate (does not extend lease)
    let ack_dup = guard.process(&target, 1200, true, false);
    assert!(ack_dup.is_idempotent_duplicate);
    assert_eq!(ack_dup.expires_at_ms, 1400);

    // 3. Same id + DIFFERENT content -> Rejected ConflictingCommandId
    let mut conflict = target;
    conflict.values[0] = 2.5;
    let ack_conflict = guard.process(&conflict, 1250, true, false);
    assert_eq!(ack_conflict.state, MotionTargetLifecycleState::Rejected);
    assert_eq!(ack_conflict.reject_reason, MotionTargetRejectReason::ConflictingCommandId);

    // 4. Unauthorized axis (Heave) -> Rejected UnauthorizedAxis
    let mut bad_axis = target;
    bad_axis.command_id = 11;
    bad_axis.axes_mask = AXIS_SURGE | AXIS_HEAVE;
    bad_axis.values = [1.0, 0.0, -0.5, 0.0, 0.0, 0.0];
    let ack_axis = guard.process(&bad_axis, 1260, true, false);
    assert_eq!(ack_axis.state, MotionTargetLifecycleState::Rejected);
    assert_eq!(ack_axis.reject_reason, MotionTargetRejectReason::UnauthorizedAxis);

    // 5. Constrained target + expiry
    let mut constrained = target;
    constrained.command_id = 12;
    constrained.replaces_command_id = 10;
    constrained.lease_ms = 300;
    let ack_c = guard.process(&constrained, 1300, true, true);
    assert_eq!(ack_c.state, MotionTargetLifecycleState::Constrained);
    let exp = guard.tick(1600).unwrap();
    assert_eq!(exp.state, MotionTargetLifecycleState::Expired);
    assert_eq!(exp.command_id, 12);
}

#[test]
fn hyd_l05_clock_mapping_epoch_invariance_uncertainty_rejection_and_regression_latch() {
    // Two identical elapsed-duration streams from completely different start epochs yield identical decisions
    let mut m_a = ClockMapper::new(20_000, 500).unwrap();
    let mut m_b = ClockMapper::new(20_000, 500).unwrap();

    assert_eq!(m_a.update_calibration(1_000, 50_000, 3_000), ClockMappingStatus::Valid);
    assert_eq!(m_b.update_calibration(9_000_001_000, 77_000_050_000, 9_000_003_000), ClockMappingStatus::Valid);

    let r_a = m_a.map_peer_event(50_000 + 80_000, 2_000 + 100_000, 50_000);
    let r_b = m_b.map_peer_event(77_000_050_000 + 80_000, 9_000_002_000 + 100_000, 50_000);
    assert_eq!(r_a.is_usable, r_b.is_usable);
    assert!(r_a.is_usable);
    assert_eq!(r_a.effective_age_us, r_b.effective_age_us);

    // Uncertain target (excessive RTT or accumulated drift beyond budget) rejected
    let mut m_unc = ClockMapper::new(5_000, 500).unwrap();
    assert_eq!(m_unc.update_calibration(1_000, 10_000, 25_000), ClockMappingStatus::UncertaintyExceeded);
    assert!(!m_unc.map_peer_event(10_000, 25_000, 100_000).is_usable);

    // Backward clock jump latches regression and refuses to extend authority
    let reg = m_a.map_peer_event(50_000 + 80_000, 1_000, 500_000);
    assert_eq!(reg.status, ClockMappingStatus::ClockRegressionDetected);
    assert!(!reg.is_usable);
    assert!(m_a.is_regression_latched());

    // Wrapping sequence & reboot epoch requirement
    let mut seq = EpochSequenceGuard::new();
    assert_eq!(seq.observe(1, u32::MAX, false), SequenceOrderingStatus::Accepted);
    assert_eq!(seq.observe(1, 0, false), SequenceOrderingStatus::Accepted);
    assert_eq!(seq.observe(1, 0, false), SequenceOrderingStatus::RejectedDuplicate);
    assert_eq!(seq.observe(1, u32::MAX, false), SequenceOrderingStatus::RejectedReorderedOrStale);
    assert_eq!(seq.observe(1, 1, true), SequenceOrderingStatus::RejectedEpochAdvanceRequired);
    assert_eq!(seq.observe(2, 0, true), SequenceOrderingStatus::AcceptedNewEpoch);
}

#[test]
fn hyd_l06_bounded_stream_single_byte_coalesced_oversize_and_priority_isolation() {
    let mut f1 = [0u8; 64];
    let n1 = encode_hr2_frame(Hr2Frame { kind: Hr2Kind::SensorHealth, sequence: 1, payload: b"ok" }, &mut f1).unwrap();
    let mut f2 = [0u8; 64];
    let n2 = encode_hr2_frame(Hr2Frame { kind: Hr2Kind::MotionTargetAck, sequence: 2, payload: b"ack" }, &mut f2).unwrap();

    // 1. Single-byte fragmented feeding + coalesced back-to-back feeding
    let mut framer: BoundedStreamFramer<128> = BoundedStreamFramer::new(64).unwrap();
    let mut seen_seq = [0u32; 4];
    let mut seen_count = 0usize;

    // Garbage prefix + 1-byte chunks of f1 + truncated f2 -> only f1 emitted, incomplete f2 NEVER emitted!
    framer.feed(&[0xaa, 0xbb], |_, s, _| { seen_seq[seen_count] = s; seen_count += 1; });
    for b in &f1[..n1] {
        framer.feed(&[*b], |_, s, _| { seen_seq[seen_count] = s; seen_count += 1; });
    }
    framer.feed(&f2[..n2 - 1], |_, s, _| { seen_seq[seen_count] = s; seen_count += 1; });
    assert_eq!(seen_count, 1);
    assert_eq!(seen_seq[0], 1);

    // Final byte completes f2
    framer.feed(&f2[n2 - 1..n2], |_, s, _| { seen_seq[seen_count] = s; seen_count += 1; });
    assert_eq!(seen_count, 2);
    assert_eq!(seen_seq[1], 2);

    // Oversize header declared_len=999 (> max_payload 64) rejected without buffer overflow
    let oversize = [b'H', b'R', HR2_VERSION, Hr2Kind::Measurement as u8, 3, 0, 0, 0, 0xe7, 0x03];
    framer.feed(&oversize, |_, _, _| {});
    assert_eq!(framer.oversize_rejections, 1);

    // 2. Dual-priority isolation: bulk telemetry flood drops bulk, never starves control/safety
    let mut q: BoundedDualPriorityQueue<4, 2> = BoundedDualPriorityQueue::new();
    assert!(q.try_enqueue(QueuedMeta { kind: Hr2Kind::Measurement, sequence: 10 }));
    assert!(q.try_enqueue(QueuedMeta { kind: Hr2Kind::Measurement, sequence: 11 }));
    assert!(!q.try_enqueue(QueuedMeta { kind: Hr2Kind::Measurement, sequence: 12 })); // overflow drops bulk
    assert_eq!(q.bulk_dropped, 1);
    assert!(q.try_enqueue(QueuedMeta { kind: Hr2Kind::SensorHealth, sequence: 99 }));
    assert_eq!(q.control_dropped, 0);
    // Control/Safety always dequeues BEFORE bulk
    assert_eq!(q.try_dequeue(), Some(QueuedMeta { kind: Hr2Kind::SensorHealth, sequence: 99 }));
}

#[test]
fn hyd_l07_rfc4231_hmac_and_trusted_peer_session_security() {
    use hydrust_core::auth_session::{
        hmac_sha256_parts, seal_envelope, AuthRejectReason, TrustedPeerSession,
        SCOPE_OBSERVE_TELEMETRY, SCOPE_SEND_MOTION_TARGETS,
    };

    // 1. Official RFC 4231 Test Case 2: key = "Jefe", data = "what do ya want for nothing?"
    let rfc_mac = hmac_sha256_parts(b"Jefe", &[b"what do ya want for nothing?"]);
    assert_eq!(
        rfc_mac,
        [
            0x5b, 0xdc, 0xc1, 0x46, 0xbf, 0x60, 0x75, 0x4e,
            0x6a, 0x04, 0x24, 0x26, 0x08, 0x95, 0x75, 0xc7,
            0x5a, 0x00, 0x3f, 0x08, 0x9d, 0x27, 0x39, 0x83,
            0x9d, 0xec, 0x58, 0xb9, 0x64, 0xec, 0x38, 0x43,
        ]
    );

    // 2. Trusted peer session lifecycle
    let key1 = *b"SUPER_SECRET_KEY_MATERIAL_K1_001";
    let key2 = *b"SUPER_SECRET_KEY_MATERIAL_K2_002";
    let mut session = TrustedPeerSession::new(
        9001,
        "hydronom-rt-01",
        SCOPE_OBSERVE_TELEMETRY | SCOPE_SEND_MOTION_TARGETS,
        50_000,
        1,
        key1,
    ).unwrap();

    // Debug output MUST NEVER contain raw key bytes
    let dbg_text = format!("{:?}", session);
    assert!(!dbg_text.contains("SUPER_SECRET_KEY_MATERIAL"));
    assert!(dbg_text.contains("[REDACTED]"));

    // Plaintext downgrade is rejected unconditionally
    let plain = Hr2Frame { kind: Hr2Kind::MotionTarget, sequence: 1, payload: b"raw" };
    assert_eq!(session.verify_frame(plain, 1_000), Err(AuthRejectReason::PlaintextDowngrade));

    // Valid sealed envelope accepted
    let mut env_buf = [0u8; 256];
    let n1 = seal_envelope(
        9001, 1, &key1, "hydronom-rt-01", 1, 20_000,
        Hr2Kind::MotionTarget, SCOPE_SEND_MOTION_TARGETS, b"target-1", &mut env_buf,
    ).unwrap();
    let ok1 = session.verify_frame(
        Hr2Frame { kind: Hr2Kind::AuthenticatedEnvelope, sequence: 1, payload: &env_buf[..n1] },
        1_000,
    ).unwrap();
    assert_eq!(ok1.inner_kind, Hr2Kind::MotionTarget);
    assert_eq!(ok1.inner_payload, b"target-1");

    // Replay / old sequence rejected
    assert_eq!(
        session.verify_frame(
            Hr2Frame { kind: Hr2Kind::AuthenticatedEnvelope, sequence: 2, payload: &env_buf[..n1] },
            1_100,
        ),
        Err(AuthRejectReason::ReplayOrOldSequence)
    );

    // Tampered payload fails MAC without advancing sequence
    let mut tampered = env_buf;
    tampered[48] ^= 0x01;
    assert_eq!(
        session.verify_frame(
            Hr2Frame { kind: Hr2Kind::AuthenticatedEnvelope, sequence: 3, payload: &tampered[..n1] },
            1_200,
        ),
        Err(AuthRejectReason::BadMac)
    );

    // Wrong peer rejected
    let n_wrong = seal_envelope(
        9001, 1, &key1, "rogue-peer-99", 2, 20_000,
        Hr2Kind::MotionTarget, SCOPE_SEND_MOTION_TARGETS, b"target-2", &mut env_buf,
    ).unwrap();
    assert_eq!(
        session.verify_frame(
            Hr2Frame { kind: Hr2Kind::AuthenticatedEnvelope, sequence: 4, payload: &env_buf[..n_wrong] },
            1_300,
        ),
        Err(AuthRejectReason::WrongPeer)
    );

    // Key rotation + revocation of old key
    assert!(session.install_rotated_key(2, key2));
    let n2 = seal_envelope(
        9001, 2, &key2, "hydronom-rt-01", 2, 20_000,
        Hr2Kind::MotionTarget, SCOPE_SEND_MOTION_TARGETS, b"target-k2", &mut env_buf,
    ).unwrap();
    assert!(session.verify_frame(
        Hr2Frame { kind: Hr2Kind::AuthenticatedEnvelope, sequence: 5, payload: &env_buf[..n2] },
        1_400,
    ).is_ok());

    session.revoke_key(1);
    let n_revoked_k = seal_envelope(
        9001, 1, &key1, "hydronom-rt-01", 3, 20_000,
        Hr2Kind::MotionTarget, SCOPE_SEND_MOTION_TARGETS, b"old-key", &mut env_buf,
    ).unwrap();
    assert_eq!(
        session.verify_frame(
            Hr2Frame { kind: Hr2Kind::AuthenticatedEnvelope, sequence: 6, payload: &env_buf[..n_revoked_k] },
            1_500,
        ),
        Err(AuthRejectReason::KeyRevoked)
    );

    // Expired session rejected
    let n_exp = seal_envelope(
        9001, 2, &key2, "hydronom-rt-01", 4, 60_000,
        Hr2Kind::MotionTarget, SCOPE_SEND_MOTION_TARGETS, b"late", &mut env_buf,
    ).unwrap();
    assert_eq!(
        session.verify_frame(
            Hr2Frame { kind: Hr2Kind::AuthenticatedEnvelope, sequence: 7, payload: &env_buf[..n_exp] },
            50_001,
        ),
        Err(AuthRejectReason::SessionExpired)
    );

    // Revoked session rejected even before expiry
    session.revoke_session();
    assert_eq!(
        session.verify_frame(
            Hr2Frame { kind: Hr2Kind::AuthenticatedEnvelope, sequence: 8, payload: &env_buf[..n_exp] },
            2_000,
        ),
        Err(AuthRejectReason::SessionRevoked)
    );
}
