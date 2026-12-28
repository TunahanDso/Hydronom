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
    if args.get(1).map(String::as_str) == Some("record") {
        return record_from_stdin(&args[2..]);
    }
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

/// `record OUTPUT WIDTH HEIGHT FPS FRAMES MODEL|- [FFMPEG]`. Without FFmpeg the output is a directory of PNG files.
fn record_from_stdin(args: &[String]) -> Result<(), String> {
    use record::{Format, Request};
    let [output, width, height, fps, frames, model, encoder @ ..] = args else {
        return Err("usage: hydronom-viz-worker record OUTPUT WIDTH HEIGHT FPS FRAMES MODEL|- [FFMPEG]".into());
    };
    let number = |s: &String| s.parse::<u32>().map_err(|e| format!("{s}: {e}"));
    let model = if model == "-" { None } else {
        let json = std::fs::read_to_string(model).map_err(|e| e.to_string())?;
        Some(VehicleModel::parse(&json).map_err(|e| format!("Vehicle model: {e:?}"))?)
    };
    let request = Request {
        output: output.into(), width: number(width)?, height: number(height)?, fps: number(fps)?, frames: number(frames)?, model,
        format: encoder.first().map_or(Format::Png, |f| Format::Mp4 { ffmpeg: f.into() }),
    };
    let codec = record::record(&request, &mut std::io::stdin().lock(), &mut |n| println!("frame {n}"))?;
    println!("done {codec}");
    Ok(())
}
