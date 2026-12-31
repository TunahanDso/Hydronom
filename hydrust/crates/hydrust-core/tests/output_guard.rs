//! HYD-H07: Final output guard tests — single-writer ownership, 4-stage separation,
//! zero re-emission on stale/cancel/shutdown/restart, and virtual-vs-physical readback honesty.

use hydrust_core::allocator::{ConstrainedAllocator, ThrusterSpec};
use hydrust_core::handshake::fixed_id_from_bytes;
use hydrust_core::output_guard::{
    FinalOutputGuard, NeutralizeReason, OutputGuardError, ReadbackSourceKind,
};
use hydrust_core::portable::{
    ActuationSink, BoundedActuationFrame, ExecutionOutputDomain, ExecutorIdentity, SinkError,
    MAX_ACTUATOR_CHANNELS,
};
use hydrust_core::session_veto::SessionVetoMachine;

struct RecordingSink {
    frames: Vec<BoundedActuationFrame>,
}
impl RecordingSink {
    fn new() -> Self {
        Self { frames: Vec::new() }
    }
}
impl ActuationSink for RecordingSink {
    fn apply(&mut self, frame: &BoundedActuationFrame) -> Result<(), SinkError> {
        if !frame.is_valid() {
            return Err(SinkError::InvalidFrame);
        }
        self.frames.push(*frame);
        Ok(())
    }
}

fn armed_veto() -> SessionVetoMachine {
    let mut sm = SessionVetoMachine::new();
    sm.on_session_bound(
        1,
        1,
        ExecutorIdentity {
            vehicle_id: fixed_id_from_bytes(b"mavera-usv").unwrap(),
            executor_id: fixed_id_from_bytes(b"hydrust-01").unwrap(),
            profile_digest: [0x77; 32],
        },
    )
    .unwrap();
    sm.on_local_interlock_verified().unwrap();
    sm.on_local_arm_enable().unwrap();
    sm
}

#[test]
fn hyd_h07_single_writer_zero_reemission_on_stale_cancel_shutdown_restart_and_honest_domain() {
    let specs = [
        ThrusterSpec { position_m: [-0.5, 0.35, 0.0], direction: [1.0, 0.0, 0.0], max_forward_n: 22.0, max_reverse_n: 0.0, supports_reverse: false, healthy: true, reaction_torque_nm_per_n: 0.0 },
        ThrusterSpec { position_m: [-0.5, -0.35, 0.0], direction: [1.0, 0.0, 0.0], max_forward_n: 22.0, max_reverse_n: 0.0, supports_reverse: false, healthy: true, reaction_torque_nm_per_n: 0.0 },
    ];
    let alloc = ConstrainedAllocator::new(&specs).unwrap();
    let rep = alloc.allocate([16.0, 0.0, 0.0, 0.0, 0.0, 0.0]).unwrap();

    let mut min_lim = [0.0; MAX_ACTUATOR_CHANNELS];
    let mut max_lim = [0.0; MAX_ACTUATOR_CHANNELS];
    min_lim[0] = 0.0; max_lim[0] = 22.0;
    min_lim[1] = 0.0; max_lim[1] = 22.0;

    let token = 0xCAFE_BABEu64;
    let mut guard = FinalOutputGuard::new(
        token, 2, min_lim, max_lim, ExecutionOutputDomain::VirtualSimulation,
    ).unwrap();
    let veto = armed_veto();
    let mut sink = RecordingSink::new();

    // 1. Unauthorized second writer rejected immediately
    assert_eq!(
        guard.apply_allocated(0xDEAD_BEEF, 10, 1000, true, &veto, &rep, &mut sink),
        Err(OutputGuardError::UnauthorizedWriter)
    );
    assert!(sink.frames.is_empty());

    // 2. Nominal active emission -> VirtualPlantReadback, NEVER PhysicalHardwareFeedback
    let a1 = guard.apply_allocated(token, 10, 2000, true, &veto, &rep, &mut sink).unwrap();
    assert_eq!(a1.neutralized_reason, None);
    assert_eq!(a1.readback_kind, ReadbackSourceKind::VirtualPlantReadback);
    assert!((a1.applied_frame.thrust_newtons[0] - 8.0).abs() < 1e-4);
    assert!((a1.applied_frame.thrust_newtons[1] - 8.0).abs() < 1e-4);

    // Negative: virtual simulation output CANNOT claim physical hardware feedback!
    assert_eq!(
        guard.verify_readback_honesty(ReadbackSourceKind::PhysicalHardwareFeedback),
        Err(OutputGuardError::VirtualCannotClaimPhysicalReadback)
    );
    assert!(guard.verify_readback_honesty(ReadbackSourceKind::VirtualPlantReadback).is_ok());

    // 3. Stale target -> neutralizes immediately, NEVER re-emits 8.0 N
    let a_stale = guard.apply_allocated(token, 10, 3000, false, &veto, &rep, &mut sink).unwrap();
    assert_eq!(a_stale.neutralized_reason, Some(NeutralizeReason::TargetExpiredOrStale));
    assert!(a_stale.applied_frame.safe_neutral);
    assert_eq!(a_stale.applied_frame.thrust_newtons[0], 0.0);

    // 4. Cancel command 10 -> neutral, and re-attempting cancelled command 10 stays neutral
    let a_cancel = guard.cancel_active_command(token, 10, 4000, &mut sink).unwrap();
    assert_eq!(a_cancel.neutralized_reason, Some(NeutralizeReason::CommandCancelled));
    let a_reemit = guard.apply_allocated(token, 10, 5000, true, &veto, &rep, &mut sink).unwrap();
    assert_eq!(a_reemit.neutralized_reason, Some(NeutralizeReason::CommandCancelled));
    assert!(a_reemit.applied_frame.safe_neutral);

    // 5. Shutdown -> neutral, blocks even fresh command 11
    let a_shut = guard.shutdown(token, 6000, &mut sink).unwrap();
    assert_eq!(a_shut.neutralized_reason, Some(NeutralizeReason::Shutdown));
    let a_during_shut = guard.apply_allocated(token, 11, 7000, true, &veto, &rep, &mut sink).unwrap();
    assert_eq!(a_during_shut.neutralized_reason, Some(NeutralizeReason::Shutdown));
    assert!(a_during_shut.applied_frame.safe_neutral);

    // 6. Restart emits neutral first (never re-emits old command), then accepts new command 12
    let a_restart = guard.restart(token, 8000, &mut sink).unwrap();
    assert_eq!(a_restart.neutralized_reason, Some(NeutralizeReason::Restart));
    assert!(a_restart.applied_frame.safe_neutral);
    let a_fresh = guard.apply_allocated(token, 12, 9000, true, &veto, &rep, &mut sink).unwrap();
    assert_eq!(a_fresh.neutralized_reason, None);
    assert!((a_fresh.applied_frame.thrust_newtons[0] - 8.0).abs() < 1e-4);

    // 7. Local hard limit violation (e.g., corrupted 50 N > 22 N limit) fails closed to neutral!
    let mut over_rep = rep;
    over_rep.thrusts_n[0] = 50.0;
    let a_over = guard.apply_allocated(token, 13, 10000, true, &veto, &over_rep, &mut sink).unwrap();
    assert_eq!(a_over.neutralized_reason, Some(NeutralizeReason::LocalLimitViolation));
    assert!(a_over.applied_frame.safe_neutral);
}
