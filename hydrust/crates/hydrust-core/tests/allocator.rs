//! HYD-H06: Constrained thruster allocation verification tests:
//! one-way, angled/vectored, symmetric asymmetric-limit, faulted reallocation, unreachable axes,
//! independent resultant force/torque consistency, and zero bound violations.

use hydrust_core::allocator::{AllocationError, ConstrainedAllocator, ThrusterSpec};
use hydrust_core::motion_target::{AXIS_HEAVE, AXIS_SURGE};

fn assert_bounds_and_independent_sum(alloc: &ConstrainedAllocator, rep: &hydrust_core::allocator::AllocationReport) {
    let mut sum_f = [0.0f64; 3];
    let mut sum_t = [0.0f64; 3];
    for i in 0..alloc.thruster_count() {
        let spec = alloc.thruster(i).unwrap();
        let u = rep.thrusts_n[i];
        assert!(u >= spec.min_thrust_n() - 1e-12 && u <= spec.max_thrust_n() + 1e-12,
            "channel {} thrust {} violated [{}, {}]", i, u, spec.min_thrust_n(), spec.max_thrust_n());
        if !spec.healthy {
            assert_eq!(u, 0.0, "faulted channel {} must output exact 0.0", i);
            continue;
        }
        let d = spec.direction;
        let r = spec.position_m;
        let f = [d[0] * u, d[1] * u, d[2] * u];
        sum_f[0] += f[0];
        sum_f[1] += f[1];
        sum_f[2] += f[2];
        sum_t[0] += r[1] * f[2] - r[2] * f[1];
        sum_t[1] += r[2] * f[0] - r[0] * f[2];
        sum_t[2] += r[0] * f[1] - r[1] * f[0];
        for k in 0..3 {
            sum_t[k] += spec.reaction_torque_nm_per_n * f[k];
        }
    }
    for k in 0..3 {
        assert!((rep.achieved_wrench[k] - sum_f[k]).abs() < 1e-11);
        assert!((rep.achieved_wrench[k + 3] - sum_t[k]).abs() < 1e-11);
        assert!((rep.residual_wrench[k] - (rep.desired_wrench[k] - rep.achieved_wrench[k])).abs() < 1e-12);
        assert!((rep.residual_wrench[k + 3] - (rep.desired_wrench[k + 3] - rep.achieved_wrench[k + 3])).abs() < 1e-12);
    }
}

#[test]
fn hyd_h06_one_way_usv_clamps_reverse_and_reports_unreachable_heave_and_residual() {
    let specs = [
        ThrusterSpec {
            position_m: [-0.5, 0.35, 0.0],
            direction: [1.0, 0.0, 0.0],
            max_forward_n: 22.0,
            max_reverse_n: 0.0,
            supports_reverse: false,
            healthy: true,
            reaction_torque_nm_per_n: 0.0,
        },
        ThrusterSpec {
            position_m: [-0.5, -0.35, 0.0],
            direction: [1.0, 0.0, 0.0],
            max_forward_n: 22.0,
            max_reverse_n: 0.0,
            supports_reverse: false,
            healthy: true,
            reaction_torque_nm_per_n: 0.0,
        },
    ];
    let alloc = ConstrainedAllocator::new(&specs).unwrap();

    // 1. Nominal forward surge + yaw: exact
    let rep_fwd = alloc.allocate([20.0, 0.0, 0.0, 0.0, 0.0, 1.4]).unwrap();
    assert_bounds_and_independent_sum(&alloc, &rep_fwd);
    assert!(rep_fwd.residual_l2_norm < 1e-4);
    assert_eq!(rep_fwd.reverse_clamped_channels_mask, 0);

    // 2. Negative surge on one-way thrusters: ZERO negative thrust, reverse_clamped_mask set, residual preserved!
    let rep_rev = alloc.allocate([-15.0, 0.0, 0.0, 0.0, 0.0, 0.0]).unwrap();
    assert_bounds_and_independent_sum(&alloc, &rep_rev);
    assert_eq!(rep_rev.thrusts_n[0], 0.0);
    assert_eq!(rep_rev.thrusts_n[1], 0.0);
    assert_eq!(rep_rev.reverse_clamped_channels_mask, 0b11);
    assert_ne!(rep_rev.unreachable_axes_mask & AXIS_SURGE, 0);
    assert!((rep_rev.residual_wrench[0] - (-15.0)).abs() < 1e-9);

    // 3. Unreachable heave axis explicitly flagged & residual never hidden
    let rep_heave = alloc.allocate([10.0, 0.0, 8.0, 0.0, 0.0, 0.0]).unwrap();
    assert_bounds_and_independent_sum(&alloc, &rep_heave);
    assert_ne!(rep_heave.unreachable_axes_mask & AXIS_HEAVE, 0);
    assert!((rep_heave.residual_wrench[2] - 8.0).abs() < 1e-9);
}

#[test]
fn hyd_h06_angled_vectored_array_asymmetric_bounds_and_faulted_reallocation() {
    // 4-thruster vectored X-configuration at 45 deg with asymmetric forward (30N) / reverse (18N) limits
    let specs = [
        ThrusterSpec { position_m: [0.4, 0.3, 0.0], direction: [1.0, -1.0, 0.0], max_forward_n: 30.0, max_reverse_n: 18.0, supports_reverse: true, healthy: true, reaction_torque_nm_per_n: 0.0 },
        ThrusterSpec { position_m: [0.4, -0.3, 0.0], direction: [1.0, 1.0, 0.0], max_forward_n: 30.0, max_reverse_n: 18.0, supports_reverse: true, healthy: true, reaction_torque_nm_per_n: 0.0 },
        ThrusterSpec { position_m: [-0.4, 0.3, 0.0], direction: [1.0, 1.0, 0.0], max_forward_n: 30.0, max_reverse_n: 18.0, supports_reverse: true, healthy: true, reaction_torque_nm_per_n: 0.0 },
        ThrusterSpec { position_m: [-0.4, -0.3, 0.0], direction: [1.0, -1.0, 0.0], max_forward_n: 30.0, max_reverse_n: 18.0, supports_reverse: true, healthy: true, reaction_torque_nm_per_n: 0.0 },
    ];
    let mut alloc = ConstrainedAllocator::new(&specs).unwrap();

    // 1. Combined surge + sway + yaw on healthy 4-thruster vectored array
    let rep_vec = alloc.allocate([20.0, 10.0, 0.0, 0.0, 0.0, 3.0]).unwrap();
    assert_bounds_and_independent_sum(&alloc, &rep_vec);
    assert!(rep_vec.residual_l2_norm < 1e-3, "vectored residual too high: {}", rep_vec.residual_l2_norm);

    // 2. Over-saturated asymmetric reverse demand (-120 N surge): clamps at -18 N per thruster, zero violations
    let rep_sat = alloc.allocate([-120.0, 0.0, 0.0, 0.0, 0.0, 0.0]).unwrap();
    assert_bounds_and_independent_sum(&alloc, &rep_sat);
    assert_eq!(rep_sat.saturated_channels_mask, 0b1111);
    assert!(rep_sat.residual_l2_norm > 50.0);

    // 3. Single thruster failure (channel 1 lost) -> remaining 3 reallocate cleanly with zero bound violation
    assert!(alloc.set_thruster_health(1, false));
    let rep_fault = alloc.allocate([15.0, 5.0, 0.0, 0.0, 0.0, 1.0]).unwrap();
    assert_bounds_and_independent_sum(&alloc, &rep_fault);
    assert_eq!(rep_fault.healthy_count, 3);
    assert_eq!(rep_fault.faulted_channels_mask, 1u8 << 1);
    assert_eq!(rep_fault.thrusts_n[1], 0.0);
    assert!(rep_fault.residual_l2_norm < 1e-2, "3-thruster fault reallocation residual too high: {}", rep_fault.residual_l2_norm);

    // 4. Negative checks: NaN wrench & invalid thruster spec rejected
    assert_eq!(alloc.allocate([f64::NAN, 0.0, 0.0, 0.0, 0.0, 0.0]), Err(AllocationError::NonFiniteDesiredWrench));
    let bad_dir = [ThrusterSpec {
        position_m: [0.0; 3],
        direction: [0.0; 3],
        max_forward_n: 10.0,
        max_reverse_n: 0.0,
        supports_reverse: false,
        healthy: true,
        reaction_torque_nm_per_n: 0.0,
    }];
    assert_eq!(ConstrainedAllocator::new(&bad_dir).err(), Some(AllocationError::InvalidThrusterSpec));
}

#[test]
fn lift_rotors_turn_the_vehicle_by_their_reaction_torque() {
    // Four upward rotors: position and direction alone give no yaw moment.
    let rotor = |x: f64, y: f64, q: f64| ThrusterSpec {
        position_m: [x, y, 0.0], direction: [0.0, 0.0, 1.0], max_forward_n: 38.0, max_reverse_n: 0.0,
        supports_reverse: false, healthy: true, reaction_torque_nm_per_n: q,
    };
    let wrench = [0.0, 0.0, 83.0, 0.0, 0.0, 0.4];
    let array = |q: f64| ConstrainedAllocator::new(&[rotor(0.42, 0.45, q), rotor(0.42, -0.45, -q), rotor(-0.42, 0.45, -q), rotor(-0.42, -0.45, q)]).unwrap();

    let modelled = array(0.015);
    let report = modelled.allocate(wrench).unwrap();
    assert_bounds_and_independent_sum(&modelled, &report);
    assert!(report.residual_l2_norm < 1e-2, "residual {}", report.residual_l2_norm);

    let unmodelled = array(0.0);
    assert!(unmodelled.allocate(wrench).unwrap().residual_l2_norm > 0.39, "an unmodelled yaw moment must stay unmet");
    assert_eq!(ConstrainedAllocator::new(&[rotor(0.0, 0.0, f64::NAN)]).err(), Some(AllocationError::InvalidThrusterSpec));
}

/// The result must meet the optimality conditions of the bounded problem: nothing gains by moving a channel inside its limits.
#[test]
fn allocation_is_the_optimum_within_the_limits() {
    let mut seed = 0x9E37_79B9_7F4A_7C15u64;
    let mut next = |low: f64, high: f64| {
        seed ^= seed << 13;
        seed ^= seed >> 7;
        seed ^= seed << 17;
        low + (high - low) * ((seed >> 11) as f64 / (1u64 << 53) as f64)
    };
    for case in 0..2000 {
        let count = 1 + case % 8;
        let specs: Vec<ThrusterSpec> = (0..count).map(|_| ThrusterSpec {
            position_m: [next(-1.0, 1.0), next(-1.0, 1.0), next(-0.3, 0.3)],
            direction: if case % 3 == 0 { [0.0, 0.0, 1.0] } else { [next(-1.0, 1.0), next(-1.0, 1.0), next(0.1, 1.0)] },
            max_forward_n: next(5.0, 40.0), max_reverse_n: next(1.0, 20.0), supports_reverse: next(0.0, 1.0) > 0.5,
            healthy: next(0.0, 1.0) > 0.1, reaction_torque_nm_per_n: next(-0.02, 0.02),
        }).collect();
        let alloc = ConstrainedAllocator::new(&specs).unwrap();
        let report = alloc.allocate([next(-60.0, 60.0), next(-60.0, 60.0), next(-90.0, 90.0), next(-9.0, 9.0), next(-9.0, 9.0), next(-3.0, 3.0)]).unwrap();
        assert_bounds_and_independent_sum(&alloc, &report);
        for i in 0..count {
            let spec = alloc.thruster(i).unwrap();
            if !spec.healthy { continue; }
            let column = spec.effectiveness_column();
            let u = report.thrusts_n[i];
            let slope = 1e-7 * u - (0..6).map(|k| column[k] * report.residual_wrench[k]).sum::<f64>();
            assert!(u >= spec.max_thrust_n() - 1e-9 || slope > -1e-6, "case {case} channel {i}: more thrust would help, slope {slope}");
            assert!(u <= spec.min_thrust_n() + 1e-9 || slope < 1e-6, "case {case} channel {i}: less thrust would help, slope {slope}");
        }
    }
}
