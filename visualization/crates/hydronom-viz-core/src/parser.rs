//! Zero-panic, zero-dependency strict JSON parser for `VizSceneDeltaV1` matching C# `Hydronom.Contracts.VizSceneDeltaV1`.

use crate::{
    CameraMode, SceneDomainKind, Vec3f, VehicleNodeV1, VizError, VizSceneDeltaV1,
};

pub fn decode_viz_scene_delta_json(raw: &str) -> Result<VizSceneDeltaV1, VizError> {
    let trimmed = raw.trim();
    if !trimmed.starts_with('{') || !trimmed.ends_with('}') {
        return Err(VizError::MalformedPayload);
    }

    let schema_version = extract_u64(trimmed, "schemaVersion").ok_or(VizError::MalformedPayload)? as u32;
    let schema_id = extract_string(trimmed, "schemaId").ok_or(VizError::MalformedPayload)?;
    let epoch = extract_u64(trimmed, "epoch").ok_or(VizError::MalformedPayload)?;
    let base_revision = extract_u64(trimmed, "baseRevision").unwrap_or(0);
    let sequence = extract_u64(trimmed, "sequence").ok_or(VizError::MalformedPayload)?;
    let is_full_snapshot = extract_bool(trimmed, "isFullSnapshot").ok_or(VizError::MalformedPayload)?;
    let sim_time_s = extract_f64(trimmed, "simTimeSeconds").ok_or(VizError::MalformedPayload)?;
    let units = extract_string(trimmed, "units").ok_or(VizError::MalformedPayload)?;
    let axis_convention = extract_string(trimmed, "axisConvention").ok_or(VizError::MalformedPayload)?;
    let domain_code = extract_u64(trimmed, "domain").unwrap_or(0);
    let camera_code = extract_u64(trimmed, "cameraMode").unwrap_or(1);
    let local_origin_world_m = Vec3f {
        x: extract_f64(trimmed, "localOriginX").unwrap_or(0.0),
        y: extract_f64(trimmed, "localOriginY").unwrap_or(0.0),
        z: extract_f64(trimmed, "localOriginZ").unwrap_or(0.0),
    };
    let visual_wave_amplitude_m = extract_f64(trimmed, "visualWaveAmplitudeM").unwrap_or(0.0);
    let underwater_fog_density = extract_f64(trimmed, "underwaterFogDensity").unwrap_or(0.0);
    let lidar_ray_count = extract_u64(trimmed, "lidarRayCount").unwrap_or(0) as u32;

    let domain = match domain_code {
        0 => SceneDomainKind::SurfaceSea,
        1 => SceneDomainKind::Underwater,
        2 => SceneDomainKind::GroundTerrain,
        _ => SceneDomainKind::AerialSky,
    };
    let camera_mode = match camera_code {
        0 => CameraMode::Free,
        1 => CameraMode::Follow,
        2 => CameraMode::Orbit,
        _ => CameraMode::Cinematic,
    };

    let vehicles = parse_vehicles_array(trimmed)?;

    let delta = VizSceneDeltaV1 {
        schema_version,
        schema_id,
        epoch,
        base_revision,
        sequence,
        is_full_snapshot,
        sim_time_s,
        units,
        axis_convention,
        domain,
        camera_mode,
        local_origin_world_m,
        visual_wave_amplitude_m,
        underwater_fog_density,
        vehicles,
        obstacles: Vec::new(),
        route_points: Vec::new(),
        lidar_ray_count,
    };

    delta.validate()?;
    Ok(delta)
}

fn parse_vehicles_array(json: &str) -> Result<Vec<VehicleNodeV1>, VizError> {
    let key = "\"vehicles\"";
    let Some(idx) = json.find(key) else {
        return Ok(Vec::new());
    };
    let rest = &json[idx + key.len()..];
    let Some(open_arr) = rest.find('[') else {
        return Err(VizError::MalformedPayload);
    };
    let Some(close_arr) = rest[open_arr..].find(']') else {
        return Err(VizError::MalformedPayload);
    };
    let body = rest[open_arr + 1..open_arr + close_arr].trim();
    if body.is_empty() {
        return Ok(Vec::new());
    }

    let mut vehicles = Vec::new();
    let mut cursor = 0usize;
    while let Some(rel_start) = body[cursor..].find('{') {
        let obj_start = cursor + rel_start;
        let Some(rel_end) = body[obj_start..].find('}') else {
            return Err(VizError::MalformedPayload);
        };
        let obj = &body[obj_start..=obj_start + rel_end];
        let vehicle_id = extract_string(obj, "vehicleId").ok_or(VizError::MalformedPayload)?;
        let profile_id = extract_string(obj, "profileId").unwrap_or_default();
        let x = extract_f64(obj, "x").ok_or(VizError::MalformedPayload)?;
        let y = extract_f64(obj, "y").ok_or(VizError::MalformedPayload)?;
        let z = extract_f64(obj, "z").ok_or(VizError::MalformedPayload)?;
        let roll_deg = extract_f64(obj, "rollDeg").unwrap_or(0.0);
        let pitch_deg = extract_f64(obj, "pitchDeg").unwrap_or(0.0);
        let yaw_deg = extract_f64(obj, "yawDeg").unwrap_or(0.0);
        let thruster_rpm_norm = extract_f64(obj, "thrusterRpmNorm").unwrap_or(0.0);
        let is_simulated = extract_bool(obj, "isSimulated").unwrap_or(true);
        let is_referee_overlay = extract_bool(obj, "isRefereeOverlay").unwrap_or(false);
        vehicles.push(VehicleNodeV1 {
            vehicle_id,
            profile_id,
            position_world_m: Vec3f { x, y, z },
            roll_deg,
            pitch_deg,
            yaw_deg,
            thruster_rpm_norm,
            is_simulated,
            is_referee_overlay,
        });
        cursor = obj_start + rel_end + 1;
    }

    Ok(vehicles)
}

fn find_value_slice<'a>(json: &'a str, key: &str) -> Option<&'a str> {
    let needle = format!("\"{key}\"");
    let pos = json.find(&needle)?;
    let after_key = &json[pos + needle.len()..];
    let colon = after_key.find(':')?;
    Some(after_key[colon + 1..].trim_start())
}

fn extract_string(json: &str, key: &str) -> Option<String> {
    let s = find_value_slice(json, key)?;
    let stripped = s.strip_prefix('"')?;
    let end = stripped.find('"')?;
    Some(stripped[..end].to_string())
}

fn extract_bool(json: &str, key: &str) -> Option<bool> {
    let s = find_value_slice(json, key)?;
    if s.starts_with("true") {
        Some(true)
    } else if s.starts_with("false") {
        Some(false)
    } else {
        None
    }
}

fn extract_u64(json: &str, key: &str) -> Option<u64> {
    let s = find_value_slice(json, key)?;
    let end = s
        .find(|c: char| !c.is_ascii_digit())
        .unwrap_or(s.len());
    if end == 0 {
        return None;
    }
    s[..end].parse::<u64>().ok()
}

fn extract_f64(json: &str, key: &str) -> Option<f64> {
    let s = find_value_slice(json, key)?;
    let end = s
        .find(|c: char| !(c.is_ascii_digit() || matches!(c, '-' | '+' | '.' | 'e' | 'E')))
        .unwrap_or(s.len());
    if end == 0 {
        return None;
    }
    s[..end].parse::<f64>().ok()
}
