//! HYD-H05: Local target tracking tests (step, reversal, post-saturation anti-windup recovery,
//! and mandatory veto on missing/NaN feedback).

use hydrust_core::handshake::{fixed_id_from_bytes, FRAME_BASE_LINK};
use hydrust_core::local_tracker::{
    AxisPidConfig, LocalFeedback6Dof, LocalTargetTracker, TrackerVeto,
};
use hydrust_core::motion_target::{MotionTarget, MotionTargetSemantic, AXIS_SURGE, AXIS_YAW};
use hydrust_core::portable::ExecutorIdentity;
use hydrust_core::session_veto::{ExecutorState, SessionVetoMachine, VetoFaultReason};

fn armed_veto() -> SessionVetoMachine {
    let mut sm = SessionVetoMachine::new();
    sm.on_session_bound(
        1,
        1,
        ExecutorIdentity {
            vehicle_id: fixed_id_from_bytes(b"mavera-usv").unwrap(),
            executor_id: fixed_id_from_bytes(b"hydrust-01").unwrap(),
            profile_digest: [0x55; 32],
        },
    )
    .unwrap();
    sm.on_local_interlock_verified().unwrap();
    sm.on_local_arm_enable().unwrap();
    sm
}

fn surge_target(cmd_id: u64, surge_setpoint: f64) -> MotionTarget {
    MotionTarget {
        command_id: cmd_id,
        replaces_command_id: 0,
        session_id: 1,
        session_epoch: 1,
        semantic: MotionTargetSemantic::BodyVelocity,
        reference_frame_mask: FRAME_BASE_LINK as u16,
        axes_mask: AXIS_SURGE,
        lease_ms: 1000,
        values: [surge_setpoint, 0.0, 0.0, 0.0, 0.0, 0.0],
    }
}

fn default_tracker() -> LocalTargetTracker {
    let mut cfgs = [AxisPidConfig::disabled(); 6];
    cfgs[0] = AxisPidConfig {
        kp: 55.0,
        ki: 45.0,
        kd: 6.0,
        min_output: -40.0,
        max_output: 40.0,
        max_integral: 30.0,
        max_slew_per_sec: 200.0,
    };
    cfgs[5] = AxisPidConfig {
        kp: 20.0,
        ki: 8.0,
        kd: 2.0,
        min_output: -15.0,
        max_output: 15.0,
        max_integral: 10.0,
        max_slew_per_sec: 100.0,
    };
    LocalTargetTracker::new(cfgs).unwrap()
}

#[test]
fn hyd_h05_step_reversal_and_post_saturation_recovery_meet_control_bounds() {
    let mut tracker = default_tracker();
    let mut veto = armed_veto();

    // Realistic first-order surge plant: m=20kg, linear drag d=12 N/(m/s), dt=0.02s
    let mass = 20.0;
    let drag = 12.0;
    let dt = 0.02;
    let mut v = 0.0f64;
    let mut peak_v = 0.0f64;

    // 1. Step from 0.0 -> +1.5 m/s over 5.0s (250 steps)
    let tgt_pos = surge_target(1, 1.5);
    for _ in 0..250 {
        let fb = LocalFeedback6Dof { values: [v, 0.0, 0.0, 0.0, 0.0, 0.0], valid_axes_mask: AXIS_SURGE };
        let res = tracker.step(&tgt_pos, Some(&fb), dt, &mut veto).unwrap();
        let accel = (res.wrench[0] - drag * v) / mass;
        v += accel * dt;
        if v > peak_v {
            peak_v = v;
        }
    }
    let overshoot_pct = ((peak_v - 1.5) / 1.5) * 100.0;
    let ss_err = (v - 1.5).abs();
    assert!(overshoot_pct < 12.0, "overshoot {}% exceeded 12%", overshoot_pct);
    assert!(ss_err < 0.015, "steady-state error {} exceeded 1%", ss_err);

    // 2. Reversal +1.5 -> -1.5 m/s over 6.0s (300 steps)
    let tgt_neg = surge_target(2, -1.5);
    let mut min_v = v;
    for _ in 0..300 {
        let fb = LocalFeedback6Dof { values: [v, 0.0, 0.0, 0.0, 0.0, 0.0], valid_axes_mask: AXIS_SURGE };
        let res = tracker.step(&tgt_neg, Some(&fb), dt, &mut veto).unwrap();
        let accel = (res.wrench[0] - drag * v) / mass;
        v += accel * dt;
        if v < min_v {
            min_v = v;
        }
    }
    assert!((v - (-1.5)).abs() < 0.02, "reversal steady-state error too high: {}", v);
    assert!(min_v > -1.75, "reversal undershoot too large: {}", min_v);

    // 3. Post-saturation recovery: command unreachable +10 m/s for 2s (forces actuator saturation)
    // Anti-windup must hold integrator bounded so stepping back to +1.0 m/s settles cleanly!
    let tgt_sat = surge_target(3, 10.0);
    let mut saw_saturation = false;
    for _ in 0..100 {
        let fb = LocalFeedback6Dof { values: [v, 0.0, 0.0, 0.0, 0.0, 0.0], valid_axes_mask: AXIS_SURGE };
        let res = tracker.step(&tgt_sat, Some(&fb), dt, &mut veto).unwrap();
        if (res.saturated_axes_mask & AXIS_SURGE) != 0 {
            saw_saturation = true;
        }
        let accel = (res.wrench[0] - drag * v) / mass;
        v += accel * dt;
    }
    assert!(saw_saturation, "expected actuator saturation during unreachable command");
    assert!(tracker.integrators()[0].abs() <= 30.0);

    // Now drop setpoint to +1.0 m/s and verify fast recovery within 5.0s (same settling window as step)
    let tgt_recover = surge_target(4, 1.0);
    for _ in 0..250 {
        let fb = LocalFeedback6Dof { values: [v, 0.0, 0.0, 0.0, 0.0, 0.0], valid_axes_mask: AXIS_SURGE };
        let res = tracker.step(&tgt_recover, Some(&fb), dt, &mut veto).unwrap();
        let accel = (res.wrench[0] - drag * v) / mass;
        v += accel * dt;
    }
    assert!((v - 1.0).abs() < 0.02, "post-saturation recovery failed: v={}", v);
}

#[test]
fn hyd_h05_missing_or_nan_feedback_triggers_immediate_local_veto() {
    let mut tracker = default_tracker();
    let mut veto = armed_veto();
    let tgt = MotionTarget {
        command_id: 10,
        replaces_command_id: 0,
        session_id: 1,
        session_epoch: 1,
        semantic: MotionTargetSemantic::BodyVelocity,
        reference_frame_mask: FRAME_BASE_LINK as u16,
        axes_mask: AXIS_SURGE | AXIS_YAW,
        lease_ms: 500,
        values: [1.0, 0.0, 0.0, 0.0, 0.0, 0.2],
    };

    // Negative 1: Feedback completely None -> MissingFeedback veto
    assert_eq!(tracker.step(&tgt, None, 0.02, &mut veto), Err(TrackerVeto::MissingFeedback));
    assert_eq!(veto.state(), ExecutorState::FaultLatched(VetoFaultReason::MissingFeedback));

    // Negative 2: Partial feedback (Surge valid, Yaw missing!) -> MissingFeedback veto
    let mut veto2 = armed_veto();
    let partial_fb = LocalFeedback6Dof { values: [0.5, 0.0, 0.0, 0.0, 0.0, 0.0], valid_axes_mask: AXIS_SURGE };
    assert_eq!(tracker.step(&tgt, Some(&partial_fb), 0.02, &mut veto2), Err(TrackerVeto::MissingFeedback));
    assert_eq!(veto2.state(), ExecutorState::FaultLatched(VetoFaultReason::MissingFeedback));

    // Negative 3: NaN feedback on active axis -> NonFiniteFeedback veto
    let mut veto3 = armed_veto();
    let nan_fb = LocalFeedback6Dof { values: [0.5, 0.0, 0.0, 0.0, 0.0, f64::NAN], valid_axes_mask: AXIS_SURGE | AXIS_YAW };
    assert_eq!(tracker.step(&tgt, Some(&nan_fb), 0.02, &mut veto3), Err(TrackerVeto::NonFiniteFeedback));
    assert_eq!(veto3.state(), ExecutorState::FaultLatched(VetoFaultReason::MissingFeedback));
}
