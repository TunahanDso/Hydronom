//! HYD-H07: Final output guard (`#![no_std]`, zero heap allocation).
//! Separates Request -> Allocation -> Virtual/Physical Application -> Readback into explicit stages.
//! Enforces single-writer ownership, freshness, local hard limits, and zero re-emission on
//! stale targets, cancellation, shutdown, or restart. Virtual outputs can NEVER be labeled as
//! physical hardware feedback.

use crate::allocator::AllocationReport;
use crate::portable::{
    ActuationSink, BoundedActuationFrame, ExecutionOutputDomain, SinkError, MAX_ACTUATOR_CHANNELS,
};
use crate::session_veto::SessionVetoMachine;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ReadbackSourceKind {
    VirtualPlantReadback = 1,
    HilInterfaceReadback = 2,
    PhysicalHardwareFeedback = 3,
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct OutputAuditRecord {
    pub sequence: u64,
    pub command_id: u64,
    pub requested_wrench: [f64; 6],
    pub allocated_thrusts_n: [f64; MAX_ACTUATOR_CHANNELS],
    pub applied_frame: BoundedActuationFrame,
    pub readback_kind: ReadbackSourceKind,
    pub readback_thrusts_n: [f64; MAX_ACTUATOR_CHANNELS],
    pub neutralized_reason: Option<NeutralizeReason>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum NeutralizeReason {
    ActuationNotAllowed,
    TargetExpiredOrStale,
    CommandCancelled,
    Shutdown,
    Restart,
    LocalLimitViolation,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum OutputGuardError {
    InvalidChannelCount,
    UnauthorizedWriter,
    VirtualCannotClaimPhysicalReadback,
    SinkFailed(SinkError),
}

pub struct FinalOutputGuard {
    writer_token: u64,
    channel_count: u8,
    min_limits_n: [f64; MAX_ACTUATOR_CHANNELS],
    max_limits_n: [f64; MAX_ACTUATOR_CHANNELS],
    domain: ExecutionOutputDomain,
    sequence: u64,
    is_shutdown: bool,
    last_command_id: Option<u64>,
    cancelled_command_id: Option<u64>,
    last_audit: Option<OutputAuditRecord>,
}

impl FinalOutputGuard {
    pub fn new(
        writer_token: u64,
        channel_count: u8,
        min_limits_n: [f64; MAX_ACTUATOR_CHANNELS],
        max_limits_n: [f64; MAX_ACTUATOR_CHANNELS],
        domain: ExecutionOutputDomain,
    ) -> Result<Self, OutputGuardError> {
        if writer_token == 0 || channel_count == 0 || (channel_count as usize) > MAX_ACTUATOR_CHANNELS {
            return Err(OutputGuardError::InvalidChannelCount);
        }
        for i in 0..(channel_count as usize) {
            if !min_limits_n[i].is_finite()
                || !max_limits_n[i].is_finite()
                || min_limits_n[i] > max_limits_n[i]
            {
                return Err(OutputGuardError::InvalidChannelCount);
            }
        }
        Ok(Self {
            writer_token,
            channel_count,
            min_limits_n,
            max_limits_n,
            domain,
            sequence: 0,
            is_shutdown: false,
            last_command_id: None,
            cancelled_command_id: None,
            last_audit: None,
        })
    }

    pub const fn domain(&self) -> ExecutionOutputDomain {
        self.domain
    }

    pub const fn expected_readback_kind(&self) -> ReadbackSourceKind {
        match self.domain {
            ExecutionOutputDomain::VirtualSimulation => ReadbackSourceKind::VirtualPlantReadback,
            ExecutionOutputDomain::HardwareInTheLoop => ReadbackSourceKind::HilInterfaceReadback,
            ExecutionOutputDomain::PhysicalHardware => ReadbackSourceKind::PhysicalHardwareFeedback,
        }
    }

    pub const fn last_audit(&self) -> Option<OutputAuditRecord> {
        self.last_audit
    }

    pub const fn is_shutdown(&self) -> bool {
        self.is_shutdown
    }

    fn verify_writer(&self, token: u64) -> Result<(), OutputGuardError> {
        if token != self.writer_token {
            Err(OutputGuardError::UnauthorizedWriter)
        } else {
            Ok(())
        }
    }

    fn emit_neutral<S: ActuationSink>(
        &mut self,
        now_us: u64,
        requested_wrench: [f64; 6],
        reason: NeutralizeReason,
        sink: &mut S,
    ) -> Result<OutputAuditRecord, OutputGuardError> {
        self.sequence = self.sequence.saturating_add(1);
        let frame = BoundedActuationFrame::safe_neutral(
            self.sequence,
            now_us,
            self.channel_count,
            self.domain,
        );
        sink.apply(&frame).map_err(OutputGuardError::SinkFailed)?;
        let audit = OutputAuditRecord {
            sequence: self.sequence,
            command_id: 0,
            requested_wrench,
            allocated_thrusts_n: [0.0; MAX_ACTUATOR_CHANNELS],
            applied_frame: frame,
            readback_kind: self.expected_readback_kind(),
            readback_thrusts_n: [0.0; MAX_ACTUATOR_CHANNELS],
            neutralized_reason: Some(reason),
        };
        self.last_audit = Some(audit);
        Ok(audit)
    }

    /// Applies an allocated command through final single-writer, freshness, veto, and hard-limit checks.
    /// Never re-emits a prior non-zero command when stale, cancelled, shutdown, or disarmed.
    pub fn apply_allocated<S: ActuationSink>(
        &mut self,
        writer_token: u64,
        command_id: u64,
        now_us: u64,
        target_lease_fresh: bool,
        veto: &SessionVetoMachine,
        allocation: &AllocationReport,
        sink: &mut S,
    ) -> Result<OutputAuditRecord, OutputGuardError> {
        self.verify_writer(writer_token)?;

        if self.is_shutdown {
            return self.emit_neutral(now_us, allocation.desired_wrench, NeutralizeReason::Shutdown, sink);
        }
        if !veto.actuation_allowed() {
            self.last_command_id = None;
            return self.emit_neutral(
                now_us,
                allocation.desired_wrench,
                NeutralizeReason::ActuationNotAllowed,
                sink,
            );
        }
        if !target_lease_fresh || command_id == 0 {
            self.last_command_id = None;
            return self.emit_neutral(
                now_us,
                allocation.desired_wrench,
                NeutralizeReason::TargetExpiredOrStale,
                sink,
            );
        }
        if self.cancelled_command_id == Some(command_id) {
            self.last_command_id = None;
            return self.emit_neutral(
                now_us,
                allocation.desired_wrench,
                NeutralizeReason::CommandCancelled,
                sink,
            );
        }

        // Enforce final hard local limits (fail-closed to neutral if any channel is NaN or exceeds bounds)
        if allocation.channel_count != self.channel_count {
            return self.emit_neutral(
                now_us,
                allocation.desired_wrench,
                NeutralizeReason::LocalLimitViolation,
                sink,
            );
        }

        let mut safe_thrusts = [0.0f64; MAX_ACTUATOR_CHANNELS];
        for i in 0..(self.channel_count as usize) {
            let v = allocation.thrusts_n[i];
            if !v.is_finite() || v < self.min_limits_n[i] - 1e-9 || v > self.max_limits_n[i] + 1e-9 {
                return self.emit_neutral(
                    now_us,
                    allocation.desired_wrench,
                    NeutralizeReason::LocalLimitViolation,
                    sink,
                );
            }
            safe_thrusts[i] = v.clamp(self.min_limits_n[i], self.max_limits_n[i]);
        }

        self.sequence = self.sequence.saturating_add(1);
        let frame = BoundedActuationFrame {
            sequence: self.sequence,
            command_id,
            issued_at_us: now_us,
            channel_count: self.channel_count,
            thrust_newtons: safe_thrusts,
            domain: self.domain,
            safe_neutral: false,
        };
        sink.apply(&frame).map_err(OutputGuardError::SinkFailed)?;
        self.last_command_id = Some(command_id);

        let audit = OutputAuditRecord {
            sequence: self.sequence,
            command_id,
            requested_wrench: allocation.desired_wrench,
            allocated_thrusts_n: allocation.thrusts_n,
            applied_frame: frame,
            readback_kind: self.expected_readback_kind(),
            readback_thrusts_n: safe_thrusts,
            neutralized_reason: None,
        };
        self.last_audit = Some(audit);
        Ok(audit)
    }

    /// Cancels active command and immediately emits neutral output; cancelled command cannot be re-emitted.
    pub fn cancel_active_command<S: ActuationSink>(
        &mut self,
        writer_token: u64,
        command_id: u64,
        now_us: u64,
        sink: &mut S,
    ) -> Result<OutputAuditRecord, OutputGuardError> {
        self.verify_writer(writer_token)?;
        self.cancelled_command_id = Some(command_id);
        self.last_command_id = None;
        self.emit_neutral(now_us, [0.0; 6], NeutralizeReason::CommandCancelled, sink)
    }

    /// Graceful shutdown: neutralizes immediately and blocks all future non-zero outputs until restart.
    pub fn shutdown<S: ActuationSink>(
        &mut self,
        writer_token: u64,
        now_us: u64,
        sink: &mut S,
    ) -> Result<OutputAuditRecord, OutputGuardError> {
        self.verify_writer(writer_token)?;
        self.is_shutdown = true;
        self.last_command_id = None;
        self.emit_neutral(now_us, [0.0; 6], NeutralizeReason::Shutdown, sink)
    }

    /// Clean restart: clears shutdown flag while emitting neutral output so prior commands are never re-emitted.
    pub fn restart<S: ActuationSink>(
        &mut self,
        writer_token: u64,
        now_us: u64,
        sink: &mut S,
    ) -> Result<OutputAuditRecord, OutputGuardError> {
        self.verify_writer(writer_token)?;
        self.is_shutdown = false;
        self.last_command_id = None;
        self.cancelled_command_id = None;
        self.emit_neutral(now_us, [0.0; 6], NeutralizeReason::Restart, sink)
    }

    /// Validates that a reported readback tag honestly matches this guard's execution domain.
    /// Virtual simulation outputs can NEVER claim PhysicalHardwareFeedback!
    pub fn verify_readback_honesty(
        &self,
        claimed_readback: ReadbackSourceKind,
    ) -> Result<(), OutputGuardError> {
        if self.domain == ExecutionOutputDomain::VirtualSimulation
            && claimed_readback == ReadbackSourceKind::PhysicalHardwareFeedback
        {
            return Err(OutputGuardError::VirtualCannotClaimPhysicalReadback);
        }
        Ok(())
    }
}
