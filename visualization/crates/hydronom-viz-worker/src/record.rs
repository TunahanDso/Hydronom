//! Renders frames that arrive on standard input. Each frame is one JSON line: camera view, new trail points and scene.
//! The result gets its final name only after the expected number of frames was written and, for a video, decoded again.
use hydronom_viz_core::view::{ViewCamera, ViewSettings};
use hydronom_viz_core::{gpu, model::VehicleModel, parser::decode_viz_scene_delta_json, SceneWorld, Vec3f};
use serde::Deserialize;
use std::fs::{self, File};
use std::io::{BufRead, BufWriter, Write};
use std::path::{Path, PathBuf};
use std::process::{Child, Command, Stdio};

/// Encoders by preference. The last one exists in every FFmpeg build, but it is not H.264.
const ENCODERS: [(&str, &[&str]); 4] = [
    ("libx264", &["-preset", "medium", "-crf", "18"]),
    ("libopenh264", &["-b:v", "16M"]),
    ("h264_mf", &["-b:v", "16M"]),
    ("mpeg4", &["-q:v", "2"]),
];

pub enum Format {
    /// A new directory with `frame_00000.png` and so on.
    Png,
    /// One file, encoded by this FFmpeg executable.
    Mp4 { ffmpeg: PathBuf },
}

pub struct Request {
    pub output: PathBuf,
    pub width: u32,
    pub height: u32,
    pub fps: u32,
    pub frames: u32,
    pub model: Option<VehicleModel>,
    pub format: Format,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
struct FrameLine {
    camera: u32,
    orthographic: bool,
    track_vehicle: bool,
    layers: u32,
    target: [f64; 3],
    yaw_deg: f64,
    pitch_deg: f64,
    distance_m: f64,
    fov_deg: f64,
    time_s: f64,
    wave_amplitude_m: f64,
    visibility_m: f64,
    sun_azimuth_deg: f64,
    sun_elevation_deg: f64,
    floor_depth_m: f64,
    /// Coordinates added to the path since the frame before.
    trail: Vec<[f64; 3]>,
    /// One `hydronom.viz_scene_delta.v1` document.
    scene: String,
}

impl FrameLine {
    fn view(&self) -> Result<ViewSettings, String> {
        let view = ViewSettings {
            camera: ViewCamera::from_u32(self.camera).ok_or("Unknown camera")?,
            orthographic: self.orthographic,
            track_vehicle: self.track_vehicle,
            layers: self.layers,
            target: self.target,
            yaw_deg: self.yaw_deg,
            pitch_deg: self.pitch_deg,
            distance_m: self.distance_m,
            fov_deg: self.fov_deg,
            time_s: self.time_s,
            wave_amplitude_m: self.wave_amplitude_m,
            visibility_m: self.visibility_m,
            sun_azimuth_deg: self.sun_azimuth_deg,
            sun_elevation_deg: self.sun_elevation_deg,
            floor_depth_m: self.floor_depth_m,
        };
        if view.is_valid() { Ok(view) } else { Err("Invalid view".into()) }
    }
}

enum Sink {
    Png(PathBuf),
    Video { encoder: Child, codec: &'static str },
}

/// Returns the name of the codec. `progress` receives the number of finished frames.
pub fn record(request: &Request, input: &mut dyn BufRead, progress: &mut dyn FnMut(u32)) -> Result<&'static str, String> {
    let r = request;
    if r.frames == 0 || !(1..=240).contains(&r.fps) || r.width % 2 != 0 || r.height % 2 != 0
        || !(64..=3840).contains(&r.width) || !(64..=2160).contains(&r.height)
    {
        return Err("Invalid size, frame rate or frame count".into());
    }
    if r.output.exists() {
        return Err(format!("{} already exists", r.output.display()));
    }
    let partial = partial_path(&r.output);
    let mut sink = match &r.format {
        Format::Png => {
            fs::create_dir(&partial).map_err(|e| format!("{}: {e}", partial.display()))?;
            Sink::Png(partial.clone())
        }
        Format::Mp4 { ffmpeg } => start_encoder(ffmpeg, r, &partial)?,
    };
    let drawn = draw(r, input, &mut sink, progress);
    let codec = match sink {
        Sink::Png(_) => {
            drawn?;
            "png"
        }
        Sink::Video { mut encoder, codec } => {
            drop(encoder.stdin.take()); // End of input.
            let status = encoder.wait().map_err(|e| e.to_string())?;
            if !status.success() {
                return Err(format!("FFmpeg failed ({status})"));
            }
            drawn?;
            let Format::Mp4 { ffmpeg } = &r.format else { unreachable!() };
            verify(ffmpeg, r, &partial)?;
            codec
        }
    };
    fs::rename(&partial, &r.output).map_err(|e| format!("{}: {e}", r.output.display()))?;
    Ok(codec)
}

/// `run.mp4` is written as `run.partial.mp4`, a directory `run` as `run.partial`.
pub fn partial_path(output: &Path) -> PathBuf {
    match output.extension() {
        Some(e) if e == "mp4" => output.with_extension("partial.mp4"),
        _ => {
            let mut name = output.as_os_str().to_owned();
            name.push(".partial");
            name.into()
        }
    }
}

fn draw(r: &Request, input: &mut dyn BufRead, sink: &mut Sink, progress: &mut dyn FnMut(u32)) -> Result<(), String> {
    let mut world = SceneWorld::new(r.width, r.height, 512).map_err(|e| format!("Renderer: {e:?}"))?;
    if let Some(model) = &r.model {
        world.set_model(model.clone());
    }
    let mut rgba = vec![0u8; r.width as usize * r.height as usize * 4];
    let mut line = String::new();
    for index in 0..r.frames {
        line.clear();
        if input.read_line(&mut line).map_err(|e| e.to_string())? == 0 {
            return Err(format!("Input ended after {index} of {} frames", r.frames));
        }
        let frame: FrameLine = serde_json::from_str(&line).map_err(|e| format!("Frame {index}: {e}"))?;
        let scene = decode_viz_scene_delta_json(&frame.scene).map_err(|e| format!("Frame {index}: {e:?}"))?;
        world.view = frame.view()?;
        world.trail.extend(frame.trail.iter().map(|p| Vec3f { x: p[0], y: p[1], z: p[2] }));
        world.apply_delta(&scene).map_err(|e| format!("Frame {index}: {e:?}"))?;
        gpu::render(&mut world, &mut rgba).map_err(|e| format!("Frame {index}: {e:?}"))?;
        match sink {
            Sink::Png(directory) => write_png(&directory.join(format!("frame_{index:05}.png")), r, &rgba)?,
            Sink::Video { encoder, .. } => encoder.stdin.as_mut().unwrap().write_all(&rgba).map_err(|e| format!("FFmpeg stopped reading: {e}"))?,
        }
        progress(index + 1);
    }
    Ok(())
}

fn write_png(file: &Path, r: &Request, rgba: &[u8]) -> Result<(), String> {
    let write = || -> Result<(), Box<dyn std::error::Error>> {
        let mut encoder = png::Encoder::new(BufWriter::new(File::create_new(file)?), r.width, r.height);
        encoder.set_color(png::ColorType::Rgb);
        encoder.set_depth(png::BitDepth::Eight);
        encoder.set_compression(png::Compression::Fast);
        let rgb: Vec<u8> = rgba.chunks_exact(4).flat_map(|p| [p[0], p[1], p[2]]).collect();
        let mut writer = encoder.write_header()?;
        writer.write_image_data(&rgb)?;
        writer.finish()?;
        Ok(())
    };
    write().map_err(|e| format!("{}: {e}", file.display()))
}

fn start_encoder(ffmpeg: &Path, r: &Request, partial: &Path) -> Result<Sink, String> {
    let list = Command::new(ffmpeg).args(["-hide_banner", "-encoders"]).stdin(Stdio::null()).output()
        .map_err(|e| format!("FFmpeg did not start ({}): {e}", ffmpeg.display()))?;
    let list = String::from_utf8_lossy(&list.stdout).into_owned();
    let (codec, options) = ENCODERS.into_iter().find(|(name, _)| list.lines().any(|l| l.split_whitespace().nth(1) == Some(name)))
        .ok_or("This FFmpeg has no H.264 or MPEG-4 encoder")?;
    let encoder = Command::new(ffmpeg)
        .args(["-hide_banner", "-v", "error", "-n", "-f", "rawvideo", "-pix_fmt", "rgba", "-s", &format!("{}x{}", r.width, r.height)])
        .args(["-framerate", &r.fps.to_string(), "-i", "-", "-an", "-c:v", codec])
        .args(options)
        .args(["-vf", "scale=out_color_matrix=bt709:out_range=tv", "-pix_fmt", "yuv420p", "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709"])
        .args(["-movflags", "+faststart", "-f", "mp4"])
        .arg(partial)
        .stdin(Stdio::piped()).stdout(Stdio::null()).spawn().map_err(|e| format!("FFmpeg did not start: {e}"))?;
    Ok(Sink::Video { encoder, codec })
}

/// Decodes the whole file and compares frame count, size and frame rate.
fn verify(ffmpeg: &Path, r: &Request, file: &Path) -> Result<(), String> {
    let out = Command::new(ffmpeg).args(["-hide_banner", "-nostdin", "-v", "error", "-xerror", "-i"]).arg(file)
        .args(["-map", "0:v:0", "-f", "framemd5", "-"]).stdin(Stdio::null()).output().map_err(|e| e.to_string())?;
    let text = String::from_utf8_lossy(&out.stdout);
    let frames = text.lines().filter(|l| !l.starts_with('#') && !l.trim().is_empty()).count();
    let has = |key: &str, value: String| text.lines().any(|l| l.starts_with(key) && l.ends_with(&value));
    if out.status.success() && frames == r.frames as usize && has("#dimensions", format!(" {}x{}", r.width, r.height)) && has("#tb", format!(" 1/{}", r.fps)) {
        return Ok(());
    }
    Err(format!("The finished video did not pass the check: {frames} of {} frames decoded. {}", r.frames, String::from_utf8_lossy(&out.stderr).trim()))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn line(i: u32) -> String {
        let scene = format!(r#"{{"schemaVersion":1,"schemaId":"hydronom.viz_scene_delta.v1","epoch":1,"baseRevision":0,"sequence":{},"isFullSnapshot":true,"simTimeSeconds":{},"units":"SI","axisConvention":"ENU","domain":0,"cameraMode":1,"localOriginX":0.0,"localOriginY":0.0,"localOriginZ":0.0,"visualWaveAmplitudeM":0.0,"underwaterFogDensity":0.0,"lidarRayCount":0,"vehicles":[{{"vehicleId":"v","profileId":"p","x":{i}.0,"y":0.0,"z":0.0,"rollDeg":0.0,"pitchDeg":0.0,"yawDeg":0.0,"thrusterRpmNorm":0.0,"isSimulated":true,"isRefereeOverlay":false}}]}}"#, i + 1, i as f64 * 0.1);
        serde_json::json!({
            "camera": 0, "orthographic": false, "trackVehicle": false, "layers": 1024, "target": [0.0, 0.0, 0.0], "yawDeg": 200.0, "pitchDeg": 20.0, "distanceM": 8.0,
            "fovDeg": 50.0, "timeS": 0.0, "waveAmplitudeM": 0.1, "visibilityM": 0.0, "sunAzimuthDeg": 200.0, "sunElevationDeg": 40.0, "floorDepthM": 6.0,
            "trail": [[i as f64, 0.0, 0.0]], "scene": scene
        }).to_string() + "\n"
    }

    fn request(name: &str, format: Format) -> Request {
        let output = std::env::temp_dir().join(format!("hydronom_record_{}_{name}", std::process::id()));
        Request { output, width: 128, height: 72, fps: 30, frames: 3, model: None, format }
    }

    #[test]
    fn png_frames_hold_the_moving_picture_and_a_short_input_never_gets_the_final_name() {
        let r = request("png", Format::Png);
        let input: String = (0..3).map(line).collect();
        let mut seen = vec![];
        assert_eq!(record(&r, &mut input.as_bytes(), &mut |n| seen.push(n)).unwrap(), "png");
        assert_eq!(seen, [1, 2, 3]);
        let read = |i: u32| {
            let mut reader = png::Decoder::new(std::io::BufReader::new(File::open(r.output.join(format!("frame_{i:05}.png"))).unwrap())).read_info().unwrap();
            let mut pixels = vec![0; reader.output_buffer_size().unwrap()];
            let info = reader.next_frame(&mut pixels).unwrap();
            assert_eq!((info.width, info.height, pixels.len()), (128, 72, 128 * 72 * 3));
            pixels
        };
        assert_ne!(read(0), read(2));
        assert!(record(&r, &mut input.as_bytes(), &mut |_| {}).unwrap_err().contains("already exists"));
        fs::remove_dir_all(&r.output).unwrap();

        assert!(record(&r, &mut line(0).as_bytes(), &mut |_| {}).unwrap_err().contains("after 1 of 3"));
        assert!(!r.output.exists());
        fs::remove_dir_all(partial_path(&r.output)).unwrap();
    }

    #[test]
    fn a_missing_encoder_is_an_error_before_anything_is_drawn() {
        let r = request("none.mp4", Format::Mp4 { ffmpeg: "no-such-ffmpeg".into() });
        let mut drawn = 0;
        assert!(record(&r, &mut "".as_bytes(), &mut |_| drawn += 1).unwrap_err().contains("did not start"));
        assert!(drawn == 0 && !r.output.exists() && !partial_path(&r.output).exists());
    }
}
