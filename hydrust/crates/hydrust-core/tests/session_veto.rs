//! HYD-H02: Session & local veto state machine transition & negative security tests.

use hydrust_core::handshake::fixed_id_from_bytes;
use hydrust_core::portable::ExecutorIdentity;
use hydrust_core::session_veto::{
    DegradationReason, ExecutorState, SessionVetoMachine, TransitionReject, VetoFaultReason,
};

fn identity(vehicle: &[u8], digest_byte: u8) -> ExecutorIdentity {
    ExecutorIdentity {
        vehicle_id: fixed_id_from_bytes(vehicle).unwrap(),
        executor_id: fixed_id_from_bytes(b"hydrust-01").unwrap(),
        profile_digest: [digest_byte; 32],
    }
}

#[test]
fn hyd_h02_starts_closed_requires_local_arm_and_reconnect_never_auto_enables() {
    let mut sm = SessionVetoMachine::new();
    let id1 = identity(b"mavera-usv", 0xAA);

    // 1. Starts closed in Init
    assert_eq!(sm.state(), ExecutorState::Init);
    assert!(!sm.actuation_allowed());
    assert_eq!(sm.accept_target(1, 1, 100), Err(TransitionReject::InvalidTransitionForState));

    // 2. SessionBound moves to Observe, still closed
    assert_eq!(sm.on_session_bound(1, 1, id1), Ok(ExecutorState::Observe));
    assert!(!sm.actuation_allowed());

    // 3. Remote peer can NEVER arm actuation
    assert_eq!(sm.on_remote_arm_request(), Err(TransitionReject::RemoteCannotGrantActuation));
    assert!(!sm.actuation_allowed());

    // 4. Local interlock moves to Ready (still closed!) -> LocalArmEnable moves to Active
    assert_eq!(sm.on_local_interlock_verified(), Ok(ExecutorState::Ready));
    assert!(!sm.actuation_allowed());
    assert_eq!(sm.on_local_arm_enable(), Ok(ExecutorState::Active));
    assert!(sm.actuation_allowed());

    // 5. Accept target while Active
    assert_eq!(sm.accept_target(1, 1, 42), Ok(()));
    assert_eq!(sm.active_target_command_id(), Some(42));

    // 6. Session lost -> drops to Observe, invalidates target, actuation closed
    assert_eq!(sm.on_session_lost(), ExecutorState::Observe);
    assert!(!sm.actuation_allowed());
    assert_eq!(sm.active_target_command_id(), None);
    assert_eq!(sm.target_invalidations(), 1);

    // 7. Reconnect alone NEVER re-enables Active!
    assert_eq!(sm.on_session_bound(2, 1, id1), Ok(ExecutorState::Observe));
    assert!(!sm.actuation_allowed());
    assert_eq!(sm.on_local_arm_enable(), Err(TransitionReject::InvalidTransitionForState));
}

#[test]
fn hyd_h02_identity_change_invalidates_old_target_and_remote_cannot_clear_local_veto() {
    let mut sm = SessionVetoMachine::new();
    let id1 = identity(b"mavera-usv", 0x11);
    let id2 = identity(b"derun-auv", 0x22);

    sm.on_session_bound(10, 1, id1).unwrap();
    sm.on_local_interlock_verified().unwrap();
    sm.on_local_arm_enable().unwrap();
    sm.accept_target(10, 1, 777).unwrap();

    // Identity / profile change immediately invalidates prior target and drops out of Active
    assert_eq!(sm.on_identity_or_profile_changed(id2), ExecutorState::Observe);
    assert!(!sm.actuation_allowed());
    assert_eq!(sm.active_target_command_id(), None);
    assert_eq!(sm.target_invalidations(), 1);

    // Re-arm on id2, then trigger degradation and local safety veto
    sm.on_session_bound(11, 1, id2).unwrap();
    sm.on_local_interlock_verified().unwrap();
    sm.on_local_arm_enable().unwrap();
    sm.accept_target(11, 1, 888).unwrap();

    assert_eq!(
        sm.on_degrade(DegradationReason::TargetLeaseExpired),
        ExecutorState::Degraded(DegradationReason::TargetLeaseExpired)
    );
    assert!(!sm.actuation_allowed());
    assert!(sm.degraded_virtual_policy_allowed());
    assert_eq!(sm.active_target_command_id(), None);

    // Local safety veto latches fault
    assert_eq!(
        sm.trigger_local_veto(VetoFaultReason::EmergencyStop),
        ExecutorState::FaultLatched(VetoFaultReason::EmergencyStop)
    );
    assert!(!sm.actuation_allowed());
    assert!(!sm.degraded_virtual_policy_allowed());

    // Negative: remote peer CANNOT clear local safety veto!
    assert_eq!(
        sm.on_remote_clear_veto_attempt(),
        Err(TransitionReject::RemoteCannotClearLocalVeto)
    );
    assert_eq!(sm.state(), ExecutorState::FaultLatched(VetoFaultReason::EmergencyStop));
    assert_eq!(sm.remote_veto_clear_attempts_rejected(), 1);
    assert_eq!(sm.on_session_bound(12, 1, id2), Err(TransitionReject::FaultIsLatched));

    // Only trusted local reset clears FaultLatched -> Observe (never directly Active!)
    assert_eq!(sm.reset_local_veto(), Ok(ExecutorState::Observe));
    assert!(!sm.actuation_allowed());
}
