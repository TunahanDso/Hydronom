//! Frame time of the renderer including the readback to the CPU, per picture size and load.
//! usage: frame_times [VEHICLE_MODEL.json] [seconds per case]
use hydronom_viz_core::view::{layer, ViewCamera, ViewSettings};
use hydronom_viz_core::{gpu, model::VehicleModel, parser::decode_viz_scene_delta_json, SceneWorld, Vec3f};
use std::time::Instant;

fn world(w: u32, h: u32, objects: usize, trail: usize, model: Option<&VehicleModel>) -> SceneWorld {
    let profile = model.map_or("profile", |m| &m.profile_id);
    let obstacles: Vec<String> = (0..objects)
        .map(|i| {
            let (x, y) = ((i % 20) as f64 * 3. - 28., (i / 20) as f64 * 3. - 14.);
            let kind = ["buoy", "obstacle", "gate", "mission_object"][i % 4];
            format!(r#"{{"obstacleId":"o{i:03}","kind":"{kind}","x":{x},"y":{y},"z":0,"radiusM":0.4,"heightM":0.9,"widthM":1.5}}"#)
        })
        .collect();
    let json = format!(
        r#"{{"schemaVersion":1,"schemaId":"hydronom.viz_scene_delta.v1","epoch":1,"baseRevision":0,"sequence":1,"isFullSnapshot":true,"simTimeSeconds":0.5,"units":"SI","axisConvention":"ENU","domain":0,"cameraMode":1,"localOriginX":0,"localOriginY":0,"localOriginZ":0,"visualWaveAmplitudeM":0,"underwaterFogDensity":0,"lidarRayCount":0,"route":[{{"x":6,"y":0,"z":0}},{{"x":14,"y":6,"z":0}}],"obstacles":[{}],"overlay":{{"geofenceRadiusM":40,"acceptanceRadiusM":0.8,"activeWaypoint":1,"estimate":{{"position":{{"x":0.1,"y":0.1,"z":0}},"rollDeg":0,"pitchDeg":0,"yawDeg":3,"positionStdM":0.15}},"velocityWorldMps":{{"x":0.8,"y":0.6,"z":0}},"forceBodyN":{{"x":14,"y":0,"z":0}}}},"vehicles":[{{"vehicleId":"v","profileId":"{profile}","x":0,"y":0,"z":0,"rollDeg":0,"pitchDeg":0,"yawDeg":0,"thrusterRpmNorm":0,"isSimulated":true,"isRefereeOverlay":false}}]}}"#,
        obstacles.join(",")
    );
    let mut world = SceneWorld::new(w, h, 1024).unwrap();
    if let Some(m) = model {
        world.set_model(m.clone());
    }
    world.apply_delta(&decode_viz_scene_delta_json(&json).unwrap()).unwrap();
    world.trail = (0..trail).map(|i| Vec3f { x: (i as f64 * 0.01).sin() * 12., y: (i as f64 * 0.013).cos() * 9., z: 0. }).collect();
    world
}

fn main() {
    let args: Vec<String> = std::env::args().collect();
    let model = args.get(1).filter(|p| p.as_str() != "-").map(|p| VehicleModel::parse(&std::fs::read_to_string(p).unwrap()).unwrap());
    let seconds: f64 = args.get(2).and_then(|s| s.parse().ok()).unwrap_or(3.);
    let base = ViewSettings { distance_m: 6., wave_amplitude_m: 0.06, ..Default::default() };
    let all = ViewSettings { layers: u32::MAX & !layer::NEUTRAL & !layer::HIDE_TRUTH, ..base };
    println!("| Picture | Load | Frames | p50 ms | p95 ms | p99 ms | Over 16.7 ms | Video memory MiB |\n|---|---|---|---|---|---|---|---|");
    for (w, h) in [(1366, 768), (1920, 1080), (2560, 1440)] {
        let cases: [(&str, Vec<SceneWorld>, ViewSettings); 5] = [
            ("mission, 4 objects", vec![world(w, h, 4, 200, model.as_ref())], base),
            ("all layers", vec![world(w, h, 4, 200, model.as_ref())], all),
            ("200 objects", vec![world(w, h, 200, 200, model.as_ref())], base),
            ("trail of 4096 points", vec![world(w, h, 4, 4096, model.as_ref())], base),
            ("two views, half each", vec![world(w / 2, h, 4, 200, model.as_ref()), world(w / 2 - 2, h, 4, 200, model.as_ref())], base),
        ];
        for (name, mut worlds, view) in cases {
            let mut buf = vec![0u8; (w * h * 4) as usize];
            let (mut ms, start) = (Vec::new(), Instant::now());
            // The first frames create buffers and are not counted.
            for i in 0.. {
                if i == 10 {
                    ms.clear();
                }
                let t = Instant::now();
                for (n, world) in worlds.iter_mut().enumerate() {
                    world.view = ViewSettings { camera: if n == 1 { ViewCamera::Top } else { view.camera }, time_s: start.elapsed().as_secs_f64(), ..view };
                    gpu::render(world, &mut buf).unwrap();
                }
                ms.push(t.elapsed().as_secs_f64() * 1000.);
                if i > 60 && start.elapsed().as_secs_f64() > seconds {
                    break;
                }
            }
            let late = ms.iter().filter(|m| **m > 1000. / 60.).count();
            ms.sort_by(f64::total_cmp);
            let q = |p: f64| ms[((ms.len() - 1) as f64 * p) as usize];
            let memory: u64 = worlds.iter().map(|w| w.stats.allocated_vram_bytes).sum::<u64>() / 1048576;
            println!("| {w}×{h} | {name} | {} | {:.2} | {:.2} | {:.2} | {late} | {memory} |", ms.len(), q(0.5), q(0.95), q(0.99));
        }
    }
    println!("\nAdapter: {}", gpu::adapter_name().unwrap());
}
