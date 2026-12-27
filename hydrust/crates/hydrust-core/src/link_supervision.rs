//! HYD-H03: Independent multi-source link supervision (`#![no_std]`, zero allocation).
//! Tracks heartbeat freshness, motion-target lease expiry, and measurement freshness separately.
//! Applies profile-selected degradation policies ONLY to virtual outputs; host crash never renews stale targets.

use crate::portable::ExecutionOutputDomain;
use crate::session_veto::{DegradationReason, ExecutorState, SessionVetoMachine, VetoFaultReason};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum DegradationPolicy {
    ZeroNeutral,
    ControlledVirtualDamp,
    VirtualSafeSurface,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct LinkSupervisionConfig {
    pub heartbeat_timeout_ms: u64,
    pub measurement_timeout_ms: u64,
    pub degradation_policy: DegradationPolicy,
    pub output_domain: ExecutionOutputDomain,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct SupervisionDecision {
    pub heartbeat_fresh: bool,
    pub target_lease_fresh: bool,
    pub measurement_fresh: bool,
    pub effective_policy: Option<DegradationPolicy>,
    pub executor_state: ExecutorState,
}

pub struct MultiSourceSupervisor {
    config: LinkSupervisionConfig,
    last_now_ms: Option<u64>,
    last_heartbeat_ms: Option<u64>,
    last_heartbeat_seq: Option<u32>,
    last_measurement_ms: Option<u64>,
    active_target_command_id: Option<u64>,
    active_target_expires_at_ms: Option<u64>,
    host_crash_count: u64,
}

impl MultiSourceSupervisor {
    pub const fn new(config: LinkSupervisionConfig) -> Option<Self> {
        if config.heartbeat_timeout_ms == 0 || config.measurement_timeout_ms == 0 {
            return None;
        }
        Some(Self {
            config,
            last_now_ms: None,
            last_heartbeat_ms: None,
            last_heartbeat_seq: None,
            last_measurement_ms: None,
            active_target_command_id: None,
            active_target_expires_at_ms: None,
            host_crash_count: 0,
        })
    }

    pub const fn host_crash_count(&self) -> u64 {
        self.host_crash_count
    }

    pub const fn active_target_command_id(&self) -> Option<u64> {
        self.active_target_command_id
    }

    /// Observes a verified heartbeat. Duplicates/reorders do NOT renew heartbeat freshness.
    /// Heartbeats NEVER renew an expired or cleared motion target lease!
    pub fn on_heartbeat(&mut self, seq: u32, now_ms: u64, veto: &mut SessionVetoMachine) -> bool {
        if self.check_clock_regression(now_ms, veto) {
            return false;
        }
        if let Some(prev) = self.last_heartbeat_seq {
            let delta = seq.wrapping_sub(prev);
            if delta == 0 || delta >= (1u32 << 31) {
                return false;
            }
        }
        self.last_heartbeat_seq = Some(seq);
        self.last_heartbeat_ms = Some(now_ms);
        true
    }

    /// Observes a fresh local/virtual measurement arrival.
    pub fn on_measurement(&mut self, now_ms: u64, veto: &mut SessionVetoMachine) -> bool {
        if self.check_clock_regression(now_ms, veto) {
            return false;
        }
        self.last_measurement_ms = Some(now_ms);
        true
    }

    /// Registers a newly accepted motion target and its explicit monotonic lease deadline.
    pub fn on_target_accepted(
        &mut self,
        command_id: u64,
        now_ms: u64,
        lease_ms: u32,
        veto: &mut SessionVetoMachine,
    ) -> bool {
        if self.check_clock_regression(now_ms, veto) || command_id == 0 || lease_ms == 0 {
            return false;
        }
        if !veto.actuation_allowed() {
            return false;
        }
        self.active_target_command_id = Some(command_id);
        self.active_target_expires_at_ms = Some(now_ms.saturating_add(lease_ms as u64));
        true
    }

    /// Called when the host process crashes or disconnects.
    /// Clears any active target lease permanently so a stale target can NEVER be renewed.
    pub fn on_host_crash(&mut self, veto: &mut SessionVetoMachine) {
        self.host_crash_count = self.host_crash_count.saturating_add(1);
        self.active_target_command_id = None;
        self.active_target_expires_at_ms = None;
        self.last_heartbeat_ms = None;
        veto.on_session_lost();
    }

    /// Evaluates all three freshness domains independently on each deterministic step.
    pub fn evaluate(&mut self, now_ms: u64, veto: &mut SessionVetoMachine) -> SupervisionDecision {
        if self.check_clock_regression(now_ms, veto) {
            return SupervisionDecision {
                heartbeat_fresh: false,
                target_lease_fresh: false,
                measurement_fresh: false,
                effective_policy: Some(DegradationPolicy::ZeroNeutral),
                executor_state: veto.state(),
            };
        }

        let heartbeat_fresh = self
            .last_heartbeat_ms
            .is_some_and(|t| now_ms.saturating_sub(t) < self.config.heartbeat_timeout_ms);

        let measurement_fresh = self
            .last_measurement_ms
            .is_some_and(|t| now_ms.saturating_sub(t) < self.config.measurement_timeout_ms);

        let target_lease_fresh = self
            .active_target_expires_at_ms
            .is_some_and(|exp| now_ms < exp);

        if !target_lease_fresh && self.active_target_command_id.is_some() {
            // Lease expired -> drop stale target immediately
            self.active_target_command_id = None;
            self.active_target_expires_at_ms = None;
        }

        let mut effective_policy: Option<DegradationPolicy> = None;

        // Enforce only when executor is Active or Degraded
        if matches!(veto.state(), ExecutorState::Active | ExecutorState::Degraded(_)) {
            if !heartbeat_fresh {
                // Heartbeat timeout is a hard link supervision fault -> latches veto + zero neutral
                self.active_target_command_id = None;
                self.active_target_expires_at_ms = None;
                veto.trigger_local_veto(VetoFaultReason::LinkSupervisionFault);
                effective_policy = Some(DegradationPolicy::ZeroNeutral);
            } else if !measurement_fresh {
                veto.on_degrade(DegradationReason::MeasurementStale);
                effective_policy = Some(self.virtual_only_policy());
            } else if !target_lease_fresh {
                veto.on_degrade(DegradationReason::TargetLeaseExpired);
                effective_policy = Some(self.virtual_only_policy());
            }
        }

        SupervisionDecision {
            heartbeat_fresh,
            target_lease_fresh,
            measurement_fresh,
            effective_policy,
            executor_state: veto.state(),
        }
    }

    fn virtual_only_policy(&self) -> DegradationPolicy {
        match self.config.output_domain {
            ExecutionOutputDomain::VirtualSimulation => self.config.degradation_policy,
            // Non-virtual domains NEVER execute non-zero degraded motion policies automatically.
            ExecutionOutputDomain::HardwareInTheLoop | ExecutionOutputDomain::PhysicalHardware => {
                DegradationPolicy::ZeroNeutral
            }
        }
    }

    fn check_clock_regression(&mut self, now_ms: u64, veto: &mut SessionVetoMachine) -> bool {
        if self.last_now_ms.is_some_and(|prev| now_ms < prev) {
            self.active_target_command_id = None;
            self.active_target_expires_at_ms = None;
            veto.trigger_local_veto(VetoFaultReason::ClockRegression);
            return true;
        }
        self.last_now_ms = Some(now_ms);
        false
    }
}
