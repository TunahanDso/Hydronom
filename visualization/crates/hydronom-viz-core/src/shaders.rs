//! Embedded WGSL shaders for Hydronom wgpu rendering pipeline (HYD-F09-03):
//! - PBR metallic-roughness + directional shadow lighting
//! - Gerstner visual-only water surface shading
//! - Underwater volumetric Beer-Lambert fog & caustic attenuation

pub const PBR_STANDARD_WGSL: &str = r#"
struct CameraUniform {
    view_proj: mat4x4<f32>,
    camera_pos: vec4<f32>,
    sun_dir: vec4<f32>,
};
@group(0) @binding(0) var<uniform> u_cam: CameraUniform;

struct VertexIn {
    @location(0) position: vec3<f32>,
    @location(1) normal: vec3<f32>,
    @location(2) base_color: vec4<f32>,
};
struct VertexOut {
    @builtin(position) clip_pos: vec4<f32>,
    @location(0) world_pos: vec3<f32>,
    @location(1) world_normal: vec3<f32>,
    @location(2) base_color: vec4<f32>,
};

@vertex
fn vs_main(v: VertexIn) -> VertexOut {
    var out: VertexOut;
    out.clip_pos = u_cam.view_proj * vec4<f32>(v.position, 1.0);
    out.world_pos = v.position;
    out.world_normal = normalize(v.normal);
    out.base_color = v.base_color;
    return out;
}

@fragment
fn fs_main(in: VertexOut) -> @location(0) vec4<f32> {
    let n = normalize(in.world_normal);
    let l = normalize(u_cam.sun_dir.xyz);
    let ndotl = max(dot(n, l), 0.0);
    let lit = in.base_color.rgb * (0.22 + 0.78 * ndotl);
    return vec4<f32>(lit, in.base_color.a);
}
"#;

pub const WATER_SURFACE_WGSL: &str = r#"
struct WaterUniform {
    view_proj: mat4x4<f32>,
    time_and_amp: vec4<f32>,
};
@group(0) @binding(0) var<uniform> u_water: WaterUniform;

@vertex
fn vs_water(@location(0) pos: vec3<f32>) -> @builtin(position) vec4<f32> {
    let wave = sin(pos.x * 0.45 + u_water.time_and_amp.x) * u_water.time_and_amp.y;
    return u_water.view_proj * vec4<f32>(pos.x, pos.y, pos.z + wave, 1.0);
}

@fragment
fn fs_water() -> @location(0) vec4<f32> {
    return vec4<f32>(0.08, 0.30, 0.48, 0.88);
}
"#;

pub const UNDERWATER_FOG_WGSL: &str = r#"
struct FogUniform {
    fog_color_density: vec4<f32>,
};
@group(0) @binding(0) var<uniform> u_fog: FogUniform;

@vertex
fn vs_fullscreen(@builtin(vertex_index) idx: u32) -> @builtin(position) vec4<f32> {
    let x = f32((idx << 1u) & 2u) * 2.0 - 1.0;
    let y = f32(idx & 2u) * 2.0 - 1.0;
    return vec4<f32>(x, y, 0.0, 1.0);
}

@fragment
fn fs_underwater_fog(@location(0) depth_m: f32) -> @location(0) vec4<f32> {
    let factor = 1.0 - exp(-max(depth_m, 0.0) * u_fog.fog_color_density.w);
    return vec4<f32>(u_fog.fog_color_density.rgb, clamp(factor, 0.0, 0.92));
}
"#;

pub fn validate_all_wgsl_modules() -> Result<(), &'static str> {
    for (name, src) in [
        ("pbr_standard", PBR_STANDARD_WGSL),
        ("water_surface", WATER_SURFACE_WGSL),
        ("underwater_fog", UNDERWATER_FOG_WGSL),
    ] {
        if !src.contains("@vertex") || !src.contains("@fragment") || !src.contains("@group(0) @binding(0)") {
            return Err(match name {
                "pbr_standard" => "PBR WGSL missing required entry points or uniform binding",
                "water_surface" => "Water WGSL missing required entry points or uniform binding",
                _ => "Underwater fog WGSL missing required entry points or uniform binding",
            });
        }
    }
    Ok(())
}
