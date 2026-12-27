//! HYD-H05: Bounded `#![no_std]` 6-DOF local motion target tracker with conditional anti-windup,
//! slew-rate limiting, and mandatory feedback-presence veto.
//! Missing or non-finite feedback on any active axis NEVER collapses to zero; it triggers a local veto.

use crate::motion_target::{MotionTarget, AXIS_ALL_6DOF};
use crate::session_veto::{SessionVetoMachine, VetoFaultReason};

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct AxisPidConfig {
    pub kp: f64,
    pub ki: f64,
    pub kd: f64,
    pub min_output: f64,
    pub max_output: f64,
    pub max_integral: f64,
    pub max_slew_per_sec: f64,
}

impl AxisPidConfig {
    pub const fn disabled() -> Self {
        Self {
            kp: 0.0,
            ki: 0.0,
            kd: 0.0,
            min_output: 0.0,
            max_output: 0.0,
            max_integral: 0.0,
            max_slew_per_sec: 0.0,
        }
    }

    pub fn is_valid(&self) -> bool {
        self.kp.is_finite()
            && self.ki.is_finite()
            && self.kd.is_finite()
            && self.min_output.is_finite()
            && self.max_output.is_finite()
            && self.max_integral.is_finite()
            && self.max_slew_per_sec.is_finite()
            && self.kp >= 0.0
            && self.ki >= 0.0
            && self.kd >= 0.0
            && self.min_output <= self.max_output
            && self.max_integral >= 0.0
            && self.max_slew_per_sec >= 0.0
    }
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct LocalFeedback6Dof {
    pub values: [f64; 6],
    pub valid_axes_mask: u8,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum TrackerVeto {
    InvalidDt,
    InvalidTarget,
    MissingFeedback,
    NonFiniteFeedback,
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct TrackedWrench6Dof {
    pub wrench: [f64; 6],
    pub saturated_axes_mask: u8,
    pub tracking_error: [f64; 6],
}

pub struct LocalTargetTracker {
    configs: [AxisPidConfig; 6],
    integrators: [f64; 6],
    prev_measurement: [f64; 6],
    has_prev: [bool; 6],
    prev_output: [f64; 6],
}

impl LocalTargetTracker {
    pub fn new(configs: [AxisPidConfig; 6]) -> Option<Self> {
        let mut i = 0;
        while i < 6 {
            if !configs[i].is_valid() {
                return None;
            }
            i += 1;
        }
        Some(Self {
            configs,
            integrators: [0.0; 6],
            prev_measurement: [0.0; 6],
            has_prev: [false; 6],
            prev_output: [0.0; 6],
        })
    }

    pub fn reset(&mut self) {
        self.integrators = [0.0; 6];
        self.prev_measurement = [0.0; 6];
        self.has_prev = [false; 6];
        self.prev_output = [0.0; 6];
    }

    pub fn integrators(&self) -> [f64; 6] {
        self.integrators
    }

    /// Executes one deterministic tracking step.
    /// If feedback for ANY commanded axis is missing or non-finite, resets integrators,
    /// trips `VetoFaultReason::MissingFeedback` on `veto`, and returns `Err(TrackerVeto)`.
    pub fn step(
        &mut self,
        target: &MotionTarget,
        feedback: Option<&LocalFeedback6Dof>,
        dt_s: f64,
        veto: &mut SessionVetoMachine,
    ) -> Result<TrackedWrench6Dof, TrackerVeto> {
        if !dt_s.is_finite() || dt_s <= 0.0 || dt_s > 1.0 {
            return Err(TrackerVeto::InvalidDt);
        }
        if !target.is_valid() {
            return Err(TrackerVeto::InvalidTarget);
        }

        let required_axes = target.axes_mask & AXIS_ALL_6DOF;
        let fb = match feedback {
            Some(f) => f,
            None => {
                self.reset();
                veto.trigger_local_veto(VetoFaultReason::MissingFeedback);
                return Err(TrackerVeto::MissingFeedback);
            }
        };

        if (fb.valid_axes_mask & required_axes) != required_axes {
            self.reset();
            veto.trigger_local_veto(VetoFaultReason::MissingFeedback);
            return Err(TrackerVeto::MissingFeedback);
        }

        let mut wrench = [0.0f64; 6];
        let mut tracking_error = [0.0f64; 6];
        let mut saturated_axes_mask = 0u8;

        for axis in 0..6 {
            let bit = 1u8 << axis;
            if (required_axes & bit) == 0 {
                // Inactive axis: hold neutral and clear stale integrator
                self.integrators[axis] = 0.0;
                self.prev_output[axis] = 0.0;
                self.has_prev[axis] = false;
                continue;
            }

            let meas = fb.values[axis];
            if !meas.is_finite() {
                self.reset();
                veto.trigger_local_veto(VetoFaultReason::MissingFeedback);
                return Err(TrackerVeto::NonFiniteFeedback);
            }

            let cfg = self.configs[axis];
            let err = target.values[axis] - meas;
            tracking_error[axis] = err;

            // Derivative-on-measurement avoids derivative kick on setpoint steps/reversals
            let d_term = if self.has_prev[axis] {
                -cfg.kd * ((meas - self.prev_measurement[axis]) / dt_s)
            } else {
                0.0
            };
            self.prev_measurement[axis] = meas;
            self.has_prev[axis] = true;

            let p_term = cfg.kp * err;
            let candidate_i = (self.integrators[axis] + cfg.ki * err * dt_s)
                .clamp(-cfg.max_integral, cfg.max_integral);

            let raw_u = p_term + candidate_i + d_term;
            let is_saturated_high = raw_u > cfg.max_output;
            let is_saturated_low = raw_u < cfg.min_output;

            // Conditional anti-windup: block further wind-up in the saturated direction,
            // while still allowing an oppositely-signed integrator to unwind smoothly during reversals.
            let pushing_high_windup = is_saturated_high && err > 0.0 && self.integrators[axis] >= 0.0;
            let pushing_low_windup = is_saturated_low && err < 0.0 && self.integrators[axis] <= 0.0;
            if pushing_high_windup || pushing_low_windup {
                saturated_axes_mask |= bit;
            } else {
                self.integrators[axis] = candidate_i;
                if is_saturated_high || is_saturated_low {
                    saturated_axes_mask |= bit;
                }
            }

            // Optional slew-rate limit
            let mut out = (p_term + self.integrators[axis] + d_term)
                .clamp(cfg.min_output, cfg.max_output);
            if cfg.max_slew_per_sec > 0.0 {
                let max_delta = cfg.max_slew_per_sec * dt_s;
                let lo = self.prev_output[axis] - max_delta;
                let hi = self.prev_output[axis] + max_delta;
                out = out.clamp(lo, hi);
            }
            self.prev_output[axis] = out;
            wrench[axis] = out;
        }

        Ok(TrackedWrench6Dof {
            wrench,
            saturated_axes_mask,
            tracking_error,
        })
    }
}
