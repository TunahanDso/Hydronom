use crate::math::{self, Mat4};
use crate::view::{layer, resolve_camera};
use crate::{model, overlay, shaders, SceneWorld, VizError};
use std::collections::HashMap;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use wgpu::{self as w, util::DeviceExt};

const FORMAT: w::TextureFormat = w::TextureFormat::Rgba8Unorm;
const DEPTH: w::TextureFormat = w::TextureFormat::Depth32Float;
const SAMPLES: u32 = 4;
const SHADOW_SIZE: u32 = 1024;
const OBJECT_STRIDE: u64 = 256;
const MAX_CACHED_MODELS: usize = 32;
/// Shadow map, environment grid and mesh buffers that do not depend on the surface size.
const FIXED_VRAM: u64 = SHADOW_SIZE as u64 * SHADOW_SIZE as u64 * 4 + 2 * 1024 * 1024;

struct SurfaceTargets {
    width: u32,
    height: u32,
    stride: u32,
    resolve: w::Texture,
    resolve_view: w::TextureView,
    color: w::TextureView,
    depth: w::TextureView,
    output: w::Buffer,
}

struct Mesh {
    buffer: w::Buffer,
    count: u32,
}

struct VehicleMesh {
    body: Mesh,
    rudder: Option<(math::V3, Mesh)>,
}

/// Buffer that keeps its allocation between frames and only grows.
struct StreamBuffer {
    buffer: w::Buffer,
    capacity: u64,
    usage: w::BufferUsages,
}

impl StreamBuffer {
    fn new(device: &w::Device, capacity: u64, usage: w::BufferUsages) -> Self {
        let usage = usage | w::BufferUsages::COPY_DST;
        let buffer = device.create_buffer(&w::BufferDescriptor { label: None, size: capacity, usage, mapped_at_creation: false });
        Self { buffer, capacity, usage }
    }
    /// Returns true when the underlying buffer was replaced.
    fn write(&mut self, device: &w::Device, queue: &w::Queue, data: &[u8]) -> bool {
        let grow = data.len() as u64 > self.capacity;
        if grow {
            *self = Self::new(device, (data.len() as u64).next_power_of_two(), self.usage);
        }
        if !data.is_empty() {
            queue.write_buffer(&self.buffer, 0, data);
        }
        grow
    }
}

struct Pipelines {
    sky: w::RenderPipeline,
    environment: w::RenderPipeline,
    mesh: w::RenderPipeline,
    ghost: w::RenderPipeline,
    shadow: w::RenderPipeline,
    flat: w::RenderPipeline,
    line: w::RenderPipeline,
    line_through: w::RenderPipeline,
}

struct Renderer {
    device: w::Device,
    queue: w::Queue,
    adapter: String,
    device_lost: Arc<AtomicBool>,
    pipelines: Pipelines,
    globals: w::Buffer,
    globals_group: w::BindGroup,
    shadow_globals_group: w::BindGroup,
    shadow_view: w::TextureView,
    object_layout: w::BindGroupLayout,
    objects: StreamBuffer,
    object_group: w::BindGroup,
    lines: StreamBuffer,
    flats: StreamBuffer,
    grid_vertices: w::Buffer,
    grid_indices: w::Buffer,
    grid_count: u32,
    buoy: Mesh,
    post: Mesh,
    crate_box: Mesh,
    meshes: HashMap<u64, VehicleMesh>,
    targets: Option<SurfaceTargets>,
}

static GPU: Mutex<Option<Renderer>> = Mutex::new(None);

/// Drops the active GPU device and cached render targets so the next render cleanly re-acquires
/// the wgpu adapter, device, and pipeline (used on device loss or explicit recovery tests).
pub fn reset_device_for_recovery() {
    if let Ok(mut guard) = GPU.lock() {
        *guard = None;
    }
}

/// Name of the adapter that renders. `None` until a frame has been drawn.
pub fn adapter_name() -> Option<String> {
    GPU.lock().unwrap_or_else(|e| e.into_inner()).as_ref().map(|g| g.adapter.clone())
}

#[repr(C)]
#[derive(Clone, Copy)]
struct Globals {
    view_proj: Mat4,
    inv_view_proj: Mat4,
    light_vp: Mat4,
    cam_time: [f32; 4],
    sun: [f32; 4],
    env: [f32; 4],
    viewport: [f32; 4],
    focus: [f32; 4],
}

#[repr(C)]
#[derive(Clone, Copy)]
struct ObjectUniform {
    model: Mat4,
    tint: [f32; 4],
    params: [f32; 4],
}

// SAFETY: both blocks are `repr(C)` and consist only of f32 arrays, so they have no padding or invalid bit patterns.
unsafe impl bytemuck::Zeroable for Globals {}
unsafe impl bytemuck::Pod for Globals {}
unsafe impl bytemuck::Zeroable for ObjectUniform {}
unsafe impl bytemuck::Pod for ObjectUniform {}

fn environment_grid() -> (Vec<[f32; 2]>, Vec<u32>) {
    const RINGS: u32 = 150;
    const SEGMENTS: u32 = 144;
    let mut v = Vec::with_capacity(((RINGS + 1) * SEGMENTS) as usize);
    for r in 0..=RINGS {
        let t = r as f32 / RINGS as f32;
        // Dense near the vehicle, reaching past the fog limit at the rim.
        let radius = 24. * t + 3500. * t.powi(6);
        for s in 0..SEGMENTS {
            let (sin, cos) = (s as f32 / SEGMENTS as f32 * std::f32::consts::TAU).sin_cos();
            v.push([radius * cos, radius * sin]);
        }
    }
    let mut i = Vec::with_capacity((RINGS * SEGMENTS * 6) as usize);
    for r in 0..RINGS {
        for s in 0..SEGMENTS {
            let n = (s + 1) % SEGMENTS;
            let (a, b, c, d) = (r * SEGMENTS + s, r * SEGMENTS + n, (r + 1) * SEGMENTS + n, (r + 1) * SEGMENTS + s);
            i.extend([a, d, c, a, c, b]);
        }
    }
    (v, i)
}

/// Unit marker buoy: radius 1, height 1, waterline at 0.
fn buoy_mesh() -> Vec<model::Vertex> {
    let mut b = model::MeshBuilder::default();
    let (orange, white) = ([0.95, 0.30, 0.06, 0.55], [0.93, 0.93, 0.92, 0.55]);
    b.cone([0., 0., -0.35], [0., 0., 0.12], 0.72, 1., orange);
    b.cone([0., 0., 0.12], [0., 0., 0.45], 1., 0.72, orange);
    b.cone([0., 0., 0.45], [0., 0., 0.62], 0.72, 0.58, white);
    b.cone([0., 0., 0.62], [0., 0., 1.], 0.58, 0.16, orange);
    b.vertices
}

/// Unit post: radius 1, height 1, standing on 0.
fn post_mesh(color: [f32; 4]) -> Vec<model::Vertex> {
    let mut b = model::MeshBuilder::default();
    b.cylinder([0.; 3], [0., 0., 1.], 1., color);
    b.vertices
}

fn box_mesh() -> Vec<model::Vertex> {
    let mut b = model::MeshBuilder::default();
    let teal = [0.17, 0.72, 0.64, 0.4];
    b.cuboid([0., 0., 0.5], [1.5, 1.5, 0.92], teal);
    for z in [0.05, 0.95] {
        b.cuboid([0., 0., z], [1.6, 1.6, 0.1], [0.10, 0.12, 0.14, 0.4]);
    }
    b.vertices
}

impl Renderer {
    async fn init() -> Result<Self, VizError> {
        let instance = w::Instance::default();
        let adapter = instance
            .request_adapter(&w::RequestAdapterOptions {
                power_preference: w::PowerPreference::HighPerformance,
                ..Default::default()
            })
            .await
            .ok_or(VizError::AdapterUnavailable)?;
        let info = adapter.get_info();
        eprintln!("Hydronom wgpu adapter: {info:?}");
        let (device, queue) = adapter
            .request_device(
                &w::DeviceDescriptor {
                    required_limits: w::Limits::downlevel_defaults().using_resolution(adapter.limits()),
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

        let uniform_entry = |dynamic, size| w::BindGroupLayoutEntry {
            binding: 0,
            visibility: w::ShaderStages::VERTEX_FRAGMENT,
            ty: w::BindingType::Buffer {
                ty: w::BufferBindingType::Uniform,
                has_dynamic_offset: dynamic,
                min_binding_size: w::BufferSize::new(size),
            },
            count: None,
        };
        let globals_size = std::mem::size_of::<Globals>() as u64;
        let object_size = std::mem::size_of::<ObjectUniform>() as u64;
        let layout = |entries: &[w::BindGroupLayoutEntry]| {
            device.create_bind_group_layout(&w::BindGroupLayoutDescriptor { label: None, entries })
        };
        let globals_layout = layout(&[
            uniform_entry(false, globals_size),
            w::BindGroupLayoutEntry {
                binding: 1,
                visibility: w::ShaderStages::FRAGMENT,
                ty: w::BindingType::Texture {
                    sample_type: w::TextureSampleType::Depth,
                    view_dimension: w::TextureViewDimension::D2,
                    multisampled: false,
                },
                count: None,
            },
            w::BindGroupLayoutEntry {
                binding: 2,
                visibility: w::ShaderStages::FRAGMENT,
                ty: w::BindingType::Sampler(w::SamplerBindingType::Comparison),
                count: None,
            },
        ]);
        let shadow_globals_layout = layout(&[uniform_entry(false, globals_size)]);
        let object_layout = layout(&[uniform_entry(true, object_size)]);

        let globals = device.create_buffer(&w::BufferDescriptor {
            label: Some("globals"),
            size: globals_size,
            usage: w::BufferUsages::UNIFORM | w::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        let shadow_view = device
            .create_texture(&w::TextureDescriptor {
                label: Some("shadow"),
                size: w::Extent3d { width: SHADOW_SIZE, height: SHADOW_SIZE, depth_or_array_layers: 1 },
                mip_level_count: 1,
                sample_count: 1,
                dimension: w::TextureDimension::D2,
                format: DEPTH,
                usage: w::TextureUsages::RENDER_ATTACHMENT | w::TextureUsages::TEXTURE_BINDING,
                view_formats: &[],
            })
            .create_view(&Default::default());
        let sampler = device.create_sampler(&w::SamplerDescriptor {
            mag_filter: w::FilterMode::Linear,
            min_filter: w::FilterMode::Linear,
            compare: Some(w::CompareFunction::GreaterEqual),
            ..Default::default()
        });
        let globals_group = device.create_bind_group(&w::BindGroupDescriptor {
            label: None,
            layout: &globals_layout,
            entries: &[
                w::BindGroupEntry { binding: 0, resource: globals.as_entire_binding() },
                w::BindGroupEntry { binding: 1, resource: w::BindingResource::TextureView(&shadow_view) },
                w::BindGroupEntry { binding: 2, resource: w::BindingResource::Sampler(&sampler) },
            ],
        });
        let shadow_globals_group = device.create_bind_group(&w::BindGroupDescriptor {
            label: None,
            layout: &shadow_globals_layout,
            entries: &[w::BindGroupEntry { binding: 0, resource: globals.as_entire_binding() }],
        });

        let [sky, environment, mesh, shadow, flat] = shaders::modules().map(|m| {
            device.create_shader_module(w::ShaderModuleDescriptor {
                label: Some(m.name),
                source: w::ShaderSource::Wgsl(m.source.into()),
            })
        });
        let pipeline_layout = |groups: &[&w::BindGroupLayout]| {
            device.create_pipeline_layout(&w::PipelineLayoutDescriptor {
                label: None,
                bind_group_layouts: groups,
                push_constant_ranges: &[],
            })
        };
        let scene_layout = pipeline_layout(&[&globals_layout]);
        let object_pipeline_layout = pipeline_layout(&[&globals_layout, &object_layout]);
        let shadow_layout = pipeline_layout(&[&shadow_globals_layout, &object_layout]);

        let mesh_attributes = w::vertex_attr_array![0=>Float32x3,1=>Float32x3,2=>Float32x4];
        let mesh_buffer =
            w::VertexBufferLayout { array_stride: 40, step_mode: w::VertexStepMode::Vertex, attributes: &mesh_attributes };
        let line_attributes = w::vertex_attr_array![0=>Float32x3,1=>Float32x3,2=>Float32x4,3=>Float32];
        let line_buffer =
            w::VertexBufferLayout { array_stride: 44, step_mode: w::VertexStepMode::Instance, attributes: &line_attributes };
        let grid_attributes = w::vertex_attr_array![0=>Float32x2];
        let grid_buffer =
            w::VertexBufferLayout { array_stride: 8, step_mode: w::VertexStepMode::Vertex, attributes: &grid_attributes };

        struct Spec<'a> {
            module: &'a w::ShaderModule,
            layout: &'a w::PipelineLayout,
            vs: &'a str,
            fs: Option<&'a str>,
            buffers: &'a [w::VertexBufferLayout<'a>],
            blend: bool,
            depth_write: bool,
            compare: w::CompareFunction,
        }
        let make = |s: Spec| {
            let target = [Some(w::ColorTargetState {
                format: FORMAT,
                blend: s.blend.then_some(w::BlendState::ALPHA_BLENDING),
                write_mask: w::ColorWrites::ALL,
            })];
            device.create_render_pipeline(&w::RenderPipelineDescriptor {
                label: Some(s.vs),
                layout: Some(s.layout),
                vertex: w::VertexState { module: s.module, entry_point: s.vs, buffers: s.buffers },
                fragment: s.fs.map(|entry_point| w::FragmentState { module: s.module, entry_point, targets: &target }),
                primitive: Default::default(),
                multisample: w::MultisampleState { count: if s.fs.is_some() { SAMPLES } else { 1 }, ..Default::default() },
                multiview: None,
                depth_stencil: Some(w::DepthStencilState {
                    format: DEPTH,
                    depth_write_enabled: s.depth_write,
                    depth_compare: s.compare,
                    stencil: Default::default(),
                    bias: Default::default(),
                }),
            })
        };
        use w::CompareFunction::{Always, GreaterEqual};
        let mesh_buffers = [mesh_buffer.clone()];
        let pipelines = Pipelines {
            sky: make(Spec { module: &sky, layout: &scene_layout, vs: "vs_sky", fs: Some("fs_sky"), buffers: &[], blend: false, depth_write: false, compare: Always }),
            environment: make(Spec { module: &environment, layout: &scene_layout, vs: "vs_env", fs: Some("fs_env"), buffers: &[grid_buffer], blend: true, depth_write: true, compare: GreaterEqual }),
            mesh: make(Spec { module: &mesh, layout: &object_pipeline_layout, vs: "vs_mesh", fs: Some("fs_mesh"), buffers: &mesh_buffers, blend: false, depth_write: true, compare: GreaterEqual }),
            ghost: make(Spec { module: &mesh, layout: &object_pipeline_layout, vs: "vs_mesh", fs: Some("fs_mesh"), buffers: &mesh_buffers, blend: true, depth_write: true, compare: GreaterEqual }),
            shadow: make(Spec { module: &shadow, layout: &shadow_layout, vs: "vs_shadow", fs: None, buffers: &mesh_buffers, blend: false, depth_write: true, compare: GreaterEqual }),
            flat: make(Spec { module: &flat, layout: &scene_layout, vs: "vs_flat", fs: Some("fs_flat"), buffers: &mesh_buffers, blend: true, depth_write: false, compare: GreaterEqual }),
            line_through: make(Spec { module: &flat, layout: &scene_layout, vs: "vs_line", fs: Some("fs_flat"), buffers: &[line_buffer.clone()], blend: true, depth_write: false, compare: w::CompareFunction::Less }),
            line: make(Spec { module: &flat, layout: &scene_layout, vs: "vs_line", fs: Some("fs_flat"), buffers: &[line_buffer], blend: true, depth_write: false, compare: GreaterEqual }),
        };
        if let Some(err) = device.pop_error_scope().await {
            eprintln!("{err}");
            return Err(VizError::AdapterUnavailable);
        }

        let init = |contents: &[u8], usage| device.create_buffer_init(&w::util::BufferInitDescriptor { label: None, contents, usage });
        let (vertices, indices) = environment_grid();
        let solid = |v: Vec<model::Vertex>| Mesh { buffer: init(bytemuck::cast_slice(&v), w::BufferUsages::VERTEX), count: v.len() as u32 };
        let objects = StreamBuffer::new(&device, OBJECT_STRIDE * 16, w::BufferUsages::UNIFORM);
        let object_group = object_bind_group(&device, &object_layout, &objects.buffer);
        Ok(Self {
            adapter: format!("{} ({:?}, {:?})", info.name, info.backend, info.device_type),
            globals_group,
            shadow_globals_group,
            shadow_view,
            objects,
            object_group,
            object_layout,
            lines: StreamBuffer::new(&device, 64 * 1024, w::BufferUsages::VERTEX),
            flats: StreamBuffer::new(&device, 64 * 1024, w::BufferUsages::VERTEX),
            grid_vertices: init(bytemuck::cast_slice(&vertices), w::BufferUsages::VERTEX),
            grid_indices: init(bytemuck::cast_slice(&indices), w::BufferUsages::INDEX),
            grid_count: indices.len() as u32,
            buoy: solid(buoy_mesh()),
            post: solid(post_mesh([0.85, 0.86, 0.87, 0.35])),
            crate_box: solid(box_mesh()),
            meshes: HashMap::new(),
            globals,
            pipelines,
            device_lost,
            targets: None,
            device,
            queue,
        })
    }

    fn ensure_targets(&mut self, width: u32, height: u32, stride: u32) {
        if self.targets.as_ref().is_some_and(|t| t.width == width && t.height == height) {
            return;
        }
        let texture = |format, samples, usage| {
            self.device.create_texture(&w::TextureDescriptor {
                label: None,
                size: w::Extent3d { width, height, depth_or_array_layers: 1 },
                mip_level_count: 1,
                sample_count: samples,
                dimension: w::TextureDimension::D2,
                format,
                usage,
                view_formats: &[],
            })
        };
        let attach = w::TextureUsages::RENDER_ATTACHMENT;
        let resolve = texture(FORMAT, 1, attach | w::TextureUsages::COPY_SRC);
        self.targets = Some(SurfaceTargets {
            width,
            height,
            stride,
            resolve_view: resolve.create_view(&Default::default()),
            resolve,
            color: texture(FORMAT, SAMPLES, attach).create_view(&Default::default()),
            depth: texture(DEPTH, SAMPLES, attach).create_view(&Default::default()),
            output: self.device.create_buffer(&w::BufferDescriptor {
                label: Some("readback"),
                size: stride as u64 * height as u64,
                usage: w::BufferUsages::MAP_READ | w::BufferUsages::COPY_DST,
                mapped_at_creation: false,
            }),
        });
    }

    fn ensure_mesh(&mut self, key: u64, source: &model::VehicleModel) {
        if self.meshes.contains_key(&key) {
            return;
        }
        if self.meshes.len() >= MAX_CACHED_MODELS {
            self.meshes.clear();
        }
        let built = model::build(source);
        let upload = |data: &[model::Vertex]| Mesh {
            buffer: self.device.create_buffer_init(&w::util::BufferInitDescriptor {
                label: Some("vehicle"),
                contents: bytemuck::cast_slice(data),
                usage: w::BufferUsages::VERTEX,
            }),
            count: data.len() as u32,
        };
        let mesh = VehicleMesh { body: upload(&built.body), rudder: built.rudder.map(|(hinge, part)| (hinge, upload(&part))) };
        self.meshes.insert(key, mesh);
    }
}

fn object_bind_group(device: &w::Device, layout: &w::BindGroupLayout, buffer: &w::Buffer) -> w::BindGroup {
    device.create_bind_group(&w::BindGroupDescriptor {
        label: None,
        layout,
        entries: &[w::BindGroupEntry {
            binding: 0,
            resource: w::BindingResource::Buffer(w::BufferBinding {
                buffer,
                offset: 0,
                size: w::BufferSize::new(std::mem::size_of::<ObjectUniform>() as u64),
            }),
        }],
    })
}

#[derive(Clone, Copy)]
enum Shape {
    Vehicle(u64),
    Rudder(u64),
    Buoy,
    Post,
    Box,
}

struct Draw {
    shape: Shape,
    ghost: bool,
    uniform: ObjectUniform,
}

fn collect_draws(world: &SceneWorld, hinge: impl Fn(u64) -> Option<math::V3>) -> Vec<Draw> {
    let mut draws = Vec::new();
    let opaque = |shape, model, tint: [f32; 3]| Draw {
        shape,
        ghost: false,
        uniform: ObjectUniform { model, tint: [tint[0], tint[1], tint[2], 1.], params: [0.; 4] },
    };
    if world.view.has(layer::OBSTACLES) {
        for o in world.obstacles.values() {
            let p = overlay::local(world, o.position_world_m);
            let (r, h) = (o.radius_m.max(0.05) as f32, o.height_m.max(0.1) as f32);
            let (s, c) = (o.yaw_deg.to_radians() as f32).sin_cos();
            let at = |p: math::V3, x: f32, y: f32, z: f32| [[c * x, s * x, 0., 0.], [-s * y, c * y, 0., 0.], [0., 0., z, 0.], [p[0], p[1], p[2], 1.]];
            match o.kind.as_str() {
                "obstacle" => draws.push(opaque(Shape::Post, at(p, r, r, h), [0.62, 0.42, 0.30])),
                "mission_object" => draws.push(opaque(Shape::Box, at(p, r, r, h), [1.; 3])),
                "gate" => {
                    let half = o.width_m.max(0.2) as f32 * 0.5;
                    let post = (half * 0.06).clamp(0.04, 0.4);
                    for side in [-half, half] {
                        draws.push(opaque(Shape::Post, at([p[0] - s * side, p[1] + c * side, p[2]], post, post, h), [1., 0.55, 0.10]));
                    }
                }
                "no_go_zone" | "start_zone" | "finish_zone" => {} // Drawn as translucent overlays.
                _ => draws.push(opaque(Shape::Buoy, at(p, r, r, h), [1.; 3])),
            }
        }
    }
    for (index, v) in world.vehicles.values().enumerate() {
        if world.view.has(layer::HIDE_TRUTH) {
            break;
        }
        let key = world.model_entry(&v.profile_id).1;
        let tint = if v.is_referee_overlay { [1., 0.45, 0.85] } else { [1.; 3] };
        let pose = overlay::node_pose(world, v);
        draws.push(opaque(Shape::Vehicle(key), pose, tint));
        if let Some(hinge) = hinge(key) {
            // A positive angle asks for a turn to port, which moves the trailing edge to port.
            let angle = if index == 0 { -world.overlay.rudder_deg.unwrap_or(0.) } else { 0. };
            draws.push(opaque(Shape::Rudder(key), math::mul(&pose, &math::pose(hinge, 0., 0., angle)), tint));
        }
    }
    let ghosts = [(layer::ESTIMATE, &world.overlay.estimate, [0.16, 0.86, 0.80, 0.45]), (layer::TWIN, &world.overlay.twin, [0.70, 0.42, 0.95, 0.5])];
    for (shown, pose, tint) in ghosts {
        if !world.view.has(shown) {
            continue;
        }
        if let (Some(e), Some(v)) = (pose, world.vehicles.values().next()) {
            draws.push(Draw {
                shape: Shape::Vehicle(world.model_entry(&v.profile_id).1),
                ghost: true,
                uniform: ObjectUniform {
                    model: math::pose(overlay::local(world, e.position), e.roll_deg, e.pitch_deg, e.yaw_deg),
                    tint,
                    params: [1., 0., 0., 0.],
                },
            });
        }
    }
    draws
}

fn globals(world: &SceneWorld) -> Option<Globals> {
    let v = &world.view;
    let cam = resolve_camera(world)?;
    let (sa, ca) = (v.sun_azimuth_deg.to_radians() as f32).sin_cos();
    let (se, ce) = (v.sun_elevation_deg.to_radians() as f32).sin_cos();
    // Azimuth is a compass bearing: 0 is north and 90 is east.
    let sun = [ce * sa, ce * ca, se];
    let first = world.vehicles.values().next();
    let focus = first.map(|n| overlay::local(world, n.position_world_m)).unwrap_or(cam.eye);
    let extent = first.map(|n| world.model_for(&n.profile_id).length_m as f32 * 1.6).unwrap_or(2.).max(1.5);
    let light_eye = math::add(focus, math::scale(sun, 40.));
    let up = if sun[2].abs() > 0.95 { [0., 1., 0.] } else { [0., 0., 1.] };
    let light_vp = math::mul(&math::orthographic(extent, extent, 1., 90.), &math::look_at(light_eye, focus, up));
    let o = world.local_origin_world_m;
    let surface = -o.z as f32;
    let amplitude = if v.wave_amplitude_m > 0. { v.wave_amplitude_m } else { world.visual_wave_amplitude_m.clamp(0., 5.) };
    // The environment mesh is centred on what the camera looks at, snapped so wave sampling stays stable.
    let anchor = if v.camera == crate::view::ViewCamera::Free || (v.camera == crate::view::ViewCamera::Top && !v.track_vehicle) {
        [(v.target[0] - o.x) as f32, (v.target[1] - o.y) as f32]
    } else {
        [focus[0], focus[1]]
    };
    let neutral = v.has(layer::NEUTRAL);
    // The workshop floor lies below the vehicle; everywhere else the surface is world height zero.
    let surface = if neutral { focus[2] - v.floor_depth_m as f32 } else { surface };
    let floor = surface - v.floor_depth_m as f32;
    Some(Globals {
        view_proj: cam.view_proj,
        inv_view_proj: cam.inv_view_proj,
        light_vp,
        cam_time: [cam.eye[0], cam.eye[1], cam.eye[2], (v.time_s % 3600.) as f32],
        sun: [sun[0], sun[1], sun[2], (se * 2.4).clamp(0.05, 1.15)],
        env: [
            if neutral { 4. } else { world.domain as u8 as f32 },
            amplitude as f32,
            v.visibility_m as f32,
            if v.has(layer::GRID) { 1. } else { 0. },
        ],
        viewport: [world.width as f32, world.height as f32, o.x.rem_euclid(1000.) as f32, o.y.rem_euclid(1000.) as f32],
        focus: [anchor[0].round(), anchor[1].round(), floor, surface],
    })
}

pub fn render(world: &mut SceneWorld, out: &mut [u8]) -> Result<(), VizError> {
    let (width, height) = (world.width, world.height);
    let stride = (width * 4).div_ceil(256) * 256;
    let bytes = stride as u64 * height as u64;
    if out.len() < width as usize * height as usize * 4 {
        return Err(VizError::InvalidSurfaceDimensions);
    }
    // Resolve and readback plus multisampled colour and depth.
    let imported: usize = world.vehicles.values().filter_map(|v| world.model_for(&v.profile_id).mesh_data.as_ref()).map(|m| m.vertices.len() * 40).sum();
    let vram = bytes * (2 + 2 * SAMPLES as u64) + FIXED_VRAM + imported as u64;
    if vram > world.budget.max_vram_bytes as u64 {
        return Err(VizError::VramBudgetExceeded);
    }
    let mut gpu_guard = GPU.lock().unwrap_or_else(|e| e.into_inner());
    let needs_init = match gpu_guard.as_ref() {
        Some(existing) => existing.device_lost.load(Ordering::SeqCst),
        None => true,
    };
    if needs_init {
        *gpu_guard = None;
        *gpu_guard = Some(pollster::block_on(Renderer::init())?);
    }
    let gpu = gpu_guard.as_mut().ok_or(VizError::AdapterUnavailable)?;
    if width.max(height) > gpu.device.limits().max_texture_dimension_2d || bytes > gpu.device.limits().max_buffer_size {
        return Err(VizError::InvalidSurfaceDimensions);
    }
    let start = std::time::Instant::now();
    gpu.ensure_targets(width, height, stride);
    for v in world.vehicles.values() {
        let (source, key) = world.model_entry(&v.profile_id);
        gpu.ensure_mesh(key, source);
    }

    let uniform = globals(world).ok_or(VizError::NonFiniteValue)?;
    let draws = collect_draws(world, |key| gpu.meshes.get(&key).and_then(|m| m.rudder.as_ref()).map(|r| r.0));
    let mut shapes = overlay::build(world);
    let visible_lines = shapes.lines.len() as u32;
    shapes.lines.append(&mut shapes.through);
    let mut object_bytes = vec![0u8; draws.len() * OBJECT_STRIDE as usize];
    for (chunk, d) in object_bytes.chunks_exact_mut(OBJECT_STRIDE as usize).zip(&draws) {
        chunk[..std::mem::size_of::<ObjectUniform>()].copy_from_slice(bytemuck::bytes_of(&d.uniform));
    }
    gpu.queue.write_buffer(&gpu.globals, 0, bytemuck::bytes_of(&uniform));
    if gpu.objects.write(&gpu.device, &gpu.queue, &object_bytes) {
        gpu.object_group = object_bind_group(&gpu.device, &gpu.object_layout, &gpu.objects.buffer);
    }
    gpu.lines.write(&gpu.device, &gpu.queue, bytemuck::cast_slice(&shapes.lines));
    gpu.flats.write(&gpu.device, &gpu.queue, bytemuck::cast_slice(&shapes.flats));

    let scene = &*gpu;
    let targets = scene.targets.as_ref().ok_or(VizError::ReadbackFailed)?;
    let mut cmd = scene.device.create_command_encoder(&Default::default());
    {
        let mut pass = cmd.begin_render_pass(&w::RenderPassDescriptor {
            label: Some("sun shadow"),
            color_attachments: &[],
            depth_stencil_attachment: Some(depth_attachment(&scene.shadow_view, w::StoreOp::Store)),
            timestamp_writes: None,
            occlusion_query_set: None,
        });
        pass.set_pipeline(&scene.pipelines.shadow);
        pass.set_bind_group(0, &scene.shadow_globals_group, &[]);
        draw_objects(&mut pass, scene, &draws, false);
    }
    {
        let mut pass = cmd.begin_render_pass(&w::RenderPassDescriptor {
            label: Some("scene"),
            color_attachments: &[Some(w::RenderPassColorAttachment {
                view: &targets.color,
                resolve_target: Some(&targets.resolve_view),
                ops: w::Operations { load: w::LoadOp::Clear(w::Color::BLACK), store: w::StoreOp::Discard },
            })],
            depth_stencil_attachment: Some(depth_attachment(&targets.depth, w::StoreOp::Discard)),
            timestamp_writes: None,
            occlusion_query_set: None,
        });
        pass.set_bind_group(0, &scene.globals_group, &[]);
        pass.set_pipeline(&scene.pipelines.sky);
        pass.draw(0..3, 0..1);
        pass.set_pipeline(&scene.pipelines.mesh);
        draw_objects(&mut pass, scene, &draws, false);
        pass.set_pipeline(&scene.pipelines.environment);
        pass.set_vertex_buffer(0, scene.grid_vertices.slice(..));
        pass.set_index_buffer(scene.grid_indices.slice(..), w::IndexFormat::Uint32);
        pass.draw_indexed(0..scene.grid_count, 0, 0..1);
        if !shapes.flats.is_empty() {
            pass.set_pipeline(&scene.pipelines.flat);
            pass.set_vertex_buffer(0, scene.flats.buffer.slice(..));
            pass.draw(0..shapes.flats.len() as u32, 0..1);
        }
        if !shapes.lines.is_empty() {
            pass.set_pipeline(&scene.pipelines.line);
            pass.set_vertex_buffer(0, scene.lines.buffer.slice(..));
            pass.draw(0..6, 0..visible_lines);
            pass.set_pipeline(&scene.pipelines.line_through);
            pass.draw(0..6, visible_lines..shapes.lines.len() as u32);
        }
        pass.set_pipeline(&scene.pipelines.ghost);
        draw_objects(&mut pass, scene, &draws, true);
    }
    cmd.copy_texture_to_buffer(
        targets.resolve.as_image_copy(),
        w::ImageCopyBuffer {
            buffer: &targets.output,
            layout: w::ImageDataLayout { offset: 0, bytes_per_row: Some(targets.stride), rows_per_image: Some(height) },
        },
        w::Extent3d { width, height, depth_or_array_layers: 1 },
    );
    scene.queue.submit(Some(cmd.finish()));
    let slice = targets.output.slice(..);
    let (tx, rx) = std::sync::mpsc::channel();
    slice.map_async(w::MapMode::Read, move |r| {
        let _ = tx.send(r);
    });
    scene.device.poll(w::Maintain::Wait);
    let mapped_ok = matches!(rx.recv(), Ok(Ok(())));
    if !mapped_ok {
        // Drop poisoned GPU device so subsequent frame can cleanly re-acquire adapter/device.
        *gpu_guard = None;
        return Err(VizError::ReadbackFailed);
    }
    {
        let mapped = slice.get_mapped_range();
        for (src, dst) in mapped.chunks_exact(stride as usize).zip(out.chunks_exact_mut(width as usize * 4)) {
            dst.copy_from_slice(&src[..dst.len()]);
        }
    }
    targets.output.unmap();
    world.stats.frame_count += 1;
    world.stats.last_frame_time_us = start.elapsed().as_micros() as u64;
    world.stats.allocated_vram_bytes = vram;
    Ok(())
}

fn depth_attachment(view: &w::TextureView, store: w::StoreOp) -> w::RenderPassDepthStencilAttachment<'_> {
    // Reverse-Z clears to zero, the far plane.
    w::RenderPassDepthStencilAttachment {
        view,
        depth_ops: Some(w::Operations { load: w::LoadOp::Clear(0.), store }),
        stencil_ops: None,
    }
}

fn draw_objects<'a>(pass: &mut w::RenderPass<'a>, scene: &'a Renderer, draws: &[Draw], ghost: bool) {
    for (i, d) in draws.iter().enumerate().filter(|(_, d)| d.ghost == ghost) {
        let mesh = match d.shape {
            Shape::Buoy => &scene.buoy,
            Shape::Post => &scene.post,
            Shape::Box => &scene.crate_box,
            Shape::Vehicle(key) => match scene.meshes.get(&key) {
                Some(m) => &m.body,
                None => continue,
            },
            Shape::Rudder(key) => match scene.meshes.get(&key).and_then(|m| m.rudder.as_ref()) {
                Some((_, m)) => m,
                None => continue,
            },
        };
        pass.set_bind_group(1, &scene.object_group, &[(i as u64 * OBJECT_STRIDE) as u32]);
        pass.set_vertex_buffer(0, mesh.buffer.slice(..));
        pass.draw(0..mesh.count, 0..1);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::parser::decode_viz_scene_delta_json;
    use crate::SceneDomainKind;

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

    /// Same scene, two cameras: the picture must change, and the scene state must not.
    #[test]
    fn camera_and_layers_change_pixels_but_never_scene_state() {
        let json = r#"{"schemaVersion":1,"schemaId":"hydronom.viz_scene_delta.v1","epoch":1,"baseRevision":0,"sequence":1,"isFullSnapshot":true,"simTimeSeconds":0.5,"units":"SI","axisConvention":"ENU","domain":0,"cameraMode":1,"localOriginX":0.0,"localOriginY":0.0,"localOriginZ":0.0,"visualWaveAmplitudeM":0.0,"underwaterFogDensity":0.0,"lidarRayCount":0,"route":[{"x":4,"y":0,"z":0},{"x":8,"y":3,"z":0}],"obstacles":[{"obstacleId":"b","x":3,"y":2,"z":0,"radiusM":0.4,"heightM":0.8}],"overlay":{"geofenceRadiusM":12,"activeWaypoint":0,"velocityWorldMps":{"x":1,"y":0,"z":0}},"vehicles":[{"vehicleId":"v1","profileId":"p1","x":1.0,"y":0.0,"z":0.0,"rollDeg":0.0,"pitchDeg":0.0,"yawDeg":0.0,"thrusterRpmNorm":0,"isSimulated":true,"isRefereeOverlay":false}]}"#;
        let delta = decode_viz_scene_delta_json(json).unwrap();
        let mut world = SceneWorld::new(320, 180, 64).unwrap();
        for domain in [SceneDomainKind::SurfaceSea, SceneDomainKind::Underwater, SceneDomainKind::GroundTerrain, SceneDomainKind::AerialSky] {
            world.apply_delta(&delta).unwrap();
            world.domain = domain;
            let frame = |world: &mut SceneWorld| {
                let mut buf = vec![0u8; 320 * 180 * 4];
                render(world, &mut buf).unwrap();
                buf
            };
            world.view = Default::default();
            let base = frame(&mut world);
            assert_eq!(base, frame(&mut world), "rendering is deterministic for {domain:?}");
            world.view.camera = crate::view::ViewCamera::Top;
            assert_ne!(base, frame(&mut world));
            world.view = Default::default();
            world.view.layers |= layer::GEOFENCE | layer::GRID | layer::VELOCITY;
            assert_ne!(base, frame(&mut world));
            assert_eq!(world.vehicles["v1"], delta.vehicles[0]);
        }
    }
}
