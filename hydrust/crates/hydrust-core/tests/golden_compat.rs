//! HYD-L08: Cross-language & version compatibility golden vector suite (Rust side).
//! Reads the shared static fixture `tests/fixtures/hydrolink-golden-vectors-v2.json`
//! independently of the Rust encoder so expected bytes are NEVER produced by the code under test.

use hydrust_core::auth_session::{
    seal_envelope, TrustedPeerSession, SCOPE_OBSERVE_TELEMETRY, SCOPE_SEND_MOTION_TARGETS,
};
use hydrust_core::handshake::{
    decode_hr2_frame, encode_hr2_frame, fixed_id_from_bytes, Hr2Frame, Hr2Kind, SessionHello,
    CURRENT_BOUNDARY_VERSION, FEATURE_AUTHENTICATED_SESSION, FEATURE_MEASUREMENT_HEALTH_V2,
    FEATURE_MOTION_TARGETS_V2, FEATURE_PROFILE_DIGEST_BINDING, FRAME_BASE_LINK, FRAME_MAP,
    FRAME_ODOM, FRAME_SENSOR_LINK, MODE_INTEGRATED_SIL, MODE_REFERENCE_SIL,
};
use hydrust_core::measurement::{MeasurementKind, MeasurementSample, MeasurementUnit};
use hydrust_core::motion_target::{MotionTarget, MotionTargetSemantic, AXIS_SURGE, AXIS_YAW};
use hydrust_core::wire::{
    classify_hr1_frame, decode as decode_hr1, encode as encode_hr1, negotiate_version,
    Frame as Hr1Frame, FrameStatus, Kind as Hr1Kind, NegotiationState,
};

const GOLDEN_JSON: &str = include_str!("../../../../tests/fixtures/hydrolink-golden-vectors-v2.json");

fn extract_json_string<'a>(json: &'a str, key: &str) -> &'a str {
    let needle = format!("\"{}\"", key);
    let idx = json.find(&needle).unwrap_or_else(|| panic!("missing key {}", key));
    let rest = &json[idx + needle.len()..];
    let colon = rest.find(':').unwrap();
    let after_colon = rest[colon + 1..].trim_start();
    assert!(after_colon.starts_with('"'), "expected string value for {}", key);
    let inner = &after_colon[1..];
    let end = inner.find('"').unwrap();
    &inner[..end]
}

fn extract_section<'a>(json: &'a str, section: &str) -> &'a str {
    let needle = format!("\"{}\"", section);
    let idx = json.find(&needle).unwrap_or_else(|| panic!("missing section {}", section));
    let rest = &json[idx + needle.len()..];
    let open = rest.find('{').unwrap();
    let mut depth = 0usize;
    for (i, ch) in rest[open..].char_indices() {
        match ch {
            '{' => depth += 1,
            '}' => {
                depth -= 1;
                if depth == 0 {
                    return &rest[open..open + i + 1];
                }
            }
            _ => {}
        }
    }
    panic!("unclosed section {}", section);
}

fn hex_to_bytes(hex: &str) -> Vec<u8> {
    assert_eq!(hex.len() % 2, 0);
    (0..hex.len())
        .step_by(2)
        .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap())
        .collect()
}

fn parse_expected_status(name: &str) -> FrameStatus {
    match name {
        "InvalidMagic" => FrameStatus::InvalidMagic,
        "UnsupportedVersion" => FrameStatus::UnsupportedVersion,
        "UnknownKind" => FrameStatus::UnknownKind,
        "TruncatedOrFragmented" => FrameStatus::TruncatedOrFragmented,
        "TrailingBytes" => FrameStatus::TrailingBytes,
        "BadCrc" => FrameStatus::BadCrc,
        "InvalidPayload" => FrameStatus::InvalidPayload,
        other => panic!("unknown FrameStatus {}", other),
    }
}

#[test]
fn hyd_l08_rust_matches_all_valid_golden_vectors_bidirectionally() {
    let valid = extract_section(GOLDEN_JSON, "validVectors");

    // 1. HR/1 Heartbeat seq=42
    let expected_hb = hex_to_bytes(extract_json_string(valid, "hr1_heartbeat_seq42"));
    let mut buf = [0u8; 256];
    let n = encode_hr1(Hr1Frame { kind: Hr1Kind::Heartbeat, sequence: 42, payload: &[] }, &mut buf).unwrap();
    assert_eq!(&buf[..n], expected_hb.as_slice());
    let dec_hb = decode_hr1(&expected_hb).unwrap();
    assert_eq!(dec_hb.kind, Hr1Kind::Heartbeat);
    assert_eq!(dec_hb.sequence, 42);
    assert!(dec_hb.payload.is_empty());

    // 2. HR/1 Status seq=7 "OKAY"
    let expected_status = hex_to_bytes(extract_json_string(valid, "hr1_status_seq7_okay"));
    let n = encode_hr1(Hr1Frame { kind: Hr1Kind::Status, sequence: 7, payload: b"OKAY" }, &mut buf).unwrap();
    assert_eq!(&buf[..n], expected_status.as_slice());
    let dec_st = decode_hr1(&expected_status).unwrap();
    assert_eq!(dec_st.kind, Hr1Kind::Status);
    assert_eq!(dec_st.sequence, 7);
    assert_eq!(dec_st.payload, b"OKAY");

    // 3. HR/2 SessionHello
    let expected_hello = hex_to_bytes(extract_json_string(valid, "hr2_session_hello_nominal"));
    let mut digest = [0u8; 32];
    for i in 0..32 {
        digest[i] = 0x11 + (i as u8);
    }
    let hello = SessionHello {
        vehicle_id: fixed_id_from_bytes(b"mavera-usv").unwrap(),
        executor_id: fixed_id_from_bytes(b"hydrust-sim-01").unwrap(),
        profile_digest: digest,
        session_id: 7001,
        session_epoch: 3,
        supported_modes: MODE_REFERENCE_SIL | MODE_INTEGRATED_SIL,
        supported_frames: FRAME_MAP | FRAME_ODOM | FRAME_BASE_LINK | FRAME_SENSOR_LINK,
        supported_features: FEATURE_MOTION_TARGETS_V2
            | FEATURE_PROFILE_DIGEST_BINDING
            | FEATURE_MEASUREMENT_HEALTH_V2
            | FEATURE_AUTHENTICATED_SESSION,
        required_features: FEATURE_MOTION_TARGETS_V2 | FEATURE_PROFILE_DIGEST_BINDING,
        boundary_version: CURRENT_BOUNDARY_VERSION,
        flags: 0,
    };
    let mut payload_buf = [0u8; 256];
    let p_len = hello.encode_payload(&mut payload_buf).unwrap();
    let f_len = encode_hr2_frame(
        Hr2Frame { kind: Hr2Kind::SessionHello, sequence: 10, payload: &payload_buf[..p_len] },
        &mut buf,
    ).unwrap();
    assert_eq!(&buf[..f_len], expected_hello.as_slice());

    let dec_f = decode_hr2_frame(&expected_hello).unwrap();
    assert_eq!(dec_f.kind, Hr2Kind::SessionHello);
    assert_eq!(dec_f.sequence, 10);
    let dec_hello = SessionHello::decode_payload(dec_f.payload).unwrap();
    assert_eq!(dec_hello, hello);

    // 4. HR/2 MeasurementSample
    let expected_meas = hex_to_bytes(extract_json_string(valid, "hr2_measurement_nominal"));
    let sample = MeasurementSample {
        sensor_id: fixed_id_from_bytes(b"imu-main").unwrap(),
        measurement_id: 101,
        kind: MeasurementKind::Imu,
        unit: MeasurementUnit::MetersPerSecondSquared,
        source_domain: 2,
        mount_revision: 4,
        local_capture_counter_us: 123_456,
        converted_utc_ticks: 638_900_000_000_000_000,
        values: [1.5, -2.25, 9.81],
        uncertainty_std: [0.01, 0.02, 0.03],
        quality_0_100: 95,
    };
    let p_len = sample.encode_payload(&mut payload_buf).unwrap();
    let f_len = encode_hr2_frame(
        Hr2Frame { kind: Hr2Kind::Measurement, sequence: 11, payload: &payload_buf[..p_len] },
        &mut buf,
    ).unwrap();
    assert_eq!(&buf[..f_len], expected_meas.as_slice());
    let dec_f = decode_hr2_frame(&expected_meas).unwrap();
    assert_eq!(MeasurementSample::decode_payload(dec_f.payload).unwrap(), sample);

    // 5. HR/2 MotionTarget
    let expected_mt = hex_to_bytes(extract_json_string(valid, "hr2_motion_target_nominal"));
    let mt = MotionTarget {
        command_id: 501,
        replaces_command_id: 500,
        session_id: 7001,
        session_epoch: 3,
        semantic: MotionTargetSemantic::BodyVelocity,
        reference_frame_mask: FRAME_BASE_LINK as u16,
        axes_mask: AXIS_SURGE | AXIS_YAW,
        lease_ms: 1500,
        values: [1.25, 0.0, 0.0, 0.0, 0.0, -0.5],
    };
    let p_len = mt.encode_payload(&mut payload_buf).unwrap();
    let f_len = encode_hr2_frame(
        Hr2Frame { kind: Hr2Kind::MotionTarget, sequence: 12, payload: &payload_buf[..p_len] },
        &mut buf,
    ).unwrap();
    assert_eq!(&buf[..f_len], expected_mt.as_slice());
    let dec_f = decode_hr2_frame(&expected_mt).unwrap();
    assert_eq!(MotionTarget::decode_payload(dec_f.payload).unwrap(), mt);

    // 6. HR/2 AuthenticatedEnvelope (HMAC-SHA256)
    let expected_auth = hex_to_bytes(extract_json_string(valid, "hr2_authenticated_envelope_nominal"));
    let key = *b"HYDRONOM_GOLDEN_VECTOR_KEY_00001";
    let p_len = seal_envelope(
        7001, 7, &key, "hydronom-rt-01", 9, 25_000,
        Hr2Kind::MotionTarget, SCOPE_SEND_MOTION_TARGETS, b"cmd-payload", &mut payload_buf,
    ).unwrap();
    let f_len = encode_hr2_frame(
        Hr2Frame { kind: Hr2Kind::AuthenticatedEnvelope, sequence: 13, payload: &payload_buf[..p_len] },
        &mut buf,
    ).unwrap();
    assert_eq!(&buf[..f_len], expected_auth.as_slice());

    let dec_f = decode_hr2_frame(&expected_auth).unwrap();
    let mut sess = TrustedPeerSession::new(
        7001, "hydronom-rt-01", SCOPE_OBSERVE_TELEMETRY | SCOPE_SEND_MOTION_TARGETS, 50_000, 7, key,
    ).unwrap();
    let verified = sess.verify_frame(dec_f, 1_000).unwrap();
    assert_eq!(verified.auth_sequence, 9);
    assert_eq!(verified.inner_kind, Hr2Kind::MotionTarget);
    assert_eq!(verified.inner_payload, b"cmd-payload");
}

#[test]
fn hyd_l08_rust_maps_invalid_corpus_and_legacy_client_matrix() {
    let invalid_hr1 = extract_section(GOLDEN_JSON, "invalidHr1Corpus");
    for case_name in [
        "bad_magic",
        "unsupported_version",
        "unknown_kind",
        "truncated_payload",
        "trailing_bytes",
        "bad_crc",
        "heartbeat_with_payload",
    ] {
        let entry = extract_section(invalid_hr1, case_name);
        let bytes = hex_to_bytes(extract_json_string(entry, "hex"));
        let expected = parse_expected_status(extract_json_string(entry, "expectedError"));
        assert_eq!(classify_hr1_frame(&bytes), expected, "HR/1 mismatch on {}", case_name);
    }

    let invalid_hr2 = extract_section(GOLDEN_JSON, "invalidHr2Corpus");
    for case_name in [
        "bad_magic",
        "unsupported_version",
        "unknown_kind",
        "truncated_header",
        "bad_crc",
    ] {
        let entry = extract_section(invalid_hr2, case_name);
        let bytes = hex_to_bytes(extract_json_string(entry, "hex"));
        let expected = parse_expected_status(extract_json_string(entry, "expectedError"));
        assert_eq!(decode_hr2_frame(&bytes).unwrap_err(), expected, "HR/2 mismatch on {}", case_name);
    }

    // Legacy client compatibility matrix
    let r1 = negotiate_version(&[1], &[1], false);
    assert_eq!(r1.state, NegotiationState::Negotiated);
    assert_eq!(r1.negotiated_version, Some(1));
    assert!(!r1.allows_motion_targets);
    assert!(!r1.allows_actuation);

    let r2 = negotiate_version(&[1, 2], &[1], true);
    assert_eq!(r2.state, NegotiationState::DiagnosticOnly);
    assert_eq!(r2.negotiated_version, Some(1));
    assert!(!r2.allows_motion_targets);

    let r3 = negotiate_version(&[1, 2], &[1, 2], true);
    assert_eq!(r3.state, NegotiationState::Negotiated);
    assert_eq!(r3.negotiated_version, Some(2));
    assert!(r3.allows_motion_targets);
    assert!(!r3.allows_actuation);

    let r4 = negotiate_version(&[2], &[1], false);
    assert_eq!(r4.state, NegotiationState::DiagnosticOnly);
    assert_eq!(r4.negotiated_version, None);
}
