use crate::{shaders, SceneDomainKind, SceneWorld, VizError};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use wgpu::{self as w, util::DeviceExt};

struct SurfaceTargets {
    width: u32,
    height: u32,
    stride: u32,
    bytes: u64,
    color: w::Texture,
    depth: w::Texture,
    output: w::Buffer,
}

struct Renderer {
    device: w::Device,
    queue: w::Queue,
    pipeline: w::RenderPipeline,
    device_lost: Arc<AtomicBool>,
    targets: Option<SurfaceTargets>,
}

static GPU: Mutex<Option<Renderer>> = Mutex::new(None);
const FORMAT: w::TextureFormat = w::TextureFormat::Rgba8Unorm;

/// Drops the active GPU device and cached render targets so the next render cleanly re-acquires
/// the wgpu adapter, device, and pipeline (used on device loss or explicit recovery tests).
pub fn reset_device_for_recovery() {
    if let Ok(mut guard) = GPU.lock() {
        *guard = None;
    }
}

impl Renderer {
    async fn init() -> Result<Self, VizError> {
        let instance = w::Instance::default();
        let adapter = instance
            .request_adapter(&w::RequestAdapterOptions::default())
            .await
            .ok_or(VizError::AdapterUnavailable)?;
        eprintln!("Hydronom wgpu adapter: {:?}", adapter.get_info());
        let (device, queue) = adapter
            .request_device(
                &w::DeviceDescriptor {
                    required_limits: w::Limits::downlevel_defaults()
                        .using_resolution(adapter.limits()),
                    ..Default::default()
                },
                None,
            )
            .await
            .map_err(|_| VizError::AdapterUnavailable)?;
        let device_lost = Arc::new(AtomicBool::new(false));
        let lost_flag = Arc::clone(&device_lost);
        device.set_device_lost_callback(move |reason, message| {
            eprintln!("Hydronom wgpu device lost ({reason:?}): {message}");
            lost_flag.store(true, Ordering::SeqCst);
        });
        device.push_error_scope(w::ErrorFilter::Validation);
        let shader = device.create_shader_module(w::ShaderModuleDescriptor {
            label: Some("vehicle"),
            source: w::ShaderSource::Wgsl(shaders::PBR_STANDARD_WGSL.into()),
        });
        for source in [shaders::WATER_SURFACE_WGSL, shaders::UNDERWATER_FOG_WGSL] {
            let _module = device.create_shader_module(w::ShaderModuleDescriptor {
                label: Some("environment"),
                source: w::ShaderSource::Wgsl(source.into()),
            });
        }
        let pipeline = device.create_render_pipeline(&w::RenderPipelineDescriptor {
            label: Some("ENU scene"),
            layout: None,
            vertex: w::VertexState {
                module: &shader,
                entry_point: "vs_main",
                buffers: &[w::VertexBufferLayout {
                    array_stride: 40,
                    step_mode: w::VertexStepMode::Vertex,
                    attributes: &w::vertex_attr_array![0=>Float32x3,1=>Float32x3,2=>Float32x4],
                }],
            },
            fragment: Some(w::FragmentState {
                module: &shader,
                entry_point: "fs_main",
                targets: &[Some(FORMAT.into())],
            }),
            primitive: Default::default(),
            multisample: Default::default(),
            multiview: None,
            depth_stencil: Some(w::DepthStencilState {
                format: w::TextureFormat::Depth32Float,
                depth_write_enabled: true,
                depth_compare: w::CompareFunction::LessEqual,
                stencil: Default::default(),
                bias: Default::default(),
            }),
        });
        if let Some(err) = device.pop_error_scope().await {
            eprintln!("{err}");
            return Err(VizError::AdapterUnavailable);
        }
        Ok(Self {
            device,
            queue,
            pipeline,
            device_lost,
            targets: None,
        })
    }

    fn ensure_targets(&mut self, width: u32, height: u32, stride: u32, bytes: u64) -> &SurfaceTargets {
        let needs_rebuild = match &self.targets {
            Some(t) => t.width != width || t.height != height || t.stride != stride || t.bytes != bytes,
            None => true,
        };
        if needs_rebuild {
            let size = w::Extent3d {
                width,
                height,
                depth_or_array_layers: 1,
            };
            let make_tex = |format, usage| {
                self.device.create_texture(&w::TextureDescriptor {
                    label: None,
                    size,
                    mip_level_count: 1,
                    sample_count: 1,
                    dimension: w::TextureDimension::D2,
                    format,
                    usage,
                    view_formats: &[],
                })
            };
            self.targets = Some(SurfaceTargets {
                width,
                height,
                stride,
                bytes,
                color: make_tex(FORMAT, w::TextureUsages::RENDER_ATTACHMENT | w::TextureUsages::COPY_SRC),
                depth: make_tex(w::TextureFormat::Depth32Float, w::TextureUsages::RENDER_ATTACHMENT),
                output: self.device.create_buffer(&w::BufferDescriptor {
                    label: None,
                    size: bytes,
                    usage: w::BufferUsages::MAP_READ | w::BufferUsages::COPY_DST,
                    mapped_at_creation: false,
                }),
            });
        }
        self.targets.as_ref().unwrap()
    }
}
fn mesh(world: &SceneWorld) -> Vec<[f32; 10]> {
    let mut data = Vec::new();
    let mut triangle = |a: [f32; 3], b: [f32; 3], c: [f32; 3], rgb: [f32; 3]| {
        let u = [b[0] - a[0], b[1] - a[1], b[2] - a[2]];
        let v = [c[0] - a[0], c[1] - a[1], c[2] - a[2]];
        let n = [
            u[1] * v[2] - u[2] * v[1],
            u[2] * v[0] - u[0] * v[2],
            u[0] * v[1] - u[1] * v[0],
        ];
        for p in [a, b, c] {
            data.push([
                p[0], p[1], p[2], n[0], n[1], n[2], rgb[0], rgb[1], rgb[2], 1.,
            ]);
        }
    };
    let base = match world.domain {
        SceneDomainKind::SurfaceSea => [0.043, 0.32, 0.49],
        SceneDomainKind::Underwater => [0.02, 0.17, 0.23],
        SceneDomainKind::GroundTerrain => [0.31, 0.42, 0.27],
        SceneDomainKind::AerialSky => [0.48, 0.69, 0.91],
    };
    let o = world.local_origin_world_m;
    for i in -13..13 {
        for j in -13..13 {
            let x = i as f32 - (o.x % 2.) as f32;
            let y = j as f32 - (o.y % 2.) as f32;
            let z = -1.5;
            let shade = if (i + j) % 2 == 0 { 1. } else { 0.91 };
            let col = base.map(|c| c * shade);
            triangle([x, y, z], [x + 1., y, z], [x, y + 1., z], col);
            triangle([x + 1., y, z], [x + 1., y + 1., z], [x, y + 1., z], col);
        }
    }
    for v in world.vehicles.values() {
        let p = v.position_world_m.sub(o);
        let (s, c) = v.yaw_deg.to_radians().sin_cos();
        let (sp, cp) = v.pitch_deg.to_radians().sin_cos();
        let (sr, cr) = v.roll_deg.to_radians().sin_cos();
        let point = |x: f64, y: f64, z: f64| {
            let (y, z) = (y * cr - z * sr, y * sr + z * cr);
            let (x, z) = (x * cp + z * sp, z * cp - x * sp);
            [
                (p.x + x * c - y * s) as f32,
                (p.y + y * c + x * s) as f32,
                (p.z + z) as f32,
            ]
        };
        let tip = point(1.6, 0., 0.);
        let l = point(-1., 0.7, 0.);
        let r = point(-1., -0.7, 0.);
        let top = point(-0.35, 0., 0.8);
        let bottom = point(-0.35, 0., -0.35);
        let col = if v.is_referee_overlay {
            [1., 0.2, 0.7]
        } else if v.is_simulated {
            [1., 0.61, 0.12]
        } else {
            [0.16, 1., 0.72]
        };
        for (a, b) in [(tip, l), (l, r), (r, tip)] {
            triangle(a, b, top, col);
            triangle(b, a, bottom, [0.75, 0.8, 0.84]);
        }
    }
    data
}
pub fn render(world: &mut SceneWorld, out: &mut [u8]) -> Result<(), VizError> {
    let (width, height) = (world.width, world.height);
    let stride = (width * 4).div_ceil(256) * 256;
    let size = w::Extent3d {
        width,
        height,
        depth_or_array_layers: 1,
    };
    let bytes = stride as u64 * height as u64;
    if out.len() < width as usize * height as usize * 4 {
        return Err(VizError::InvalidSurfaceDimensions);
    }
    if bytes * 3 + 400000 + world.vehicles.len() as u64 * 720 > world.budget.max_vram_bytes as u64 {
        return Err(VizError::VramBudgetExceeded);
    }
    let mut gpu_guard = GPU.lock().unwrap_or_else(|e| e.into_inner());
    let needs_init = match gpu_guard.as_ref() {
        Some(existing) => existing.device_lost.load(Ordering::SeqCst),
        None => true,
    };
    if needs_init {
        *gpu_guard = Some(pollster::block_on(Renderer::init())?);
    }
    let gpu = gpu_guard.as_mut().ok_or(VizError::AdapterUnavailable)?;
    if width.max(height) > gpu.device.limits().max_texture_dimension_2d
        || bytes > gpu.device.limits().max_buffer_size
    {
        return Err(VizError::InvalidSurfaceDimensions);
    }
    let start = std::time::Instant::now();
    gpu.ensure_targets(width, height, stride, bytes);
    let d = &gpu.device;
    let targets = gpu.targets.as_ref().unwrap();
    let color = &targets.color;
    let depth = &targets.depth;
    let output = &targets.output;
    let aspect = height as f32 / width as f32;
    let matrix: [f32; 24] = [
        0.14 * aspect,
        -0.06,
        -0.012,
        0.,
        0.09 * aspect,
        0.096,
        0.019,
        0.,
        0.,
        0.13,
        -0.024,
        0.,
        0.,
        0.,
        0.5,
        1.,
        0.,
        0.,
        10.,
        1.,
        0.4,
        -0.5,
        1.,
        0.,
    ];
    let uniform = d.create_buffer_init(&w::util::BufferInitDescriptor {
        label: None,
        contents: bytemuck::cast_slice(&matrix),
        usage: w::BufferUsages::UNIFORM,
    });
    let group = d.create_bind_group(&w::BindGroupDescriptor {
        label: None,
        layout: &gpu.pipeline.get_bind_group_layout(0),
        entries: &[w::BindGroupEntry {
            binding: 0,
            resource: uniform.as_entire_binding(),
        }],
    });
    let data = mesh(world);
    let vertices = d.create_buffer_init(&w::util::BufferInitDescriptor {
        label: None,
        contents: bytemuck::cast_slice(&data),
        usage: w::BufferUsages::VERTEX,
    });
    let mut cmd = d.create_command_encoder(&Default::default());
    {
        let cv = color.create_view(&Default::default());
        let dv = depth.create_view(&Default::default());
        let mut pass = cmd.begin_render_pass(&w::RenderPassDescriptor {
            label: None,
            color_attachments: &[Some(w::RenderPassColorAttachment {
                view: &cv,
                resolve_target: None,
                ops: w::Operations {
                    load: w::LoadOp::Clear(w::Color::BLACK),
                    store: w::StoreOp::Store,
                },
            })],
            depth_stencil_attachment: Some(w::RenderPassDepthStencilAttachment {
                view: &dv,
                depth_ops: Some(w::Operations {
                    load: w::LoadOp::Clear(1.),
                    store: w::StoreOp::Discard,
                }),
                stencil_ops: None,
            }),
            timestamp_writes: None,
            occlusion_query_set: None,
        });
        pass.set_pipeline(&gpu.pipeline);
        pass.set_bind_group(0, &group, &[]);
        pass.set_vertex_buffer(0, vertices.slice(..));
        pass.draw(0..data.len() as u32, 0..1);
    }
    cmd.copy_texture_to_buffer(
        color.as_image_copy(),
        w::ImageCopyBuffer {
            buffer: &output,
            layout: w::ImageDataLayout {
                offset: 0,
                bytes_per_row: Some(stride),
                rows_per_image: Some(height),
            },
        },
        size,
    );
    gpu.queue.submit(Some(cmd.finish()));
    let slice = output.slice(..);
    let (tx, rx) = std::sync::mpsc::channel();
    slice.map_async(w::MapMode::Read, move |r| {
        let _ = tx.send(r);
    });
    d.poll(w::Maintain::Wait);
    let map_status = rx
        .recv()
        .map_err(|_| VizError::ReadbackFailed)
        .and_then(|r| r.map_err(|_| VizError::ReadbackFailed));
    if let Err(err) = map_status {
        // Drop poisoned GPU device so subsequent frame can cleanly re-acquire adapter/device.
        *gpu_guard = None;
        return Err(err);
    }
    let mapped = slice.get_mapped_range();
    for (src, dst) in mapped
        .chunks_exact(stride as usize)
        .zip(out.chunks_exact_mut(width as usize * 4))
    {
        dst.copy_from_slice(&src[..dst.len()]);
    }
    drop(mapped);
    output.unmap();
    world.stats.frame_count += 1;
    world.stats.last_frame_time_us = start.elapsed().as_micros() as u64;
    world.stats.allocated_vram_bytes = bytes * 3 + data.len() as u64 * 40 + 96;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::parser::decode_viz_scene_delta_json;

    #[test]
    fn hyd_z02_device_loss_recovery_and_resize_reacquire_cleanly() {
        let mut world = SceneWorld::new(160, 90, 64).unwrap();
        let json = r#"{"schemaVersion":1,"schemaId":"hydronom.viz_scene_delta.v1","epoch":1,"baseRevision":0,"sequence":1,"isFullSnapshot":true,"simTimeSeconds":0.5,"units":"SI","axisConvention":"ENU","domain":0,"cameraMode":1,"localOriginX":0.0,"localOriginY":0.0,"localOriginZ":0.0,"visualWaveAmplitudeM":0.2,"underwaterFogDensity":0.0,"lidarRayCount":16,"vehicles":[{"vehicleId":"v1","profileId":"p1","x":1.0,"y":2.0,"z":0.0,"rollDeg":0.0,"pitchDeg":0.0,"yawDeg":0.0,"thrusterRpmNorm":0.5,"isSimulated":true,"isRefereeOverlay":false}]}"#;
        let delta = decode_viz_scene_delta_json(json).unwrap();
        world.apply_delta(&delta).unwrap();

        let mut buf = vec![0u8; 160 * 90 * 4];
        render(&mut world, &mut buf).unwrap();
        assert!(buf.iter().any(|&b| b != 0));

        // Simulate device loss / drop and verify clean automatic re-acquisition on next render.
        reset_device_for_recovery();
        world.resize(200, 120).unwrap();
        let mut resized = vec![0u8; 200 * 120 * 4];
        render(&mut world, &mut resized).unwrap();
        assert!(resized.iter().any(|&b| b != 0));
        assert_eq!(world.stats.frame_count, 2);
    }
}
