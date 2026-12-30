#![forbid(unsafe_code)]
//! HYD-H08: Standalone HydRust Host process speaking real binary HydroLink HR/2 frames over stdio.
//!
//! All safety state transitions, constrained allocation, and final output guarding execute inside
//! the portable `#![no_std]` `hydrust-core` crate. This host process provides ONLY OS stdio framing,
//! CLI profile configuration, monotonic timing instrumentation, and visible lifecycle exit codes.

use std::env;
use std::io::{self, Read, Write};
use std::process::ExitCode;
use std::time::Instant;

use hydrust_core::allocator::{ConstrainedAllocator, ThrusterSpec};
use hydrust_core::handshake::{
    encode_hr2_frame, fixed_id_from_bytes, Hr2Frame, Hr2Kind, SessionHello, FIXED_ID_LEN,
    HR2_MAX_FRAME, HR2_MAX_PAYLOAD,
};
use hydrust_core::motion_target::{MotionTarget, MotionTargetSemantic};
use hydrust_core::output_guard::FinalOutputGuard;
use hydrust_core::portable::{
    ActuationSink, BoundedActuationFrame, ExecutionOutputDomain, ExecutorIdentity, SinkError,
    MAX_ACTUATOR_CHANNELS,
};
use hydrust_core::session_veto::{ExecutorState, SessionVetoMachine};
use hydrust_core::transport::BoundedStreamFramer;

pub const HOST_ACK_PAYLOAD_LEN: usize = 136;
const WRITER_TOKEN: u64 = 0x4859_4452_5553_5401;

struct HostConfig {
    vehicle_id: [u8; FIXED_ID_LEN],
    executor_id: [u8; FIXED_ID_LEN],
    profile_digest: [u8; 32],
    thrusters: Vec<ThrusterSpec>,
    local_virtual_arm: bool,
    step_budget_us: u64,
}

struct LatestFrameSink {
    last: Option<BoundedActuationFrame>,
}

impl ActuationSink for LatestFrameSink {
    fn apply(&mut self, frame: &BoundedActuationFrame) -> Result<(), SinkError> {
        if !frame.is_valid() {
            return Err(SinkError::InvalidFrame);
        }
        self.last = Some(*frame);
        Ok(())
    }
}

fn parse_hex32(hex: &str) -> Result<[u8; 32], String> {
    if hex.len() != 64 {
        return Err(format!("profile digest must be 64 hex chars, got {}", hex.len()));
    }
    let mut out = [0u8; 32];
    for i in 0..32 {
        out[i] = u8::from_str_radix(&hex[i * 2..i * 2 + 2], 16)
            .map_err(|_| "invalid hex in profile digest".to_string())?;
    }
    Ok(out)
}

fn parse_thrusters(spec_str: &str) -> Result<Vec<ThrusterSpec>, String> {
    let mut out = Vec::new();
    for entry in spec_str.split(';').filter(|s| !s.trim().is_empty()) {
        let parts: Vec<&str> = entry.split(',').collect();
        // The optional tenth field is the reaction torque in Nm/N. Callers that do not model it send nine.
        if parts.len() != 9 && parts.len() != 10 {
            return Err(format!("thruster entry must have 9 or 10 comma-separated fields, got {}", parts.len()));
        }
        let p = |idx: usize| -> Result<f64, String> {
            parts[idx].trim().parse::<f64>().map_err(|e| format!("bad float field {}: {}", idx, e))
        };
        let rev = match parts[8].trim() {
            "1" | "true" | "True" => true,
            "0" | "false" | "False" => false,
            other => return Err(format!("invalid supports_reverse bool: {}", other)),
        };
        out.push(ThrusterSpec {
            position_m: [p(0)?, p(1)?, p(2)?],
            direction: [p(3)?, p(4)?, p(5)?],
            max_forward_n: p(6)?,
            max_reverse_n: p(7)?,
            supports_reverse: rev,
            healthy: true,
            reaction_torque_nm_per_n: if parts.len() == 10 { p(9)? } else { 0.0 },
        });
    }
    if out.is_empty() || out.len() > MAX_ACTUATOR_CHANNELS {
        return Err(format!("thruster count must be 1..={}", MAX_ACTUATOR_CHANNELS));
    }
    Ok(out)
}

fn parse_args() -> Result<HostConfig, String> {
    let mut vehicle_str = "hydronom-usv".to_string();
    let mut executor_str = "hydrust-host-01".to_string();
    let mut digest = [0x11u8; 32];
    let mut thrusters = vec![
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
    let mut local_virtual_arm = false;
    let mut step_budget_us = 2_000u64;

    let args: Vec<String> = env::args().skip(1).collect();
    let mut i = 0;
    while i < args.len() {
        match args[i].as_str() {
            "--vehicle-id" => {
                i += 1;
                vehicle_str = args.get(i).ok_or("--vehicle-id requires value")?.clone();
            }
            "--executor-id" => {
                i += 1;
                executor_str = args.get(i).ok_or("--executor-id requires value")?.clone();
            }
            "--profile-digest" => {
                i += 1;
                let h = args.get(i).ok_or("--profile-digest requires 64-char hex")?;
                digest = parse_hex32(h)?;
            }
            "--thrusters" => {
                i += 1;
                let s = args.get(i).ok_or("--thrusters requires spec string")?;
                thrusters = parse_thrusters(s)?;
            }
            "--local-arm" => {
                local_virtual_arm = true;
            }
            "--step-budget-us" => {
                i += 1;
                let v = args.get(i).ok_or("--step-budget-us requires integer")?;
                step_budget_us = v.parse::<u64>().map_err(|e| format!("bad step-budget-us: {}", e))?;
            }
            other => return Err(format!("unknown argument: {}", other)),
        }
        i += 1;
    }

    let vehicle_id = fixed_id_from_bytes(vehicle_str.as_bytes())
        .ok_or("invalid vehicle_id (must be 1..=16 ASCII bytes)")?;
    let executor_id = fixed_id_from_bytes(executor_str.as_bytes())
        .ok_or("invalid executor_id (must be 1..=16 ASCII bytes)")?;

    Ok(HostConfig {
        vehicle_id,
        executor_id,
        profile_digest: digest,
        thrusters,
        local_virtual_arm,
        step_budget_us,
    })
}

fn state_code(s: ExecutorState) -> u8 {
    match s {
        ExecutorState::Init => 0,
        ExecutorState::Observe => 1,
        ExecutorState::Ready => 2,
        ExecutorState::Active => 3,
        ExecutorState::Degraded(_) => 4,
        ExecutorState::FaultLatched(_) => 5,
    }
}

fn write_hr2(stdout: &mut io::StdoutLock<'_>, kind: Hr2Kind, seq: u32, payload: &[u8]) -> io::Result<()> {
    let mut out = [0u8; HR2_MAX_FRAME];
    let n = encode_hr2_frame(Hr2Frame { kind, sequence: seq, payload }, &mut out)
        .map_err(|_| io::Error::new(io::ErrorKind::InvalidData, "hr2 encode failed"))?;
    stdout.write_all(&out[..n])?;
    stdout.flush()
}

fn main() -> ExitCode {
    let cfg = match parse_args() {
        Ok(c) => c,
        Err(e) => {
            eprintln!("[hydrust-host] config error: {}", e);
            return ExitCode::from(2);
        }
    };

    let mut allocator = match ConstrainedAllocator::new(&cfg.thrusters) {
        Ok(a) => a,
        Err(e) => {
            eprintln!("[hydrust-host] allocator init error: {:?}", e);
            return ExitCode::from(3);
        }
    };

    let ch_count = allocator.thruster_count() as u8;
    let mut min_lim = [0.0f64; MAX_ACTUATOR_CHANNELS];
    let mut max_lim = [0.0f64; MAX_ACTUATOR_CHANNELS];
    for i in 0..allocator.thruster_count() {
        let t = allocator.thruster(i).unwrap();
        min_lim[i] = t.min_thrust_n();
        max_lim[i] = t.max_thrust_n();
    }

    let mut guard = match FinalOutputGuard::new(
        WRITER_TOKEN,
        ch_count,
        min_lim,
        max_lim,
        ExecutionOutputDomain::VirtualSimulation,
    ) {
        Ok(g) => g,
        Err(e) => {
            eprintln!("[hydrust-host] output guard init error: {:?}", e);
            return ExitCode::from(4);
        }
    };

    let mut veto = SessionVetoMachine::new();
    let mut sink = LatestFrameSink { last: None };
    let mut framer: BoundedStreamFramer<2048> = BoundedStreamFramer::new(HR2_MAX_PAYLOAD).unwrap();
    let start_instant = Instant::now();
    let mut tx_seq: u32 = 0;
    let mut bound_session: Option<(u64, u64)> = None;
    let mut budget_overruns: u64 = 0;

    let stdin = io::stdin();
    let stdout = io::stdout();
    let mut in_lock = stdin.lock();
    let mut out_lock = stdout.lock();
    let mut read_buf = [0u8; 512];

    eprintln!(
        "[hydrust-host] ready channels={} local_arm={} step_budget_us={}",
        ch_count, cfg.local_virtual_arm, cfg.step_budget_us
    );

    loop {
        match in_lock.read(&mut read_buf) {
            Ok(0) => {
                // Clean EOF -> neutralize on shutdown and exit 0
                let now_us = start_instant.elapsed().as_micros() as u64;
                let _ = guard.shutdown(WRITER_TOKEN, now_us, &mut sink);
                eprintln!(
                    "[hydrust-host] clean shutdown frames={} overruns={}",
                    framer.completed_frames, budget_overruns
                );
                return ExitCode::SUCCESS;
            }
            Ok(n) => {
                let mut io_err: Option<io::Error> = None;
                framer.feed(&read_buf[..n], |kind, _rx_seq, payload| {
                    if io_err.is_some() {
                        return;
                    }
                    let step_start = Instant::now();
                    let now_us = start_instant.elapsed().as_micros() as u64;

                    match kind {
                        Hr2Kind::SessionHello => {
                            let mut ack = [0u8; 16];
                            match SessionHello::decode_payload(payload) {
                                Ok(hello) => {
                                    let identity_ok = hello.vehicle_id == cfg.vehicle_id
                                        && hello.profile_digest == cfg.profile_digest;
                                    if !identity_ok {
                                        ack[0] = 1; // RejectedVehicleOrDigestMismatch
                                        ack[1] = state_code(veto.state());
                                        ack[2] = ch_count;
                                    } else {
                                        let id = ExecutorIdentity {
                                            vehicle_id: cfg.vehicle_id,
                                            executor_id: cfg.executor_id,
                                            profile_digest: cfg.profile_digest,
                                        };
                                        if veto.on_session_bound(hello.session_id, hello.session_epoch, id).is_ok() {
                                            bound_session = Some((hello.session_id, hello.session_epoch));
                                            if cfg.local_virtual_arm {
                                                let _ = veto.on_local_interlock_verified();
                                                let _ = veto.on_local_arm_enable();
                                            }
                                            ack[0] = 0; // Accepted
                                        } else {
                                            ack[0] = 2; // FaultLatched
                                        }
                                        ack[1] = state_code(veto.state());
                                        ack[2] = ch_count;
                                        ack[3] = ExecutionOutputDomain::VirtualSimulation as u8;
                                        ack[4..12].copy_from_slice(&hello.session_id.to_le_bytes());
                                    }
                                }
                                Err(_) => {
                                    ack[0] = 9; // InvalidPayload
                                    ack[1] = state_code(veto.state());
                                    ack[2] = ch_count;
                                }
                            }
                            tx_seq = tx_seq.wrapping_add(1);
                            if let Err(e) = write_hr2(&mut out_lock, Hr2Kind::SessionAck, tx_seq, &ack) {
                                io_err = Some(e);
                            }
                        }
                        Hr2Kind::MotionTarget => {
                            let mut ack = [0u8; HOST_ACK_PAYLOAD_LEN];
                            match MotionTarget::decode_payload(payload) {
                                Ok(mt) => {
                                    ack[0..8].copy_from_slice(&mt.command_id.to_le_bytes());
                                    let session_matches = bound_session == Some((mt.session_id, mt.session_epoch));
                                    let desired_wrench = match mt.semantic {
                                        MotionTargetSemantic::BodyWrench => mt.values,
                                        MotionTargetSemantic::NeutralStop => [0.0; 6],
                                        _ => mt.values,
                                    };

                                    let alloc_res = allocator.allocate(desired_wrench);
                                    if let Ok(rep) = alloc_res {
                                        let lease_fresh = session_matches
                                            && mt.semantic != MotionTargetSemantic::NeutralStop
                                            && veto.accept_target(mt.session_id, mt.session_epoch, mt.command_id).is_ok();
                                        if let Ok(audit) = guard.apply_allocated(
                                            WRITER_TOKEN,
                                            mt.command_id,
                                            now_us,
                                            lease_fresh,
                                            &veto,
                                            &rep,
                                            &mut sink,
                                        ) {
                                            let applied_wrench = allocator
                                                .compute_resultant_wrench(&audit.applied_frame.thrust_newtons);
                                            ack[8] = state_code(veto.state());
                                            ack[9] = if audit.applied_frame.safe_neutral { 1 } else { 0 };
                                            ack[10] = ch_count;
                                            ack[11] = audit.applied_frame.domain as u8;
                                            ack[12] = rep.saturated_channels_mask;
                                            ack[13] = rep.reverse_clamped_channels_mask;
                                            ack[14] = rep.unreachable_axes_mask;
                                            ack[15] = allocator.healthy_channels_mask();
                                            for k in 0..6 {
                                                let off = 16 + k * 8;
                                                ack[off..off + 8].copy_from_slice(&applied_wrench[k].to_le_bytes());
                                            }
                                            for c in 0..MAX_ACTUATOR_CHANNELS {
                                                let off = 64 + c * 8;
                                                ack[off..off + 8]
                                                    .copy_from_slice(&audit.applied_frame.thrust_newtons[c].to_le_bytes());
                                            }
                                        } else {
                                            ack[8] = state_code(veto.state());
                                            ack[9] = 1;
                                            ack[10] = ch_count;
                                            ack[11] = ExecutionOutputDomain::VirtualSimulation as u8;
                                        }
                                    } else {
                                        ack[8] = state_code(veto.state());
                                        ack[9] = 1;
                                        ack[10] = ch_count;
                                        ack[11] = ExecutionOutputDomain::VirtualSimulation as u8;
                                    }
                                }
                                Err(_) => {
                                    ack[8] = state_code(veto.state());
                                    ack[9] = 1;
                                    ack[10] = ch_count;
                                    ack[11] = ExecutionOutputDomain::VirtualSimulation as u8;
                                }
                            }

                            let elapsed_ns = step_start.elapsed().as_nanos() as u64;
                            if elapsed_ns / 1_000 > cfg.step_budget_us {
                                budget_overruns = budget_overruns.saturating_add(1);
                            }
                            ack[128..136].copy_from_slice(&elapsed_ns.to_le_bytes());

                            tx_seq = tx_seq.wrapping_add(1);
                            if let Err(e) = write_hr2(&mut out_lock, Hr2Kind::MotionTargetAck, tx_seq, &ack) {
                                io_err = Some(e);
                            }
                        }
                        Hr2Kind::ActuatorHealth => {
                            // Feedback of the virtual drives. The next acknowledgement carries the mask in use, so no reply is needed.
                            // A report that does not fit the bound channels is dropped: the sender sees the old mask and fails closed.
                            // Bytes after the mask, one for each channel, give the share of its thrust that is left in 255ths. Older senders leave them out.
                            let count = allocator.thruster_count();
                            let shares = payload.len() == 2 + count;
                            if bound_session.is_some() && (payload.len() == 2 || shares) && payload[0] == ch_count {
                                for i in 0..count {
                                    allocator.set_thruster_health(i, payload[1] & (1 << i) != 0);
                                    allocator.set_thruster_share(i, if shares { payload[2 + i] as f64 / 255.0 } else { 1.0 });
                                }
                            }
                        }
                        _ => {}
                    }
                });
                if let Some(e) = io_err {
                    eprintln!("[hydrust-host] stdout write error: {}", e);
                    return ExitCode::from(5);
                }
            }
            Err(e) => {
                eprintln!("[hydrust-host] stdin read error: {}", e);
                return ExitCode::from(6);
            }
        }
    }
}
