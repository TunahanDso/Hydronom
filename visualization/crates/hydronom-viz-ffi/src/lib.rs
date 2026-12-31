//! Safe versioned C-ABI bridge (`hydronom-viz-ffi`) — HYD-F09-02 & HYD-Z02.
//! Zero panic across FFI boundary (`catch_unwind`), explicit ABI version handshake,
//! and verified 100x create/destroy surface lifecycle stress test.

use std::panic::catch_unwind;
use std::slice;

use hydronom_viz_core::parser::decode_viz_scene_delta_json;
use hydronom_viz_core::view::{self, ViewCamera, ViewSettings};
use hydronom_viz_core::{fleet, gpu, mesh_import, model::VehicleModel, DeltaApplyStatus, SceneWorld, Vec3f};

pub const VIZ_ABI_VERSION: u32 = 1;

pub const VIZ_OK: i32 = 0;
pub const VIZ_ERR_NULL_PTR: i32 = -1;
pub const VIZ_ERR_INVALID_ARGS: i32 = -2;
pub const VIZ_ERR_DECODE: i32 = -3;
pub const VIZ_STATUS_NEEDS_FULL_SNAPSHOT: i32 = 1;
pub const VIZ_STATUS_IGNORED_STALE: i32 = 2;

#[repr(C)]
#[derive(Debug, Clone, Copy, Default)]
pub struct VizFrameStatsC {
    pub frame_count: u64,
    pub last_frame_time_us: u64,
    pub active_vehicles: u32,
    pub active_obstacles: u32,
    pub active_lidar_rays: u32,
    pub allocated_vram_bytes: u64,
    pub needs_full_snapshot_count: u64,
}

/// Operator view. Additive to ABI v1: `struct_size` guards the layout.
#[repr(C)]
#[derive(Debug, Clone, Copy)]
pub struct VizViewC {
    pub struct_size: u32,
    pub camera: u32,
    pub flags: u32,
    pub layers: u32,
    pub target_x: f64,
    pub target_y: f64,
    pub target_z: f64,
    pub yaw_deg: f64,
    pub pitch_deg: f64,
    pub distance_m: f64,
    pub fov_deg: f64,
    pub time_s: f64,
    pub wave_amplitude_m: f64,
    pub visibility_m: f64,
    pub sun_azimuth_deg: f64,
    pub sun_elevation_deg: f64,
    pub floor_depth_m: f64,
}

pub const VIZ_VIEW_ORTHOGRAPHIC: u32 = 1;
pub const VIZ_VIEW_TRACK_VEHICLE: u32 = 2;
pub const VIZ_MAX_TRAIL_POINTS: usize = 100_000;

pub struct VizContext {
    world: SceneWorld,
}

#[no_mangle]
pub extern "C" fn viz_abi_version() -> u32 {
    VIZ_ABI_VERSION
}

#[no_mangle]
pub extern "C" fn viz_create(
    abi_version: u32,
    width: u32,
    height: u32,
    max_vram_mb: u32,
) -> *mut VizContext {
    if abi_version != VIZ_ABI_VERSION {
        return std::ptr::null_mut();
    }
    match catch_unwind(|| SceneWorld::new(width, height, max_vram_mb as usize)) {
        Ok(Ok(world)) => Box::into_raw(Box::new(VizContext { world })),
        _ => std::ptr::null_mut(),
    }
}

#[no_mangle]
pub unsafe extern "C" fn viz_resize(ctx: *mut VizContext, width: u32, height: u32) -> i32 {
    if ctx.is_null() {
        return VIZ_ERR_NULL_PTR;
    }
    match catch_unwind(std::panic::AssertUnwindSafe(|| {
        let context = &mut *ctx;
        context.world.resize(width, height)
    })) {
        Ok(Ok(())) => VIZ_OK,
        _ => VIZ_ERR_INVALID_ARGS,
    }
}

#[no_mangle]
pub unsafe extern "C" fn viz_apply_delta(
    ctx: *mut VizContext,
    json_ptr: *const u8,
    json_len: usize,
) -> i32 {
    if ctx.is_null() || json_ptr.is_null() || json_len == 0 {
        return VIZ_ERR_NULL_PTR;
    }
    match catch_unwind(std::panic::AssertUnwindSafe(|| {
        let context = &mut *ctx;
        let bytes = slice::from_raw_parts(json_ptr, json_len);
        let text = std::str::from_utf8(bytes).map_err(|_| VIZ_ERR_DECODE)?;
        let delta = decode_viz_scene_delta_json(text).map_err(|_| VIZ_ERR_DECODE)?;
        match context.world.apply_delta(&delta) {
            Ok(DeltaApplyStatus::Applied) => Ok(VIZ_OK),
            Ok(DeltaApplyStatus::NeedsFullSnapshot) => Ok(VIZ_STATUS_NEEDS_FULL_SNAPSHOT),
            Ok(DeltaApplyStatus::IgnoredStaleSequence) => Ok(VIZ_STATUS_IGNORED_STALE),
            Err(_) => Err(VIZ_ERR_DECODE),
        }
    })) {
        Ok(Ok(code)) => code,
        Ok(Err(code)) => code,
        Err(_) => VIZ_ERR_DECODE,
    }
}

#[no_mangle]
pub unsafe extern "C" fn viz_render_frame(
    ctx: *mut VizContext,
    out_rgba: *mut u8,
    out_len: usize,
) -> i32 {
    if ctx.is_null() || out_rgba.is_null() || out_len == 0 {
        return VIZ_ERR_NULL_PTR;
    }
    match catch_unwind(std::panic::AssertUnwindSafe(|| {
        let context = &mut *ctx;
        let buf = slice::from_raw_parts_mut(out_rgba, out_len);
        hydronom_viz_core::gpu::render(&mut context.world, buf)
    })) {
        Ok(Ok(_)) => VIZ_OK,
        _ => VIZ_ERR_INVALID_ARGS,
    }
}

#[no_mangle]
pub unsafe extern "C" fn viz_get_stats(
    ctx: *const VizContext,
    out_stats: *mut VizFrameStatsC,
) -> i32 {
    if ctx.is_null() || out_stats.is_null() {
        return VIZ_ERR_NULL_PTR;
    }
    let s = (&*ctx).world.stats;
    *out_stats = VizFrameStatsC {
        frame_count: s.frame_count,
        last_frame_time_us: s.last_frame_time_us,
        active_vehicles: s.active_vehicles,
        active_obstacles: s.active_obstacles,
        active_lidar_rays: s.active_lidar_rays,
        allocated_vram_bytes: s.allocated_vram_bytes,
        needs_full_snapshot_count: s.needs_full_snapshot_count,
    };
    VIZ_OK
}

/// Applies `body` to a live context and turns a panic into an argument error.
unsafe fn with_context(ctx: *mut VizContext, body: impl FnOnce(&mut SceneWorld) -> i32) -> i32 {
    if ctx.is_null() {
        return VIZ_ERR_NULL_PTR;
    }
    catch_unwind(std::panic::AssertUnwindSafe(|| body(&mut (*ctx).world))).unwrap_or(VIZ_ERR_INVALID_ARGS)
}

#[no_mangle]
pub unsafe extern "C" fn viz_set_view(ctx: *mut VizContext, view: *const VizViewC) -> i32 {
    if view.is_null() {
        return VIZ_ERR_NULL_PTR;
    }
    if std::ptr::read_unaligned(view as *const u32) as usize != std::mem::size_of::<VizViewC>() {
        return VIZ_ERR_INVALID_ARGS;
    }
    let v = std::ptr::read_unaligned(view);
    with_context(ctx, |world| {
        let Some(camera) = ViewCamera::from_u32(v.camera) else { return VIZ_ERR_INVALID_ARGS };
        let next = ViewSettings {
            camera,
            orthographic: v.flags & VIZ_VIEW_ORTHOGRAPHIC != 0,
            track_vehicle: v.flags & VIZ_VIEW_TRACK_VEHICLE != 0,
            layers: v.layers,
            target: [v.target_x, v.target_y, v.target_z],
            yaw_deg: v.yaw_deg,
            pitch_deg: v.pitch_deg,
            distance_m: v.distance_m,
            fov_deg: v.fov_deg,
            time_s: v.time_s,
            wave_amplitude_m: v.wave_amplitude_m,
            visibility_m: v.visibility_m,
            sun_azimuth_deg: v.sun_azimuth_deg,
            sun_elevation_deg: v.sun_elevation_deg,
            floor_depth_m: v.floor_depth_m,
        };
        if !next.is_valid() {
            return VIZ_ERR_INVALID_ARGS;
        }
        world.view = next;
        VIZ_OK
    })
}

#[no_mangle]
pub unsafe extern "C" fn viz_set_vehicle_model(ctx: *mut VizContext, json_ptr: *const u8, json_len: usize) -> i32 {
    if json_ptr.is_null() || json_len == 0 {
        return VIZ_ERR_NULL_PTR;
    }
    let bytes = slice::from_raw_parts(json_ptr, json_len);
    with_context(ctx, |world| match std::str::from_utf8(bytes).ok().and_then(|t| VehicleModel::parse(t).ok()) {
        Some(m) => {
            world.set_model(m);
            VIZ_OK
        }
        None => VIZ_ERR_DECODE,
    })
}

/// Checks a glTF file without a context. Writes a UTF-8 JSON report and returns its length, or a negative error.
/// The bounds are metres in vehicle axes (x forward, y left, z up) before any user scale.
#[no_mangle]
pub unsafe extern "C" fn viz_inspect_mesh(path: *const u8, path_len: usize, out: *mut u8, capacity: usize) -> isize {
    if path.is_null() || out.is_null() || path_len == 0 {
        return VIZ_ERR_NULL_PTR as isize;
    }
    let Ok(path) = std::str::from_utf8(slice::from_raw_parts(path, path_len)) else { return VIZ_ERR_INVALID_ARGS as isize };
    let result = catch_unwind(|| mesh_import::load(std::path::Path::new(path))).unwrap_or_else(|_| Err("The file could not be read".into()));
    let report = match result {
        Ok(m) => serde_json::json!({ "ok": true, "triangles": m.vertices.len() / 3, "min": m.min, "max": m.max, "warnings": m.warnings }),
        Err(e) => serde_json::json!({ "ok": false, "error": e }),
    }.to_string();
    if report.len() > capacity {
        return VIZ_ERR_INVALID_ARGS as isize;
    }
    std::ptr::copy_nonoverlapping(report.as_ptr(), out, report.len());
    report.len() as isize
}

/// Replaces the past track. `xyz` holds `count` world ENU triples and may be null when `count` is zero.
#[no_mangle]
pub unsafe extern "C" fn viz_set_trail(ctx: *mut VizContext, xyz: *const f64, count: usize) -> i32 {
    if count > 0 && xyz.is_null() {
        return VIZ_ERR_NULL_PTR;
    }
    if count > VIZ_MAX_TRAIL_POINTS {
        return VIZ_ERR_INVALID_ARGS;
    }
    let values: &[f64] = if count == 0 { &[] } else { slice::from_raw_parts(xyz, count * 3) };
    with_context(ctx, |world| {
        if values.iter().any(|v| !v.is_finite()) {
            return VIZ_ERR_INVALID_ARGS;
        }
        world.trail.clear();
        world.trail.extend(values.chunks_exact(3).map(|p| Vec3f { x: p[0], y: p[1], z: p[2] }));
        VIZ_OK
    })
}

/// Ground of the scene: `columns` × `rows` heights in metres, west to east and then south to north. No points removes it.
#[no_mangle]
pub unsafe extern "C" fn viz_set_terrain(ctx: *mut VizContext, min_x: f64, min_y: f64, step_m: f64, columns: u32, rows: u32, heights: *const f32) -> i32 {
    let count = columns as usize * rows as usize;
    if count > 0 && heights.is_null() {
        return VIZ_ERR_NULL_PTR;
    }
    if count > fleet::MAX_TERRAIN_POINTS {
        return VIZ_ERR_INVALID_ARGS;
    }
    let values: &[f32] = if count == 0 { &[] } else { slice::from_raw_parts(heights, count) };
    with_context(ctx, |world| {
        if count == 0 {
            world.terrain = None;
            return VIZ_OK;
        }
        match fleet::Terrain::new([min_x, min_y], step_m, columns as usize, rows as usize, values) {
            Ok(t) => {
                world.terrain = Some(t);
                VIZ_OK
            }
            Err(_) => VIZ_ERR_INVALID_ARGS,
        }
    })
}

/// Land of a river basin: `land` is what `FleetSim land` writes, `works` the part `Basin` of the scene with bridges, roads and buildings. No bytes removes it.
#[no_mangle]
pub unsafe extern "C" fn viz_set_land(ctx: *mut VizContext, land: *const u8, land_len: usize, works: *const u8, works_len: usize) -> i32 {
    if land_len == 0 {
        return with_context(ctx, |world| {
            world.land = None;
            VIZ_OK
        });
    }
    if land.is_null() || works.is_null() {
        return VIZ_ERR_NULL_PTR;
    }
    let (land, works) = (slice::from_raw_parts(land, land_len), slice::from_raw_parts(works, works_len));
    with_context(ctx, |world| match (std::str::from_utf8(land), std::str::from_utf8(works)) {
        (Ok(l), Ok(k)) => match hydronom_viz_core::land::Land::parse(l, k) {
            Ok(made) => {
                world.land = Some(std::sync::Arc::new(made));
                VIZ_OK
            }
            Err(_) => VIZ_ERR_DECODE,
        },
        _ => VIZ_ERR_DECODE,
    })
}

/// Rain, clouds, wind and the state of the river for the frame that is shown, see `land::Weather`.
#[no_mangle]
pub unsafe extern "C" fn viz_set_weather(ctx: *mut VizContext, json_ptr: *const u8, json_len: usize) -> i32 {
    if json_ptr.is_null() || json_len == 0 {
        return VIZ_ERR_NULL_PTR;
    }
    let bytes = slice::from_raw_parts(json_ptr, json_len);
    with_context(ctx, |world| match std::str::from_utf8(bytes).ok().and_then(|t| hydronom_viz_core::land::Weather::parse(t).ok()) {
        Some(w) => {
            world.weather = w;
            VIZ_OK
        }
        None => VIZ_ERR_DECODE,
    })
}

/// Replaces one of the lists of coloured paths. `json` is an array of paths, see `fleet::PathV1`.
#[no_mangle]
pub unsafe extern "C" fn viz_set_paths(ctx: *mut VizContext, slot: u32, json_ptr: *const u8, json_len: usize) -> i32 {
    if json_ptr.is_null() || json_len == 0 {
        return VIZ_ERR_NULL_PTR;
    }
    if slot as usize >= fleet::PATH_SLOTS {
        return VIZ_ERR_INVALID_ARGS;
    }
    let bytes = slice::from_raw_parts(json_ptr, json_len);
    with_context(ctx, |world| match std::str::from_utf8(bytes).ok().and_then(|t| fleet::parse_paths(t).ok()) {
        Some(paths) => {
            world.paths[slot as usize] = paths;
            VIZ_OK
        }
        None => VIZ_ERR_DECODE,
    })
}

/// World point to pixel. Returns `VIZ_ERR_INVALID_ARGS` when the point is not in front of the camera.
#[no_mangle]
pub unsafe extern "C" fn viz_project(ctx: *mut VizContext, x: f64, y: f64, z: f64, out_xy: *mut f64) -> i32 {
    if out_xy.is_null() {
        return VIZ_ERR_NULL_PTR;
    }
    with_context(ctx, |world| write_pair(view::project(world, [x, y, z]), out_xy))
}

/// Pixel to the horizontal plane at `plane_z`.
#[no_mangle]
pub unsafe extern "C" fn viz_unproject(ctx: *mut VizContext, px: f64, py: f64, plane_z: f64, out_xy: *mut f64) -> i32 {
    if out_xy.is_null() {
        return VIZ_ERR_NULL_PTR;
    }
    with_context(ctx, |world| write_pair(view::unproject(world, px, py, plane_z), out_xy))
}

unsafe fn write_pair(value: Option<[f64; 2]>, out: *mut f64) -> i32 {
    match value {
        Some(v) if v.iter().all(|c| c.is_finite()) => {
            std::ptr::copy_nonoverlapping(v.as_ptr(), out, 2);
            VIZ_OK
        }
        _ => VIZ_ERR_INVALID_ARGS,
    }
}

/// Line of sight through a pixel. Writes the start point and the unit direction, six values.
#[no_mangle]
pub unsafe extern "C" fn viz_ray(ctx: *mut VizContext, px: f64, py: f64, out_six: *mut f64) -> i32 {
    if out_six.is_null() {
        return VIZ_ERR_NULL_PTR;
    }
    with_context(ctx, |world| match view::ray(world, px, py) {
        Some((from, dir)) => {
            std::ptr::copy_nonoverlapping(from.as_ptr(), out_six, 3);
            std::ptr::copy_nonoverlapping(dir.as_ptr(), out_six.add(3), 3);
            VIZ_OK
        }
        None => VIZ_ERR_INVALID_ARGS,
    })
}

/// World point of the vehicle surface under a pixel, three values. `VIZ_ERR_INVALID_ARGS` when the pixel shows no vehicle.
#[no_mangle]
pub unsafe extern "C" fn viz_pick_vehicle(ctx: *mut VizContext, px: f64, py: f64, out_xyz: *mut f64) -> i32 {
    if out_xyz.is_null() {
        return VIZ_ERR_NULL_PTR;
    }
    with_context(ctx, |world| match view::pick_vehicle(world, px, py) {
        Some(p) => {
            std::ptr::copy_nonoverlapping(p.as_ptr(), out_xyz, 3);
            VIZ_OK
        }
        None => VIZ_ERR_INVALID_ARGS,
    })
}

/// Copies the UTF-8 adapter name and returns its byte length. Zero means no frame has been drawn yet.
#[no_mangle]
pub unsafe extern "C" fn viz_adapter_name(out: *mut u8, capacity: usize) -> usize {
    if out.is_null() {
        return 0;
    }
    let name = catch_unwind(gpu::adapter_name).ok().flatten().unwrap_or_default();
    let mut n = name.len().min(capacity);
    while !name.is_char_boundary(n) {
        n -= 1;
    }
    std::ptr::copy_nonoverlapping(name.as_ptr(), out, n);
    n
}

#[no_mangle]
pub unsafe extern "C" fn viz_destroy(ctx: *mut VizContext) {
    if !ctx.is_null() {
        let _ = Box::from_raw(ctx);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn f09_02_and_z02_abi_handshake_rejects_mismatch_and_survives_100x_lifecycle() {
        assert_eq!(viz_abi_version(), VIZ_ABI_VERSION);

        // ABI mismatch MUST return null safely!
        let bad = viz_create(999, 128, 128, 32);
        assert!(bad.is_null());

        // 100x create -> resize -> apply delta (valid + corrupt) -> render -> stats -> destroy (HYD-Z02).
        let valid = br#"{"schemaVersion":1,"schemaId":"hydronom.viz_scene_delta.v1","epoch":1,"baseRevision":0,"sequence":1,"isFullSnapshot":true,"simTimeSeconds":0.5,"units":"SI","axisConvention":"ENU","domain":0,"cameraMode":1,"localOriginX":0.0,"localOriginY":0.0,"localOriginZ":0.0,"visualWaveAmplitudeM":0.2,"underwaterFogDensity":0.0,"lidarRayCount":32,"vehicles":[{"vehicleId":"v1","profileId":"p1","x":1.0,"y":2.0,"z":0.0,"rollDeg":0.0,"pitchDeg":0.0,"yawDeg":0.0,"thrusterRpmNorm":0.5,"isSimulated":true,"isRefereeOverlay":false}]}"#;
        let corrupt = b"{not-json";

        for _ in 0..100 {
            let ctx = viz_create(VIZ_ABI_VERSION, 64, 48, 32);
            assert!(!ctx.is_null());
            unsafe {
                assert_eq!(viz_resize(ctx, 80, 60), VIZ_OK);
                assert_eq!(viz_resize(ctx, 0, 0), VIZ_ERR_INVALID_ARGS);
                assert_eq!(viz_apply_delta(ctx, corrupt.as_ptr(), corrupt.len()), VIZ_ERR_DECODE);
                assert_eq!(viz_apply_delta(ctx, valid.as_ptr(), valid.len()), VIZ_OK);

                let mut rgba = vec![0u8; 80 * 60 * 4];
                assert_eq!(viz_render_frame(ctx, rgba.as_mut_ptr(), rgba.len()), VIZ_OK);

                let mut stats = VizFrameStatsC::default();
                assert_eq!(viz_get_stats(ctx, &mut stats), VIZ_OK);
                assert_eq!(stats.frame_count, 1);
                assert_eq!(stats.active_vehicles, 1);

                viz_destroy(ctx);
            }
        }
    }

    #[test]
    fn view_model_and_trail_reject_bad_input_and_accept_good_input() {
        unsafe {
            let ctx = viz_create(VIZ_ABI_VERSION, 64, 48, 32);
            let mut v = VizViewC {
                struct_size: std::mem::size_of::<VizViewC>() as u32, camera: 0, flags: 0, layers: 0,
                target_x: 0., target_y: 0., target_z: 0., yaw_deg: 30., pitch_deg: 40., distance_m: 10., fov_deg: 50., time_s: 0.,
                wave_amplitude_m: 0., visibility_m: 0., sun_azimuth_deg: 0., sun_elevation_deg: 40., floor_depth_m: 5.,
            };
            assert_eq!(viz_set_view(ctx, &v), VIZ_OK);
            assert_eq!(viz_set_view(std::ptr::null_mut(), &v), VIZ_ERR_NULL_PTR);
            let mut xy = [0f64; 2];
            assert_eq!(viz_project(ctx, 0., 0., 0., xy.as_mut_ptr()), VIZ_OK);
            assert!((xy[0] - 32.).abs() < 0.01 && (xy[1] - 24.).abs() < 0.01);
            assert_eq!(viz_unproject(ctx, 32., 24., 0., xy.as_mut_ptr()), VIZ_OK);
            assert!(xy.iter().all(|c| c.abs() < 0.01));
            v.camera = 99;
            assert_eq!(viz_set_view(ctx, &v), VIZ_ERR_INVALID_ARGS);
            v.camera = 1;
            v.struct_size = 8;
            assert_eq!(viz_set_view(ctx, &v), VIZ_ERR_INVALID_ARGS);
            assert_eq!(viz_set_vehicle_model(ctx, b"{}".as_ptr(), 2), VIZ_ERR_DECODE);
            let mut report = [0u8; 512];
            let missing = b"no-such-file.glb";
            let n = viz_inspect_mesh(missing.as_ptr(), missing.len(), report.as_mut_ptr(), report.len());
            assert!(n > 0 && std::str::from_utf8(&report[..n as usize]).unwrap().contains("\"ok\":false"));
            assert_eq!(viz_set_trail(ctx, [0., 0., f64::NAN].as_ptr(), 1), VIZ_ERR_INVALID_ARGS);
            assert_eq!(viz_set_trail(ctx, [0., 0., 0., 1., 0., 0.].as_ptr(), 2), VIZ_OK);
            assert_eq!(viz_set_trail(ctx, std::ptr::null(), 0), VIZ_OK);
            viz_destroy(ctx);
        }
    }
}
