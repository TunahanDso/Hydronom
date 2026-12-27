//! HYD-H01: Portable, `#![no_std]`, zero-allocation execution traits for HydRust.
//! Operating system clocks, transports, simulators, and physical hardware drivers live in
//! external adapter crates and interact with `hydrust-core` strictly through these bounded traits.
//!
//! No UI, no dynamic network client, no heap allocation, and no ML runtime dependencies exist here.

use crate::handshake::FIXED_ID_LEN;
use crate::measurement::MeasurementSample;
use crate::motion_target::MotionTarget;

pub const MAX_ACTUATOR_CHANNELS: usize = 8;

/// Monotonic time source in microseconds (strictly separate from wall-clock UTC).
pub trait MonotonicClock {
    fn now_us(&self) -> u64;

    fn now_ms(&self) -> u64 {
        self.now_us() / 1_000
    }
}

/// Provenance domain of an execution output so virtual simulation outputs are never mislabeled
/// as physical hardware feedback.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum ExecutionOutputDomain {
    VirtualSimulation = 1,
    HardwareInTheLoop = 2,
    PhysicalHardware = 3,
}

/// Bounded measurement feed provided by a virtual device or hardware driver adapter.
pub trait MeasurementSource {
    fn poll_measurement(&mut self) -> Option<MeasurementSample>;
}

/// Bounded motion-target source fed by the HydroLink transport adapter.
pub trait MotionTargetSource {
    fn poll_motion_target(&mut self) -> Option<MotionTarget>;
}

/// Fixed-capacity actuator output frame emitted to either a virtual plant or physical driver.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct BoundedActuationFrame {
    pub sequence: u64,
    pub command_id: u64,
    pub issued_at_us: u64,
    pub channel_count: u8,
    pub thrust_newtons: [f64; MAX_ACTUATOR_CHANNELS],
    pub domain: ExecutionOutputDomain,
    pub safe_neutral: bool,
}

impl BoundedActuationFrame {
    pub const fn safe_neutral(sequence: u64, issued_at_us: u64, channel_count: u8, domain: ExecutionOutputDomain) -> Self {
        Self {
            sequence,
            command_id: 0,
            issued_at_us,
            channel_count,
            thrust_newtons: [0.0; MAX_ACTUATOR_CHANNELS],
            domain,
            safe_neutral: true,
        }
    }

    pub fn is_valid(&self) -> bool {
        if (self.channel_count as usize) > MAX_ACTUATOR_CHANNELS {
            return false;
        }
        let mut i = 0usize;
        while i < MAX_ACTUATOR_CHANNELS {
            if !self.thrust_newtons[i].is_finite() {
                return false;
            }
            if i >= (self.channel_count as usize) && self.thrust_newtons[i] != 0.0 {
                return false;
            }
            if self.safe_neutral && self.thrust_newtons[i] != 0.0 {
                return false;
            }
            i += 1;
        }
        true
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum SinkError {
    InvalidFrame,
    ChannelCountMismatch,
    BackpressureFull,
    WriterRejected,
}

/// Bounded sink for final actuation commands (virtual physics plant or hardware driver).
pub trait ActuationSink {
    fn apply(&mut self, frame: &BoundedActuationFrame) -> Result<(), SinkError>;
}

/// Portable status summary produced on every deterministic executor tick.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct ExecutorIdentity {
    pub vehicle_id: [u8; FIXED_ID_LEN],
    pub executor_id: [u8; FIXED_ID_LEN],
    pub profile_digest: [u8; 32],
}
