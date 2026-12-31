//! Operator view state: camera, visual environment and layer switches.
//! Nothing here is simulation input. It only changes how a scene is drawn.
use crate::math::*;
use crate::SceneWorld;

pub mod layer {
    pub const GRID: u32 = 1;
    pub const AXES: u32 = 1 << 1;
    pub const ROUTE: u32 = 1 << 2;
    pub const TRAIL: u32 = 1 << 3;
    pub const SENSORS: u32 = 1 << 4;
    pub const FORCES: u32 = 1 << 5;
    pub const VELOCITY: u32 = 1 << 6;
    pub const CENTERS: u32 = 1 << 7;
    pub const ESTIMATE: u32 = 1 << 8;
    pub const GEOFENCE: u32 = 1 << 9;
    pub const OBSTACLES: u32 = 1 << 10;
    pub const WAKE: u32 = 1 << 11;
    pub const COLLISION: u32 = 1 << 12;
    /// Plain workshop backdrop and floor instead of the mission environment.
    pub const NEUTRAL: u32 = 1 << 13;
    pub const TWIN: u32 = 1 << 14;
    /// Hides the vehicle at its simulated true pose, to compare the other layers alone.
    pub const HIDE_TRUTH: u32 = 1 << 15;
    pub const UNCERTAINTY: u32 = 1 << 16;
    /// Requested and achieved force and torque of the whole vehicle.
    pub const WRENCH: u32 = 1 << 17;
    /// Wind, apparent wind and current.
    pub const FLOW: u32 = 1 << 18;
    /// What sensors measured, as opposed to the declared volume of SENSORS.
    pub const MEASUREMENTS: u32 = 1 << 19;
    pub const FORECAST: u32 = 1 << 20;
    pub const WORLD_AXES: u32 = 1 << 21;
    /// Clears the water surface so that the seabed and divers show from above.
    pub const CLEAR_SEA: u32 = 1 << 22;
    pub const DEFAULT: u32 = ROUTE | TRAIL | OBSTACLES | WAKE;
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ViewCamera {
    Free = 0,
    Follow = 1,
    Orbit = 2,
    Cinematic = 3,
    Onboard = 4,
    Top = 5,
}

impl ViewCamera {
    pub fn from_u32(v: u32) -> Option<Self> {
        Some(match v {
            0 => Self::Free,
            1 => Self::Follow,
            2 => Self::Orbit,
            3 => Self::Cinematic,
            4 => Self::Onboard,
            5 => Self::Top,
            _ => return None,
        })
    }
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct ViewSettings {
    pub camera: ViewCamera,
    pub orthographic: bool,
    /// Free and Top use `target` as a world point when false. Otherwise it is an offset from the vehicle.
    pub track_vehicle: bool,
    pub layers: u32,
    pub target: [f64; 3],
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

impl Default for ViewSettings {
    fn default() -> Self {
        Self {
            camera: ViewCamera::Follow,
            orthographic: false,
            track_vehicle: true,
            layers: layer::DEFAULT,
            target: [0.; 3],
            yaw_deg: 28.,
            pitch_deg: 20.,
            distance_m: 5.5,
            fov_deg: 50.,
            time_s: 0.,
            wave_amplitude_m: 0.04,
            visibility_m: 0.,
            sun_azimuth_deg: 215.,
            sun_elevation_deg: 38.,
            floor_depth_m: 8.,
        }
    }
}

impl ViewSettings {
    pub fn is_valid(&self) -> bool {
        let v = [
            self.target[0], self.target[1], self.target[2], self.yaw_deg, self.pitch_deg, self.distance_m,
            self.fov_deg, self.time_s, self.wave_amplitude_m, self.visibility_m, self.sun_azimuth_deg,
            self.sun_elevation_deg, self.floor_depth_m,
        ];
        v.iter().all(|x| x.is_finite())
            && self.distance_m > 0.
            && (5. ..=120.).contains(&self.fov_deg)
            && (0. ..=5.).contains(&self.wave_amplitude_m)
            && self.visibility_m >= 0.
            && self.floor_depth_m > 0.
    }
    pub fn has(&self, layer: u32) -> bool {
        self.layers & layer != 0
    }
}

pub struct ResolvedCamera {
    pub eye: V3,
    pub view_proj: Mat4,
    pub inv_view_proj: Mat4,
}

fn local(world: &SceneWorld, p: [f64; 3]) -> V3 {
    let o = world.local_origin_world_m;
    [(p[0] - o.x) as f32, (p[1] - o.y) as f32, (p[2] - o.z) as f32]
}

/// Lifts an eye that would be in a hill, or behind one that hides what it looks at. Under water it keeps off the bed only.
fn clear_of_land(world: &SceneWorld, eye: V3, look: V3) -> V3 {
    let Some(land) = &world.land else { return eye };
    let o = world.local_origin_world_m;
    let ground = |p: V3| land.height(p[0] as f64 + o.x, p[1] as f64 + o.y) - (world.weather.rise_m + o.z) as f32;
    let surface = -o.z as f32;
    let mut e = eye;
    if e[2] < surface {
        e[2] = e[2].max(ground(e) + 0.4).min(surface.max(ground(e) + 0.4));
        return e;
    }
    e[2] = e[2].max(ground(e) + 1.2);
    let far = length(sub(e, look));
    for _ in 0..24 {
        // The last metres before the subject may touch: a vehicle on a road stands on the ground.
        let hidden = (1..24).map(|k| k as f32 / 24.).filter(|t| t * far > 6.).any(|t| {
            let p = add(look, scale(sub(e, look), t));
            p[2] < ground(p) + 0.5
        });
        if !hidden {
            break;
        }
        e[2] += far * 0.05 + 0.5;
    }
    e
}

pub fn resolve_camera(world: &SceneWorld) -> Option<ResolvedCamera> {
    let v = &world.view;
    let focus = world.focus();
    let (vehicle, heading) = focus
        .map(|n| {
            let p = n.position_world_m;
            (local(world, [p.x, p.y, p.z]), n.yaw_deg)
        })
        .unwrap_or(([0.; 3], 0.));
    let tracked = match v.camera {
        ViewCamera::Free => false,
        ViewCamera::Top => v.track_vehicle && focus.is_some(),
        _ => focus.is_some(),
    };
    let size = focus.map(|n| world.model_for(&n.profile_id).length_m as f32).unwrap_or(1.);
    let target = if tracked {
        let t = v.target;
        add(vehicle, [t[0] as f32, t[1] as f32, t[2] as f32 + 0.12 * size])
    } else {
        local(world, v.target)
    };
    let aspect = world.width as f32 / world.height as f32;
    let distance = v.distance_m.clamp(0.2, 2000.) as f32;
    let (eye, look, up) = match v.camera {
        ViewCamera::Onboard if focus.is_some() => {
            let node = focus?;
            let m = pose(vehicle, node.roll_deg, node.pitch_deg, node.yaw_deg);
            let model = world.model_for(&node.profile_id);
            let eye = [-0.45 * model.length_m as f32, 0., (model.height_m as f32 * 1.7).max(0.35)];
            let (sy, cy) = (v.yaw_deg.to_radians() as f32).sin_cos();
            let (sp, cp) = ((-v.pitch_deg * 0.4).to_radians() as f32).sin_cos();
            let ahead = add(eye, [cy * cp, sy * cp, sp]);
            (transform_point(&m, eye), transform_point(&m, ahead), transform_dir(&m, [0., 0., 1.]))
        }
        ViewCamera::Top => (add(target, [0., 0., distance]), target, [0., 1., 0.]),
        _ => {
            let azimuth = if v.camera == ViewCamera::Follow { heading + 180. + v.yaw_deg } else { v.yaw_deg };
            let (sa, ca) = (azimuth.to_radians() as f32).sin_cos();
            let (sp, cp) = (v.pitch_deg.clamp(-89., 89.).to_radians() as f32).sin_cos();
            (add(target, [distance * cp * ca, distance * cp * sa, distance * sp]), target, [0., 0., 1.])
        }
    };
    let eye = if v.camera == ViewCamera::Onboard { eye } else { clear_of_land(world, eye, look) };
    let fov = (v.fov_deg as f32).to_radians();
    let projection = if v.orthographic {
        let half = distance * (fov * 0.5).tan();
        orthographic(half * aspect, half, -1500., 1500.)
    } else {
        perspective(fov, aspect, (distance * 0.02).clamp(0.02, 1.), if world.land.is_some() { 16000. } else { 4000. })
    };
    let view_proj = mul(&projection, &look_at(eye, look, up));
    Some(ResolvedCamera { eye, view_proj, inv_view_proj: inverse(&view_proj)? })
}

/// World ENU point to pixel coordinates. `None` when it lies behind the camera or outside the depth range.
pub fn project(world: &SceneWorld, p: [f64; 3]) -> Option<[f64; 2]> {
    let l = local(world, p);
    let c = transform(&resolve_camera(world)?.view_proj, [l[0], l[1], l[2], 1.]);
    if c[3] <= 1e-4 || c[2] < 0. || c[2] > c[3] {
        return None;
    }
    Some([
        (c[0] / c[3] * 0.5 + 0.5) as f64 * world.width as f64,
        (0.5 - c[1] / c[3] * 0.5) as f64 * world.height as f64,
    ])
}

/// Pixel to the horizontal plane `z = plane_z` (world). `None` when the ray does not reach it.
pub fn unproject(world: &SceneWorld, px: f64, py: f64, plane_z: f64) -> Option<[f64; 2]> {
    let cam = resolve_camera(world)?;
    let x = (px / world.width as f64 * 2. - 1.) as f32;
    let y = (1. - py / world.height as f64 * 2.) as f32;
    let at = |z: f32| {
        let v = transform(&cam.inv_view_proj, [x, y, z, 1.]);
        [(v[0] / v[3]) as f64, (v[1] / v[3]) as f64, (v[2] / v[3]) as f64]
    };
    let (a, b) = (at(1.), at(0.25));
    let z = plane_z - world.local_origin_world_m.z;
    let dz = b[2] - a[2];
    if dz.abs() < 1e-9 {
        return None;
    }
    let t = (z - a[2]) / dz;
    if t < 0. || !t.is_finite() {
        return None;
    }
    let o = world.local_origin_world_m;
    Some([a[0] + (b[0] - a[0]) * t + o.x, a[1] + (b[1] - a[1]) * t + o.y])
}

/// Line of sight through a pixel: start and unit direction in the world.
pub fn ray(world: &SceneWorld, px: f64, py: f64) -> Option<([f64; 3], [f64; 3])> {
    let cam = resolve_camera(world)?;
    let x = (px / world.width as f64 * 2. - 1.) as f32;
    let y = (1. - py / world.height as f64 * 2.) as f32;
    let at = |z: f32| {
        let v = transform(&cam.inv_view_proj, [x, y, z, 1.]);
        [(v[0] / v[3]) as f64, (v[1] / v[3]) as f64, (v[2] / v[3]) as f64]
    };
    let (a, b) = (at(1.), at(0.25));
    let d = [b[0] - a[0], b[1] - a[1], b[2] - a[2]];
    let n = d.iter().map(|v| v * v).sum::<f64>().sqrt();
    if !n.is_finite() || n < 1e-9 {
        return None;
    }
    let o = world.local_origin_world_m;
    Some(([a[0] + o.x, a[1] + o.y, a[2] + o.z], d.map(|v| v / n)))
}

/// Nearest point of the drawn vehicle body under a pixel, in the world.
pub fn pick_vehicle(world: &SceneWorld, px: f64, py: f64) -> Option<[f64; 3]> {
    let (from, dir) = ray(world, px, py)?;
    let node = world.focus()?;
    let p = node.position_world_m;
    let m = pose([0.; 3], node.roll_deg, node.pitch_deg, node.yaw_deg);
    // The rotation is orthonormal, so its transpose brings the ray into the body frame.
    let to_body = |v: [f64; 3]| [0, 1, 2].map(|c| (0..3).map(|r| m[c][r] as f64 * v[r]).sum::<f64>());
    let (o, d) = (to_body([from[0] - p.x, from[1] - p.y, from[2] - p.z]), to_body(dir));
    let cross = |a: [f64; 3], b: [f64; 3]| [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
    let dot = |a: [f64; 3], b: [f64; 3]| a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
    let sub = |a: [f64; 3], b: [f64; 3]| [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
    let body = crate::model::build(world.model_for(&node.profile_id)).body;
    let nearest = body.chunks_exact(3).filter_map(|t| {
        let [a, b, c] = [0, 1, 2].map(|i| [t[i][0] as f64, t[i][1] as f64, t[i][2] as f64]);
        let (e1, e2) = (sub(b, a), sub(c, a));
        let h = cross(d, e2);
        let det = dot(e1, h);
        if det.abs() < 1e-14 {
            return None;
        }
        let s = sub(o, a);
        let u = dot(s, h) / det;
        let q = cross(s, e1);
        let v = dot(d, q) / det;
        let t = dot(e2, q) / det;
        (u >= -1e-9 && v >= -1e-9 && u + v <= 1. + 1e-9 && t > 0.).then_some(t)
    }).min_by(f64::total_cmp)?;
    Some([0, 1, 2].map(|i| from[i] + dir[i] * nearest))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn every_camera_projects_and_unprojects_the_same_ground_point() {
        let mut world = SceneWorld::new(1280, 720, 64).unwrap();
        world.local_origin_world_m = crate::Vec3f { x: 10_000., y: -5_000., z: 0. };
        for camera in [ViewCamera::Free, ViewCamera::Orbit, ViewCamera::Top] {
            for orthographic in [false, true] {
                world.view = ViewSettings {
                    camera, orthographic, track_vehicle: false,
                    target: [10_000., -5_000., 0.], distance_m: 20., ..Default::default()
                };
                let p = [10_003., -4_998., 0.];
                let s = project(&world, p).unwrap();
                let back = unproject(&world, s[0], s[1], 0.).unwrap();
                assert!((back[0] - p[0]).abs() < 0.02 && (back[1] - p[1]).abs() < 0.02, "{camera:?} {back:?}");
            }
        }
    }

    #[test]
    fn picking_finds_the_surface_that_faces_the_camera() {
        let mut world = SceneWorld::new(1280, 720, 64).unwrap();
        world.vehicles.insert("v".into(), crate::VehicleNodeV1 {
            vehicle_id: "v".into(), profile_id: "generic".into(), position_world_m: crate::Vec3f { x: 5., y: 2., z: 0. },
            roll_deg: 0., pitch_deg: 0., yaw_deg: 90., thruster_rpm_norm: 0., is_simulated: true, is_referee_overlay: false,
        });
        world.view = ViewSettings { camera: ViewCamera::Top, track_vehicle: false, target: [5., 2., 0.], distance_m: 6., ..Default::default() };
        let center = project(&world, [5., 2., 0.]).unwrap();
        let hit = pick_vehicle(&world, center[0], center[1]).unwrap();
        assert!((hit[0] - 5.).abs() < 1e-2 && (hit[1] - 2.).abs() < 1e-2 && hit[2] > 0., "{hit:?}");
        // The bow of the 1.2 m vehicle points north, so there is hull 0.5 m to the north and only water 0.5 m to the east.
        let north = project(&world, [5., 2.5, 0.]).unwrap();
        let east = project(&world, [5.5, 2., 0.]).unwrap();
        assert!(pick_vehicle(&world, north[0], north[1]).is_some());
        assert!(pick_vehicle(&world, east[0], east[1]).is_none());
        let (from, dir) = ray(&world, center[0], center[1]).unwrap();
        assert!(from[2] > 5. && dir[2] < -0.999, "{from:?} {dir:?}");
    }

    #[test]
    fn rejects_non_finite_or_degenerate_views() {
        assert!(ViewSettings::default().is_valid());
        assert!(!ViewSettings { distance_m: 0., ..Default::default() }.is_valid());
        assert!(!ViewSettings { yaw_deg: f64::NAN, ..Default::default() }.is_valid());
    }
}
