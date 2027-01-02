//! Typed decoding shared by the C ABI and the isolated worker.
use crate::{
    CameraMode, EstimateOverlayV1, ForecastPointV1, ObstacleNodeV1, PositionFixV1, RoutePointV1, ScanV1, SceneDomainKind,
    SceneOverlayV1, SensorStateV1, Vec3f, VehicleNodeV1,
    VizError, VizSceneDeltaV1,
};
use serde::Deserialize;
use std::collections::HashSet;

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct WireScene {
    schema_version: u32,
    schema_id: String,
    epoch: u64,
    base_revision: u64,
    sequence: u64,
    is_full_snapshot: bool,
    sim_time_seconds: f64,
    units: String,
    axis_convention: String,
    domain: u8,
    camera_mode: u8,
    local_origin_x: f64,
    local_origin_y: f64,
    local_origin_z: f64,
    visual_wave_amplitude_m: f64,
    underwater_fog_density: f64,
    lidar_ray_count: u32,
    vehicles: Vec<WireVehicle>,
    // Additive V1 members. Producers that omit them stay valid.
    #[serde(default)]
    obstacles: Option<Vec<WireObstacle>>,
    #[serde(default)]
    route: Option<Vec<WireVec>>,
    #[serde(default)]
    overlay: Option<WireOverlay>,
    #[serde(default)]
    focus_vehicle_id: Option<String>,
    #[serde(default)]
    vehicle_overlays: Option<std::collections::BTreeMap<String, WireOverlay>>,
    #[serde(default)]
    waves: Option<Vec<crate::fleet::WaveV1>>,
    #[serde(default)]
    water_visibility_m: Option<f64>,
}

#[derive(Deserialize, Clone, Copy)]
struct WireVec {
    x: f64,
    y: f64,
    z: f64,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct WireObstacle {
    obstacle_id: String,
    x: f64,
    y: f64,
    z: f64,
    radius_m: f64,
    height_m: f64,
    #[serde(default)]
    kind: Option<String>,
    #[serde(default)]
    width_m: f64,
    #[serde(default)]
    yaw_deg: f64,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct WireEstimate {
    position: WireVec,
    roll_deg: f64,
    pitch_deg: f64,
    yaw_deg: f64,
    #[serde(default)]
    position_std_m: Option<f64>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct WireThrust {
    id: String,
    thrust_n: f64,
    #[serde(default)]
    saturated: bool,
    #[serde(default)]
    failed: bool,
}

#[derive(Deserialize)]
struct WireSensor {
    id: String,
    level: u8,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct WireFix {
    position: WireVec,
    age_seconds: f64,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct WireScan {
    position: WireVec,
    yaw_deg: f64,
    first_angle_deg: f64,
    step_deg: f64,
    ranges_m: Vec<Option<f64>>,
    age_seconds: f64,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct WireForecast {
    position: WireVec,
    #[serde(default)]
    position_std_m: Option<f64>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct WireOverlay {
    #[serde(default)]
    geofence_radius_m: Option<f64>,
    #[serde(default)]
    acceptance_radius_m: Option<f64>,
    #[serde(default)]
    active_waypoint: Option<u32>,
    #[serde(default)]
    route_completed: bool,
    #[serde(default)]
    estimate: Option<WireEstimate>,
    #[serde(default)]
    velocity_world_mps: Option<WireVec>,
    #[serde(default)]
    force_body_n: Option<WireVec>,
    #[serde(default)]
    thrusters: Option<Vec<WireThrust>>,
    #[serde(default)]
    twin: Option<WireEstimate>,
    #[serde(default)]
    twin_path: Option<Vec<WireVec>>,
    #[serde(default)]
    force_scale_m_per_n: Option<f64>,
    #[serde(default)]
    rudder_deg: Option<f64>,
    #[serde(default)]
    kits: Option<u32>,
    #[serde(default)]
    torque_body_nm: Option<WireVec>,
    #[serde(default)]
    requested_force_body_n: Option<WireVec>,
    #[serde(default)]
    requested_torque_body_nm: Option<WireVec>,
    #[serde(default)]
    wind_world_mps: Option<WireVec>,
    #[serde(default)]
    apparent_wind_world_mps: Option<WireVec>,
    #[serde(default)]
    current_world_mps: Option<WireVec>,
    #[serde(default)]
    sensors: Option<Vec<WireSensor>>,
    #[serde(default)]
    fixes: Option<Vec<WireFix>>,
    #[serde(default)]
    scans: Option<Vec<WireScan>>,
    #[serde(default)]
    forecast: Option<Vec<WireForecast>>,
}

fn overlay(w: WireOverlay) -> SceneOverlayV1 {
    let a = |v: WireVec| [v.x, v.y, v.z];
    let at = |v: WireVec| Vec3f { x: v.x, y: v.y, z: v.z };
    let thrusters = w.thrusters.unwrap_or_default();
    let named = |pick: fn(&WireThrust) -> bool| thrusters.iter().filter(|t| pick(t)).map(|t| t.id.clone()).collect::<Vec<_>>();
    let (saturated, failed) = (named(|t| t.saturated), named(|t| t.failed));
    let pose = |e: WireEstimate| EstimateOverlayV1 {
        position: Vec3f { x: e.position.x, y: e.position.y, z: e.position.z },
        roll_deg: e.roll_deg,
        pitch_deg: e.pitch_deg,
        yaw_deg: e.yaw_deg,
        position_std_m: e.position_std_m.unwrap_or(0.),
    };
    SceneOverlayV1 {
        geofence_radius_m: w.geofence_radius_m.unwrap_or(0.),
        acceptance_radius_m: w.acceptance_radius_m.unwrap_or(0.),
        active_waypoint: w.active_waypoint,
        route_completed: w.route_completed,
        estimate: w.estimate.map(pose),
        twin: w.twin.map(pose),
        twin_path: w.twin_path.unwrap_or_default().into_iter().map(|p| Vec3f { x: p.x, y: p.y, z: p.z }).collect(),
        force_scale_m_per_n: w.force_scale_m_per_n.unwrap_or(0.),
        rudder_deg: w.rudder_deg,
        kits: w.kits,
        velocity_world_mps: w.velocity_world_mps.map(a),
        force_body_n: w.force_body_n.map(a),
        thrust_n: thrusters.into_iter().map(|t| (t.id, t.thrust_n)).collect(),
        saturated,
        failed,
        torque_body_nm: w.torque_body_nm.map(a),
        requested_force_body_n: w.requested_force_body_n.map(a),
        requested_torque_body_nm: w.requested_torque_body_nm.map(a),
        wind_world_mps: w.wind_world_mps.map(a),
        apparent_wind_world_mps: w.apparent_wind_world_mps.map(a),
        current_world_mps: w.current_world_mps.map(a),
        sensors: w.sensors.unwrap_or_default().into_iter().map(|s| SensorStateV1 { id: s.id, level: s.level }).collect(),
        fixes: w.fixes.unwrap_or_default().into_iter().map(|f| PositionFixV1 { position: at(f.position), age_s: f.age_seconds }).collect(),
        scans: w
            .scans
            .unwrap_or_default()
            .into_iter()
            .map(|s| ScanV1 {
                position: at(s.position),
                yaw_deg: s.yaw_deg,
                first_angle_deg: s.first_angle_deg,
                step_deg: s.step_deg,
                ranges_m: s.ranges_m,
                age_s: s.age_seconds,
            })
            .collect(),
        forecast: w
            .forecast
            .unwrap_or_default()
            .into_iter()
            .map(|f| ForecastPointV1 { position: at(f.position), position_std_m: f.position_std_m.unwrap_or(0.) })
            .collect(),
    }
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct WireVehicle {
    vehicle_id: String,
    profile_id: String,
    x: f64,
    y: f64,
    z: f64,
    roll_deg: f64,
    pitch_deg: f64,
    yaw_deg: f64,
    thruster_rpm_norm: f64,
    is_simulated: bool,
    is_referee_overlay: bool,
}

pub fn decode_viz_scene_delta_json(raw: &str) -> Result<VizSceneDeltaV1, VizError> {
    let scene: WireScene = serde_json::from_str(raw).map_err(|_| VizError::MalformedPayload)?;
    let mut ids = HashSet::new();
    let mut vehicles = Vec::with_capacity(scene.vehicles.len());
    for v in scene.vehicles {
        if !ids.insert(v.vehicle_id.clone()) || v.profile_id.trim().is_empty() {
            return Err(VizError::MalformedPayload);
        }
        vehicles.push(VehicleNodeV1 {
            vehicle_id: v.vehicle_id,
            profile_id: v.profile_id,
            position_world_m: Vec3f {
                x: v.x,
                y: v.y,
                z: v.z,
            },
            roll_deg: v.roll_deg,
            pitch_deg: v.pitch_deg,
            yaw_deg: v.yaw_deg,
            thruster_rpm_norm: v.thruster_rpm_norm,
            is_simulated: v.is_simulated,
            is_referee_overlay: v.is_referee_overlay,
        });
    }
    let delta = VizSceneDeltaV1 {
        schema_version: scene.schema_version,
        schema_id: scene.schema_id,
        epoch: scene.epoch,
        base_revision: scene.base_revision,
        sequence: scene.sequence,
        is_full_snapshot: scene.is_full_snapshot,
        sim_time_s: scene.sim_time_seconds,
        units: scene.units,
        axis_convention: scene.axis_convention,
        domain: match scene.domain {
            0 => SceneDomainKind::SurfaceSea,
            1 => SceneDomainKind::Underwater,
            2 => SceneDomainKind::GroundTerrain,
            3 => SceneDomainKind::AerialSky,
            _ => return Err(VizError::MalformedPayload),
        },
        camera_mode: match scene.camera_mode {
            0 => CameraMode::Free,
            1 => CameraMode::Follow,
            2 => CameraMode::Orbit,
            3 => CameraMode::Cinematic,
            _ => return Err(VizError::MalformedPayload),
        },
        local_origin_world_m: Vec3f {
            x: scene.local_origin_x,
            y: scene.local_origin_y,
            z: scene.local_origin_z,
        },
        visual_wave_amplitude_m: scene.visual_wave_amplitude_m,
        underwater_fog_density: scene.underwater_fog_density,
        lidar_ray_count: scene.lidar_ray_count,
        vehicles,
        obstacles: scene
            .obstacles
            .unwrap_or_default()
            .into_iter()
            .map(|o| ObstacleNodeV1 {
                obstacle_id: o.obstacle_id,
                position_world_m: Vec3f { x: o.x, y: o.y, z: o.z },
                radius_m: o.radius_m,
                height_m: o.height_m,
                kind: o.kind.unwrap_or_else(|| "buoy".into()),
                width_m: o.width_m,
                yaw_deg: o.yaw_deg,
            })
            .collect(),
        route_points: scene
            .route
            .unwrap_or_default()
            .into_iter()
            .map(|p| RoutePointV1 { x: p.x, y: p.y, z: p.z })
            .collect(),
        overlay: scene.overlay.map(overlay).unwrap_or_default(),
        focus_vehicle_id: scene.focus_vehicle_id,
        vehicle_overlays: scene.vehicle_overlays.unwrap_or_default().into_iter().map(|(id, o)| (id, overlay(o))).collect(),
        waves: scene.waves.unwrap_or_default(),
        water_visibility_m: scene.water_visibility_m.unwrap_or(0.),
    };
    delta.validate()?;
    Ok(delta)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn preserves_identity_and_rejects_missing_provenance_or_unknown_domain() {
        let frame = r#"{"schemaVersion":1,"schemaId":"hydronom.viz_scene_delta.v1","epoch":1,"baseRevision":0,"sequence":1,"isFullSnapshot":true,"simTimeSeconds":1,"units":"SI","axisConvention":"ENU","domain":0,"cameraMode":1,"localOriginX":0,"localOriginY":0,"localOriginZ":0,"visualWaveAmplitudeM":0,"underwaterFogDensity":0,"lidarRayCount":0,"vehicles":[{"vehicleId":"a]b\u00fc","profileId":"p","x":0,"y":0,"z":0,"rollDeg":0,"pitchDeg":0,"yawDeg":0,"thrusterRpmNorm":0,"isSimulated":false,"isRefereeOverlay":false}]}"#;
        let decoded = decode_viz_scene_delta_json(frame).unwrap();
        assert_eq!(decoded.vehicles[0].vehicle_id, "a]bü");
        assert!(!decoded.vehicles[0].is_simulated);
        for bad in [
            frame.replace("\"isSimulated\":false,", ""),
            frame.replace("\"domain\":0", "\"domain\":5"),
            frame.replace("\"epoch\":1", "\"epoch\":2,\"epoch\":1"),
        ] {
            assert!(decode_viz_scene_delta_json(&bad).is_err());
        }
        assert_eq!(decoded.overlay, SceneOverlayV1::default());
        let rich = frame.replace("\"vehicles\":", r#""route":[{"x":1,"y":2,"z":0}],"obstacles":[{"obstacleId":"b","x":3,"y":4,"z":0,"radiusM":0.5,"heightM":1}],"overlay":{"activeWaypoint":0,"estimate":null,"velocityWorldMps":{"x":1,"y":0,"z":0},"thrusters":[{"id":"t","thrustN":-2.5}]},"vehicles":"#);
        let rich = decode_viz_scene_delta_json(&rich).unwrap();
        assert_eq!((rich.route_points.len(), rich.obstacles.len(), rich.overlay.active_waypoint), (1, 1, Some(0)));
        assert_eq!(rich.overlay.thrust_n, [("t".to_string(), -2.5)]);
        assert!(rich.overlay.estimate.is_none());
    }
}
