//! Engineering overlays built from recorded or live scene data. Absent data produces no geometry.
use crate::math::*;
use crate::view::layer;
use crate::{SceneDomainKind, SceneWorld, VehicleNodeV1, Vec3f};

/// a, b, rgba, width in pixels.
pub type LineInstance = [f32; 11];
pub type FlatVertex = [f32; 10];

#[derive(Default)]
pub struct OverlayGeometry {
    pub lines: Vec<LineInstance>,
    pub flats: Vec<FlatVertex>,
}

const PATH_PAST: [f32; 4] = [0.28, 0.56, 1.0, 0.95];
const ROUTE: [f32; 4] = [0.20, 0.86, 0.80, 0.75];
const DONE: [f32; 4] = [0.30, 0.82, 0.47, 0.9];
const ACTIVE: [f32; 4] = [0.98, 0.73, 0.20, 1.0];
const FENCE: [f32; 4] = [0.93, 0.32, 0.30, 0.8];
const ESTIMATE: [f32; 4] = [0.20, 0.90, 0.85, 0.9];
const FORCE: [f32; 4] = [0.98, 0.52, 0.18, 1.0];
const VELOCITY: [f32; 4] = [0.45, 0.95, 0.40, 1.0];

impl OverlayGeometry {
    pub fn line(&mut self, a: V3, b: V3, c: [f32; 4], width: f32) {
        self.lines.push([a[0], a[1], a[2], b[0], b[1], b[2], c[0], c[1], c[2], c[3], width]);
    }
    fn tri(&mut self, p: [V3; 3], c: [[f32; 4]; 3]) {
        for (p, c) in p.into_iter().zip(c) {
            self.flats.push([p[0], p[1], p[2], 0., 0., 1., c[0], c[1], c[2], c[3]]);
        }
    }
    fn quad(&mut self, p: [V3; 4], c: [[f32; 4]; 4]) {
        self.tri([p[0], p[1], p[2]], [c[0], c[1], c[2]]);
        self.tri([p[0], p[2], p[3]], [c[0], c[2], c[3]]);
    }
    fn circle(&mut self, center: V3, radius: f32, c: [f32; 4], width: f32) {
        let n = (24. + radius * 4.).min(160.) as usize;
        let at = |i: usize| {
            let (s, k) = (i as f32 / n as f32 * std::f32::consts::TAU).sin_cos();
            add(center, [radius * k, radius * s, 0.])
        };
        for i in 0..n {
            self.line(at(i), at(i + 1), c, width);
        }
    }
    fn wall(&mut self, center: V3, radius: f32, height: f32, bottom: [f32; 4], top: [f32; 4]) {
        let n = (24. + radius * 3.).min(140.) as usize;
        let at = |i: usize, z: f32| {
            let (s, k) = (i as f32 / n as f32 * std::f32::consts::TAU).sin_cos();
            add(center, [radius * k, radius * s, z])
        };
        for i in 0..n {
            self.quad([at(i, 0.), at(i + 1, 0.), at(i + 1, height), at(i, height)], [bottom, bottom, top, top]);
        }
    }
    fn arrow(&mut self, from: V3, vector: V3, c: [f32; 4], width: f32) {
        let len = length(vector);
        if len < 0.02 {
            return;
        }
        let tip = add(from, vector);
        let d = scale(vector, 1. / len);
        let (u, v) = basis(d);
        let head = (len * 0.25).min(0.16);
        self.line(from, tip, c, width);
        for s in [u, scale(u, -1.), v, scale(v, -1.)] {
            self.line(tip, add(sub(tip, scale(d, head)), scale(s, head * 0.45)), c, width);
        }
    }
}

pub fn local(world: &SceneWorld, p: Vec3f) -> V3 {
    let v = p.sub(world.local_origin_world_m);
    [v.x as f32, v.y as f32, v.z as f32]
}

pub fn node_pose(world: &SceneWorld, n: &VehicleNodeV1) -> Mat4 {
    pose(local(world, n.position_world_m), n.roll_deg, n.pitch_deg, n.yaw_deg)
}

pub fn build(world: &SceneWorld) -> OverlayGeometry {
    let mut g = OverlayGeometry::default();
    let view = &world.view;
    let surface = -world.local_origin_world_m.z as f32;
    let o = &world.overlay;
    let lift = 0.05 + view.wave_amplitude_m as f32 * 0.6;

    if view.has(layer::GEOFENCE) && o.geofence_radius_m > 0. {
        let c = local(world, Vec3f::ZERO);
        let r = o.geofence_radius_m as f32;
        let mut faint = FENCE;
        faint[3] = 0.;
        let mut base = FENCE;
        base[3] = 0.22;
        g.wall([c[0], c[1], surface], r, 1.1, base, faint);
        g.circle([c[0], c[1], surface + lift], r, FENCE, 2.);
    }

    if view.has(layer::ROUTE) && !world.route_points.is_empty() {
        let at = |i: usize| {
            let p = &world.route_points[i];
            let mut q = local(world, Vec3f { x: p.x, y: p.y, z: p.z });
            q[2] += lift;
            q
        };
        let active = o.active_waypoint;
        for i in 0..world.route_points.len() {
            let p = at(i);
            if i > 0 {
                let done = active.is_some_and(|a| i < a as usize) || o.route_completed;
                g.line(at(i - 1), p, if done { DONE } else { ROUTE }, 2.5);
            }
            let color = if o.route_completed || active.is_some_and(|a| i < a as usize) {
                DONE
            } else if active == Some(i as u32) {
                ACTIVE
            } else {
                ROUTE
            };
            let (mut base, mut top) = (color, color);
            base[3] = 0.32;
            top[3] = 0.;
            g.wall(p, 0.3, 0.8, base, top);
            g.circle(p, 0.3, color, 2.5);
            let accept = o.acceptance_radius_m as f32;
            if accept > 0.31 {
                g.circle(p, accept, [color[0], color[1], color[2], 0.45], 1.2);
            }
        }
    }

    let trail: Vec<V3> = world.trail.iter().map(|p| local(world, *p)).collect();
    if view.has(layer::TRAIL) {
        for w in trail.windows(2) {
            g.line(add(w[0], [0., 0., lift]), add(w[1], [0., 0., lift]), PATH_PAST, 2.5);
        }
    }

    for (index, n) in world.vehicles.values().enumerate() {
        let model = world.model_for(&n.profile_id);
        let m = node_pose(world, n);
        let p = local(world, n.position_world_m);
        let len = model.length_m as f32;

        if index == 0 && view.has(layer::WAKE) && world.domain == SceneDomainKind::SurfaceSea {
            if let Some(v) = o.velocity_world_mps {
                wake(&mut g, &trail, p, model.width_m as f32, ((v[0] * v[0] + v[1] * v[1]).sqrt() as f32 / 0.9).min(1.), surface + lift * 0.6);
            }
        }
        if view.has(layer::AXES) {
            for (axis, c) in [([1., 0., 0.], [0.95, 0.30, 0.28, 1.]), ([0., 1., 0.], [0.40, 0.85, 0.35, 1.]), ([0., 0., 1.], [0.35, 0.60, 1., 1.])] {
                g.arrow(p, scale(transform_dir(&m, axis), len * 0.8), c, 2.5);
            }
        }
        if view.has(layer::COLLISION) && model.collision_radius_m > 0. {
            let r = model.collision_radius_m as f32;
            for z in [-0.6f32, 0., 0.6] {
                g.circle(add(p, [0., 0., z * r]), r * (1. - z * z).sqrt(), [1., 0.45, 0.75, 0.8], 1.5);
            }
        }
        if view.has(layer::CENTERS) {
            let mark = |g: &mut OverlayGeometry, at: [f64; 3], c: [f32; 4]| {
                let q = transform_point(&m, at.map(|v| v as f32));
                for a in [[1., 0., 0.], [0., 1., 0.], [0., 0., 1.]] {
                    let d = scale(a, len * 0.12);
                    g.line(sub(q, d), add(q, d), c, 3.);
                }
            };
            mark(&mut g, model.center_of_mass, [1., 0.85, 0.2, 1.]);
            if let Some(b) = model.center_of_buoyancy {
                mark(&mut g, b, [0.35, 0.75, 1., 1.]);
            }
        }
        if view.has(layer::SENSORS) {
            for s in model.sensors.iter().filter(|s| s.fov_deg > 0. && s.range_m > 0.) {
                sensor_fan(&mut g, &m, s.position, s.rotation_deg[2], s.fov_deg, s.range_m);
            }
        }
        if index != 0 {
            continue;
        }
        if view.has(layer::VELOCITY) {
            if let Some(v) = o.velocity_world_mps {
                g.arrow(add(p, [0., 0., model.height_m as f32]), v.map(|c| c as f32), VELOCITY, 3.5);
            }
        }
        if view.has(layer::FORCES) {
            // 0.1 m of arrow per newton.
            for t in &model.thrusters {
                if let Some((_, thrust)) = o.thrust_n.iter().find(|(id, _)| *id == t.id) {
                    let at = transform_point(&m, t.position.map(|v| v as f32));
                    let d = normalize(transform_dir(&m, t.direction.map(|v| v as f32)));
                    g.arrow(at, scale(d, *thrust as f32 * 0.1), FORCE, 4.);
                }
            }
            if let Some(f) = o.force_body_n {
                let at = transform_point(&m, model.center_of_mass.map(|v| v as f32));
                g.arrow(add(at, [0., 0., model.height_m as f32 * 0.8]), scale(transform_dir(&m, f.map(|v| v as f32)), 0.1), [1., 0.8, 0.25, 1.], 4.);
            }
        }
        if view.has(layer::ESTIMATE) {
            if let Some(e) = &o.estimate {
                let q = local(world, e.position);
                g.line(add(p, [0., 0., 0.02]), add(q, [0., 0., 0.02]), ESTIMATE, 2.);
                if e.position_std_m > 0. {
                    // Two-sigma horizontal bound reported by the twin.
                    let r = 2. * e.position_std_m as f32;
                    g.circle([q[0], q[1], q[2] + lift], r, ESTIMATE, 2.);
                    g.wall([q[0], q[1], q[2] + lift], r, 0.25, [ESTIMATE[0], ESTIMATE[1], ESTIMATE[2], 0.25], [0.2, 0.9, 0.85, 0.]);
                }
            }
        }
    }
    g
}

fn wake(g: &mut OverlayGeometry, trail: &[V3], stern: V3, beam: f32, strength: f32, z: f32) {
    if strength < 0.05 {
        return;
    }
    let mut travelled = 0.;
    let mut prev = stern;
    let mut row: Option<([V3; 2], f32)> = None;
    for p in trail.iter().rev() {
        let step = [prev[0] - p[0], prev[1] - p[1], 0.];
        let len = length(step);
        if len < 0.04 {
            continue;
        }
        travelled += len;
        if travelled > 14. {
            break;
        }
        let side = scale([-step[1], step[0], 0.], 1. / len);
        let half = beam * 0.42 + travelled * 0.11;
        let alpha = 0.34 * strength * (-travelled / 4.5).exp() * (travelled / 0.6).min(1.);
        let pair = [
            [p[0] + side[0] * half, p[1] + side[1] * half, z],
            [p[0] - side[0] * half, p[1] - side[1] * half, z],
        ];
        if let Some((last, a)) = row {
            let c = |a: f32| [0.90, 0.96, 0.98, a];
            let (mid0, mid1) = (scale(add(last[0], last[1]), 0.5), scale(add(pair[0], pair[1]), 0.5));
            // Brighter edges and a calmer centre.
            g.quad([last[0], pair[0], mid1, mid0], [c(a), c(alpha), c(alpha * 0.3), c(a * 0.3)]);
            g.quad([mid0, mid1, pair[1], last[1]], [c(a * 0.3), c(alpha * 0.3), c(alpha), c(a)]);
        }
        row = Some((pair, alpha));
        prev = *p;
    }
}

fn sensor_fan(g: &mut OverlayGeometry, m: &Mat4, at: [f64; 3], yaw_deg: f64, fov_deg: f64, range: f64) {
    let origin = at.map(|v| v as f32);
    let steps = (fov_deg / 6.).ceil().max(2.) as usize;
    let dir = |i: usize| {
        let a = (yaw_deg - fov_deg * 0.5 + fov_deg * i as f64 / steps as f64).to_radians() as f32;
        transform_point(m, add(origin, [a.cos() * range as f32, a.sin() * range as f32, 0.]))
    };
    let center = transform_point(m, origin);
    let (inner, outer) = ([0.25, 0.75, 1., 0.20], [0.25, 0.75, 1., 0.03]);
    for i in 0..steps {
        g.tri([center, dir(i), dir(i + 1)], [inner, outer, outer]);
        g.line(dir(i), dir(i + 1), [0.35, 0.80, 1., 0.55], 1.5);
    }
    if fov_deg < 359. {
        g.line(center, dir(0), [0.35, 0.80, 1., 0.55], 1.5);
        g.line(center, dir(steps), [0.35, 0.80, 1., 0.55], 1.5);
    }
}
