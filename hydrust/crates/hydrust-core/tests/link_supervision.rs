//! HYD-H03: Independent heartbeat / target-lease / measurement freshness supervision tests.

use hydrust_core::handshake::fixed_id_from_bytes;
use hydrust_core::link_supervision::{
    DegradationPolicy, LinkSupervisionConfig, MultiSourceSupervisor,
};
use hydrust_core::portable::{ExecutionOutputDomain, ExecutorIdentity};
use hydrust_core::session_veto::{
    DegradationReason, ExecutorState, SessionVetoMachine, VetoFaultReason,
};

fn armed_machine() -> SessionVetoMachine {
    let mut sm = SessionVetoMachine::new();
    let id = ExecutorIdentity {
        vehicle_id: fixed_id_from_bytes(b"mavera-usv").unwrap(),
        executor_id: fixed_id_from_bytes(b"hydrust-01").unwrap(),
        profile_digest: [0x33; 32],
    };
    sm.on_session_bound(1, 1, id).unwrap();
    sm.on_local_interlock_verified().unwrap();
    sm.on_local_arm_enable().unwrap();
    sm
}

#[test]
fn hyd_h03_heartbeat_present_target_timeout_triggers_profile_policy_on_virtual_only() {
    let mut veto = armed_machine();
    let mut sup = MultiSourceSupervisor::new(LinkSupervisionConfig {
        heartbeat_timeout_ms: 500,
        measurement_timeout_ms: 400,
        degradation_policy: DegradationPolicy::ControlledVirtualDamp,
        output_domain: ExecutionOutputDomain::VirtualSimulation,
    }).unwrap();

    assert!(sup.on_heartbeat(1, 1000, &mut veto));
    assert!(sup.on_measurement(1000, &mut veto));
    assert!(sup.on_target_accepted(55, 1000, 200, &mut veto));

    // At t=1150: all three fresh -> stays Active
    let d1 = sup.evaluate(1150, &mut veto);
    assert!(d1.heartbeat_fresh && d1.target_lease_fresh && d1.measurement_fresh);
    assert_eq!(d1.executor_state, ExecutorState::Active);
    assert_eq!(d1.effective_policy, None);

    // At t=1200: keep heartbeat and measurement fresh, but target lease (1000+200) expired!
    assert!(sup.on_heartbeat(2, 1200, &mut veto));
    assert!(sup.on_measurement(1200, &mut veto));
    let d2 = sup.evaluate(1200, &mut veto);
    assert!(d2.heartbeat_fresh);
    assert!(d2.measurement_fresh);
    assert!(!d2.target_lease_fresh);
    assert_eq!(d2.executor_state, ExecutorState::Degraded(DegradationReason::TargetLeaseExpired));
    assert_eq!(d2.effective_policy, Some(DegradationPolicy::ControlledVirtualDamp));
    assert_eq!(sup.active_target_command_id(), None);
}

#[test]
fn hyd_h03_target_present_heartbeat_timeout_latches_veto_and_host_crash_never_renews_stale_target() {
    // 1. Target lease long (1000ms), heartbeat short (200ms) -> heartbeat timeout latches veto
    let mut veto = armed_machine();
    let mut sup = MultiSourceSupervisor::new(LinkSupervisionConfig {
        heartbeat_timeout_ms: 200,
        measurement_timeout_ms: 1000,
        degradation_policy: DegradationPolicy::VirtualSafeSurface,
        output_domain: ExecutionOutputDomain::VirtualSimulation,
    }).unwrap();

    assert!(sup.on_heartbeat(1, 1000, &mut veto));
    assert!(sup.on_measurement(1000, &mut veto));
    assert!(sup.on_target_accepted(77, 1000, 1000, &mut veto));

    let d = sup.evaluate(1200, &mut veto);
    assert!(!d.heartbeat_fresh);
    assert_eq!(d.executor_state, ExecutorState::FaultLatched(VetoFaultReason::LinkSupervisionFault));
    assert_eq!(d.effective_policy, Some(DegradationPolicy::ZeroNeutral));
    assert_eq!(sup.active_target_command_id(), None);

    // 2. Host crash permanently clears target; resuming heartbeat NEVER renews old target
    let mut veto2 = armed_machine();
    let mut sup2 = MultiSourceSupervisor::new(LinkSupervisionConfig {
        heartbeat_timeout_ms: 500,
        measurement_timeout_ms: 500,
        degradation_policy: DegradationPolicy::ControlledVirtualDamp,
        output_domain: ExecutionOutputDomain::VirtualSimulation,
    }).unwrap();
    assert!(sup2.on_heartbeat(1, 1000, &mut veto2));
    assert!(sup2.on_measurement(1000, &mut veto2));
    assert!(sup2.on_target_accepted(88, 1000, 2000, &mut veto2));

    sup2.on_host_crash(&mut veto2);
    assert_eq!(sup2.host_crash_count(), 1);
    assert_eq!(sup2.active_target_command_id(), None);
    assert!(!veto2.actuation_allowed());

    // Heartbeat resumes at t=1100: stale target 88 MUST NOT come back
    assert!(sup2.on_heartbeat(2, 1100, &mut veto2));
    let d_after = sup2.evaluate(1100, &mut veto2);
    assert!(!d_after.target_lease_fresh);
    assert_eq!(sup2.active_target_command_id(), None);
    assert_eq!(d_after.executor_state, ExecutorState::Observe);

    // 3. PhysicalHardware domain NEVER runs non-zero degraded motion policy
    let mut veto3 = armed_machine();
    let mut sup3 = MultiSourceSupervisor::new(LinkSupervisionConfig {
        heartbeat_timeout_ms: 500,
        measurement_timeout_ms: 500,
        degradation_policy: DegradationPolicy::VirtualSafeSurface,
        output_domain: ExecutionOutputDomain::PhysicalHardware,
    }).unwrap();
    assert!(sup3.on_heartbeat(1, 1000, &mut veto3));
    assert!(sup3.on_measurement(1000, &mut veto3));
    let d_phys = sup3.evaluate(1050, &mut veto3);
    assert_eq!(d_phys.effective_policy, Some(DegradationPolicy::ZeroNeutral));
}
