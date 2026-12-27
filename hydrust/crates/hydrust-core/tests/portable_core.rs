//! HYD-H01: Portable `#![no_std]` core verification & negative tests.

use hydrust_core::measurement::MeasurementSample;
use hydrust_core::motion_target::MotionTarget;
use hydrust_core::portable::{
    ActuationSink, BoundedActuationFrame, ExecutionOutputDomain, MeasurementSource,
    MonotonicClock, MotionTargetSource, SinkError, MAX_ACTUATOR_CHANNELS,
};

struct FixedClock(u64);
impl MonotonicClock for FixedClock {
    fn now_us(&self) -> u64 {
        self.0
    }
}

struct EmptySources;
impl MeasurementSource for EmptySources {
    fn poll_measurement(&mut self) -> Option<MeasurementSample> {
        None
    }
}
impl MotionTargetSource for EmptySources {
    fn poll_motion_target(&mut self) -> Option<MotionTarget> {
        None
    }
}

struct CapturingSink {
    expected_channels: u8,
    last: Option<BoundedActuationFrame>,
}
impl ActuationSink for CapturingSink {
    fn apply(&mut self, frame: &BoundedActuationFrame) -> Result<(), SinkError> {
        if !frame.is_valid() {
            return Err(SinkError::InvalidFrame);
        }
        if frame.channel_count != self.expected_channels {
            return Err(SinkError::ChannelCountMismatch);
        }
        self.last = Some(*frame);
        Ok(())
    }
}

#[test]
fn hyd_h01_portable_core_traits_are_bounded_and_reject_invalid_frames() {
    let clock = FixedClock(12_345_678);
    assert_eq!(clock.now_us(), 12_345_678);
    assert_eq!(clock.now_ms(), 12_345);

    let mut src = EmptySources;
    assert!(src.poll_measurement().is_none());
    assert!(src.poll_motion_target().is_none());

    let mut sink = CapturingSink { expected_channels: 4, last: None };

    // Valid neutral frame succeeds
    let neutral = BoundedActuationFrame::safe_neutral(1, clock.now_us(), 4, ExecutionOutputDomain::VirtualSimulation);
    assert!(neutral.is_valid());
    assert!(sink.apply(&neutral).is_ok());

    // Negative: safe_neutral=true with non-zero thrust MUST be rejected
    let mut bad_neutral = neutral;
    bad_neutral.thrust_newtons[0] = 5.0;
    assert!(!bad_neutral.is_valid());
    assert_eq!(sink.apply(&bad_neutral), Err(SinkError::InvalidFrame));

    // Negative: NaN thrust MUST be rejected
    let mut bad_nan = neutral;
    bad_nan.safe_neutral = false;
    bad_nan.thrust_newtons[1] = f64::NAN;
    assert!(!bad_nan.is_valid());
    assert_eq!(sink.apply(&bad_nan), Err(SinkError::InvalidFrame));

    // Negative: thrust written beyond channel_count MUST be rejected
    let mut bad_tail = neutral;
    bad_tail.safe_neutral = false;
    bad_tail.thrust_newtons[5] = 1.0;
    assert!(!bad_tail.is_valid());

    // Negative: channel_count > MAX_ACTUATOR_CHANNELS MUST be rejected
    let mut bad_count = neutral;
    bad_count.channel_count = (MAX_ACTUATOR_CHANNELS as u8) + 1;
    assert!(!bad_count.is_valid());
}

#[test]
fn hyd_h01_crate_manifest_has_zero_ui_network_ml_or_std_dependencies() {
    let manifest = include_str!("../Cargo.toml");
    assert!(!manifest.contains("[dependencies]"), "hydrust-core must stay zero-dependency no_std");
    let lib_rs = include_str!("../src/lib.rs");
    assert!(lib_rs.contains("#![no_std]"));
    assert!(lib_rs.contains("#![forbid(unsafe_code)]"));
}
