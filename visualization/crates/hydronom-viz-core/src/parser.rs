//! Typed decoding shared by the C ABI and the isolated worker.
use crate::{CameraMode, SceneDomainKind, Vec3f, VehicleNodeV1, VizError, VizSceneDeltaV1};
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
        obstacles: Vec::new(),
        route_points: Vec::new(),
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
    }
}
