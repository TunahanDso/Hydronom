//! HYD-H06: Constrained 6-DOF thruster allocator (`#![no_std]`, zero heap allocation).
//! Solves bounded least-squares `min 0.5*||B*u - w||^2 + 0.5*lambda*||u||^2` subject to
//! asymmetric per-thruster limits `[min_j, max_j]` (including one-way forward-only and faulted channels).
//! Explicitly reports achieved wrench, residual error, unreachable axes, saturation, reverse clamps, and faults.

use crate::portable::MAX_ACTUATOR_CHANNELS;

/// Pure `#![no_std]` Newton-Raphson square root for non-negative finite f64.
pub fn sqrt_no_std(x: f64) -> f64 {
    if !x.is_finite() || x <= 0.0 {
        return 0.0;
    }
    let mut g = if x > 1.0 { x } else { 1.0 };
    // 24 iterations guarantee full IEEE-754 f64 precision across practical scales.
    let mut i = 0;
    while i < 32 {
        let next = 0.5 * (g + x / g);
        if (next - g).abs() <= 1e-15 * next {
            return next;
        }
        g = next;
        i += 1;
    }
    g
}

type Matrix = [[f64; MAX_ACTUATOR_CHANNELS]; MAX_ACTUATOR_CHANNELS];
type Channels = [f64; MAX_ACTUATOR_CHANNELS];

/// Minimizes `0.5 u'Hu - g'u` with `lo <= u <= hi` for a positive definite `H` by the primal active set method.
/// It ends at the exact optimum after few steps, also when an axis such as the reaction torque of a rotor is hundreds of times
/// weaker than the others. Sweeping channel by channel is too slow there and can leave a yaw moment of the wrong sign.
/// Channels that are not free at the start stay at zero.
fn solve_bounded(count: usize, h: &Matrix, g: &Channels, lo: &Channels, hi: &Channels, usable: [bool; MAX_ACTUATOR_CHANNELS]) -> Channels {
    let mut free = usable;
    let mut u = [0.0f64; MAX_ACTUATOR_CHANNELS]; // Zero is always inside the bounds.
    for _step in 0..8 * MAX_ACTUATOR_CHANNELS {
        let target = solve_free(count, h, g, &u, &free);
        // Go towards the optimum of the free channels up to the first bound.
        let (mut share, mut blocking) = (1.0f64, None);
        for i in 0..count {
            if !free[i] {
                continue;
            }
            let change = target[i] - u[i];
            let bound = if target[i] > hi[i] { hi[i] } else if target[i] < lo[i] { lo[i] } else { continue };
            let reach = (bound - u[i]) / change;
            if reach < share || blocking.is_none() {
                share = reach.clamp(0.0, share);
                blocking = Some((i, bound));
            }
        }
        for i in 0..count {
            if free[i] {
                u[i] += share * (target[i] - u[i]);
            }
        }
        if let Some((i, bound)) = blocking {
            u[i] = bound;
            free[i] = false;
            continue;
        }
        // Release the bound channel that would improve the result most. None: this is the optimum.
        let (mut worst, mut release) = (1e-9f64, None);
        for i in 0..count {
            if free[i] || !usable[i] || lo[i] >= hi[i] {
                continue;
            }
            let mut slope = -g[i];
            for j in 0..count {
                slope += h[i][j] * u[j];
            }
            let gain = if u[i] <= lo[i] { -slope } else { slope };
            if gain > worst {
                worst = gain;
                release = Some(i);
            }
        }
        match release {
            Some(i) => free[i] = true,
            None => break,
        }
    }
    u
}

/// Cholesky solution of the free channels with the others held at `u`.
fn solve_free(count: usize, h: &Matrix, g: &Channels, u: &Channels, free: &[bool; MAX_ACTUATOR_CHANNELS]) -> Channels {
    let mut l = [[0.0f64; MAX_ACTUATOR_CHANNELS]; MAX_ACTUATOR_CHANNELS];
    let mut x = *u;
    for i in (0..count).filter(|&i| free[i]) {
        let mut rhs = g[i];
        for j in (0..count).filter(|&j| !free[j]) {
            rhs -= h[i][j] * u[j];
        }
        for j in (0..i).filter(|&j| free[j]) {
            let mut sum = h[i][j];
            for k in (0..j).filter(|&k| free[k]) {
                sum -= l[i][k] * l[j][k];
            }
            l[i][j] = sum / l[j][j];
            rhs -= l[i][j] * x[j];
        }
        let mut pivot = h[i][i];
        for k in (0..i).filter(|&k| free[k]) {
            pivot -= l[i][k] * l[i][k];
        }
        l[i][i] = sqrt_no_std(pivot.max(1e-12));
        x[i] = rhs / l[i][i];
    }
    for i in (0..count).rev().filter(|&i| free[i]) {
        for j in (i + 1..count).filter(|&j| free[j]) {
            x[i] -= l[j][i] * x[j];
        }
        x[i] /= l[i][i];
    }
    x
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct ThrusterSpec {
    pub position_m: [f64; 3],
    pub direction: [f64; 3],
    pub max_forward_n: f64,
    pub max_reverse_n: f64,
    pub supports_reverse: bool,
    pub healthy: bool,
    /// Moment about the thrust axis per Newton (Nm/N) from the spin of the rotor. Its sign is the spin direction, 0 means not modelled.
    pub reaction_torque_nm_per_n: f64,
}

impl ThrusterSpec {
    pub fn validated_normalized(mut self) -> Option<Self> {
        for i in 0..3 {
            if !self.position_m[i].is_finite() || !self.direction[i].is_finite() {
                return None;
            }
        }
        if !self.max_forward_n.is_finite()
            || !self.max_reverse_n.is_finite()
            || !self.reaction_torque_nm_per_n.is_finite()
            || self.max_forward_n < 0.0
            || self.max_reverse_n < 0.0
        {
            return None;
        }
        let norm_sq = self.direction[0] * self.direction[0]
            + self.direction[1] * self.direction[1]
            + self.direction[2] * self.direction[2];
        if norm_sq < 1e-12 {
            return None;
        }
        let norm = sqrt_no_std(norm_sq);
        self.direction[0] /= norm;
        self.direction[1] /= norm;
        self.direction[2] /= norm;
        if !self.supports_reverse {
            self.max_reverse_n = 0.0;
        }
        Some(self)
    }

    pub const fn min_thrust_n(&self) -> f64 {
        if !self.healthy || !self.supports_reverse {
            0.0
        } else {
            -self.max_reverse_n
        }
    }

    pub const fn max_thrust_n(&self) -> f64 {
        if !self.healthy {
            0.0
        } else {
            self.max_forward_n
        }
    }

    /// Computes this thruster's 6-DOF effectiveness column `[fx, fy, fz, tx, ty, tz]` per Newton.
    pub fn effectiveness_column(&self) -> [f64; 6] {
        if !self.healthy {
            return [0.0; 6];
        }
        let r = self.position_m;
        let d = self.direction;
        let q = self.reaction_torque_nm_per_n;
        // Torque = r x d + q d
        let tx = r[1] * d[2] - r[2] * d[1] + q * d[0];
        let ty = r[2] * d[0] - r[0] * d[2] + q * d[1];
        let tz = r[0] * d[1] - r[1] * d[0] + q * d[2];
        [d[0], d[1], d[2], tx, ty, tz]
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum AllocationError {
    InvalidChannelCount,
    InvalidThrusterSpec,
    NonFiniteDesiredWrench,
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct AllocationReport {
    pub channel_count: u8,
    pub healthy_count: u8,
    pub thrusts_n: [f64; MAX_ACTUATOR_CHANNELS],
    pub desired_wrench: [f64; 6],
    pub achieved_wrench: [f64; 6],
    pub residual_wrench: [f64; 6],
    pub residual_l2_norm: f64,
    pub saturated_channels_mask: u8,
    pub reverse_clamped_channels_mask: u8,
    pub faulted_channels_mask: u8,
    pub unreachable_axes_mask: u8,
}

pub struct ConstrainedAllocator {
    count: usize,
    thrusters: [ThrusterSpec; MAX_ACTUATOR_CHANNELS],
    axis_weights: [f64; 6],
    regularization: f64,
    /// Thrust that each channel gives for each Newton of its order, 0..1. 1 is a drive that does what it is told.
    share: [f64; MAX_ACTUATOR_CHANNELS],
    /// Set once shares are reported. From then on a turn comes before thrust ahead when the drives cannot give both.
    prefers_moment: bool,
}

const DUMMY_THRUSTER: ThrusterSpec = ThrusterSpec {
    position_m: [0.0; 3],
    direction: [1.0, 0.0, 0.0],
    max_forward_n: 0.0,
    max_reverse_n: 0.0,
    supports_reverse: false,
    healthy: false,
    reaction_torque_nm_per_n: 0.0,
};

impl ConstrainedAllocator {
    pub fn new(specs: &[ThrusterSpec]) -> Result<Self, AllocationError> {
        if specs.is_empty() || specs.len() > MAX_ACTUATOR_CHANNELS {
            return Err(AllocationError::InvalidChannelCount);
        }
        let mut arr = [DUMMY_THRUSTER; MAX_ACTUATOR_CHANNELS];
        for (i, s) in specs.iter().enumerate() {
            arr[i] = s
                .validated_normalized()
                .ok_or(AllocationError::InvalidThrusterSpec)?;
        }
        Ok(Self {
            count: specs.len(),
            thrusters: arr,
            axis_weights: [1.0; 6],
            regularization: 1e-7,
            share: [1.0; MAX_ACTUATOR_CHANNELS],
            prefers_moment: false,
        })
    }

    /// Sets what is left of the thrust of a channel. A channel that gives nothing is better reported as failed.
    pub fn set_thruster_share(&mut self, index: usize, share: f64) -> bool {
        if index >= self.count || !share.is_finite() || !(0.0..=1.0).contains(&share) {
            return false;
        }
        self.share[index] = share;
        self.prefers_moment = (0..self.count).any(|i| self.share[i] < 1.0);
        true
    }

    pub fn thruster_share(&self, index: usize) -> Option<f64> {
        (index < self.count).then(|| self.share[index])
    }

    /// One Newton metre is little beside one Newton for a short lever, so with equal weights a weak hull gives up its turn first and then cannot
    /// steer. With reduced drives each moment axis counts four times as much as the thrust that makes it.
    fn weights(&self, b: &[[f64; MAX_ACTUATOR_CHANNELS]; 6]) -> [f64; 6] {
        let mut weights = self.axis_weights;
        if self.prefers_moment {
            for k in 3..6 {
                let arm = (0..self.count).fold(0.0f64, |most, j| most.max(b[k][j].abs()));
                // Drives that sit below the centre of mass all pitch the hull the same way when they push. That is no steering, and counted as
                // such it would hold back the thrust ahead.
                let both_ways = (0..self.count).any(|j| b[k][j] > 1e-6) && (0..self.count).any(|j| b[k][j] < -1e-6);
                if arm > 1e-6 && both_ways {
                    weights[k] = (4.0 / (arm * arm)).clamp(1.0, 400.0);
                }
            }
        }
        weights
    }

    pub fn set_thruster_health(&mut self, index: usize, healthy: bool) -> bool {
        if index >= self.count {
            return false;
        }
        self.thrusters[index].healthy = healthy;
        true
    }

    /// Bit i is set when channel i works.
    pub fn healthy_channels_mask(&self) -> u8 {
        let mut mask = 0u8;
        for i in 0..self.count {
            if self.thrusters[i].healthy {
                mask |= 1 << i;
            }
        }
        mask
    }

    pub fn thruster_count(&self) -> usize {
        self.count
    }

    pub fn thruster(&self, index: usize) -> Option<ThrusterSpec> {
        if index < self.count {
            Some(self.thrusters[index])
        } else {
            None
        }
    }

    /// Independently sums 6-DOF body wrench from individual thruster commands & geometry.
    pub fn compute_resultant_wrench(&self, thrusts_n: &[f64; MAX_ACTUATOR_CHANNELS]) -> [f64; 6] {
        let mut wrench = [0.0f64; 6];
        for j in 0..self.count {
            if !self.thrusters[j].healthy {
                continue;
            }
            let col = self.thrusters[j].effectiveness_column();
            let t = thrusts_n[j] * self.share[j];
            for k in 0..6 {
                wrench[k] += col[k] * t;
            }
        }
        wrench
    }

    /// Allocates a 6-DOF desired body wrench `[fx, fy, fz, tx, ty, tz]` under strict actuator bounds.
    pub fn allocate(&self, desired_wrench: [f64; 6]) -> Result<AllocationReport, AllocationError> {
        for k in 0..6 {
            if !desired_wrench[k].is_finite() {
                return Err(AllocationError::NonFiniteDesiredWrench);
            }
        }

        let mut b = [[0.0f64; MAX_ACTUATOR_CHANNELS]; 6];
        let mut lo = [0.0f64; MAX_ACTUATOR_CHANNELS];
        let mut hi = [0.0f64; MAX_ACTUATOR_CHANNELS];
        let mut faulted_mask = 0u8;
        let mut healthy_count = 0u8;

        for j in 0..self.count {
            let t = self.thrusters[j];
            if t.healthy {
                healthy_count += 1;
                let col = t.effectiveness_column();
                for k in 0..6 {
                    b[k][j] = col[k] * self.share[j];
                }
                lo[j] = t.min_thrust_n();
                hi[j] = t.max_thrust_n();
            } else {
                faulted_mask |= 1u8 << j;
            }
        }

        // Determine unreachable axes: axis has non-trivial demand but no healthy thruster can push in that direction
        let mut unreachable_axes_mask = 0u8;
        for k in 0..6 {
            let d = desired_wrench[k];
            if d.abs() <= 1e-9 {
                continue;
            }
            let mut can_push = false;
            for j in 0..self.count {
                let eff = b[k][j];
                if eff.abs() <= 1e-9 {
                    continue;
                }
                let max_contrib = (eff * hi[j]).max(eff * lo[j]);
                let min_contrib = (eff * hi[j]).min(eff * lo[j]);
                if (d > 0.0 && max_contrib > 1e-9) || (d < 0.0 && min_contrib < -1e-9) {
                    can_push = true;
                    break;
                }
            }
            if !can_push {
                unreachable_axes_mask |= 1u8 << k;
            }
        }

        let weights = self.weights(&b);
        // Build normal equations H = B^T W B + lambda * I and g = B^T W w_des
        let mut h = [[0.0f64; MAX_ACTUATOR_CHANNELS]; MAX_ACTUATOR_CHANNELS];
        let mut g = [0.0f64; MAX_ACTUATOR_CHANNELS];
        for i in 0..self.count {
            for j in 0..self.count {
                let mut sum = 0.0;
                for k in 0..6 {
                    sum += weights[k] * b[k][i] * b[k][j];
                }
                if i == j {
                    sum += self.regularization;
                }
                h[i][j] = sum;
            }
            let mut rhs = 0.0;
            for k in 0..6 {
                rhs += weights[k] * b[k][i] * desired_wrench[k];
            }
            g[i] = rhs;
        }

        let mut free = [false; MAX_ACTUATOR_CHANNELS];
        for i in 0..self.count {
            free[i] = self.thrusters[i].healthy;
        }
        let mut u = solve_bounded(self.count, &h, &g, &lo, &hi, free);
        let mut reverse_clamped_mask = 0u8;

        // Final diagnostic pass for exact reverse clamp & saturation masks
        let mut saturated_mask = 0u8;
        for i in 0..self.count {
            if !self.thrusters[i].healthy {
                continue;
            }
            let mut off_diag = 0.0;
            for j in 0..self.count {
                if j != i {
                    off_diag += h[i][j] * u[j];
                }
            }
            let raw = (g[i] - off_diag) / h[i][i];
            if !self.thrusters[i].supports_reverse && raw < -1e-6 {
                reverse_clamped_mask |= 1u8 << i;
            }
            if (hi[i] > 0.0 && (u[i] >= hi[i] - 1e-7 && raw > hi[i] + 1e-6))
                || (lo[i] < 0.0 && (u[i] <= lo[i] + 1e-7 && raw < lo[i] - 1e-6))
                || (!self.thrusters[i].supports_reverse && raw < -1e-6)
            {
                saturated_mask |= 1u8 << i;
            }
            // Hard clamp guarantee: zero bound violation ever
            u[i] = u[i].clamp(lo[i], hi[i]);
        }

        let achieved_wrench = self.compute_resultant_wrench(&u);
        let mut residual_wrench = [0.0f64; 6];
        let mut res_sq = 0.0;
        for k in 0..6 {
            residual_wrench[k] = desired_wrench[k] - achieved_wrench[k];
            res_sq += residual_wrench[k] * residual_wrench[k];
        }

        Ok(AllocationReport {
            channel_count: self.count as u8,
            healthy_count,
            thrusts_n: u,
            desired_wrench,
            achieved_wrench,
            residual_wrench,
            residual_l2_norm: sqrt_no_std(res_sq),
            saturated_channels_mask: saturated_mask,
            reverse_clamped_channels_mask: reverse_clamped_mask,
            faulted_channels_mask: faulted_mask,
            unreachable_axes_mask,
        })
    }
}
