//! Isolated Headless Cinematic Export Worker (`hydronom-viz-worker`) — HYD-F09-05 & HYD-Z04.
//!
//! Guarantees:
//! - Exact half-open interval `[0, duration_s)` sampling: 10.0 s at 30 fps = EXACTLY 300 frames, never overflows!
//! - Camera spline keyframe interpolation + multi-camera cuts synchronized to replay timestamp.
//! - Preserves deterministic frame sequence on disk when external video encoder (FFmpeg) is unavailable.
//! - Clean cooperative cancellation (`AtomicBool`): cancelled exports NEVER report `Completed`!

pub mod record;

use std::fs;
use std::path::Path;
use std::sync::atomic::{AtomicBool, Ordering};

use hydronom_viz_core::view::ViewCamera;
use hydronom_viz_core::{CameraMode, SceneDomainKind, SceneWorld, VizError, VizSceneDeltaV1};
#[cfg(test)]
use hydronom_viz_core::{Vec3f, VehicleNodeV1, VIZ_SCENE_SCHEMA_ID, VIZ_SCENE_SCHEMA_VERSION};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ExportOutcome {
    CompletedFrameSequence,
    CompletedWithVideoContainer,
    CancelledPartial,
    FailedInvalidConfig,
}

#[derive(Debug, Clone)]
pub struct CameraKeyframe {
    pub time_s: f64,
    pub mode: CameraMode,
    pub focus_x: f64,
    pub focus_y: f64,
}

#[derive(Debug, Clone)]
pub struct CinematicExportRequest {
    pub duration_s: f64,
    pub fps: u32,
    pub width: u32,
    pub height: u32,
    pub domain: SceneDomainKind,
    pub keyframes: Vec<CameraKeyframe>,
    pub encoder_available: bool,
    pub replay: Vec<VizSceneDeltaV1>,
    /// Profile geometry for the exported vehicles. Unknown profiles use a neutral hull.
    pub models: Vec<hydronom_viz_core::model::VehicleModel>,
}

#[derive(Debug, Clone)]
pub struct CinematicExportReport {
    pub outcome: ExportOutcome,
    pub expected_frame_count: u32,
    pub rendered_frame_count: u32,
    pub total_render_time_us: u64,
    pub frames_preserved_on_disk: bool,
    pub last_sampled_time_s: f64,
}

pub fn sample_camera_at(keyframes: &[CameraKeyframe], t: f64) -> (CameraMode, f64, f64) {
    if keyframes.is_empty() {
        return (CameraMode::Follow, 0.0, 0.0);
    }
    if t <= keyframes[0].time_s || keyframes.len() == 1 {
        return (
            keyframes[0].mode,
            keyframes[0].focus_x,
            keyframes[0].focus_y,
        );
    }
    for win in keyframes.windows(2) {
        let a = &win[0];
        let b = &win[1];
        if t >= a.time_s && t <= b.time_s {
            let span = (b.time_s - a.time_s).max(1e-9);
            let frac = ((t - a.time_s) / span).clamp(0.0, 1.0);
            let fx = a.focus_x + (b.focus_x - a.focus_x) * frac;
            let fy = a.focus_y + (b.focus_y - a.focus_y) * frac;
            return (a.mode, fx, fy);
        }
    }
    let last = &keyframes[keyframes.len() - 1];
    (last.mode, last.focus_x, last.focus_y)
}

pub fn run_headless_cinematic_export(
    request: &CinematicExportRequest,
    output_dir: &Path,
    cancel_flag: &AtomicBool,
) -> Result<CinematicExportReport, VizError> {
    if !request.duration_s.is_finite()
        || request.duration_s <= 0.0
        || request.fps == 0
        || request.fps > 240
    {
        return Ok(CinematicExportReport {
            outcome: ExportOutcome::FailedInvalidConfig,
            expected_frame_count: 0,
            rendered_frame_count: 0,
            total_render_time_us: 0,
            frames_preserved_on_disk: false,
            last_sampled_time_s: 0.0,
        });
    }

    // Half-open interval [0, duration_s): exact integer frame count (10.0s * 30fps = 300 frames, indices 0..299).
    let expected_frames = (request.duration_s * (request.fps as f64)).ceil() as u32;

    if cancel_flag.load(Ordering::SeqCst) {
        return Ok(CinematicExportReport {
            outcome: ExportOutcome::CancelledPartial,
            expected_frame_count: expected_frames,
            rendered_frame_count: 0,
            total_render_time_us: 0,
            frames_preserved_on_disk: false,
            last_sampled_time_s: 0.,
        });
    }
    let frames = &request.replay;
    if frames.len() < 2
        || frames.iter().any(|f| {
            !f.is_full_snapshot
                || f.validate().is_err()
                || f.vehicles.is_empty()
                || f.epoch != frames[0].epoch
                || f.domain != request.domain
        })
        || frames
            .windows(2)
            .any(|w| w[1].sim_time_s <= w[0].sim_time_s || w[1].sequence <= w[0].sequence)
        || request.duration_s > frames.last().unwrap().sim_time_s - frames[0].sim_time_s + 1e-8
        || expected_frames == 0
    {
        return Err(VizError::MalformedPayload);
    }
    let mut world = SceneWorld::new(request.width, request.height, 256)?;
    fs::create_dir(output_dir).map_err(|_| VizError::ExportFailed)?;
    for m in &request.models {
        world.set_model(m.clone());
    }
    let mut rgba = vec![0u8; request.width as usize * request.height as usize * 4];
    let mut report = CinematicExportReport {
        outcome: ExportOutcome::CancelledPartial,
        expected_frame_count: expected_frames,
        rendered_frame_count: 0,
        total_render_time_us: 0,
        frames_preserved_on_disk: false,
        last_sampled_time_s: 0.,
    };
    for idx in 0..expected_frames {
        if cancel_flag.load(Ordering::SeqCst) {
            return Ok(report);
        }
        let t = idx as f64 / request.fps as f64;
        let pos = frames
            .partition_point(|f| f.sim_time_s - frames[0].sim_time_s <= t)
            .saturating_sub(1);
        let mut scene = frames[pos].clone();
        if !request.keyframes.is_empty() {
            let (mode, x, y) = sample_camera_at(&request.keyframes, t);
            scene.camera_mode = mode;
            scene.local_origin_world_m.x = x;
            scene.local_origin_world_m.y = y;
        }
        world.view.camera = match scene.camera_mode {
            CameraMode::Free | CameraMode::Orbit => ViewCamera::Orbit,
            CameraMode::Follow => ViewCamera::Follow,
            CameraMode::Cinematic => ViewCamera::Cinematic,
        };
        world.view.time_s = t;
        world.trail.clear();
        world.trail.extend(frames[..=pos].iter().filter_map(|f| f.vehicles.first().map(|v| v.position_world_m)));
        world.apply_delta(&scene)?;
        hydronom_viz_core::gpu::render(&mut world, &mut rgba)?;
        let mut ppm = format!("P6\n{} {}\n255\n", request.width, request.height).into_bytes();
        ppm.reserve(rgba.len() / 4 * 3);
        for pixel in rgba.chunks_exact(4) {
            ppm.extend_from_slice(&pixel[..3]);
        }
        fs::write(output_dir.join(format!("frame_{idx:05}.ppm")), ppm)
            .map_err(|_| VizError::ExportFailed)?;
        report.rendered_frame_count += 1;
        report.total_render_time_us += world.stats.last_frame_time_us;
        report.frames_preserved_on_disk = true;
        report.last_sampled_time_s = t;
    }
    if cancel_flag.load(Ordering::SeqCst) {
        return Ok(report);
    }
    if !request.encoder_available {
        report.outcome = ExportOutcome::CompletedFrameSequence;
        return Ok(report);
    }
    let mut encoder = std::process::Command::new("ffmpeg");
    encoder.current_dir(output_dir).args([
        "-nostdin",
        "-v",
        "error",
        "-n",
        "-framerate",
        &request.fps.to_string(),
        "-i",
        "frame_%05d.ppm",
        "-frames:v",
        &expected_frames.to_string(),
        "-c:v",
        "libx264",
        "-pix_fmt",
        "yuv420p",
        "partial.mp4",
    ]);
    if !wait_process(encoder, cancel_flag)? {
        return Ok(report);
    }
    let mut decoder = std::process::Command::new("ffmpeg");
    decoder.current_dir(output_dir).args([
        "-nostdin",
        "-v",
        "error",
        "-xerror",
        "-i",
        "partial.mp4",
        "-map",
        "0:v:0",
        "-f",
        "framemd5",
        "decoded.md5",
    ]);
    if !wait_process(decoder, cancel_flag)? {
        return Ok(report);
    }
    let result =
        fs::read_to_string(output_dir.join("decoded.md5")).map_err(|_| VizError::ExportFailed)?;
    if result
        .lines()
        .filter(|s| !s.starts_with('#') && !s.is_empty())
        .count()
        != expected_frames as usize
        || !result.lines().any(|s| {
            s.starts_with("#dimensions")
                && s.ends_with(&format!("{}x{}", request.width, request.height))
        })
    {
        return Err(VizError::ExportFailed);
    }
    if cancel_flag.load(Ordering::SeqCst) {
        return Ok(report);
    }
    fs::rename(
        output_dir.join("partial.mp4"),
        output_dir.join("replay.mp4"),
    )
    .map_err(|_| VizError::ExportFailed)?;
    report.outcome = ExportOutcome::CompletedWithVideoContainer;
    Ok(report)
}
fn wait_process(mut cmd: std::process::Command, cancel: &AtomicBool) -> Result<bool, VizError> {
    let mut child = cmd.spawn().map_err(|_| VizError::ExportFailed)?;
    loop {
        if cancel.load(Ordering::SeqCst) {
            let _ = child.kill();
            let _ = child.wait();
            return Ok(false);
        }
        if let Some(status) = child.try_wait().map_err(|_| VizError::ExportFailed)? {
            return if status.success() {
                Ok(true)
            } else {
                Err(VizError::ExportFailed)
            };
        }
        std::thread::sleep(std::time::Duration::from_millis(20));
    }
}
#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn f09_05_and_z04_half_open_300_frames_encoder_fallback_and_cancellation() {
        let temp_dir = std::env::temp_dir().join("hydronom_viz_worker_z04_test");
        let _ = fs::remove_dir_all(&temp_dir);

        let req = CinematicExportRequest {
            duration_s: 10.0,
            fps: 30,
            width: 64,
            height: 48,
            domain: SceneDomainKind::SurfaceSea,
            keyframes: vec![
                CameraKeyframe {
                    time_s: 0.0,
                    mode: CameraMode::Follow,
                    focus_x: 0.0,
                    focus_y: 0.0,
                },
                CameraKeyframe {
                    time_s: 10.0,
                    mode: CameraMode::Cinematic,
                    focus_x: 20.0,
                    focus_y: 0.0,
                },
            ],
            encoder_available: false,
            replay: [0, 10]
                .iter()
                .map(|&t| VizSceneDeltaV1 {
                    schema_version: VIZ_SCENE_SCHEMA_VERSION,
                    schema_id: VIZ_SCENE_SCHEMA_ID.into(),
                    epoch: 1,
                    base_revision: 0,
                    sequence: t + 1,
                    is_full_snapshot: true,
                    sim_time_s: t as f64,
                    units: "SI".into(),
                    axis_convention: "ENU".into(),
                    domain: SceneDomainKind::SurfaceSea,
                    camera_mode: CameraMode::Follow,
                    local_origin_world_m: Vec3f::ZERO,
                    visual_wave_amplitude_m: 0.,
                    underwater_fog_density: 0.,
                    vehicles: vec![VehicleNodeV1 {
                        vehicle_id: "test".into(),
                        profile_id: "test".into(),
                        position_world_m: Vec3f::ZERO,
                        roll_deg: 0.,
                        pitch_deg: 0.,
                        yaw_deg: 0.,
                        thruster_rpm_norm: 0.,
                        is_simulated: true,
                        is_referee_overlay: false,
                    }],
                    obstacles: vec![],
                    route_points: vec![],
                    lidar_ray_count: 0,
                    overlay: Default::default(),
                    focus_vehicle_id: None,
                    vehicle_overlays: Default::default(),
                    waves: vec![],
                    water_visibility_m: 0.,
                })
                .collect(),
            models: vec![],
        };

        let cancel = AtomicBool::new(false);
        let report = run_headless_cinematic_export(&req, &temp_dir, &cancel).unwrap();
        assert_eq!(report.outcome, ExportOutcome::CompletedFrameSequence);
        assert_eq!(report.expected_frame_count, 300);
        assert_eq!(report.rendered_frame_count, 300);
        assert!(
            report.last_sampled_time_s < 10.0,
            "half-open last frame must not overflow"
        );
        assert!(report.frames_preserved_on_disk);
        assert_eq!(
            fs::metadata(temp_dir.join("frame_00299.ppm"))
                .unwrap()
                .len(),
            64 * 48 * 3 + 13
        );
        assert_ne!(
            fs::read(temp_dir.join("frame_00000.ppm")).unwrap(),
            fs::read(temp_dir.join("frame_00299.ppm")).unwrap()
        );
        assert!(!temp_dir.join("frame_00300.ppm").exists());

        // Negative: Cancelled export MUST NEVER report Completed!
        let cancel_now = AtomicBool::new(true);
        let cancelled = run_headless_cinematic_export(&req, &temp_dir, &cancel_now).unwrap();
        assert_eq!(cancelled.outcome, ExportOutcome::CancelledPartial);
        assert_eq!(cancelled.rendered_frame_count, 0);

        let _ = fs::remove_dir_all(&temp_dir);
    }
}
