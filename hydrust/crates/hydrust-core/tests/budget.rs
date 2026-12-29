//! HYD-H09: Time & resource budget tests (static memory ceiling, 2000-step profiled stress run,
//! slow-consumer backpressure degradation, time-budget overrun veto, and host-p99 != target-WCET guard).

use std::mem::size_of;
use std::time::Instant;

use hydrust_core::allocator::{ConstrainedAllocator, ThrusterSpec};
use hydrust_core::budget::{
    BudgetError, ResourceBudgetMonitor, StepBudgetConfig, TimingProvenance,
};
use hydrust_core::handshake::fixed_id_from_bytes;
use hydrust_core::output_guard::FinalOutputGuard;
use hydrust_core::portable::ExecutorIdentity;
use hydrust_core::session_veto::{
    DegradationReason, ExecutorState, SessionVetoMachine, VetoFaultReason,
};
use hydrust_core::transport::BoundedStreamFramer;
use hydrust_core::virtual_device::VirtualDeviceBank;

fn armed_veto() -> SessionVetoMachine {
    let mut sm = SessionVetoMachine::new();
    sm.on_session_bound(
        1,
        1,
        ExecutorIdentity {
            vehicle_id: fixed_id_from_bytes(b"mavera-usv").unwrap(),
            executor_id: fixed_id_from_bytes(b"hydrust-01").unwrap(),
            profile_digest: [0x99; 32],
        },
    )
    .unwrap();
    sm.on_local_interlock_verified().unwrap();
    sm.on_local_arm_enable().unwrap();
    sm
}

#[test]
fn hyd_h09_static_footprint_stress_distribution_backpressure_overrun_and_wcet_honesty() {
    let mut mon = ResourceBudgetMonitor::new(StepBudgetConfig {
        max_step_us: 2_000,
        max_consecutive_overruns: 3,
        max_slow_consumer_drops_before_degrade: 2,
        static_memory_ceiling_bytes: 32 * 1024, // 32 KiB embedded RAM ceiling
        provenance: TimingProvenance::HostSimulationProfile,
    }).unwrap();

    // 1. Static memory footprint stays well inside embedded RAM ceiling
    let core_footprint = size_of::<SessionVetoMachine>()
        + size_of::<ConstrainedAllocator>()
        + size_of::<FinalOutputGuard>()
        + size_of::<BoundedStreamFramer<2048>>()
        + size_of::<VirtualDeviceBank>();
    assert!(mon.check_static_footprint(core_footprint).is_ok(), "core footprint {} exceeded ceiling", core_footprint);
    assert_eq!(mon.check_static_footprint(64 * 1024), Err(BudgetError::StaticMemoryCeilingExceeded));

    // 2. Negative: host p99 result MUST NEVER be presented as target hardware WCET!
    assert_eq!(mon.validate_wcet_claim(true), Err(BudgetError::HostP99CannotClaimTargetWcet));
    assert!(mon.validate_wcet_claim(false).is_ok());

    // 3. Profiled 2,000-step allocation stress run
    let specs = [
        ThrusterSpec { position_m: [0.4, 0.3, 0.0], direction: [1.0, -1.0, 0.0], max_forward_n: 30.0, max_reverse_n: 18.0, supports_reverse: true, healthy: true, reaction_torque_nm_per_n: 0.0 },
        ThrusterSpec { position_m: [0.4, -0.3, 0.0], direction: [1.0, 1.0, 0.0], max_forward_n: 30.0, max_reverse_n: 18.0, supports_reverse: true, healthy: true, reaction_torque_nm_per_n: 0.0 },
        ThrusterSpec { position_m: [-0.4, 0.3, 0.0], direction: [1.0, 1.0, 0.0], max_forward_n: 30.0, max_reverse_n: 18.0, supports_reverse: true, healthy: true, reaction_torque_nm_per_n: 0.0 },
        ThrusterSpec { position_m: [-0.4, -0.3, 0.0], direction: [1.0, -1.0, 0.0], max_forward_n: 30.0, max_reverse_n: 18.0, supports_reverse: true, healthy: true, reaction_torque_nm_per_n: 0.0 },
    ];
    let alloc = ConstrainedAllocator::new(&specs).unwrap();
    let mut veto = armed_veto();
    let mut samples_ns = Vec::with_capacity(2_000);

    for i in 0..2_000u64 {
        let t0 = Instant::now();
        let fx = 10.0 + ((i % 20) as f64);
        let tz = ((i % 7) as f64) - 3.0;
        let rep = alloc.allocate([fx, 2.0, 0.0, 0.0, 0.0, tz]).unwrap();
        assert!(rep.residual_l2_norm < 1e-2);
        let ns = t0.elapsed().as_nanos() as u64;
        samples_ns.push(ns);
        mon.record_step(ns / 1_000, &mut veto);
    }

    samples_ns.sort_unstable();
    let p99_ns = samples_ns[(samples_ns.len() * 99) / 100];
    let snap = mon.snapshot();
    assert_eq!(snap.total_steps, 2_000);
    assert!(!snap.is_target_hardware_wcet);
    assert!(p99_ns < 5_000_000, "unexpectedly huge host p99: {} ns", p99_ns);

    // 4. Slow-consumer backpressure injection -> visible counter + local Degraded measure
    mon.record_slow_consumer_drop(2, &mut veto);
    assert_eq!(mon.snapshot().slow_consumer_drops, 2);
    assert_eq!(veto.state(), ExecutorState::Degraded(DegradationReason::SlowConsumerBackpressure));

    // 5. Consecutive time-budget overrun injection -> visible counter + local FaultLatched veto!
    let mut veto2 = armed_veto();
    let mut mon2 = ResourceBudgetMonitor::new(StepBudgetConfig {
        max_step_us: 1_000,
        max_consecutive_overruns: 3,
        max_slow_consumer_drops_before_degrade: 2,
        static_memory_ceiling_bytes: 32 * 1024,
        provenance: TimingProvenance::HostSimulationProfile,
    }).unwrap();
    mon2.record_step(1_500, &mut veto2);
    mon2.record_step(1_600, &mut veto2);
    assert_eq!(veto2.state(), ExecutorState::Active); // below threshold of 3
    mon2.record_step(1_700, &mut veto2);
    assert_eq!(mon2.snapshot().overrun_count, 3);
    assert_eq!(veto2.state(), ExecutorState::FaultLatched(VetoFaultReason::TimeBudgetOverrun));
}
