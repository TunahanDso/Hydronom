use hydronom_viz_core::model::VehicleModel;
use hydronom_viz_core::parser::decode_viz_scene_delta_json;
use hydronom_viz_worker::*;
use std::{
    env,
    fs::File,
    io::{BufRead, BufReader},
    path::Path,
    sync::atomic::AtomicBool,
};
fn main() -> Result<(), String> {
    let args: Vec<_> = env::args().collect();
    if !matches!(args.len(), 4 | 5) || !matches!(args[3].as_str(), "frames" | "mp4") {
        return Err("usage: hydronom-viz-worker scene.ndjson NEW_DIRECTORY frames|mp4 [vehicle-model.json]".into());
    }
    let models = match args.get(4) {
        Some(path) => {
            let json = std::fs::read_to_string(path).map_err(|e| e.to_string())?;
            vec![VehicleModel::parse(&json).map_err(|e| format!("Vehicle model: {e:?}"))?]
        }
        None => vec![],
    };
    let file = File::open(&args[1]).map_err(|e| e.to_string())?;
    if file.metadata().map_err(|e| e.to_string())?.len() > 256 * 1024 * 1024 {
        return Err("Replay exceeds 256 MiB".into());
    }
    let mut replay = Vec::new();
    for line in BufReader::new(file).lines() {
        let line = line.map_err(|e| e.to_string())?;
        replay.push(decode_viz_scene_delta_json(&line).map_err(|e| format!("{e:?}"))?);
    }
    if replay.len() < 2 {
        return Err("Need at least two full snapshots".into());
    }
    let request = CinematicExportRequest {
        duration_s: replay.last().unwrap().sim_time_s - replay[0].sim_time_s,
        fps: 30,
        width: 960,
        height: 540,
        domain: replay[0].domain,
        keyframes: vec![],
        encoder_available: args[3] == "mp4",
        replay,
        models,
    };
    let result =
        run_headless_cinematic_export(&request, Path::new(&args[2]), &AtomicBool::new(false))
            .map_err(|e| format!("{e:?}"))?;
    println!("{result:?}");
    if !matches!(
        result.outcome,
        ExportOutcome::CompletedWithVideoContainer | ExportOutcome::CompletedFrameSequence
    ) {
        return Err("Export incomplete".into());
    }
    Ok(())
}
