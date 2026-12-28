//! Safe versioned C-ABI bridge (`hydronom-viz-ffi`) — HYD-F09-02 & HYD-Z02.
//! Zero panic across FFI boundary (`catch_unwind`), explicit ABI version handshake,
//! and verified 100x create/destroy surface lifecycle stress test.

use std::panic::catch_unwind;
use std::slice;

use hydronom_viz_core::parser::decode_viz_scene_delta_json;
use hydronom_viz_core::{DeltaApplyStatus, SceneWorld};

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
}
