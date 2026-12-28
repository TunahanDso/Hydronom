//! Renders reference stills and measures the 1080p frame time including CPU readback.
//! usage: scene_preview OUTPUT_DIRECTORY VEHICLE_MODEL.json [seconds]
use hydronom_viz_core::view::{layer, ViewCamera, ViewSettings};
use hydronom_viz_core::{gpu, model::VehicleModel, parser::decode_viz_scene_delta_json, SceneDomainKind, SceneWorld, Vec3f};
use std::{fs, path::Path, time::Instant};

fn save(path: &Path, w: u32, h: u32, rgba: &[u8]) {
    let mut data = format!("P6\n{w} {h}\n255\n").into_bytes();
    rgba.chunks_exact(4).for_each(|p| data.extend_from_slice(&p[..3]));
    fs::write(path, data).unwrap();
}

fn main() {
    let args: Vec<String> = std::env::args().collect();
    let out = Path::new(&args[1]);
    fs::create_dir_all(out).unwrap();
    let model = VehicleModel::parse(&fs::read_to_string(&args[2]).unwrap()).unwrap();
    let json = r#"{"schemaVersion":1,"schemaId":"hydronom.viz_scene_delta.v1","epoch":1,"baseRevision":0,"sequence":1,"isFullSnapshot":true,"simTimeSeconds":0.5,"units":"SI","axisConvention":"ENU","domain":0,"cameraMode":1,"localOriginX":0,"localOriginY":0,"localOriginZ":0,"visualWaveAmplitudeM":0,"underwaterFogDensity":0,"lidarRayCount":0,"route":[{"x":6,"y":0,"z":0},{"x":14,"y":6,"z":0},{"x":4,"y":12,"z":0}],"obstacles":[{"obstacleId":"b","x":7,"y":4,"z":0,"radiusM":0.4,"heightM":0.9}],"overlay":{"geofenceRadiusM":18,"acceptanceRadiusM":0.8,"activeWaypoint":1,"estimate":{"position":{"x":7.2,"y":0.9,"z":0},"rollDeg":0,"pitchDeg":0,"yawDeg":40,"positionStdM":0.15},"velocityWorldMps":{"x":0.8,"y":0.6,"z":0},"forceBodyN":{"x":14,"y":0,"z":0},"thrusters":[{"id":"port_thruster","thrustN":9},{"id":"starboard_thruster","thrustN":5}]},"vehicles":[{"vehicleId":"v","profileId":"PROFILE","x":7.05,"y":0.85,"z":0,"rollDeg":0,"pitchDeg":0,"yawDeg":37,"thrusterRpmNorm":0,"isSimulated":true,"isRefereeOverlay":false}]}"#
        .replace("PROFILE", &model.profile_id);
    let delta = decode_viz_scene_delta_json(&json).unwrap();
    let (w, h) = (1920, 1080);
    let mut world = SceneWorld::new(w, h, 512).unwrap();
    world.set_model(model.clone());
    world.apply_delta(&delta).unwrap();
    world.trail = (0..140).map(|i| {
        let t = i as f64 / 139.;
        Vec3f { x: 7.05 * t, y: 0.85 * t.powi(6), z: 0. }
    }).collect();
    let mut buf = vec![0u8; (w * h * 4) as usize];
    let base = ViewSettings { distance_m: 3.4 * model.length_m, time_s: 3., ..Default::default() };
    let shots = [
        ("follow", SceneDomainKind::SurfaceSea, base),
        ("engineering", SceneDomainKind::SurfaceSea, ViewSettings { layers: u32::MAX, distance_m: 4., pitch_deg: 32., ..base }),
        ("top", SceneDomainKind::SurfaceSea, ViewSettings { camera: ViewCamera::Top, orthographic: true, track_vehicle: false, target: [7., 5., 0.], distance_m: 28., layers: layer::DEFAULT | layer::GRID | layer::GEOFENCE, ..base }),
        ("onboard", SceneDomainKind::SurfaceSea, ViewSettings { camera: ViewCamera::Onboard, yaw_deg: 0., pitch_deg: 10., ..base }),
        ("underwater", SceneDomainKind::Underwater, ViewSettings { pitch_deg: 8., floor_depth_m: 3., ..base }),
        ("ground", SceneDomainKind::GroundTerrain, base),
        ("air", SceneDomainKind::AerialSky, ViewSettings { pitch_deg: 12., ..base }),
        ("dusk", SceneDomainKind::SurfaceSea, ViewSettings { sun_elevation_deg: 6., sun_azimuth_deg: 60., wave_amplitude_m: 0.12, pitch_deg: 9., ..base }),
    ];
    for (name, domain, view) in shots {
        world.view = view;
        world.domain = domain;
        gpu::render(&mut world, &mut buf).unwrap();
        save(&out.join(format!("{name}.ppm")), w, h, &buf);
    }
    println!("adapter: {}", gpu::adapter_name().unwrap());
    let seconds: f64 = args.get(3).and_then(|s| s.parse().ok()).unwrap_or(5.);
    for (name, _, view) in &shots[..2] {
        world.view = *view;
        world.domain = SceneDomainKind::SurfaceSea;
        let (start, mut ms) = (Instant::now(), Vec::new());
        while start.elapsed().as_secs_f64() < seconds {
            world.view.time_s = start.elapsed().as_secs_f64();
            let t = Instant::now();
            gpu::render(&mut world, &mut buf).unwrap();
            ms.push(t.elapsed().as_secs_f64() * 1000.);
        }
        ms.sort_by(f64::total_cmp);
        let q = |p: f64| ms[((ms.len() - 1) as f64 * p) as usize];
        println!("{w}x{h} {name}: {} frames, p50 {:.2} ms, p95 {:.2} ms, p99 {:.2} ms, {:.0} fps mean", ms.len(), q(0.5), q(0.95), q(0.99), ms.len() as f64 / start.elapsed().as_secs_f64());
    }
}
