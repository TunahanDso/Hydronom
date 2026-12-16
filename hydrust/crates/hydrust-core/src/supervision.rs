//! Local monotonic-clock link supervision. A healthy link is not permission to actuate.
//! The adapter must enforce physical interlocks separately.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Fault { Timeout, ClockRegression, EmergencyStop, InvalidFrame, LinkReset }
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum State { AwaitingHeartbeat, Healthy, FaultLatched(Fault) }
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum ObserveError { StaleSequence, Latched }

pub struct LinkMonitor {
    state: State,
    deadline_ms: u64,
    last_clock: Option<u64>,
    last_heartbeat: Option<u64>,
    last_sequence: Option<u32>,
}
impl LinkMonitor {
    /// Deadline is inclusive (elapsed >= timeout). Zero is invalid.
    pub const fn new(deadline_ms: u64) -> Option<Self> {
        if deadline_ms == 0 { return None; }
        Some(Self { state: State::AwaitingHeartbeat, deadline_ms,
            last_clock: None, last_heartbeat: None, last_sequence: None })
    }
    pub fn state(&self) -> State { self.state }
    /// Call periodically even when transport is silent.
    pub fn tick(&mut self, now_ms: u64) {
        if matches!(self.state, State::FaultLatched(_)) { return; }
        if self.last_clock.is_some_and(|last| now_ms < last) {
            self.trip(Fault::ClockRegression);
            return;
        }
        self.last_clock = Some(now_ms);
        if self.last_heartbeat.is_some_and(|last| now_ms - last >= self.deadline_ms) {
            self.trip(Fault::Timeout);
        }
    }
    /// Only a verified HR/1 heartbeat may reach this method.
    /// Duplicates and out-of-order frames cannot renew the deadline.
    pub fn heartbeat(&mut self, sequence: u32, now_ms: u64) -> Result<(), ObserveError> {
        self.tick(now_ms);
        if matches!(self.state, State::FaultLatched(_)) { return Err(ObserveError::Latched); }
        if let Some(previous) = self.last_sequence {
            let delta = sequence.wrapping_sub(previous);
            if delta == 0 || delta >= (1u32 << 31) { return Err(ObserveError::StaleSequence); }
        }
        self.last_sequence = Some(sequence);
        self.last_heartbeat = Some(now_ms);
        self.state = State::Healthy;
        Ok(())
    }
    /// First fault is retained; no packet may clear a latch.
    pub fn trip(&mut self, fault: Fault) {
        if !matches!(self.state, State::FaultLatched(_)) {
            self.state = State::FaultLatched(fault);
        }
    }
    /// Called only by a trusted LOCAL adapter after verifying safe conditions.
    /// This is deliberately not a wire message; a fresh heartbeat is required.
    pub fn reset_local(&mut self) {
        self.state = State::AwaitingHeartbeat;
        self.last_clock = None;
        self.last_heartbeat = None;
        self.last_sequence = None;
    }
}
