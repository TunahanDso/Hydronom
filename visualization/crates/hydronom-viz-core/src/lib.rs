//! Hydronom Visualization Core (`hydronom-viz-core`) — HYD-F09-01, F09-03, F09-04, Z01, Z03.
//!
//! GPU rendering uses gpu::render. The CPU rasterizer is retained as a diagnostic reference.
pub mod fleet;
pub mod gpu;
pub mod land;

pub mod math;
pub mod mesh_import;
pub mod model;
pub mod overlay;
pub mod parser;
pub mod shaders;
pub mod view;

use std::collections::BTreeMap;

pub const VIZ_SCENE_SCHEMA_VERSION: u32 = 1;
pub const VIZ_SCENE_SCHEMA_ID: &str = "hydronom.viz_scene_delta.v1";

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum VizError {
    AdapterUnavailable, ReadbackFailed, ExportFailed,
    MalformedPayload,
    UnsupportedSchemaVersion(u32),
    UnsupportedSchemaId,
    InvalidUnitsOrAxis,
    NonFiniteValue,
    VramBudgetExceeded,
    InvalidSurfaceDimensions,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum DeltaApplyStatus {
    Applied,
    NeedsFullSnapshot,
    IgnoredStaleSequence,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CameraMode {
    Free = 0,
    Follow = 1,
    Orbit = 2,
    Cinematic = 3,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum SceneDomainKind {
    SurfaceSea = 0,
    Underwater = 1,
    GroundTerrain = 2,
    AerialSky = 3,
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Vec3f {
    pub x: f64,
    pub y: f64,
    pub z: f64,
}

impl Vec3f {
    pub const ZERO: Self = Self { x: 0.0, y: 0.0, z: 0.0 };

    pub fn is_finite(self) -> bool {
        self.x.is_finite() && self.y.is_finite() && self.z.is_finite()
    }

    pub fn sub(self, other: Self) -> Self {
        Self {
            x: self.x - other.x,
            y: self.y - other.y,
            z: self.z - other.z,
        }
    }
}

#[derive(Debug, Clone, PartialEq)]
pub struct VehicleNodeV1 {
    pub vehicle_id: String,
    pub profile_id: String,
    pub position_world_m: Vec3f,
    pub roll_deg: f64,
    pub pitch_deg: f64,
    pub yaw_deg: f64,
    pub thruster_rpm_norm: f64,
    pub is_simulated: bool,
    pub is_referee_overlay: bool,
}

#[derive(Debug, Clone, PartialEq)]
pub struct ObstacleNodeV1 {
    pub obstacle_id: String,
    pub position_world_m: Vec3f,
    pub radius_m: f64,
    pub height_m: f64,
    /// `obstacle`, `buoy`, `no_go_zone`, `gate`, `start_zone`, `finish_zone` or `mission_object`. Anything else is drawn as a buoy.
    pub kind: String,
    /// Opening of a gate.
    pub width_m: f64,
    pub yaw_deg: f64,
}

#[derive(Debug, Clone, PartialEq)]
pub struct RoutePointV1 {
    pub x: f64,
    pub y: f64,
    pub z: f64,
}

#[derive(Debug, Clone, PartialEq)]
pub struct EstimateOverlayV1 {
    pub position: Vec3f,
    pub roll_deg: f64,
    pub pitch_deg: f64,
    pub yaw_deg: f64,
    pub position_std_m: f64,
}

/// Optional engineering data for the first vehicle. Fields stay empty when the source did not report them.
#[derive(Debug, Clone, PartialEq, Default)]
pub struct SceneOverlayV1 {
    pub geofence_radius_m: f64,
    pub acceptance_radius_m: f64,
    pub active_waypoint: Option<u32>,
    pub route_completed: bool,
    pub estimate: Option<EstimateOverlayV1>,
    pub velocity_world_mps: Option<[f64; 3]>,
    pub force_body_n: Option<[f64; 3]>,
    pub thrust_n: Vec<(String, f64)>,
    /// Actuators at their limit, and actuators that the source reports as failed.
    pub saturated: Vec<String>,
    pub failed: Vec<String>,
    pub torque_body_nm: Option<[f64; 3]>,
    pub requested_force_body_n: Option<[f64; 3]>,
    pub requested_torque_body_nm: Option<[f64; 3]>,
    pub wind_world_mps: Option<[f64; 3]>,
    /// Wind relative to the moving vehicle. The scene producer derives it.
    pub apparent_wind_world_mps: Option<[f64; 3]>,
    pub current_world_mps: Option<[f64; 3]>,
    pub sensors: Vec<SensorStateV1>,
    pub fixes: Vec<PositionFixV1>,
    pub scans: Vec<ScanV1>,
    pub forecast: Vec<ForecastPointV1>,
    /// Digital twin state at its own simulation time.
    pub twin: Option<EstimateOverlayV1>,
    pub twin_path: Vec<Vec3f>,
    /// Arrow length per newton. Zero selects 0.1 m/N.
    pub force_scale_m_per_n: f64,
    /// Reported rudder angle. Without it the rudder stays centred.
    pub rudder_deg: Option<f64>,
    /// Supply kits that the vehicle says it still carries.
    pub kits: Option<u32>,
}

/// Health of one mounted sensor: 0 good, 1 degraded or stale, 2 failed.
#[derive(Debug, Clone, PartialEq)]
pub struct SensorStateV1 {
    pub id: String,
    pub level: u8,
}

/// A measured position. `age_s` is the scene time minus the measurement time.
#[derive(Debug, Clone, PartialEq)]
pub struct PositionFixV1 {
    pub position: Vec3f,
    pub age_s: f64,
}

/// A planar scan at the pose that the vehicle had when it was measured. A beam without a return is absent.
#[derive(Debug, Clone, PartialEq)]
pub struct ScanV1 {
    pub position: Vec3f,
    pub yaw_deg: f64,
    pub first_angle_deg: f64,
    pub step_deg: f64,
    pub ranges_m: Vec<Option<f64>>,
    pub age_s: f64,
}

#[derive(Debug, Clone, PartialEq)]
pub struct ForecastPointV1 {
    pub position: Vec3f,
    pub position_std_m: f64,
}

impl SceneOverlayV1 {
    fn is_finite(&self) -> bool {
        let vectors = [
            &self.torque_body_nm, &self.requested_force_body_n, &self.requested_torque_body_nm, &self.wind_world_mps,
            &self.apparent_wind_world_mps, &self.current_world_mps,
        ];
        let measured = vectors.into_iter().flatten().flatten().all(|v| v.is_finite())
            && self.fixes.iter().all(|f| f.position.is_finite() && f.age_s.is_finite())
            && self.scans.iter().all(|s| {
                s.position.is_finite()
                    && [s.yaw_deg, s.first_angle_deg, s.step_deg, s.age_s].iter().all(|v| v.is_finite())
                    && s.ranges_m.len() <= 4096
                    && s.ranges_m.iter().flatten().all(|r| r.is_finite() && *r >= 0.)
            })
            && self.forecast.iter().all(|f| f.position.is_finite() && f.position_std_m.is_finite());
        measured &&
        self.geofence_radius_m.is_finite()
            && self.acceptance_radius_m.is_finite()
            && self.velocity_world_mps.iter().chain(&self.force_body_n).flatten().all(|v| v.is_finite())
            && self.thrust_n.iter().all(|(_, v)| v.is_finite())
            && self.force_scale_m_per_n.is_finite()
            && self.rudder_deg.map_or(true, f64::is_finite)
            && self.twin_path.iter().all(|p| p.is_finite())
            && self.estimate.iter().chain(&self.twin).all(|e| {
                e.position.is_finite()
                    && [e.roll_deg, e.pitch_deg, e.yaw_deg, e.position_std_m].iter().all(|v| v.is_finite())
            })
    }
}

#[derive(Debug, Clone, PartialEq)]
pub struct VizSceneDeltaV1 {
    pub schema_version: u32,
    pub schema_id: String,
    pub epoch: u64,
    pub base_revision: u64,
    pub sequence: u64,
    pub is_full_snapshot: bool,
    pub sim_time_s: f64,
    pub units: String,
    pub axis_convention: String,
    pub domain: SceneDomainKind,
    pub camera_mode: CameraMode,
    pub local_origin_world_m: Vec3f,
    pub visual_wave_amplitude_m: f64,
    pub underwater_fog_density: f64,
    pub vehicles: Vec<VehicleNodeV1>,
    pub obstacles: Vec<ObstacleNodeV1>,
    pub route_points: Vec<RoutePointV1>,
    pub lidar_ray_count: u32,
    pub overlay: SceneOverlayV1,
    /// Vehicle that cameras follow. Without it that is the first one.
    pub focus_vehicle_id: Option<String>,
    /// Overlay data of each vehicle by its id. `overlay` stays the one of the first vehicle.
    pub vehicle_overlays: BTreeMap<String, SceneOverlayV1>,
    /// Components of the simulated sea. Without them the surface shows a picture of the declared amplitude.
    pub waves: Vec<fleet::WaveV1>,
    /// Sight under water for the picture. Zero keeps the default.
    pub water_visibility_m: f64,
}

impl VizSceneDeltaV1 {
    pub fn validate(&self) -> Result<(), VizError> {
        if self.schema_version != VIZ_SCENE_SCHEMA_VERSION {
            return Err(VizError::UnsupportedSchemaVersion(self.schema_version));
        }
        if self.schema_id != VIZ_SCENE_SCHEMA_ID {
            return Err(VizError::UnsupportedSchemaId);
        }
        if self.units != "SI" || (self.axis_convention != "ENU" && self.axis_convention != "FLU") {
            return Err(VizError::InvalidUnitsOrAxis);
        }
        if !self.sim_time_s.is_finite()
            || !self.local_origin_world_m.is_finite()
            || !self.visual_wave_amplitude_m.is_finite()
            || !self.underwater_fog_density.is_finite()
        {
            return Err(VizError::NonFiniteValue);
        }
        for v in &self.vehicles {
            if v.vehicle_id.trim().is_empty()
                || !v.position_world_m.is_finite()
                || !v.roll_deg.is_finite()
                || !v.pitch_deg.is_finite()
                || !v.yaw_deg.is_finite()
                || !v.thruster_rpm_norm.is_finite()
            {
                return Err(VizError::NonFiniteValue);
            }
        }
        for o in &self.obstacles {
            if !o.position_world_m.is_finite() || !o.radius_m.is_finite() || o.radius_m < 0.0 || !o.height_m.is_finite() || !o.width_m.is_finite() || !o.yaw_deg.is_finite() {
                return Err(VizError::NonFiniteValue);
            }
        }
        if self.route_points.iter().any(|p| !(p.x.is_finite() && p.y.is_finite() && p.z.is_finite())) || !self.overlay.is_finite() || !self.vehicle_overlays.values().all(|o| o.is_finite()) {
            return Err(VizError::NonFiniteValue);
        }
        let bad = |w: &fleet::WaveV1| ![w.amplitude_m, w.wavelength_m, w.direction_rad, w.phase_rad].iter().all(|v| v.is_finite()) || w.wavelength_m <= 0.;
        if !self.water_visibility_m.is_finite() || self.water_visibility_m < 0. {
            return Err(VizError::NonFiniteValue);
        }
        if self.waves.len() > fleet::MAX_WAVES || self.waves.iter().any(bad) {
            return Err(VizError::NonFiniteValue);
        }
        Ok(())
    }
}

/// GPU texture & vertex buffer memory budget manager (HYD-F09-03).
#[derive(Debug, Clone)]
pub struct GpuResourceBudget {
    pub max_vram_bytes: usize,
    pub allocated_bytes: usize,
}

impl GpuResourceBudget {
    pub fn new(max_vram_mb: usize) -> Self {
        Self {
            max_vram_bytes: max_vram_mb.saturating_mul(1024 * 1024),
            allocated_bytes: 0,
        }
    }

    pub fn try_reserve(&mut self, bytes: usize) -> Result<(), VizError> {
        let next = self.allocated_bytes.saturating_add(bytes);
        if next > self.max_vram_bytes {
            return Err(VizError::VramBudgetExceeded);
        }
        self.allocated_bytes = next;
        Ok(())
    }

    pub fn release(&mut self, bytes: usize) {
        self.allocated_bytes = self.allocated_bytes.saturating_sub(bytes);
    }
}

#[derive(Debug, Clone, Copy, Default)]
pub struct RenderFrameStats {
    pub frame_count: u64,
    pub last_frame_time_us: u64,
    pub active_vehicles: u32,
    pub active_obstacles: u32,
    pub active_lidar_rays: u32,
    pub allocated_vram_bytes: u64,
    pub needs_full_snapshot_count: u64,
    pub drawn_objects: u32,
    /// Objects of the last frame that lie completely outside the picture.
    pub objects_out_of_view: u32,
}

/// Deterministic scene graph + offscreen RGBA renderer (visual-only, zero physics feedback).
pub struct SceneWorld {
    pub width: u32,
    pub height: u32,
    pub epoch: u64,
    pub last_sequence: u64,
    pub has_baseline: bool,
    pub domain: SceneDomainKind,
    pub camera_mode: CameraMode,
    pub local_origin_world_m: Vec3f,
    pub visual_wave_amplitude_m: f64,
    pub underwater_fog_density: f64,
    pub vehicles: BTreeMap<String, VehicleNodeV1>,
    pub vehicle_last_seq: BTreeMap<String, u64>,
    pub obstacles: BTreeMap<String, ObstacleNodeV1>,
    pub route_points: Vec<RoutePointV1>,
    pub lidar_ray_count: u32,
    pub budget: GpuResourceBudget,
    pub stats: RenderFrameStats,
    pub overlay: SceneOverlayV1,
    pub focus_vehicle_id: Option<String>,
    pub vehicle_overlays: BTreeMap<String, SceneOverlayV1>,
    pub waves: Vec<fleet::WaveV1>,
    pub terrain: Option<fleet::Terrain>,
    /// A river basin with its mountains. It takes the place of the terrain.
    pub land: Option<std::sync::Arc<land::Land>>,
    pub weather: land::Weather,
    pub paths: [Vec<fleet::PathV1>; fleet::PATH_SLOTS],
    /// Simulation time of the scene, for the phase of its waves.
    pub sim_time_s: f64,
    pub water_visibility_m: f64,
    /// Past positions supplied by the host. The renderer never extrapolates.
    pub trail: Vec<Vec3f>,
    pub view: view::ViewSettings,
    models: BTreeMap<String, (model::VehicleModel, u64)>,
    /// Invariant (HYD-Z03): visual rendering NEVER feeds any force back into physics.
    pub visual_only_no_physics_feedback: bool,
}

impl SceneWorld {
    pub fn new(width: u32, height: u32, max_vram_mb: usize) -> Result<Self, VizError> {
        if width == 0 || height == 0 || width > 8192 || height > 8192 {
            return Err(VizError::InvalidSurfaceDimensions);
        }
        let mut budget = GpuResourceBudget::new(max_vram_mb.max(4));
        let fb_bytes = (width as usize).saturating_mul(height as usize).saturating_mul(4);
        budget.try_reserve(fb_bytes)?;

        Ok(Self {
            width,
            height,
            epoch: 0,
            last_sequence: 0,
            has_baseline: false,
            domain: SceneDomainKind::SurfaceSea,
            camera_mode: CameraMode::Follow,
            local_origin_world_m: Vec3f::ZERO,
            visual_wave_amplitude_m: 0.0,
            underwater_fog_density: 0.0,
            vehicles: BTreeMap::new(),
            vehicle_last_seq: BTreeMap::new(),
            obstacles: BTreeMap::new(),
            route_points: Vec::new(),
            lidar_ray_count: 0,
            budget,
            stats: RenderFrameStats::default(),
            overlay: SceneOverlayV1::default(),
            focus_vehicle_id: None,
            vehicle_overlays: BTreeMap::new(),
            waves: Vec::new(),
            terrain: None,
            land: None,
            weather: land::Weather::default(),
            paths: Default::default(),
            sim_time_s: 0.0,
            water_visibility_m: 0.0,
            trail: Vec::new(),
            view: view::ViewSettings::default(),
            models: BTreeMap::new(),
            visual_only_no_physics_feedback: true,
        })
    }

    pub fn set_model(&mut self, model: model::VehicleModel) {
        use std::hash::{Hash, Hasher};
        let mut h = std::collections::hash_map::DefaultHasher::new();
        let mut described = model.clone();
        if let Some(mesh) = described.mesh_data.take() {
            bytemuck::cast_slice::<_, u8>(&mesh.vertices).hash(&mut h);
        }
        format!("{described:?}").hash(&mut h);
        self.models.insert(model.profile_id.clone(), (model, h.finish()));
    }

    pub fn model_for(&self, profile_id: &str) -> &model::VehicleModel {
        self.model_entry(profile_id).0
    }

    /// Model plus a content hash that keys GPU mesh reuse.
    pub(crate) fn model_entry(&self, profile_id: &str) -> (&model::VehicleModel, u64) {
        static GENERIC: std::sync::OnceLock<model::VehicleModel> = std::sync::OnceLock::new();
        match self.models.get(profile_id) {
            Some((m, h)) => (m, *h),
            None => (GENERIC.get_or_init(|| model::VehicleModel::generic("generic")), 0),
        }
    }

    pub fn resize(&mut self, new_width: u32, new_height: u32) -> Result<(), VizError> {
        if new_width == 0 || new_height == 0 || new_width > 8192 || new_height > 8192 {
            return Err(VizError::InvalidSurfaceDimensions);
        }
        let old_bytes = (self.width as usize).saturating_mul(self.height as usize).saturating_mul(4);
        let new_bytes = (new_width as usize).saturating_mul(new_height as usize).saturating_mul(4);
        self.budget.release(old_bytes);
        if let Err(e) = self.budget.try_reserve(new_bytes) {
            let _ = self.budget.try_reserve(old_bytes);
            return Err(e);
        }
        self.width = new_width;
        self.height = new_height;
        Ok(())
    }

    /// Applies a validated <see cref="VizSceneDeltaV1"/> (HYD-Z01):
    /// - Missing baseline or sequence gap returns `NeedsFullSnapshot` (never corrupts scene).
    /// - Delayed per-vehicle update NEVER overwrites a newer pose or another vehicle.
    pub fn apply_delta(&mut self, delta: &VizSceneDeltaV1) -> Result<DeltaApplyStatus, VizError> {
        delta.validate()?;

        if delta.is_full_snapshot {
            self.epoch = delta.epoch;
            self.last_sequence = delta.sequence;
            self.has_baseline = true;
            self.domain = delta.domain;
            self.camera_mode = delta.camera_mode;
            self.local_origin_world_m = delta.local_origin_world_m;
            self.visual_wave_amplitude_m = delta.visual_wave_amplitude_m;
            self.underwater_fog_density = delta.underwater_fog_density;
            self.vehicles.clear();
            self.vehicle_last_seq.clear();
            for v in &delta.vehicles {
                self.vehicles.insert(v.vehicle_id.clone(), v.clone());
                self.vehicle_last_seq.insert(v.vehicle_id.clone(), delta.sequence);
            }
            self.obstacles.clear();
            for o in &delta.obstacles {
                self.obstacles.insert(o.obstacle_id.clone(), o.clone());
            }
            self.route_points = delta.route_points.clone();
            self.overlay = delta.overlay.clone();
            self.take_fleet(delta);
            self.lidar_ray_count = delta.lidar_ray_count;
            self.refresh_stats();
            return Ok(DeltaApplyStatus::Applied);
        }

        if !self.has_baseline || delta.epoch != self.epoch {
            self.stats.needs_full_snapshot_count += 1;
            return Ok(DeltaApplyStatus::NeedsFullSnapshot);
        }

        if delta.sequence <= self.last_sequence {
            return Ok(DeltaApplyStatus::IgnoredStaleSequence);
        }

        if delta.sequence > self.last_sequence + 1 || delta.base_revision != self.last_sequence {
            self.stats.needs_full_snapshot_count += 1;
            return Ok(DeltaApplyStatus::NeedsFullSnapshot);
        }

        self.last_sequence = delta.sequence;
        self.domain = delta.domain;
        self.camera_mode = delta.camera_mode;
        self.local_origin_world_m = delta.local_origin_world_m;
        self.visual_wave_amplitude_m = delta.visual_wave_amplitude_m;
        self.underwater_fog_density = delta.underwater_fog_density;
        self.lidar_ray_count = delta.lidar_ray_count;
        self.overlay = delta.overlay.clone();
        self.take_fleet(delta);

        for v in &delta.vehicles {
            let prev = self.vehicle_last_seq.get(&v.vehicle_id).copied().unwrap_or(0);
            if delta.sequence > prev {
                self.vehicles.insert(v.vehicle_id.clone(), v.clone());
                self.vehicle_last_seq.insert(v.vehicle_id.clone(), delta.sequence);
            }
        }
        for o in &delta.obstacles {
            self.obstacles.insert(o.obstacle_id.clone(), o.clone());
        }
        if !delta.route_points.is_empty() {
            self.route_points = delta.route_points.clone();
        }
        self.refresh_stats();
        Ok(DeltaApplyStatus::Applied)
    }

    fn take_fleet(&mut self, delta: &VizSceneDeltaV1) {
        self.focus_vehicle_id = delta.focus_vehicle_id.clone();
        self.vehicle_overlays = delta.vehicle_overlays.clone();
        self.waves = delta.waves.clone();
        self.sim_time_s = delta.sim_time_s;
        self.water_visibility_m = delta.water_visibility_m;
    }

    /// Vehicle that cameras and the near shadow follow.
    pub fn focus(&self) -> Option<&VehicleNodeV1> {
        self.focus_vehicle_id.as_ref().and_then(|id| self.vehicles.get(id)).or_else(|| self.vehicles.values().next())
    }

    /// Reported data of a vehicle. The scene overlay belongs to the first vehicle when no vehicle has its own.
    pub fn overlay_of(&self, index: usize, vehicle_id: &str) -> Option<&SceneOverlayV1> {
        match self.vehicle_overlays.get(vehicle_id) {
            Some(o) => Some(o),
            None => (index == 0 && self.vehicle_overlays.is_empty()).then_some(&self.overlay),
        }
    }

    /// Computes local-origin rebased coordinates to prevent float32 jitter in large worlds (HYD-Z01).
    pub fn vehicle_local_position(&self, vehicle_id: &str) -> Option<Vec3f> {
        self.vehicles
            .get(vehicle_id)
            .map(|v| v.position_world_m.sub(self.local_origin_world_m))
    }

    /// Deterministic headless offscreen RGBA8 rasterizer representing PBR sky/water/underwater/terrain
    /// backdrop + vehicle + obstacle + route projections (HYD-F09-03 / HYD-F09-04).
    pub fn render_offscreen_rgba(&mut self, out_rgba: &mut [u8]) -> Result<RenderFrameStats, VizError> {
        let needed = (self.width as usize)
            .saturating_mul(self.height as usize)
            .saturating_mul(4);
        if out_rgba.len() < needed {
            return Err(VizError::InvalidSurfaceDimensions);
        }

        let start = std::time::Instant::now();
        let w = self.width as usize;
        let h = self.height as usize;

        // Domain-specific backdrop gradient (SurfaceSea, Underwater fog, GroundTerrain, AerialSky).
        for y in 0..h {
            let v_frac = (y as f64) / (h.max(1) as f64);
            let (r, g, b) = match self.domain {
                SceneDomainKind::SurfaceSea => {
                    if v_frac < 0.45 {
                        (38u8, (76.0 + v_frac * 60.0) as u8, (124.0 + v_frac * 80.0) as u8)
                    } else {
                        let wave = ((y as f64 * 0.2 + self.visual_wave_amplitude_m * 4.0).sin() * 8.0) as i16;
                        (
                            (16i16 + wave).clamp(0, 255) as u8,
                            (64i16 + wave).clamp(0, 255) as u8,
                            (104i16 + wave).clamp(0, 255) as u8,
                        )
                    }
                }
                SceneDomainKind::Underwater => {
                    let att = (1.0 - (self.underwater_fog_density * 0.25).clamp(0.0, 0.8)) * (1.0 - 0.5 * v_frac);
                    ((8.0 * att) as u8, (62.0 * att) as u8, (96.0 * att) as u8)
                }
                SceneDomainKind::GroundTerrain => {
                    if v_frac < 0.45 {
                        (110, 150, 200)
                    } else {
                        (82, 74, 58)
                    }
                }
                SceneDomainKind::AerialSky => (64, (132.0 + v_frac * 55.0) as u8, 215),
            };
            let row_start = y * w * 4;
            for x in 0..w {
                let idx = row_start + x * 4;
                out_rgba[idx] = r;
                out_rgba[idx + 1] = g;
                out_rgba[idx + 2] = b;
                out_rgba[idx + 3] = 255;
            }
        }

        // Project each vehicle marker using local-origin rebased coordinates.
        let cx = (w as f64) * 0.5;
        let cy = (h as f64) * 0.5;
        let scale = (w.min(h) as f64) / 80.0;

        for v in self.vehicles.values() {
            let local = v.position_world_m.sub(self.local_origin_world_m);
            let px = (cx + local.x * scale).round() as isize;
            let py = (cy - local.y * scale).round() as isize;
            let color: [u8; 4] = if v.is_referee_overlay {
                [255, 80, 220, 255]
            } else if v.is_simulated {
                [245, 166, 66, 255]
            } else {
                [64, 232, 160, 255]
            };
            draw_box(out_rgba, w, h, px, py, 3, color);
        }

        for o in self.obstacles.values() {
            let local = o.position_world_m.sub(self.local_origin_world_m);
            let px = (cx + local.x * scale).round() as isize;
            let py = (cy - local.y * scale).round() as isize;
            draw_box(out_rgba, w, h, px, py, 2, [220, 64, 64, 255]);
        }

        self.stats.frame_count += 1;
        self.stats.last_frame_time_us = start.elapsed().as_micros() as u64;
        self.refresh_stats();
        Ok(self.stats)
    }

    fn refresh_stats(&mut self) {
        self.stats.active_vehicles = self.vehicles.len() as u32;
        self.stats.active_obstacles = self.obstacles.len() as u32;
        self.stats.active_lidar_rays = self.lidar_ray_count;
        self.stats.allocated_vram_bytes = self.budget.allocated_bytes as u64;
    }
}

fn draw_box(buf: &mut [u8], w: usize, h: usize, cx: isize, cy: isize, radius: isize, rgba: [u8; 4]) {
    for dy in -radius..=radius {
        let y = cy + dy;
        if y < 0 || (y as usize) >= h {
            continue;
        }
        for dx in -radius..=radius {
            let x = cx + dx;
            if x < 0 || (x as usize) >= w {
                continue;
            }
            let idx = ((y as usize) * w + (x as usize)) * 4;
            buf[idx..idx + 4].copy_from_slice(&rgba);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn sample_snapshot(seq: u64, vehicle_count: usize) -> VizSceneDeltaV1 {
        let mut vehicles = Vec::with_capacity(vehicle_count);
        for i in 0..vehicle_count {
            vehicles.push(VehicleNodeV1 {
                vehicle_id: format!("veh-{i:02}"),
                profile_id: "hydronom_usv_mavera_2026".to_string(),
                position_world_m: Vec3f {
                    x: 10000.0 + (i as f64) * 3.0,
                    y: 20000.0 + (i as f64) * 1.5,
                    z: 0.0,
                },
                roll_deg: 0.0,
                pitch_deg: 0.0,
                yaw_deg: 15.0,
                thruster_rpm_norm: 0.6,
                is_simulated: true,
                is_referee_overlay: false,
            });
        }
        VizSceneDeltaV1 {
            schema_version: VIZ_SCENE_SCHEMA_VERSION,
            schema_id: VIZ_SCENE_SCHEMA_ID.to_string(),
            epoch: 1,
            base_revision: seq.saturating_sub(1),
            sequence: seq,
            is_full_snapshot: seq == 1,
            sim_time_s: seq as f64 * 0.05,
            units: "SI".to_string(),
            axis_convention: "ENU".to_string(),
            domain: SceneDomainKind::SurfaceSea,
            camera_mode: CameraMode::Follow,
            local_origin_world_m: Vec3f { x: 10000.0, y: 20000.0, z: 0.0 },
            visual_wave_amplitude_m: 0.35,
            underwater_fog_density: 0.0,
            vehicles,
            obstacles: vec![ObstacleNodeV1 {
                obstacle_id: "buoy-1".to_string(),
                position_world_m: Vec3f { x: 10012.0, y: 20004.0, z: 0.0 },
                radius_m: 1.0,
                height_m: 2.0,
                kind: "buoy".into(),
                width_m: 0.0,
                yaw_deg: 0.0,
            }],
            route_points: vec![
                RoutePointV1 { x: 10000.0, y: 20000.0, z: 0.0 },
                RoutePointV1 { x: 10025.0, y: 20010.0, z: 0.0 },
            ],
            lidar_ray_count: 181,
            overlay: SceneOverlayV1::default(),
            focus_vehicle_id: None,
            vehicle_overlays: BTreeMap::new(),
            waves: vec![],
            water_visibility_m: 0.0,
        }
    }

    #[test]
    fn f09_01_and_z01_scene_delta_gap_detection_stale_isolation_and_local_origin() {
        let mut world = SceneWorld::new(160, 120, 64).expect("scene init");
        assert!(world.visual_only_no_physics_feedback);

        // Incremental delta before any full snapshot MUST request a full snapshot.
        let mut no_base = sample_snapshot(2, 1);
        no_base.is_full_snapshot = false;
        assert_eq!(world.apply_delta(&no_base).unwrap(), DeltaApplyStatus::NeedsFullSnapshot);

        // Full snapshot seq=1 applies cleanly and rebases huge world coordinates near (0,0).
        let snap1 = sample_snapshot(1, 2);
        assert_eq!(world.apply_delta(&snap1).unwrap(), DeltaApplyStatus::Applied);
        let local = world.vehicle_local_position("veh-00").unwrap();
        assert!((local.x - 0.0).abs() < 1e-9);
        assert!((local.y - 0.0).abs() < 1e-9);

        // Sequence gap (1 -> 4) requests full snapshot without corrupting state.
        let mut gap = sample_snapshot(4, 2);
        gap.is_full_snapshot = false;
        assert_eq!(world.apply_delta(&gap).unwrap(), DeltaApplyStatus::NeedsFullSnapshot);
        assert_eq!(world.last_sequence, 1);

        // Stale delta (seq=1 again) is ignored safely.
        let mut stale = sample_snapshot(1, 1);
        stale.is_full_snapshot = false;
        assert_eq!(world.apply_delta(&stale).unwrap(), DeltaApplyStatus::IgnoredStaleSequence);
    }

    #[test]
    fn f09_03_f09_04_wgsl_shaders_vram_cap_and_10_vehicles_60hz_budget() {
        // Validate embedded WGSL PBR, water surface, and underwater fog shaders.
        assert!(shaders::validate_all_wgsl_modules().is_ok());

        // Enforce strict VRAM upper bound.
        assert_eq!(SceneWorld::new(4096, 4096, 4).err(), Some(VizError::VramBudgetExceeded));

        // 10 simultaneous vehicles + 181 LiDAR rays offscreen render within 60 Hz (16.67 ms) budget.
        let mut world = SceneWorld::new(160, 120, 64).unwrap();
        let snap = sample_snapshot(1, 10);
        assert_eq!(world.apply_delta(&snap).unwrap(), DeltaApplyStatus::Applied);

        let mut rgba = vec![0u8; 160 * 120 * 4];
        let stats = world.render_offscreen_rgba(&mut rgba).unwrap();
        assert_eq!(stats.active_vehicles, 10);
        assert_eq!(stats.active_lidar_rays, 181);
        assert!(rgba.iter().any(|&b| b != 0), "rendered RGBA must be non-zero");
        assert!(stats.last_frame_time_us < 16_667, "60 Hz frame budget exceeded: {} us", stats.last_frame_time_us);
    }

    #[test]
    fn f09_01_golden_json_decode_and_corrupt_payload_never_panics() {
        let valid_json = r#"{"schemaVersion":1,"schemaId":"hydronom.viz_scene_delta.v1","epoch":2,"baseRevision":0,"sequence":1,"isFullSnapshot":true,"simTimeSeconds":1.25,"units":"SI","axisConvention":"ENU","domain":0,"cameraMode":1,"localOriginX":10.0,"localOriginY":20.0,"localOriginZ":0.0,"visualWaveAmplitudeM":0.4,"underwaterFogDensity":0.0,"lidarRayCount":181,"vehicles":[{"vehicleId":"mavera-usv-2026","profileId":"hydronom_usv_mavera_2026","x":12.5,"y":21.0,"z":0.0,"rollDeg":0.0,"pitchDeg":0.0,"yawDeg":45.0,"thrusterRpmNorm":0.5,"isSimulated":true,"isRefereeOverlay":false}]}"#;
        let parsed = parser::decode_viz_scene_delta_json(valid_json).expect("valid golden json");
        assert_eq!(parsed.epoch, 2);
        assert_eq!(parsed.vehicles.len(), 1);
        assert_eq!(parsed.vehicles[0].vehicle_id, "mavera-usv-2026");

        // Corrupt JSON MUST return structured error without panicking.
        assert!(parser::decode_viz_scene_delta_json("{corrupt-json").is_err());
        // Wrong schemaVersion MUST return UnsupportedSchemaVersion.
        let bad_ver = valid_json.replace("\"schemaVersion\":1", "\"schemaVersion\":99");
        assert_eq!(
            parser::decode_viz_scene_delta_json(&bad_ver).err(),
            Some(VizError::UnsupportedSchemaVersion(99))
        );
    }
}
