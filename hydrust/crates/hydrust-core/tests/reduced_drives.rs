//! Allocation with drives that give less than they are told.
use hydrust_core::allocator::{ConstrainedAllocator, ThrusterSpec};

fn pair() -> ConstrainedAllocator {
    let drive = |y: f64| ThrusterSpec {
        position_m: [-0.58, y, 0.0],
        direction: [1.0, 0.0, 0.0],
        max_forward_n: 32.0,
        max_reverse_n: 18.0,
        supports_reverse: true,
        healthy: true,
        reaction_torque_nm_per_n: 0.0,
    };
    ConstrainedAllocator::new(&[drive(0.26), drive(-0.26)]).unwrap()
}

#[test]
fn full_shares_change_nothing() {
    let (plain, mut told) = (pair(), pair());
    assert!(told.set_thruster_share(0, 1.0) && told.set_thruster_share(1, 1.0));
    for w in [[20.0, 0.0, 0.0, 0.0, 0.0, 4.0], [60.0, 0.0, 0.0, 0.0, 0.0, -8.0], [-9.0, 0.0, 0.0, 0.0, 0.0, 8.0]] {
        assert_eq!(plain.allocate(w).unwrap(), told.allocate(w).unwrap());
    }
}

#[test]
fn a_weak_drive_gets_a_greater_order_and_the_wrench_is_kept() {
    let mut a = pair();
    a.set_thruster_share(0, 0.5);
    let r = a.allocate([12.0, 0.0, 0.0, 0.0, 0.0, 0.0]).unwrap();
    assert!((r.thrusts_n[0] - 12.0).abs() < 1e-3 && (r.thrusts_n[1] - 6.0).abs() < 1e-3, "{:?}", r.thrusts_n);
    assert!((r.achieved_wrench[0] - 12.0).abs() < 1e-3 && r.achieved_wrench[5].abs() < 1e-3);
}

#[test]
fn the_turn_comes_before_the_thrust_ahead_when_both_do_not_fit() {
    let mut a = pair();
    a.set_thruster_share(0, 0.25);
    // Straight on with full thrust: the weak side gives 8 N, so the other one may not give more than that.
    let r = a.allocate([40.0, 0.0, 0.0, 0.0, 0.0, 0.0]).unwrap();
    assert!(r.achieved_wrench[5].abs() < 1.7, "{:?}", r.achieved_wrench);
    assert!(r.achieved_wrench[0] > 15.0);
}

#[test]
fn bad_shares_are_refused() {
    let mut a = pair();
    assert!(!a.set_thruster_share(2, 0.5));
    for s in [-0.1, 1.1, f64::NAN] {
        assert!(!a.set_thruster_share(0, s));
    }
    assert_eq!(a.thruster_share(0), Some(1.0));
}

#[test]
fn drives_below_the_centre_of_mass_keep_their_thrust_when_one_is_weak() {
    let drive = |y: f64| ThrusterSpec {
        position_m: [-0.58, y, -0.12],
        direction: [1.0, 0.0, 0.0],
        max_forward_n: 32.0,
        max_reverse_n: 18.0,
        supports_reverse: true,
        healthy: true,
        reaction_torque_nm_per_n: 0.0,
    };
    let mut a = ConstrainedAllocator::new(&[drive(0.26), drive(-0.26)]).unwrap();
    let full = a.allocate([44.0, 0.0, 0.0, 0.0, 0.0, 0.0]).unwrap().achieved_wrench[0];
    a.set_thruster_share(0, 0.76);
    // 44 N are still there: 0.76 * 29 N on one side and 22 N on the other. The pitch that comes with them is no reason to push less.
    let r = a.allocate([44.0, 0.0, 0.0, 0.0, 0.0, 0.0]).unwrap();
    assert!(r.achieved_wrench[0] > 0.98 * full, "{:?}", r);
    assert!(r.achieved_wrench[5].abs() < 0.2);
}
