//! HYD-H04: Virtual device layer tests (capture vs read time, calibration, multi-rate replay,
//! and explicit missing/faulted handling — never fake zero!).

use hydrust_core::handshake::fixed_id_from_bytes;
use hydrust_core::measurement::{MeasurementKind, MeasurementUnit};
use hydrust_core::portable::MeasurementSource;
use hydrust_core::virtual_device::{
    ChannelCalibration, ChannelFault, ChannelReadResult, VirtualDeviceBank,
};

fn build_multi_rate_replay() -> Vec<(u64, u64, [f64; 3])> {
    let mut bank = VirtualDeviceBank::new();
    // Ch0: 100Hz IMU (10_000 us period) with bias calibration
    let mut imu_cal = ChannelCalibration::identity(-50.0, 50.0);
    imu_cal.bias = [0.1, -0.2, 0.0];
    assert!(bank.configure_channel(
        0,
        fixed_id_from_bytes(b"imu-0").unwrap(),
        MeasurementKind::Imu,
        MeasurementUnit::MetersPerSecondSquared,
        1,
        imu_cal,
    ));
    // Ch1: 20Hz DVL (50_000 us period) with scale calibration
    let mut dvl_cal = ChannelCalibration::identity(-20.0, 20.0);
    dvl_cal.scale = [1.02, 1.0, 1.0];
    assert!(bank.configure_channel(
        1,
        fixed_id_from_bytes(b"dvl-0").unwrap(),
        MeasurementKind::Dvl,
        MeasurementUnit::MetersPerSecond,
        1,
        dvl_cal,
    ));

    // Simulate 100ms at 10ms ticks: IMU every tick, DVL every 5th tick
    for tick in 0..10u64 {
        let t_us = (tick + 1) * 10_000;
        bank.ingest_simulation_sample(0, t_us, [tick as f64, 0.0, 9.81], [0.01; 3], 95).unwrap();
        if tick % 5 == 0 {
            bank.ingest_simulation_sample(1, t_us, [1.5, 0.0, 0.0], [0.05; 3], 90).unwrap();
        }
    }

    let mut out = Vec::new();
    while let Some(m) = bank.poll_measurement() {
        out.push((m.measurement_id, m.local_capture_counter_us, m.values));
    }
    out
}

#[test]
fn hyd_h04_multi_rate_replay_is_identical_and_separates_capture_from_read_time() {
    let run1 = build_multi_rate_replay();
    let run2 = build_multi_rate_replay();
    assert_eq!(run1, run2);
    assert_eq!(run1.len(), 12); // 10 IMU + 2 DVL

    let mut bank = VirtualDeviceBank::new();
    let mut cal = ChannelCalibration::identity(-100.0, 100.0);
    cal.scale = [2.0, 1.0, 1.0];
    cal.bias = [0.5, 0.0, 0.0];
    bank.configure_channel(
        0,
        fixed_id_from_bytes(b"imu-main").unwrap(),
        MeasurementKind::Imu,
        MeasurementUnit::RadiansPerSecond,
        2,
        cal,
    );

    // Negative: before any sample arrives, channel returns Missing (NEVER fake zero!)
    assert_eq!(bank.read_channel(0, 50_000), ChannelReadResult::Missing);

    // Ingest at capture_time=100_000us, read later at read_time=107_500us
    let seq = bank.ingest_simulation_sample(0, 100_000, [3.0, -1.0, 0.0], [0.01; 3], 99).unwrap();
    assert_eq!(seq, 1);

    match bank.read_channel(0, 107_500) {
        ChannelReadResult::Sample(r) => {
            assert_eq!(r.sequence, 1);
            assert_eq!(r.capture_time_us, 100_000);
            assert_eq!(r.read_time_us, 107_500);
            assert_eq!(r.age_us, 7_500);
            assert!((r.calibrated_values[0] - 6.5).abs() < 1e-12); // 3.0 * 2.0 + 0.5
        }
        other => panic!("expected Sample, got {:?}", other),
    }

    // Negative: read_time < capture_time rejected explicitly
    assert_eq!(bank.read_channel(0, 99_999), ChannelReadResult::ClockSkewInvalid);

    // Negative: dropout / NaN / out-of-range faults never turn into zero samples
    bank.set_channel_fault(0, ChannelFault::Dropout);
    assert_eq!(
        bank.ingest_simulation_sample(0, 110_000, [1.0, 0.0, 0.0], [0.01; 3], 90),
        Err(ChannelFault::Dropout)
    );
    assert_eq!(bank.read_channel(0, 120_000), ChannelReadResult::Faulted(ChannelFault::Dropout));

    bank.set_channel_fault(0, ChannelFault::None);
    assert_eq!(
        bank.ingest_simulation_sample(0, 120_000, [f64::NAN, 0.0, 0.0], [0.01; 3], 90),
        Err(ChannelFault::NonFinite)
    );
    assert_eq!(bank.read_channel(0, 125_000), ChannelReadResult::Faulted(ChannelFault::NonFinite));
}
