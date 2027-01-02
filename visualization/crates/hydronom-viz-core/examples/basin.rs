//! Draws a river basin to a raw RGBA file, to look at it without the Studio.
//! usage: basin LAND.json WORKS.json OUT.rgba WIDTH HEIGHT x y z yaw pitch distance [key=value ...]
use hydronom_viz_core::land::{Land, Weather};
use hydronom_viz_core::view::{layer, ViewCamera, ViewSettings};
use hydronom_viz_core::{gpu, parser::decode_viz_scene_delta_json, SceneWorld};

fn main() {
    let a: Vec<String> = std::env::args().collect();
    let n = |i: usize| a[i].parse::<f64>().unwrap();
    let opt = |k: &str, d: f64| a.iter().find_map(|s| s.strip_prefix(&format!("{k}="))).map_or(d, |v| v.parse().unwrap());
    let (w, h) = (n(4) as u32, n(5) as u32);
    let start = std::time::Instant::now();
    let land = Land::parse(&std::fs::read_to_string(&a[1]).unwrap(), &std::fs::read_to_string(&a[2]).unwrap()).unwrap();
    eprintln!("land read in {} ms", start.elapsed().as_millis());
    let mut world = SceneWorld::new(w, h, 1024).unwrap();
    let json = r#"{"schemaVersion":1,"schemaId":"hydronom.viz_scene_delta.v1","epoch":1,"baseRevision":0,"sequence":1,"isFullSnapshot":true,"simTimeSeconds":0.5,"units":"SI","axisConvention":"ENU","domain":0,"cameraMode":1,"localOriginX":0,"localOriginY":0,"localOriginZ":0,"visualWaveAmplitudeM":0,"underwaterFogDensity":0,"lidarRayCount":0,"route":[],"obstacles":[],"vehicles":[]}"#;
    world.apply_delta(&decode_viz_scene_delta_json(json).unwrap()).unwrap();
    world.land = Some(std::sync::Arc::new(land));
    world.weather = Weather {
        rise_m: opt("rise", 0.), rain_mm_per_hour: opt("rain", 0.), cloud_share: opt("cloud", 0.35), flow_factor: opt("flow", 1.), soil_water: opt("soil", 0.3),
        wind_east: opt("wind", 4.), wind_north: 2., bridges_down: if opt("down", 0.) > 0. { vec!["kirik-kopru".into()] } else { vec![] },
    };
    world.water_visibility_m = opt("sight", 1.8);
    world.view = ViewSettings {
        camera: ViewCamera::Free, layers: layer::DEFAULT, target: [n(6), n(7), n(8)], yaw_deg: n(9), pitch_deg: n(10), distance_m: n(11), fov_deg: opt("fov", 50.), time_s: opt("t", 12.),
        visibility_m: opt("vis", 8000.), sun_azimuth_deg: opt("az", 130.), sun_elevation_deg: opt("sun", 32.), ..Default::default()
    };
    // Everything of a record: a scene as the Studio sends it, and the models of the vehicles.
    if let Some(file) = a.iter().find_map(|s| s.strip_prefix("scene=")) {
        world.apply_delta(&decode_viz_scene_delta_json(&std::fs::read_to_string(file).unwrap()).unwrap()).unwrap();
    }
    if let Some(file) = a.iter().find_map(|s| s.strip_prefix("models=")) {
        for line in std::fs::read_to_string(file).unwrap().lines() {
            let m = hydronom_viz_core::model::VehicleModel::parse(line).unwrap();
            world.set_model(m);
        }
    }
    let mut buf = vec![0u8; (w * h * 4) as usize];
    let first = std::time::Instant::now();
    gpu::render(&mut world, &mut buf).unwrap();
    eprintln!("first picture in {} ms", first.elapsed().as_millis());
    let again = std::time::Instant::now();
    for i in 0..20 {
        world.view.time_s += 0.02 * i as f64;
        gpu::render(&mut world, &mut buf).unwrap();
    }
    eprintln!("{:.1} ms a picture on {}", again.elapsed().as_secs_f64() * 50., gpu::adapter_name().unwrap());
    std::fs::write(&a[3], &buf).unwrap();
}
