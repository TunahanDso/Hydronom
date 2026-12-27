//! HYD-L05: Independent clock mapping, uncertainty budget, regression latch, and epoch/sequence ordering (`no_std`).
//! Mirrors `Hydronom.Contracts.HydroLinkClockMapperV2` and `HydroLinkEpochSequenceGuardV2`.

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum ClockMappingStatus {
    Valid = 0,
    Uncalibrated = 1,
    UncertaintyExceeded = 2,
    ClockRegressionDetected = 3,
    DriftBudgetExceeded = 4,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum SequenceOrderingStatus {
    Accepted = 0,
    AcceptedNewEpoch = 1,
    RejectedDuplicate = 2,
    RejectedReorderedOrStale = 3,
    RejectedEpochRegressed = 4,
    RejectedEpochAdvanceRequired = 5,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct ClockMappingResult {
    pub status: ClockMappingStatus,
    pub is_usable: bool,
    pub mapped_host_time_us: i64,
    pub uncertainty_us: u64,
    pub effective_age_us: u64,
}

pub struct ClockMapper {
    max_uncertainty_budget_us: u64,
    max_drift_ppm: u32,
    calibrated: bool,
    offset_host_minus_peer_us: i64,
    calibration_uncertainty_us: u64,
    last_calibration_host_us: u64,
    last_observed_host_us: Option<u64>,
    last_observed_peer_us: Option<u64>,
    regression_latched: bool,
}

impl ClockMapper {
    pub const fn new(max_uncertainty_budget_us: u64, max_drift_ppm: u32) -> Option<Self> {
        if max_uncertainty_budget_us == 0 {
            return None;
        }
        Some(Self {
            max_uncertainty_budget_us,
            max_drift_ppm,
            calibrated: false,
            offset_host_minus_peer_us: 0,
            calibration_uncertainty_us: 0,
            last_calibration_host_us: 0,
            last_observed_host_us: None,
            last_observed_peer_us: None,
            regression_latched: false,
        })
    }

    pub const fn is_regression_latched(&self) -> bool {
        self.regression_latched
    }

    pub fn update_calibration(
        &mut self,
        host_send_us: u64,
        peer_timestamp_us: u64,
        host_recv_us: u64,
    ) -> ClockMappingStatus {
        if self.regression_latched {
            return ClockMappingStatus::ClockRegressionDetected;
        }
        if host_recv_us < host_send_us
            || self.last_observed_host_us.is_some_and(|h| host_recv_us < h)
            || self.last_observed_peer_us.is_some_and(|p| peer_timestamp_us < p)
        {
            self.regression_latched = true;
            return ClockMappingStatus::ClockRegressionDetected;
        }

        let rtt_us = host_recv_us - host_send_us;
        let half_rtt_us = (rtt_us + 1) / 2;
        let host_mid_us = host_send_us + (rtt_us / 2);

        if half_rtt_us > self.max_uncertainty_budget_us {
            return ClockMappingStatus::UncertaintyExceeded;
        }

        let new_offset = (host_mid_us as i64).wrapping_sub(peer_timestamp_us as i64);
        if self.calibrated && host_mid_us > self.last_calibration_host_us {
            let elapsed_us = host_mid_us - self.last_calibration_host_us;
            let delta = new_offset.abs_diff(self.offset_host_minus_peer_us);
            let max_allowed = ((elapsed_us.saturating_mul(self.max_drift_ppm as u64)) / 1_000_000)
                .saturating_add(half_rtt_us)
                .saturating_add(self.calibration_uncertainty_us);
            if delta > max_allowed {
                return ClockMappingStatus::DriftBudgetExceeded;
            }
        }

        self.offset_host_minus_peer_us = new_offset;
        self.calibration_uncertainty_us = half_rtt_us;
        self.last_calibration_host_us = host_mid_us;
        self.last_observed_host_us = Some(host_recv_us);
        self.last_observed_peer_us = Some(peer_timestamp_us);
        self.calibrated = true;
        ClockMappingStatus::Valid
    }

    pub fn map_peer_event(
        &mut self,
        peer_event_us: u64,
        host_now_us: u64,
        max_allowed_age_us: u64,
    ) -> ClockMappingResult {
        if self.regression_latched {
            return ClockMappingResult {
                status: ClockMappingStatus::ClockRegressionDetected,
                is_usable: false,
                mapped_host_time_us: 0,
                uncertainty_us: u64::MAX,
                effective_age_us: u64::MAX,
            };
        }

        if self.last_observed_host_us.is_some_and(|h| host_now_us < h) {
            self.regression_latched = true;
            return ClockMappingResult {
                status: ClockMappingStatus::ClockRegressionDetected,
                is_usable: false,
                mapped_host_time_us: 0,
                uncertainty_us: u64::MAX,
                effective_age_us: u64::MAX,
            };
        }

        if !self.calibrated {
            return ClockMappingResult {
                status: ClockMappingStatus::Uncalibrated,
                is_usable: false,
                mapped_host_time_us: 0,
                uncertainty_us: u64::MAX,
                effective_age_us: u64::MAX,
            };
        }

        self.last_observed_host_us = Some(host_now_us);
        let since_cal = host_now_us.saturating_sub(self.last_calibration_host_us);
        let drift_unc = (since_cal.saturating_mul(self.max_drift_ppm as u64)) / 1_000_000;
        let total_unc = self.calibration_uncertainty_us.saturating_add(drift_unc);

        if total_unc > self.max_uncertainty_budget_us {
            return ClockMappingResult {
                status: ClockMappingStatus::UncertaintyExceeded,
                is_usable: false,
                mapped_host_time_us: 0,
                uncertainty_us: total_unc,
                effective_age_us: u64::MAX,
            };
        }

        let mapped_host = (peer_event_us as i64).wrapping_add(self.offset_host_minus_peer_us);
        let signed_age = (host_now_us as i64).wrapping_sub(mapped_host);
        if signed_age < -(total_unc as i64) {
            return ClockMappingResult {
                status: ClockMappingStatus::UncertaintyExceeded,
                is_usable: false,
                mapped_host_time_us: mapped_host,
                uncertainty_us: total_unc,
                effective_age_us: u64::MAX,
            };
        }

        let conservative_age = if signed_age < 0 {
            total_unc
        } else {
            (signed_age as u64).saturating_add(total_unc)
        };
        let usable = conservative_age <= max_allowed_age_us;
        ClockMappingResult {
            status: if usable {
                ClockMappingStatus::Valid
            } else {
                ClockMappingStatus::UncertaintyExceeded
            },
            is_usable: usable,
            mapped_host_time_us: mapped_host,
            uncertainty_us: total_unc,
            effective_age_us: conservative_age,
        }
    }
}

pub struct EpochSequenceGuard {
    current_epoch: Option<u64>,
    last_sequence: Option<u32>,
}

impl EpochSequenceGuard {
    pub const fn new() -> Self {
        Self {
            current_epoch: None,
            last_sequence: None,
        }
    }

    pub fn observe(
        &mut self,
        session_epoch: u64,
        sequence: u32,
        peer_restarted_flag: bool,
    ) -> SequenceOrderingStatus {
        if session_epoch == 0 {
            return SequenceOrderingStatus::RejectedEpochRegressed;
        }
        match self.current_epoch {
            None => {
                self.current_epoch = Some(session_epoch);
                self.last_sequence = Some(sequence);
                SequenceOrderingStatus::Accepted
            }
            Some(cur) if session_epoch < cur => SequenceOrderingStatus::RejectedEpochRegressed,
            Some(cur) if session_epoch > cur => {
                self.current_epoch = Some(session_epoch);
                self.last_sequence = Some(sequence);
                SequenceOrderingStatus::AcceptedNewEpoch
            }
            Some(_) => {
                if peer_restarted_flag {
                    return SequenceOrderingStatus::RejectedEpochAdvanceRequired;
                }
                let prev = self.last_sequence.unwrap_or(0);
                let delta = sequence.wrapping_sub(prev);
                if delta == 0 {
                    SequenceOrderingStatus::RejectedDuplicate
                } else if delta >= (1u32 << 31) {
                    SequenceOrderingStatus::RejectedReorderedOrStale
                } else {
                    self.last_sequence = Some(sequence);
                    SequenceOrderingStatus::Accepted
                }
            }
        }
    }
}
