//! Engineering overlays built from recorded or live scene data. Absent data produces no geometry.
use crate::math::*;
use crate::model::{propeller_place, SensorModel, ThrusterModel, VehicleModel};
use crate::view::layer;
use crate::fleet::PathV1;
use crate::{SceneDomainKind, SceneOverlayV1, SceneWorld, VehicleNodeV1, Vec3f};

/// a, b, rgba, width in pixels.
pub type LineInstance = [f32; 11];
pub type FlatVertex = [f32; 10];

#[derive(Default)]
pub struct OverlayGeometry {
    pub lines: Vec<LineInstance>,
    pub flats: Vec<FlatVertex>,
    /// Parts of force, axis and centre marks that also show, fainter, through the vehicle body.
    pub through: Vec<LineInstance>,
}

const PATH_PAST: [f32; 4] = [0.28, 0.56, 1.0, 0.95];
const ROUTE: [f32; 4] = [0.20, 0.86, 0.80, 0.75];
const DONE: [f32; 4] = [0.30, 0.82, 0.47, 0.9];
const ACTIVE: [f32; 4] = [0.98, 0.73, 0.20, 1.0];
const FENCE: [f32; 4] = [0.93, 0.32, 0.30, 0.8];
const ESTIMATE: [f32; 4] = [1.0, 0.88, 0.25, 0.95];
const TWIN: [f32; 4] = [0.78, 0.52, 0.98, 0.95];
const FINISH: [f32; 4] = [0.95, 0.96, 0.98, 0.9];
const FORCE: [f32; 4] = [0.98, 0.52, 0.18, 1.0];
const VELOCITY: [f32; 4] = [0.45, 0.95, 0.40, 1.0];
const SATURATED: [f32; 4] = [1.0, 0.24, 0.20, 1.0];
const ACHIEVED: [f32; 4] = [1., 0.8, 0.25, 1.];
const REQUESTED: [f32; 4] = [0.55, 0.85, 1.0, 1.];
const WIND: [f32; 4] = [0.92, 0.94, 0.97, 0.95];
const APPARENT: [f32; 4] = [0.98, 0.62, 0.86, 0.95];
const CURRENT: [f32; 4] = [0.30, 0.55, 1.0, 0.95];
const MEASURED: [f32; 4] = [0.35, 1.0, 0.62, 1.0];
const FORECAST: [f32; 4] = [0.60, 0.68, 0.78, 0.95];
const AXIS_COLORS: [[f32; 4]; 3] = [[0.95, 0.30, 0.28, 1.], [0.40, 0.85, 0.35, 1.], [0.35, 0.60, 1., 1.]];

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
    /// Arc around an axis with a head that shows the sense of rotation. Its angle follows the magnitude, up to 300 degrees.
    fn turn(&mut self, center: V3, axis: V3, value: f32, radius: f32, per_unit: f32, c: [f32; 4], width: f32) {
        let angle = (value * per_unit).clamp(-5.2, 5.2);
        if angle.abs() < 0.03 {
            return;
        }
        let (u, v) = basis(axis);
        // `basis` may be left handed; the arc has to turn by the right hand rule.
        let v = if dot(cross(u, v), axis) < 0. { scale(v, -1.) } else { v };
        let at = |a: f32, r: f32| add(center, add(scale(u, r * a.cos()), scale(v, r * a.sin())));
        let n = (angle.abs() * 8.).ceil().max(2.) as usize;
        for i in 0..n {
            self.line(at(angle * i as f32 / n as f32, radius), at(angle * (i + 1) as f32 / n as f32, radius), c, width);
        }
        let back = angle - angle.abs().min(0.22) * angle.signum();
        for r in [radius * 0.86, radius * 1.14] {
            self.line(at(angle, radius), at(back, r), c, width);
        }
    }
    fn axes(&mut self, m: &Mat4, len: f32, width: f32, fade: f32) {
        let p = transform_point(m, [0.; 3]);
        for (axis, mut c) in [[1., 0., 0.], [0., 1., 0.], [0., 0., 1.]].into_iter().zip(AXIS_COLORS) {
            c[3] = fade;
            self.arrow(p, scale(transform_dir(m, axis), len), c, width);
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

    if view.has(layer::OBSTACLES) {
        for n in world.obstacles.values() {
            let p = local(world, n.position_world_m);
            let (r, h) = (n.radius_m.max(0.05) as f32, n.height_m.max(0.1) as f32);
            let mut zone = |color: [f32; 4], fill: f32, height: f32| {
                let at = [p[0], p[1], p[2] + lift];
                let (mut base, mut top) = (color, color);
                base[3] = fill;
                top[3] = fill * 0.1;
                g.wall(at, r, height, base, top);
                g.circle(at, r, color, 2.5);
            };
            match n.kind.as_str() {
                "no_go_zone" => {
                    zone(FENCE, 0.42, h);
                    g.circle([p[0], p[1], p[2] + h], r, FENCE, 1.5);
                }
                "start_zone" => zone(DONE, 0.3, h.min(0.6)),
                "finish_zone" => zone(FINISH, 0.3, h.min(0.6)),
                "gate" => {
                    let (s, c) = (n.yaw_deg.to_radians() as f32).sin_cos();
                    let half = n.width_m.max(0.2) as f32 * 0.5;
                    let side = [-s * half, c * half, 0.];
                    let (a, b) = (add(p, side), sub(p, side));
                    let up = [0., 0., h];
                    let (mut low, mut high) = (ACTIVE, ACTIVE);
                    low[3] = 0.05;
                    high[3] = 0.28;
                    g.quad([a, b, add(b, up), add(a, up)], [low, low, high, high]);
                    g.arrow(add(p, [-c * half * 0.5, -s * half * 0.5, lift]), [c * half, s * half, 0.], ACTIVE, 2.5);
                }
                _ => {}
            }
        }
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

        let own = world.overlay_of(index, &n.vehicle_id);
        if index == 0 && view.has(layer::WAKE) && world.domain == SceneDomainKind::SurfaceSea {
            if let Some(v) = o.velocity_world_mps {
                wake(&mut g, &trail, p, model.width_m as f32, ((v[0] * v[0] + v[1] * v[1]).sqrt() as f32 / 0.9).min(1.), |_| surface + lift * 0.6);
            }
        }
        if view.has(layer::AXES) {
            g.axes(&m, len * 0.8, 2.5, 1.);
        }
        if view.has(layer::WORLD_AXES) {
            // East, north and up at the place of the vehicle, longer and paler than the body axes.
            g.axes(&pose(p, 0., 0., 0.), len * 1.3, 1.5, 0.6);
        }
        if view.has(layer::COLLISION) && model.collision_radius_m > 0. {
            let r = model.collision_radius_m as f32;
            for z in [-0.6f32, 0., 0.6] {
                g.circle(add(p, [0., 0., z * r]), r * (1. - z * z).sqrt(), [1., 0.45, 0.75, 0.8], 1.5);
            }
        }
        let marks = g.lines.len();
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
                sensor_volume(&mut g, &m, s);
            }
            for s in &model.sensors {
                let [roll, pitch, yaw] = s.rotation_deg;
                let mount = mul(&m, &pose(s.position.map(|v| v as f32), roll, pitch, yaw));
                g.axes(&mount, len * 0.14, 2., 1.);
                // The ring tells the reported health. Without a report there is no ring.
                if let Some(state) = own.and_then(|o| o.sensors.iter().find(|r| r.id == s.id)) {
                    let color = match state.level {
                        0 => DONE,
                        1 => ACTIVE,
                        _ => SATURATED,
                    };
                    g.circle(transform_point(&mount, [0.; 3]), len * 0.06, color, 3.);
                }
            }
        }
        let Some(o) = own else { continue };
        // A disc in the duct means that the source reported thrust. The blades do not turn: no source reports a shaft speed.
        for t in model.thrusters.iter().filter(|t| t.max_thrust_n > 0.) {
            if let Some((_, thrust)) = o.thrust_n.iter().find(|(id, _)| *id == t.id) {
                let level = (thrust.abs() / t.max_thrust_n).min(1.) as f32;
                if level > 0.01 {
                    propeller_disc(&mut g, &m, model, t, level);
                }
            }
        }
        if view.has(layer::VELOCITY) {
            if let Some(v) = o.velocity_world_mps {
                g.arrow(add(p, [0., 0., model.height_m as f32]), v.map(|c| c as f32), VELOCITY, 3.5);
            }
        }
        if view.has(layer::FORCES) {
            let per_newton = if o.force_scale_m_per_n > 0. { o.force_scale_m_per_n as f32 } else { 0.1 };
            for t in &model.thrusters {
                if let Some((_, thrust)) = o.thrust_n.iter().find(|(id, _)| *id == t.id) {
                    let at = transform_point(&m, t.position.map(|v| v as f32));
                    let d = normalize(transform_dir(&m, t.direction.map(|v| v as f32)));
                    g.arrow(at, scale(d, *thrust as f32 * per_newton), if o.saturated.contains(&t.id) { SATURATED } else { FORCE }, 4.);
                }
                if o.failed.contains(&t.id) {
                    let at = transform_point(&m, t.position.map(|v| v as f32));
                    let r = len * 0.07;
                    for (a, b) in [([r, r, 0.], [-r, -r, 0.]), ([r, -r, 0.], [-r, r, 0.]), ([0., 0., r], [0., 0., -r])] {
                        g.line(add(at, a), add(at, b), SATURATED, 4.);
                    }
                }
            }
        }
        if view.has(layer::WRENCH) {
            let per_newton = if o.force_scale_m_per_n > 0. { o.force_scale_m_per_n as f32 } else { 0.1 };
            let at = add(transform_point(&m, model.center_of_mass.map(|v| v as f32)), [0., 0., model.height_m as f32 * 0.8]);
            for (force, torque, color, width, radius) in
                [(o.requested_force_body_n, o.requested_torque_body_nm, REQUESTED, 8., 0.46), (o.force_body_n, o.torque_body_nm, ACHIEVED, 3.5, 0.38)]
            {
                if let Some(f) = force {
                    g.arrow(at, scale(transform_dir(&m, f.map(|v| v as f32)), per_newton), color, width);
                }
                for (i, axis) in [[1., 0., 0.], [0., 1., 0.], [0., 0., 1.]].into_iter().enumerate() {
                    if let Some(t) = torque {
                        g.turn(at, normalize(transform_dir(&m, axis)), t[i] as f32, len * radius, 0.6, color, width * 0.7);
                    }
                }
            }
        }
        if view.has(layer::FLOW) {
            let at = add(p, [0., 0., model.height_m as f32 * 1.6 + 0.3]);
            let step = [0., 0., 0.12];
            for (i, (flow, color)) in [(o.wind_world_mps, WIND), (o.apparent_wind_world_mps, APPARENT), (o.current_world_mps, CURRENT)].into_iter().enumerate() {
                if let Some(v) = flow {
                    // The arrow ends at the vehicle, as a flow that arrives there.
                    let v = scale(v.map(|c| c as f32), len * if i == 2 { 0.9 } else { 0.25 });
                    g.arrow(sub(add(at, scale(step, i as f32)), v), v, color, 3.);
                }
            }
        }
        if view.has(layer::MEASUREMENTS) {
            measurements(&mut g, world, o, len);
        }
        if view.has(layer::FORECAST) && !o.forecast.is_empty() {
            let mut last = p;
            for f in &o.forecast {
                let q = local(world, f.position);
                g.line(add(last, [0., 0., lift + 0.03]), add(q, [0., 0., lift + 0.03]), FORECAST, 2.5);
                bound(&mut g, q, f.position_std_m as f32, lift, FORECAST);
                last = q;
            }
            g.circle(add(last, [0., 0., lift + 0.03]), len * 0.12, FORECAST, 3.);
        }
        g.through.extend(g.lines[marks..].iter().map(|l| { let mut l = *l; l[9] *= 0.5; l }));
        if view.has(layer::ESTIMATE) {
            if let Some(e) = &o.estimate {
                if !view.has(layer::HIDE_TRUTH) {
                    g.line(add(p, [0., 0., 0.02]), add(local(world, e.position), [0., 0., 0.02]), ESTIMATE, 2.);
                }
                bound(&mut g, local(world, e.position), e.position_std_m as f32, lift, ESTIMATE);
            }
        }
    }
    for path in world.paths.iter().flatten() {
        draw_path(&mut g, world, path, surface, lift);
    }
    for (o, t) in std::iter::once(o).chain(world.vehicle_overlays.values()).filter_map(|o| Some((o, o.twin.as_ref()?))) {
        let q = local(world, t.position);
        if view.has(layer::TWIN) {
            let path: Vec<V3> = o.twin_path.iter().map(|p| add(local(world, *p), [0., 0., lift + 0.02])).collect();
            for w in path.windows(2) {
                g.line(w[0], w[1], TWIN, 2.);
            }
        }
        if view.has(layer::UNCERTAINTY) {
            bound(&mut g, q, t.position_std_m as f32, lift, TWIN);
        }
    }
    g
}

/// Height of the simulated sea above its rest level at a point in local coordinates.
pub fn wave_height(world: &SceneWorld, p: V3) -> f32 {
    wave_terms(world).iter().map(|w| w[0] * (w[1] * p[0] + w[2] * p[1] + w[3]).cos()).sum()
}

/// Amplitude, wave vector and phase at the local origin. Deep water: the longest waves here are shorter than twice the depth.
pub fn wave_terms(world: &SceneWorld) -> Vec<[f32; 4]> {
    let o = world.local_origin_world_m;
    world.waves.iter().map(|w| {
        let k = std::f64::consts::TAU / w.wavelength_m;
        let (s, c) = w.direction_rad.sin_cos();
        let phase = k * (o.x * c + o.y * s) - (9.81 * k).sqrt() * world.sim_time_s + w.phase_rad;
        [w.amplitude_m as f32, (k * c) as f32, (k * s) as f32, phase.rem_euclid(std::f64::consts::TAU) as f32]
    }).collect()
}

fn draw_path(g: &mut OverlayGeometry, world: &SceneWorld, path: &PathV1, surface: f32, lift: f32) {
    let points: Vec<V3> = path.points.chunks_exact(3).map(|p| local(world, Vec3f { x: p[0], y: p[1], z: p[2] })).collect();
    let afloat = |p: V3| surface + wave_height(world, p);
    if path.wake_beam_m > 0. {
        if let (true, Some((stern, past))) = (world.view.has(layer::WAKE), points.split_last()) {
            wake(g, past, *stern, path.wake_beam_m as f32, path.wake_strength.clamp(0., 1.) as f32, |p| afloat(p) + 0.05);
        }
        return;
    }
    if path.fill > 0. && points.len() > 2 {
        // A patch on the water rides on the waves.
        let on = |p: V3| if (p[2] - surface).abs() < 0.01 { [p[0], p[1], afloat(p) + lift * 0.5] } else { p };
        let center = on(scale(points.iter().fold([0.; 3], |a, p| add(a, *p)), 1. / points.len() as f32));
        let (mut inner, mut outer) = (path.color, path.color);
        inner[3] = path.fill;
        outer[3] = path.fill * 0.55;
        for i in 0..points.len() {
            g.tri([center, on(points[i]), on(points[(i + 1) % points.len()])], [inner, outer, outer]);
        }
    }
    if path.width <= 0. {
        return;
    }
    let first = g.lines.len();
    for w in points.windows(2).step_by(if path.pairs { 2 } else { 1 }) {
        g.line(w[0], w[1], path.color, path.width);
    }
    if path.through {
        let faint: Vec<_> = g.lines[first..].iter().map(|l| { let mut l = *l; l[9] *= 0.45; l }).collect();
        g.through.extend(faint);
    }
}

/// Measured data only. Older measurements are paler and stay where they were taken.
fn measurements(g: &mut OverlayGeometry, world: &SceneWorld, o: &SceneOverlayV1, len: f32) {
    let fresh = |age: f64| (1. - age.max(0.) as f32 / 1.5).clamp(0.25, 1.);
    for f in &o.fixes {
        let (q, mut c, r) = (local(world, f.position), MEASURED, len * 0.16);
        c[3] = fresh(f.age_s);
        for (a, b) in [([r, 0., 0.], [-r, 0., 0.]), ([0., r, 0.], [0., -r, 0.])] {
            g.line(add(q, a), add(q, b), c, 3.);
        }
        g.line(q, add(q, [0., 0., len * 0.9]), c, 2.);
        g.circle(q, r * 0.7, c, 2.5);
    }
    for s in &o.scans {
        let from = local(world, s.position);
        let fade = fresh(s.age_s);
        let hits: Vec<Option<V3>> = s
            .ranges_m
            .iter()
            .enumerate()
            .map(|(i, r)| {
                r.map(|r| {
                    let (sin, cos) = ((s.yaw_deg + s.first_angle_deg + s.step_deg * i as f64).to_radians() as f32).sin_cos();
                    add(from, [cos * r as f32, sin * r as f32, 0.])
                })
            })
            .collect();
        for h in hits.iter().flatten() {
            g.line(from, *h, [MEASURED[0], MEASURED[1], MEASURED[2], 0.10 * fade], 1.);
            g.line(add(*h, [0., 0., -0.05]), add(*h, [0., 0., 0.12]), [MEASURED[0], MEASURED[1], MEASURED[2], fade], 4.);
        }
    }
}

/// Two-sigma horizontal bound as reported. Nothing is drawn without a reported deviation.
fn bound(g: &mut OverlayGeometry, q: V3, std: f32, lift: f32, color: [f32; 4]) {
    if std > 0. {
        let at = [q[0], q[1], q[2] + lift];
        let (mut base, mut top) = (color, color);
        base[3] = 0.25;
        top[3] = 0.;
        g.circle(at, 2. * std, color, 2.);
        g.wall(at, 2. * std, 0.25, base, top);
    }
}

fn propeller_disc(g: &mut OverlayGeometry, m: &Mat4, model: &VehicleModel, t: &ThrusterModel, level: f32) {
    let (radius, set_back) = propeller_place(model, t);
    let d = normalize(t.direction.map(|v| v as f32));
    let center = sub(t.position.map(|v| v as f32), scale(d, set_back));
    let (u, v) = basis(d);
    const N: usize = 24;
    let at = |i: usize| {
        let (s, c) = (i as f32 / N as f32 * std::f32::consts::TAU).sin_cos();
        transform_point(m, add(center, add(scale(u, radius * c), scale(v, radius * s))))
    };
    let (inner, outer) = ([0.75, 0.90, 1., 0.12 + 0.2 * level], [0.75, 0.90, 1., 0.15 + 0.45 * level]);
    let hub = transform_point(m, center);
    for i in 0..N {
        g.tri([hub, at(i), at(i + 1)], [inner, outer, outer]);
    }
}

fn wake(g: &mut OverlayGeometry, trail: &[V3], stern: V3, beam: f32, strength: f32, z: impl Fn(V3) -> f32) {
    let size = (beam / 0.68).max(1.);
    if strength < 0.05 {
        return;
    }
    let mut travelled = 0.;
    let mut prev = stern;
    let mut row: Option<([V3; 2], f32)> = None;
    for p in trail.iter().rev() {
        let step = [prev[0] - p[0], prev[1] - p[1], 0.];
        let len = length(step);
        if len < 0.04 * size {
            continue;
        }
        travelled += len;
        if travelled > 14. * size {
            break;
        }
        let side = scale([-step[1], step[0], 0.], 1. / len);
        let half = beam * 0.42 + travelled * 0.11;
        let alpha = 0.34 * strength * (-travelled / (4.5 * size)).exp() * (travelled / (0.6 * size)).min(1.);
        let pair = [1., -1.].map(|s: f32| {
            let q = [p[0] + s * side[0] * half, p[1] + s * side[1] * half, 0.];
            [q[0], q[1], z(q)]
        });
        if let Some((last, a)) = row {
            let c = |a: f32| [0.90, 0.96, 0.98, a];
            let (mid0, mid1) = (scale(add(last[0], last[1]), 0.5), scale(add(pair[0], pair[1]), 0.5));
            // Brighter crests that fade to both sides, and a calmer centre.
            for s in 0..2 {
                let at = |row: &[V3; 2], mid: V3, t: f32| add(mid, scale([row[s][0] - mid[0], row[s][1] - mid[1], row[s][2] - mid[2]], t));
                g.quad([at(&last, mid0, 0.8), at(&pair, mid1, 0.8), mid1, mid0], [c(a), c(alpha), c(alpha * 0.25), c(a * 0.25)]);
                g.quad([at(&last, mid0, 1.25), at(&pair, mid1, 1.25), at(&pair, mid1, 0.8), at(&last, mid0, 0.8)], [c(0.), c(0.), c(alpha), c(a)]);
            }
        }
        row = Some((pair, alpha));
        prev = *p;
    }
}

/// Planar scanners get a fan. Other sensors with an opening angle get a cone around their forward axis.
fn sensor_volume(g: &mut OverlayGeometry, vehicle: &Mat4, s: &SensorModel) {
    let [roll, pitch, yaw] = s.rotation_deg;
    let m = mul(vehicle, &pose(s.position.map(|v| v as f32), roll, pitch, yaw));
    let range = s.range_m as f32;
    let center = transform_point(&m, [0.; 3]);
    let (inner, outer, edge) = ([0.25, 0.75, 1., 0.20], [0.25, 0.75, 1., 0.03], [0.35, 0.80, 1., 0.55]);
    let planar = s.kind.to_ascii_lowercase().contains("lidar") || s.fov_deg >= 170.;
    let half = (s.fov_deg * 0.5).to_radians() as f32;
    let steps = if planar { (s.fov_deg / 6.).ceil().max(2.) as usize } else { 32 };
    let rim = |i: usize| {
        let t = i as f32 / steps as f32;
        let dir = if planar {
            let (sin, cos) = (half * (2. * t - 1.)).sin_cos();
            [cos, sin, 0.]
        } else {
            let (sin, cos) = (t * std::f32::consts::TAU).sin_cos();
            [half.cos(), half.sin() * cos, half.sin() * sin]
        };
        transform_point(&m, scale(dir, range))
    };
    for i in 0..steps {
        g.tri([center, rim(i), rim(i + 1)], [inner, outer, outer]);
        g.line(rim(i), rim(i + 1), edge, 1.5);
        if !planar && i % 8 == 0 {
            g.line(center, rim(i), edge, 1.2);
        }
    }
    if planar && s.fov_deg < 359. {
        g.line(center, rim(0), edge, 1.5);
        g.line(center, rim(steps), edge, 1.5);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{parser::decode_viz_scene_delta_json, view::layer};

    fn world(overlay: &str, layers: u32) -> SceneWorld {
        let json = r#"{"schemaVersion":1,"schemaId":"hydronom.viz_scene_delta.v1","epoch":1,"baseRevision":0,"sequence":1,"isFullSnapshot":true,"simTimeSeconds":0.5,"units":"SI","axisConvention":"ENU","domain":0,"cameraMode":1,"localOriginX":0.0,"localOriginY":0.0,"localOriginZ":0.0,"visualWaveAmplitudeM":0.0,"underwaterFogDensity":0.0,"lidarRayCount":0,"overlay":{OVERLAY},"vehicles":[{"vehicleId":"v1","profileId":"p1","x":0,"y":0,"z":0,"rollDeg":0.0,"pitchDeg":0.0,"yawDeg":0.0,"thrusterRpmNorm":0,"isSimulated":true,"isRefereeOverlay":false}]}"#
            .replace("OVERLAY", overlay);
        let mut world = SceneWorld::new(64, 64, 64).unwrap();
        world.apply_delta(&decode_viz_scene_delta_json(&json).unwrap()).unwrap();
        world.view.layers = layers;
        world
    }
    fn lines(overlay: &str, layers: u32) -> usize {
        build(&world(overlay, layers)).lines.len()
    }

    #[test]
    fn data_layers_draw_nothing_without_reported_data() {
        for l in [layer::WRENCH, layer::FLOW, layer::MEASUREMENTS, layer::FORECAST] {
            assert_eq!(lines("", l), 0, "layer {l}");
        }
        assert!(lines("", layer::WORLD_AXES) > 0);
    }

    #[test]
    fn each_reported_quantity_adds_its_own_marks() {
        assert!(lines(r#""requestedForceBodyN":{"x":5,"y":0,"z":0}"#, layer::WRENCH) > 0);
        assert!(lines(r#""torqueBodyNm":{"x":0,"y":0,"z":1}"#, layer::WRENCH) > 0);
        assert!(lines(r#""windWorldMps":{"x":0,"y":4,"z":0}"#, layer::FLOW) > 0);
        assert!(lines(r#""forecast":[{"position":{"x":2,"y":0,"z":0},"positionStdM":0.2}]"#, layer::FORECAST) > 0);
        assert!(lines(r#""fixes":[{"position":{"x":1,"y":0,"z":0},"ageSeconds":0.1}]"#, layer::MEASUREMENTS) > 0);
        // Two of three beams returned: a beam and a mark for each.
        let scan = r#""scans":[{"position":{"x":0,"y":0,"z":0},"yawDeg":90,"firstAngleDeg":0,"stepDeg":10,"rangesM":[4,null,6],"ageSeconds":0}]"#;
        assert_eq!(lines(scan, layer::MEASUREMENTS), 4);
        assert_eq!(lines(scan, layer::SENSORS), 0, "a measurement is not a declared volume");
    }

    #[test]
    fn torque_arc_follows_the_right_hand_rule() {
        for (value, side) in [(1., 1.), (-1., -1.)] {
            let mut g = OverlayGeometry::default();
            g.turn([0.; 3], [0., 0., 1.], value, 1., 1., ACHIEVED, 1.);
            let (a, b) = (&g.lines[0][0..3], &g.lines[0][3..6]);
            assert_eq!((a[0] * b[1] - a[1] * b[0]).signum(), side);
        }
    }
}
