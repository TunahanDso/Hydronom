//! HYD-H09: Deterministic time & resource budget monitor (`#![no_std]`, zero heap allocation).
//! Tracks per-step execution time histograms, deadline overruns, slow-consumer backpressure drops,
//! and static memory upper bounds. Triggers local degradation/veto on budget violations and
//! forbids presenting host p99 timings as target embedded worst-case execution time (WCET).

use crate::session_veto::{DegradationReason, SessionVetoMachine, VetoFaultReason};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum TimingProvenance {
    HostSimulationProfile = 1,
    TargetHardwareInstrumented = 2,
}

impl TimingProvenance {
    pub const fn is_target_hardware_wcet(self) -> bool {
        matches!(self, Self::TargetHardwareInstrumented)
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum BudgetError {
    InvalidConfig,
    StaticMemoryCeilingExceeded,
    HostP99CannotClaimTargetWcet,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct StepBudgetConfig {
    pub max_step_us: u64,
    pub max_consecutive_overruns: u32,
    pub max_slow_consumer_drops_before_degrade: u64,
    pub static_memory_ceiling_bytes: usize,
    pub provenance: TimingProvenance,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct BudgetSnapshot {
    pub total_steps: u64,
    pub overrun_count: u64,
    pub consecutive_overruns: u32,
    pub slow_consumer_drops: u64,
    pub max_observed_step_us: u64,
    /// Fixed latency buckets: `[<100us, 100..500us, 500..1000us, 1000..2000us, >=2000us]`.
    pub histogram_buckets: [u64; 5],
    pub provenance: TimingProvenance,
    pub is_target_hardware_wcet: bool,
}

pub struct ResourceBudgetMonitor {
    config: StepBudgetConfig,
    total_steps: u64,
    overrun_count: u64,
    consecutive_overruns: u32,
    slow_consumer_drops: u64,
    max_observed_step_us: u64,
    histogram_buckets: [u64; 5],
}

impl ResourceBudgetMonitor {
    pub const fn new(config: StepBudgetConfig) -> Result<Self, BudgetError> {
        if config.max_step_us == 0
            || config.max_consecutive_overruns == 0
            || config.static_memory_ceiling_bytes == 0
        {
            return Err(BudgetError::InvalidConfig);
        }
        Ok(Self {
            config,
            total_steps: 0,
            overrun_count: 0,
            consecutive_overruns: 0,
            slow_consumer_drops: 0,
            max_observed_step_us: 0,
            histogram_buckets: [0; 5],
        })
    }

    pub const fn check_static_footprint(&self, actual_bytes: usize) -> Result<(), BudgetError> {
        if actual_bytes > self.config.static_memory_ceiling_bytes {
            Err(BudgetError::StaticMemoryCeilingExceeded)
        } else {
            Ok(())
        }
    }

    /// Rejects any attempt to label host profiling p99 results as target embedded hardware WCET.
    pub const fn validate_wcet_claim(&self, claim_as_target_wcet: bool) -> Result<(), BudgetError> {
        if claim_as_target_wcet && !self.config.provenance.is_target_hardware_wcet() {
            Err(BudgetError::HostP99CannotClaimTargetWcet)
        } else {
            Ok(())
        }
    }

    /// Records one step's elapsed duration in microseconds and triggers local veto on budget breach.
    pub fn record_step(&mut self, elapsed_us: u64, veto: &mut SessionVetoMachine) {
        self.total_steps = self.total_steps.saturating_add(1);
        if elapsed_us > self.max_observed_step_us {
            self.max_observed_step_us = elapsed_us;
        }
        let bucket = if elapsed_us < 100 {
            0
        } else if elapsed_us < 500 {
            1
        } else if elapsed_us < 1_000 {
            2
        } else if elapsed_us < 2_000 {
            3
        } else {
            4
        };
        self.histogram_buckets[bucket] = self.histogram_buckets[bucket].saturating_add(1);

        if elapsed_us > self.config.max_step_us {
            self.overrun_count = self.overrun_count.saturating_add(1);
            self.consecutive_overruns = self.consecutive_overruns.saturating_add(1);
            if self.consecutive_overruns >= self.config.max_consecutive_overruns {
                veto.trigger_local_veto(VetoFaultReason::TimeBudgetOverrun);
            }
        } else {
            self.consecutive_overruns = 0;
        }
    }

    /// Records slow-consumer backpressure/queue drop and triggers local degradation policy.
    pub fn record_slow_consumer_drop(&mut self, drops: u64, veto: &mut SessionVetoMachine) {
        self.slow_consumer_drops = self.slow_consumer_drops.saturating_add(drops);
        if self.slow_consumer_drops >= self.config.max_slow_consumer_drops_before_degrade {
            veto.on_degrade(DegradationReason::SlowConsumerBackpressure);
        }
    }

    pub const fn snapshot(&self) -> BudgetSnapshot {
        BudgetSnapshot {
            total_steps: self.total_steps,
            overrun_count: self.overrun_count,
            consecutive_overruns: self.consecutive_overruns,
            slow_consumer_drops: self.slow_consumer_drops,
            max_observed_step_us: self.max_observed_step_us,
            histogram_buckets: self.histogram_buckets,
            provenance: self.config.provenance,
            is_target_hardware_wcet: self.config.provenance.is_target_hardware_wcet(),
        }
    }
}
