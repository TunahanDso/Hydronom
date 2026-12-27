//! HYD-H02: Session & local safety veto state machine (`#![no_std]`, zero allocation).
//!
//! States: `Init -> Observe -> Ready -> Active -> Degraded -> FaultLatched`.
//! Invariants:
//! - Actuation starts closed (`Init`, `actuation_allowed() == false`).
//! - Connection/handshake alone NEVER grants actuation.
//! - Reconnection after disconnect NEVER automatically re-enables `Active`.
//! - Identity or profile-digest change immediately invalidates any prior target and revokes `Active`.
//! - Remote peer requests can NEVER clear a local safety veto or arm local actuation.

use crate::portable::ExecutorIdentity;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum VetoFaultReason {
    EmergencyStop,
    LinkSupervisionFault,
    ClockRegression,
    MissingFeedback,
    HardwareInterlockTripped,
    IdentityOrProfileViolation,
    TimeBudgetOverrun,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum DegradationReason {
    TargetLeaseExpired,
    MeasurementStale,
    SlowConsumerBackpressure,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ExecutorState {
    Init,
    Observe,
    Ready,
    Active,
    Degraded(DegradationReason),
    FaultLatched(VetoFaultReason),
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum TransitionReject {
    InvalidTransitionForState,
    SessionNotBound,
    IdentityOrProfileMismatch,
    RemoteCannotClearLocalVeto,
    RemoteCannotGrantActuation,
    FaultIsLatched,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct SessionVetoMachine {
    state: ExecutorState,
    bound_session_id: Option<u64>,
    bound_session_epoch: u64,
    bound_identity: Option<ExecutorIdentity>,
    active_target_command_id: Option<u64>,
    target_invalidations: u64,
    remote_veto_clear_attempts_rejected: u64,
}

impl SessionVetoMachine {
    pub const fn new() -> Self {
        Self {
            state: ExecutorState::Init,
            bound_session_id: None,
            bound_session_epoch: 0,
            bound_identity: None,
            active_target_command_id: None,
            target_invalidations: 0,
            remote_veto_clear_attempts_rejected: 0,
        }
    }

    pub const fn state(&self) -> ExecutorState {
        self.state
    }

    pub const fn actuation_allowed(&self) -> bool {
        matches!(self.state, ExecutorState::Active)
    }

    pub const fn degraded_virtual_policy_allowed(&self) -> bool {
        matches!(self.state, ExecutorState::Degraded(_))
    }

    pub const fn active_target_command_id(&self) -> Option<u64> {
        self.active_target_command_id
    }

    pub const fn target_invalidations(&self) -> u64 {
        self.target_invalidations
    }

    pub const fn remote_veto_clear_attempts_rejected(&self) -> u64 {
        self.remote_veto_clear_attempts_rejected
    }

    fn invalidate_active_target(&mut self) {
        if self.active_target_command_id.is_some() {
            self.active_target_command_id = None;
            self.target_invalidations = self.target_invalidations.saturating_add(1);
        }
    }

    /// Binds a verified HR/2 session. NEVER enables actuation directly.
    /// If vehicle identity or profile digest changed, any prior target is immediately invalidated.
    pub fn on_session_bound(
        &mut self,
        session_id: u64,
        session_epoch: u64,
        identity: ExecutorIdentity,
    ) -> Result<ExecutorState, TransitionReject> {
        if matches!(self.state, ExecutorState::FaultLatched(_)) {
            return Err(TransitionReject::FaultIsLatched);
        }
        if session_id == 0 {
            return Err(TransitionReject::SessionNotBound);
        }

        let identity_changed = match self.bound_identity {
            Some(prev) => prev != identity,
            None => false,
        };
        let session_changed = self.bound_session_id != Some(session_id)
            || self.bound_session_epoch != session_epoch;

        if identity_changed || session_changed {
            self.invalidate_active_target();
        }

        self.bound_session_id = Some(session_id);
        self.bound_session_epoch = session_epoch;
        self.bound_identity = Some(identity);

        // Even on reconnect, state ALWAYS drops to Observe (never auto-Active!).
        self.state = ExecutorState::Observe;
        Ok(self.state)
    }

    /// Explicit notification that vehicle identity or profile digest changed on the peer.
    pub fn on_identity_or_profile_changed(
        &mut self,
        new_identity: ExecutorIdentity,
    ) -> ExecutorState {
        self.invalidate_active_target();
        self.bound_identity = Some(new_identity);
        self.bound_session_id = None;
        if !matches!(self.state, ExecutorState::FaultLatched(_)) {
            self.state = ExecutorState::Observe;
        }
        self.state
    }

    /// Transport disconnect: revokes actuation and invalidates any active target.
    pub fn on_session_lost(&mut self) -> ExecutorState {
        self.invalidate_active_target();
        self.bound_session_id = None;
        if !matches!(self.state, ExecutorState::FaultLatched(_)) {
            self.state = ExecutorState::Observe;
        }
        self.state
    }

    /// Local safety interlock check passes (`Observe -> Ready`). Still does NOT enable actuation!
    pub fn on_local_interlock_verified(&mut self) -> Result<ExecutorState, TransitionReject> {
        match self.state {
            ExecutorState::FaultLatched(_) => Err(TransitionReject::FaultIsLatched),
            ExecutorState::Observe => {
                if self.bound_session_id.is_none() || self.bound_identity.is_none() {
                    return Err(TransitionReject::SessionNotBound);
                }
                self.state = ExecutorState::Ready;
                Ok(self.state)
            }
            _ => Err(TransitionReject::InvalidTransitionForState),
        }
    }

    /// Trusted LOCAL arming command (`Ready -> Active`).
    pub fn on_local_arm_enable(&mut self) -> Result<ExecutorState, TransitionReject> {
        match self.state {
            ExecutorState::FaultLatched(_) => Err(TransitionReject::FaultIsLatched),
            ExecutorState::Ready => {
                if self.bound_session_id.is_none() || self.bound_identity.is_none() {
                    return Err(TransitionReject::SessionNotBound);
                }
                self.state = ExecutorState::Active;
                Ok(self.state)
            }
            _ => Err(TransitionReject::InvalidTransitionForState),
        }
    }

    /// Remote peer attempting to arm actuation directly is ALWAYS rejected.
    pub fn on_remote_arm_request(&mut self) -> Result<ExecutorState, TransitionReject> {
        Err(TransitionReject::RemoteCannotGrantActuation)
    }

    /// Local disarm (`Active | Degraded -> Ready`) invalidating any active target.
    pub fn on_local_disarm(&mut self) -> Result<ExecutorState, TransitionReject> {
        match self.state {
            ExecutorState::FaultLatched(_) => Err(TransitionReject::FaultIsLatched),
            ExecutorState::Active | ExecutorState::Degraded(_) => {
                self.invalidate_active_target();
                self.state = ExecutorState::Ready;
                Ok(self.state)
            }
            _ => Err(TransitionReject::InvalidTransitionForState),
        }
    }

    /// Records an active motion target ONLY if in `Active` state and bound session matches.
    pub fn accept_target(
        &mut self,
        session_id: u64,
        session_epoch: u64,
        command_id: u64,
    ) -> Result<(), TransitionReject> {
        if !self.actuation_allowed() {
            return Err(TransitionReject::InvalidTransitionForState);
        }
        if self.bound_session_id != Some(session_id) || self.bound_session_epoch != session_epoch {
            self.invalidate_active_target();
            return Err(TransitionReject::IdentityOrProfileMismatch);
        }
        if command_id == 0 {
            return Err(TransitionReject::InvalidTransitionForState);
        }
        self.active_target_command_id = Some(command_id);
        Ok(())
    }

    /// Degradation transition (`Active -> Degraded(reason)`), invalidating active target.
    pub fn on_degrade(&mut self, reason: DegradationReason) -> ExecutorState {
        self.invalidate_active_target();
        if matches!(self.state, ExecutorState::Active | ExecutorState::Degraded(_)) {
            self.state = ExecutorState::Degraded(reason);
        }
        self.state
    }

    /// Local safety veto (highest authority): latches fault from ANY state, drops target & actuation.
    pub fn trigger_local_veto(&mut self, reason: VetoFaultReason) -> ExecutorState {
        self.invalidate_active_target();
        if !matches!(self.state, ExecutorState::FaultLatched(_)) {
            self.state = ExecutorState::FaultLatched(reason);
        }
        self.state
    }

    /// Remote peer attempting to clear a local safety veto is ALWAYS rejected!
    pub fn on_remote_clear_veto_attempt(&mut self) -> Result<ExecutorState, TransitionReject> {
        self.remote_veto_clear_attempts_rejected =
            self.remote_veto_clear_attempts_rejected.saturating_add(1);
        Err(TransitionReject::RemoteCannotClearLocalVeto)
    }

    /// Trusted LOCAL reset after physical/virtual safety conditions are verified.
    /// Returns to `Observe` (NEVER directly to `Active`) and clears session binding so a fresh
    /// handshake + interlock + local arm is required.
    pub fn reset_local_veto(&mut self) -> Result<ExecutorState, TransitionReject> {
        match self.state {
            ExecutorState::FaultLatched(_) => {
                self.invalidate_active_target();
                self.bound_session_id = None;
                self.state = ExecutorState::Observe;
                Ok(self.state)
            }
            _ => Err(TransitionReject::InvalidTransitionForState),
        }
    }
}
