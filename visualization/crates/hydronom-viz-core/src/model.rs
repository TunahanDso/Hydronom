//! Parametric vehicle geometry built from the vehicle profile.
//! It shows declared dimensions, thrusters and sensors. It is not CAD and carries no physical authority.
use crate::math::*;
use crate::mesh_import::{self, ImportedMesh};
use crate::VizError;
use serde::Deserialize;
use std::sync::Arc;

#[derive(Debug, Clone, PartialEq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct VehicleModel {
    pub profile_id: String,
    #[serde(default)]
    pub platform_kind: String,
    /// Optional hint such as `catamaran` or `sail`.
    #[serde(default)]
    pub layout: String,
    pub length_m: f64,
    pub width_m: f64,
    pub height_m: f64,
    #[serde(default)]
    pub collision_radius_m: f64,
    #[serde(default)]
    pub center_of_mass: [f64; 3],
    #[serde(default)]
    pub center_of_buoyancy: Option<[f64; 3]>,
    #[serde(default)]
    pub thrusters: Vec<ThrusterModel>,
    /// Landing place for an aircraft on top of a boat.
    #[serde(default)]
    pub deck: Option<DeckModel>,
    /// Places for supply kits on the rack.
    #[serde(default)]
    pub kit_places: u32,
    #[serde(default)]
    pub sensors: Vec<SensorModel>,
    /// User geometry that replaces the parametric body. Its placement is visual and separate from the physical profile.
    #[serde(default)]
    pub mesh: Option<MeshPlacement>,
    #[serde(skip)]
    pub mesh_data: Option<Arc<ImportedMesh>>,
}

#[derive(Debug, Clone, PartialEq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct MeshPlacement {
    pub file: String,
    pub scale: f64,
    /// Roll, pitch and yaw applied after the glTF axes were turned to forward, left, up.
    #[serde(default)]
    pub rotation_deg: [f64; 3],
    #[serde(default)]
    pub offset_m: [f64; 3],
}

#[derive(Debug, Clone, PartialEq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ThrusterModel {
    pub id: String,
    pub position: [f64; 3],
    pub direction: [f64; 3],
    #[serde(default)]
    pub max_thrust_n: f64,
}

#[derive(Debug, Clone, Copy, PartialEq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct DeckModel {
    pub length_m: f64,
    pub width_m: f64,
    /// Above the origin of the body.
    pub height_m: f64,
}

#[derive(Debug, Clone, PartialEq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SensorModel {
    pub id: String,
    pub kind: String,
    pub position: [f64; 3],
    #[serde(default)]
    pub rotation_deg: [f64; 3],
    #[serde(default)]
    pub fov_deg: f64,
    #[serde(default)]
    pub range_m: f64,
}

impl VehicleModel {
    /// Neutral stand-in for a profile whose description was never supplied.
    pub fn generic(profile_id: &str) -> Self {
        Self {
            profile_id: profile_id.into(),
            platform_kind: String::new(),
            layout: String::new(),
            length_m: 1.2,
            width_m: 0.6,
            height_m: 0.35,
            collision_radius_m: 0.,
            center_of_mass: [0.; 3],
            center_of_buoyancy: None,
            thrusters: vec![],
            deck: None,
            kit_places: 0,
            sensors: vec![],
            mesh: None,
            mesh_data: None,
        }
    }

    /// Where the kits stand, in the body frame, from the front to the back.
    pub fn kit_places(&self) -> Vec<V3> {
        let (l, w) = (self.length_m as f32, self.width_m as f32);
        let z = self.rack_z() + 0.012;
        (0..self.kit_places).map(|i| [l * 0.02 - (i / 2) as f32 * 0.24, if i % 2 == 0 { w * 0.17 } else { -w * 0.17 }, z]).collect()
    }
    /// Upper side of the rack of a ground vehicle.
    fn rack_z(&self) -> f32 {
        let h = self.height_m as f32;
        let axle = self.thrusters.iter().find(|t| t.id.to_ascii_lowercase().contains("wheel")).map_or(-h * 0.25, |t| t.position[2] as f32);
        axle + h * 0.42 + h * 0.2
    }

    pub fn parse(json: &str) -> Result<Self, VizError> {
        let mut m: Self = serde_json::from_str(json).map_err(|_| VizError::MalformedPayload)?;
        let dims = [m.length_m, m.width_m, m.height_m];
        let points = m.thrusters.iter().flat_map(|t| [t.position, t.direction])
            .chain(m.sensors.iter().flat_map(|s| [s.position, s.rotation_deg, [s.fov_deg, s.range_m, 0.]]))
            .chain([m.center_of_mass, m.center_of_buoyancy.unwrap_or_default(), [m.collision_radius_m, 0., 0.]]);
        if m.profile_id.trim().is_empty()
            || dims.iter().any(|d| !d.is_finite() || *d <= 0. || *d > 500.)
            || m.thrusters.len() > 64
            || m.sensors.len() > 128
            || m.kit_places > 16
            || m.deck.is_some_and(|d| [d.length_m, d.width_m].iter().any(|v| !v.is_finite() || *v <= 0. || *v > 100.) || !d.height_m.is_finite() || d.height_m.abs() > 100.)
            || points.flatten().any(|v| !v.is_finite() || v.abs() > 1e5)
        {
            return Err(VizError::MalformedPayload);
        }
        if let Some(p) = &m.mesh {
            let placement = p.rotation_deg.iter().chain(&p.offset_m).all(|v| v.is_finite() && v.abs() < 1e5);
            if !placement || !p.scale.is_finite() || p.scale <= 0. || p.scale > 1e5 {
                return Err(VizError::MalformedPayload);
            }
            let mesh = mesh_import::load(std::path::Path::new(&p.file)).map_err(|_| VizError::MalformedPayload)?;
            m.mesh_data = Some(Arc::new(mesh));
        }
        Ok(m)
    }
}

/// position, normal, linear-ish sRGB colour, gloss. 40 bytes.
pub type Vertex = [f32; 10];

const HULL: [f32; 4] = [0.93, 0.94, 0.95, 0.75];
const ACCENT: [f32; 4] = [0.95, 0.45, 0.10, 0.6];
const DARK: [f32; 4] = [0.09, 0.10, 0.12, 0.45];
const METAL: [f32; 4] = [0.55, 0.58, 0.62, 0.8];
const DECK: [f32; 4] = [0.22, 0.25, 0.29, 0.25];
const GLASS: [f32; 4] = [0.03, 0.05, 0.08, 0.95];
const PANEL: [f32; 4] = [0.05, 0.10, 0.22, 0.9];

#[derive(Default)]
pub struct MeshBuilder {
    pub vertices: Vec<Vertex>,
}

impl MeshBuilder {
    fn push(&mut self, p: V3, n: V3, c: [f32; 4]) {
        self.vertices.push([p[0], p[1], p[2], n[0], n[1], n[2], c[0], c[1], c[2], c[3]]);
    }
    pub fn triangle(&mut self, a: V3, b: V3, c: V3, col: [f32; 4]) {
        self.tri(a, b, c, col);
    }
    pub fn boat_hull(&mut self, length: f32, half_beam: f32, keel_z: f32, deck_z: f32, col: [f32; 4]) {
        self.hull(0., length, half_beam, keel_z, deck_z, col);
    }
    fn tri(&mut self, a: V3, b: V3, c: V3, col: [f32; 4]) {
        let cr = cross(sub(b, a), sub(c, a));
        if length(cr) < 1e-10 {
            return;
        }
        let n = normalize(cr);
        for p in [a, b, c] {
            self.push(p, n, col);
        }
    }
    fn quad(&mut self, a: V3, b: V3, c: V3, d: V3, col: [f32; 4]) {
        self.tri(a, b, c, col);
        self.tri(a, c, d, col);
    }
    pub fn cuboid(&mut self, center: V3, size: V3, col: [f32; 4]) {
        let h = scale(size, 0.5);
        let p = |x: f32, y: f32, z: f32| add(center, [x * h[0], y * h[1], z * h[2]]);
        self.quad(p(-1., -1., 1.), p(1., -1., 1.), p(1., 1., 1.), p(-1., 1., 1.), col);
        self.quad(p(-1., 1., -1.), p(1., 1., -1.), p(1., -1., -1.), p(-1., -1., -1.), col);
        self.quad(p(1., -1., -1.), p(1., 1., -1.), p(1., 1., 1.), p(1., -1., 1.), col);
        self.quad(p(-1., 1., -1.), p(-1., -1., -1.), p(-1., -1., 1.), p(-1., 1., 1.), col);
        self.quad(p(1., 1., -1.), p(-1., 1., -1.), p(-1., 1., 1.), p(1., 1., 1.), col);
        self.quad(p(-1., -1., -1.), p(1., -1., -1.), p(1., -1., 1.), p(-1., -1., 1.), col);
    }
    /// Truncated cone from `a` to `b` with smooth sides and flat caps.
    pub fn cone(&mut self, a: V3, b: V3, ra: f32, rb: f32, col: [f32; 4]) {
        let axis = normalize(sub(b, a));
        let (u, v) = basis(axis);
        let len = length(sub(b, a)).max(1e-6);
        const N: usize = 24;
        let ring = |i: usize| {
            let (s, c) = (i as f32 / N as f32 * std::f32::consts::TAU).sin_cos();
            add(scale(u, c), scale(v, s))
        };
        for i in 0..N {
            let (d0, d1) = (ring(i), ring(i + 1));
            let slope = (ra - rb) / len;
            let (n0, n1) = (normalize(add(d0, scale(axis, slope))), normalize(add(d1, scale(axis, slope))));
            let (a0, a1) = (add(a, scale(d0, ra)), add(a, scale(d1, ra)));
            let (b0, b1) = (add(b, scale(d0, rb)), add(b, scale(d1, rb)));
            for (p, n) in [(a0, n0), (a1, n1), (b1, n1), (a0, n0), (b1, n1), (b0, n0)] {
                self.push(p, n, col);
            }
            self.tri(a, a1, a0, col);
            self.tri(b, b0, b1, col);
        }
    }
    pub fn cylinder(&mut self, a: V3, b: V3, r: f32, col: [f32; 4]) {
        self.cone(a, b, r, r, col);
    }
    /// Open tube wall drawn on both sides, used for thruster ducts and rotor guards.
    fn duct(&mut self, a: V3, b: V3, r: f32, thickness: f32, col: [f32; 4]) {
        let axis = normalize(sub(b, a));
        let (u, v) = basis(axis);
        const N: usize = 28;
        let ring = |i: usize| {
            let (s, c) = (i as f32 / N as f32 * std::f32::consts::TAU).sin_cos();
            add(scale(u, c), scale(v, s))
        };
        let inner = r - thickness;
        for i in 0..N {
            let (d0, d1) = (ring(i), ring(i + 1));
            let at = |base: V3, d: V3, r: f32| add(base, scale(d, r));
            for (p, n) in [
                (at(a, d0, r), d0), (at(a, d1, r), d1), (at(b, d1, r), d1),
                (at(a, d0, r), d0), (at(b, d1, r), d1), (at(b, d0, r), d0),
            ] {
                self.push(p, n, col);
            }
            for (p, n) in [
                (at(a, d1, inner), d1), (at(a, d0, inner), d0), (at(b, d0, inner), d0),
                (at(a, d1, inner), d1), (at(b, d0, inner), d0), (at(b, d1, inner), d1),
            ] {
                self.push(p, scale(n, -1.), col);
            }
            self.quad(at(b, d0, inner), at(b, d0, r), at(b, d1, r), at(b, d1, inner), col);
            self.quad(at(a, d0, r), at(a, d0, inner), at(a, d1, inner), at(a, d1, r), col);
        }
    }
    pub fn sphere(&mut self, c: V3, r: V3, col: [f32; 4]) {
        self.rounded(c, r, 1., col);
    }
    /// Superellipsoid with half sizes `r`: `e` = 1 is an ellipsoid, towards 0 it becomes a box with soft edges.
    fn rounded(&mut self, c: V3, r: V3, e: f32, col: [f32; 4]) {
        let pow = |v: f32, e: f32| v.signum() * v.abs().powf(e);
        const A: usize = 24;
        const B: usize = 12;
        let at = |i: usize, j: usize| {
            let (st, ct) = (j as f32 / B as f32 * std::f32::consts::PI).sin_cos();
            let (sp, cp) = (i as f32 / A as f32 * std::f32::consts::TAU).sin_cos();
            let (p, n) = (|v: f32| pow(v, e), |v: f32| pow(v, 2. - e));
            ([p(st) * p(cp), p(st) * p(sp), p(ct)], [n(st) * n(cp), n(st) * n(sp), n(ct)])
        };
        for i in 0..A {
            for j in 0..B {
                let q = [at(i, j), at(i, j + 1), at(i + 1, j + 1), at(i + 1, j)];
                for k in [0, 1, 2, 0, 2, 3] {
                    let (d, g) = q[k];
                    let n = normalize([g[0] / r[0], g[1] / r[1], g[2] / r[2]]);
                    self.push(add(c, [d[0] * r[0], d[1] * r[1], d[2] * r[2]]), n, col);
                }
            }
        }
    }
    /// Displacement hull lofted along x. `beam` and `depth` are half-beam and draft plus freeboard limits.
    fn hull(&mut self, center_y: f32, length: f32, half_beam: f32, keel_z: f32, deck_z: f32, col: [f32; 4]) {
        const S: usize = 28;
        // Cross-section from port deck edge under the keel to starboard deck edge: (beam factor, height factor).
        const P: [(f32, f32); 9] = [
            (1., 1.), (1., 0.72), (0.92, 0.42), (0.62, 0.14), (0., 0.), (-0.62, 0.14), (-0.92, 0.42), (-1., 0.72), (-1., 1.),
        ];
        let section = |i: usize| -> Vec<V3> {
            let t = i as f32 / S as f32;
            let x = (t - 0.5) * length;
            let bow = ((t - 0.55) / 0.45).max(0.);
            let stern = ((0.12 - t) / 0.12).max(0.);
            let w = half_beam * (1. - bow.powf(2.2)).max(0.015) * (1. - 0.18 * stern);
            let keel = keel_z + (deck_z - keel_z) * (0.78 * bow.powf(2.6) + 0.22 * stern);
            let sheer = deck_z + (deck_z - keel_z) * 0.16 * bow.powi(2);
            P.iter().map(|&(b, h)| [x + 0.03 * length * bow * h, center_y + b * w, keel + (sheer - keel) * h]).collect()
        };
        let rows: Vec<_> = (0..=S).map(section).collect();
        let normal = |i: usize, k: usize| {
            let (i0, i1) = (i.saturating_sub(1), (i + 1).min(S));
            let (k0, k1) = (k.saturating_sub(1), (k + 1).min(P.len() - 1));
            normalize(cross(sub(rows[i][k1], rows[i][k0]), sub(rows[i1][k], rows[i0][k])))
        };
        for i in 0..S {
            for k in 0..P.len() - 1 {
                let c = if k == 0 || k == P.len() - 2 { col } else if (2..6).contains(&k) { ACCENT } else { col };
                for (a, b) in [(i, k), (i + 1, k), (i + 1, k + 1), (i, k), (i + 1, k + 1), (i, k + 1)] {
                    let n = normal(a, b);
                    // Section runs port to starboard, so the outward side is the one facing away from the hull axis.
                    let p = rows[a][b];
                    let out = [0., p[1] - center_y, p[2] - (keel_z + deck_z) * 0.5];
                    self.push(p, if dot(n, out) < 0. { scale(n, -1.) } else { n }, c);
                }
            }
            let last = P.len() - 1;
            self.quad(rows[i][0], rows[i][last], rows[i + 1][last], rows[i + 1][0], DECK);
        }
        let r = &rows[0];
        for k in 1..P.len() - 1 {
            self.tri(r[0], r[k], r[k + 1], col);
        }
    }

    /// Tapered aerofoil from `root` to `tip` (quarter-chord points), chord along x.
    fn wing(&mut self, root: V3, tip: V3, root_chord: f32, tip_chord: f32, thickness: f32, col: [f32; 4]) {
        // Chord position from the leading edge and half thickness, clockwise around the section.
        const P: [(f32, f32); 12] = [
            (0., 0.), (0.04, 0.3), (0.15, 0.47), (0.35, 0.5), (0.65, 0.32), (0.85, 0.15),
            (1., 0.), (0.85, -0.15), (0.65, -0.32), (0.35, -0.5), (0.15, -0.47), (0.04, -0.3),
        ];
        let up = normalize(cross(sub(tip, root), [1., 0., 0.]));
        let at = |o: V3, chord: f32, k: usize| {
            let (x, t) = P[k % P.len()];
            add(add(o, [(0.25 - x) * chord, 0., 0.]), scale(up, t * thickness * chord))
        };
        for k in 0..P.len() {
            let (a, b, c, d) = (at(root, root_chord, k), at(root, root_chord, k + 1), at(tip, tip_chord, k + 1), at(tip, tip_chord, k));
            let mid = scale(add(root, tip), 0.5);
            let n = cross(sub(b, a), sub(d, a));
            // Both sides of the aircraft use this section, so the winding follows the outward direction.
            if dot(n, sub(scale(add(a, c), 0.5), mid)) >= 0. { self.quad(a, b, c, d, col) } else { self.quad(d, c, b, a, col) }
            self.tri(sub(tip, [tip_chord * 0.25, 0., 0.]), d, c, col);
            self.tri(sub(tip, [tip_chord * 0.25, 0., 0.]), c, d, col);
        }
    }

    fn thruster(&mut self, t: &ThrusterModel, size: f32, mount: V3) {
        let p = t.position.map(|v| v as f32);
        let d = normalize(t.direction.map(|v| v as f32));
        let r = size;
        self.cylinder(sub(p, scale(d, r * 1.5)), add(p, scale(d, r * 1.1)), r * 0.38, DARK);
        self.sphere(add(p, scale(d, r * 1.1)), [r * 0.38; 3], METAL);
        self.duct(sub(p, scale(d, r * 1.35)), sub(p, scale(d, r * 0.35)), r, r * 0.12, DARK);
        let (u, v) = basis(d);
        let hub = sub(p, scale(d, r * 0.85));
        for k in 0..3 {
            let (s, c) = (k as f32 * std::f32::consts::TAU / 3.).sin_cos();
            let radial = add(scale(u, c), scale(v, s));
            let side = normalize(add(cross(d, radial), scale(d, 0.6)));
            let tip = add(hub, scale(radial, r * 0.84));
            let w = scale(side, r * 0.2);
            self.quad(sub(hub, w), add(hub, w), add(tip, w), sub(tip, w), METAL);
            self.quad(sub(tip, w), add(tip, w), add(hub, w), sub(hub, w), METAL);
        }
        if length(sub(mount, p)) > r * 0.5 {
            self.cylinder(p, mount, r * 0.2, METAL);
        }
    }

    fn rotor(&mut self, t: &ThrusterModel, radius: f32) {
        let p = t.position.map(|v| v as f32);
        self.cylinder(sub(p, [0., 0., radius * 0.12]), add(p, [0., 0., radius * 0.12]), radius * 0.14, DARK);
        let top = add(p, [0., 0., radius * 0.13]);
        // A parked position per rotor. The blades never turn here: only a reported thrust draws the disc.
        let park = 0.5 + p[0].signum() * 0.45 + p[1].signum() * 0.8;
        for a in [park, park + std::f32::consts::PI] {
            let (d, side) = ([a.cos(), a.sin(), 0.], [-a.sin(), a.cos(), 0.12]);
            let at = |along: f32, width: f32| (add(top, add(scale(d, radius * along), scale(side, radius * width))), add(top, add(scale(d, radius * along), scale(side, -radius * width))));
            let (r0, r1) = at(0.08, 0.05);
            let (m0, m1) = at(0.35, 0.1);
            let (t0, t1) = at(1., 0.045);
            for (a0, a1, b0, b1) in [(r0, r1, m0, m1), (m0, m1, t0, t1)] {
                self.quad(a1, b1, b0, a0, DARK);
                self.quad(a0, b0, b1, a1, DARK);
            }
        }
    }

    fn sensor(&mut self, s: &SensorModel, deck_z: f32, unit: f32) {
        let p = s.position.map(|v| v as f32);
        let kind = s.kind.to_ascii_lowercase();
        let r = unit;
        if p[2] > deck_z + r {
            self.cylinder([p[0], p[1], deck_z], [p[0], p[1], p[2] - r * 0.3], r * 0.28, METAL);
        }
        if kind.contains("lidar") {
            self.cylinder([p[0], p[1], p[2] - r * 0.8], [p[0], p[1], p[2] - r * 0.35], r, DARK);
            self.cylinder([p[0], p[1], p[2] - r * 0.35], [p[0], p[1], p[2] + r * 0.35], r * 0.94, GLASS);
            self.cylinder([p[0], p[1], p[2] + r * 0.35], [p[0], p[1], p[2] + r * 0.7], r, METAL);
        } else if kind.contains("gps") || kind.contains("gnss") {
            self.cylinder([p[0], p[1], p[2] - r * 0.3], [p[0], p[1], p[2] + r * 0.1], r * 1.25, HULL);
            self.sphere([p[0], p[1], p[2] + r * 0.1], [r * 1.25, r * 1.25, r * 0.55], HULL);
        } else if kind.contains("camera") {
            self.cuboid(p, [r * 1.4, r * 1.8, r * 1.3], DARK);
            self.cylinder([p[0] + r * 0.6, p[1], p[2]], [p[0] + r * 1.15, p[1], p[2]], r * 0.5, GLASS);
        } else if kind.contains("sonar") || kind.contains("echo") || kind.contains("depth") {
            self.cylinder([p[0], p[1], p[2] - r * 0.7], [p[0], p[1], p[2] + r * 0.7], r * 0.6, DARK);
        } else if !kind.contains("battery") {
            self.cuboid(p, [r * 1.3, r * 1.3, r * 0.6], ACCENT);
        }
    }
}

/// Vehicle geometry. The rudder is a separate part so that it can follow a reported angle.
pub struct BuiltModel {
    pub body: Vec<Vertex>,
    /// Hinge position and geometry relative to it.
    pub rudder: Option<(V3, Vec<Vertex>)>,
}

fn placed(mesh: &ImportedMesh, p: &MeshPlacement) -> Vec<Vertex> {
    let [r, pitch, y] = p.rotation_deg;
    let m = pose(p.offset_m.map(|v| v as f32), r, pitch, y);
    mesh.vertices.iter().map(|v| {
        let q = transform_point(&m, scale([v[0], v[1], v[2]], p.scale as f32));
        let n = transform_dir(&m, [v[3], v[4], v[5]]);
        [q[0], q[1], q[2], n[0], n[1], n[2], v[6], v[7], v[8], v[9]]
    }).collect()
}

/// Radius and distance behind the mounting point of a propeller, shared by the geometry and its thrust disc.
pub fn propeller_place(m: &VehicleModel, t: &ThrusterModel) -> (f32, f32) {
    let (l, w, h) = (m.length_m as f32, m.width_m as f32, m.height_m as f32);
    let kind = m.platform_kind.to_ascii_lowercase();
    if kind.contains("underwater") || kind.contains("rov") {
        let r = l.min(w) * 0.13;
        (r * 0.84, r * 0.85)
    } else if kind.contains("ground") {
        (0., 0.) // Wheels have no disc.
    } else if kind.contains("aerial") {
        let r = l.min(w);
        if t.direction[2].abs() > 0.7 { (r * 0.2, -r * 0.03) } else { (r * 0.059, r * 0.06) }
    } else {
        (h * 0.109, h * 0.11)
    }
}

pub fn build(m: &VehicleModel) -> BuiltModel {
    if let (Some(p), Some(mesh)) = (&m.mesh, &m.mesh_data) {
        return BuiltModel { body: placed(mesh, p), rudder: None };
    }
    let mut b = MeshBuilder::default();
    let mut rudder = None;
    let (l, w, h) = (m.length_m as f32, m.width_m as f32, m.height_m as f32);
    let kind = m.platform_kind.to_ascii_lowercase();
    let layout = m.layout.to_ascii_lowercase();
    let unit = (l.min(w * 1.6) * 0.045).max(0.008);
    let wheel = |t: &ThrusterModel| t.id.to_ascii_lowercase().contains("wheel");
    let vertical = |t: &ThrusterModel| t.direction[2].abs() > 0.7;
    let deck_top;

    if kind.contains("underwater") || kind.contains("rov") {
        // Open-frame vehicle with a buoyancy block and twin pressure housings. The profile may place thrusters
        // outside the declared body, so the keel spine reaches as far as they do.
        b.rounded([0., 0., h * 0.34], [l * 0.48, w * 0.42, h * 0.15], 0.35, ACCENT);
        b.rounded([0., 0., h * 0.36], [l * 0.3, w * 0.435, h * 0.05], 0.3, HULL);
        let reach = m.thrusters.iter().map(|t| t.position[0].abs() as f32).fold(l * 0.4, f32::max);
        b.cylinder([-reach, 0., -h * 0.05], [reach, 0., -h * 0.05], h * 0.035, DARK);
        for y in [-0.22, 0.22] {
            b.cylinder([-l * 0.36, w * y, -h * 0.05], [l * 0.36, w * y, -h * 0.05], h * 0.14, METAL);
            b.sphere([l * 0.36, w * y, -h * 0.05], [h * 0.14; 3], GLASS);
        }
        for y in [-0.46f32, 0.46] {
            b.cuboid([0., w * y, -h * 0.46], [l, w * 0.05, h * 0.06], DARK);
            for x in [-0.4f32, 0.4] {
                b.cuboid([l * x, w * y, -h * 0.12], [l * 0.05, w * 0.05, h * 0.68], DARK);
            }
        }
        deck_top = h * 0.47;
        for t in &m.thrusters {
            let p = t.position.map(|v| v as f32);
            // On the centre line the spine carries it, elsewhere the nearest pressure housing.
            let mount = if p[1].abs() < w * 0.1 { [p[0], 0., -h * 0.05] } else { [p[0].clamp(-l * 0.3, l * 0.3), p[1].signum() * w * 0.22, -h * 0.05] };
            b.thruster(t, l.min(w) * 0.13, mount);
        }
    } else if kind.contains("ground") {
        let axle = m.thrusters.iter().find(|t| wheel(t)).map(|t| t.position[2] as f32).unwrap_or(-h * 0.25);
        let body = axle + h * 0.42;
        b.rounded([0., 0., body], [l * 0.47, w * 0.32, h * 0.18], 0.25, DECK);
        if m.kit_places > 0 {
            // An open rack for the kits, with a rail around it, and the electronics in front.
            let z = m.rack_z();
            b.cuboid([-l * 0.10, 0., z - h * 0.02], [l * 0.62, w * 0.72, h * 0.035], METAL);
            for y in [-0.36f32, 0.36] {
                b.cylinder([-l * 0.41, w * y, z + h * 0.16], [l * 0.21, w * y, z + h * 0.16], h * 0.018, ACCENT);
                for x in [-0.41f32, -0.1, 0.21] {
                    b.cylinder([l * x, w * y, z], [l * x, w * y, z + h * 0.16], h * 0.015, ACCENT);
                }
            }
            b.cylinder([-l * 0.41, -w * 0.36, z + h * 0.16], [-l * 0.41, w * 0.36, z + h * 0.16], h * 0.018, ACCENT);
            b.rounded([l * 0.33, 0., body + h * 0.21], [l * 0.10, w * 0.25, h * 0.12], 0.3, ACCENT);
            b.cuboid([l * 0.33, 0., body + h * 0.335], [l * 0.12, w * 0.3, h * 0.02], PANEL);
        } else {
            b.rounded([-l * 0.06, 0., body + h * 0.21], [l * 0.3, w * 0.26, h * 0.1], 0.3, ACCENT);
            b.cuboid([-l * 0.06, 0., body + h * 0.315], [l * 0.4, w * 0.36, h * 0.02], PANEL);
        }
        b.cylinder([l * 0.49, -w * 0.3, body - h * 0.04], [l * 0.49, w * 0.3, body - h * 0.04], h * 0.04, DARK);
        for y in [-0.2f32, 0.2] {
            b.cylinder([l * 0.44, w * y, body + h * 0.04], [l * 0.475, w * y, body + h * 0.04], h * 0.05, HULL);
        }
        deck_top = body + h * 0.16;
        for t in &m.thrusters {
            let p = t.position.map(|v| v as f32);
            let (r, side) = (h * 0.3, if p[1] < 0. { -1. } else { 1. });
            b.cylinder([p[0], p[1] - side * w * 0.07, p[2]], [p[0], p[1] + side * w * 0.07, p[2]], r, DARK);
            b.cylinder([p[0], p[1] + side * w * 0.05, p[2]], [p[0], p[1] + side * w * 0.085, p[2]], r * 0.5, METAL);
            b.cylinder([p[0], p[1], p[2]], [p[0] * 0.85, side * w * 0.2, body - h * 0.08], h * 0.035, METAL);
            for k in 0..14 {
                let (s, c) = (k as f32 / 14. * std::f32::consts::TAU).sin_cos();
                let at = |y: f32| [p[0] + c * r, p[1] + y, p[2] + s * r];
                b.cylinder(at(-w * 0.065), at(w * 0.065), r * 0.07, DARK);
            }
        }
    } else if kind.contains("aerial") {
        let r = l.min(w);
        b.sphere([l * 0.04, 0., 0.], [l * 0.42, r * 0.13, r * 0.11], HULL);
        b.sphere([l * 0.3, 0., r * 0.03], [l * 0.14, r * 0.09, r * 0.075], GLASS);
        let fixed_wing = layout.contains("vtol") || layout.contains("wing") || w > l * 1.25;
        if fixed_wing {
            for s in [-1., 1.] {
                b.wing([0., 0., r * 0.075], [-l * 0.03, s * w * 0.49, r * 0.1], l * 0.21, l * 0.12, 0.12, HULL);
                b.wing([-l * 0.44, 0., r * 0.1], [-l * 0.46, s * w * 0.17, r * 0.1], l * 0.12, l * 0.08, 0.12, ACCENT);
            }
            b.wing([-l * 0.44, 0., r * 0.08], [-l * 0.48, 0., r * 0.3], l * 0.13, l * 0.07, 0.12, ACCENT);
        }
        for s in [-1., 1.] {
            b.cylinder([-l * 0.16, s * r * 0.13, -r * 0.2], [l * 0.18, s * r * 0.13, -r * 0.2], r * 0.012, DARK);
            for x in [-0.09f32, 0.1] {
                b.cylinder([l * x, s * r * 0.06, -r * 0.05], [l * x, s * r * 0.13, -r * 0.2], r * 0.01, DARK);
            }
        }
        for t in &m.thrusters {
            let p = t.position.map(|v| v as f32);
            if vertical(t) {
                let root = if fixed_wing { [0., p[1], r * 0.075] } else { [p[0] * 0.15, p[1] * 0.15, 0.] };
                b.cylinder(root, [p[0], p[1], p[2] - r * 0.02], r * 0.022, DARK);
                b.rotor(t, r * 0.2);
            } else {
                b.thruster(t, r * 0.07, [p[0] * 0.8, p[1] * 0.5, 0.]);
            }
        }
        deck_top = r * 0.11;
    } else if layout.contains("sail") {
        b.hull(0., l, w * 0.48, -h * 0.12, h * 0.13, HULL);
        deck_top = h * 0.13;
        let mast = h * 0.9;
        b.cuboid([-l * 0.06, 0., -h * 0.2], [l * 0.16, w * 0.05, h * 0.2], DARK);
        let mut blade = MeshBuilder::default();
        blade.cuboid([-l * 0.028, 0., 0.], [l * 0.06, w * 0.035, h * 0.2], ACCENT);
        blade.cylinder([0., 0., -h * 0.09], [0., 0., h * 0.2], l * 0.006, METAL);
        rudder = Some(([-l * 0.47, 0., -h * 0.09], blade.vertices));
        b.cylinder([l * 0.1, 0., deck_top], [l * 0.1, 0., mast], l * 0.009, METAL);
        b.cylinder([l * 0.1, 0., deck_top + h * 0.05], [-l * 0.38, 0., deck_top + h * 0.05], l * 0.007, METAL);
        for (a, c, d) in [
            ([l * 0.09, 0., deck_top + h * 0.07], [-l * 0.37, 0., deck_top + h * 0.07], [l * 0.09, 0., mast * 0.98]),
            ([l * 0.48, 0., deck_top + h * 0.02], [l * 0.12, 0., deck_top + h * 0.05], [l * 0.11, 0., mast * 0.85]),
        ] {
            b.tri(a, c, d, HULL);
            b.tri(d, c, a, HULL);
        }
    } else {
        // Surface vessel: twin hulls when the actuation layout says so, otherwise a single hull.
        let twin = layout.contains("catamaran")
            || (m.thrusters.len() >= 2 && m.thrusters.iter().all(|t| t.position[1].abs() > m.width_m * 0.3));
        let (keel, deck) = (-h * 0.34, h * 0.26);
        if twin {
            let ty = m.thrusters.iter().map(|t| t.position[1].abs() as f32).fold(0., f32::max);
            let y = if ty > w * 0.25 && ty < w * 0.46 { ty } else { w * 0.38 };
            let half = (w * 0.5 - y).clamp(w * 0.06, w * 0.16);
            for s in [-1., 1.] {
                b.hull(s * y, l, half, keel, deck, HULL);
            }
            for x in [-0.26f32, 0.17] {
                b.cylinder([l * x, -y, deck + h * 0.03], [l * x, y, deck + h * 0.03], h * 0.045, METAL);
            }
            b.cuboid([-l * 0.05, 0., deck + h * 0.09], [l * 0.52, y * 1.75, h * 0.05], DECK);
            if let Some(d) = m.deck {
                landing_deck(&mut b, &d, y, deck);
            } else {
            b.cuboid([-l * 0.12, 0., deck + h * 0.22], [l * 0.27, w * 0.32, h * 0.22], HULL);
            b.cuboid([-l * 0.12, 0., deck + h * 0.34], [l * 0.24, w * 0.28, h * 0.025], PANEL);
            b.cuboid([l * 0.05, 0., deck + h * 0.2], [l * 0.05, w * 0.26, h * 0.14], ACCENT);
            b.cuboid([l * 0.28, 0., deck + h * 0.075], [l * 0.24, w * 0.12, h * 0.04], METAL);
            }
            deck_top = deck + h * 0.1;
        } else {
            b.hull(0., l, w * 0.48, keel, deck, HULL);
            b.cuboid([-l * 0.08, 0., deck + h * 0.15], [l * 0.36, w * 0.52, h * 0.3], HULL);
            b.cuboid([-l * 0.08, 0., deck + h * 0.31], [l * 0.32, w * 0.46, h * 0.03], PANEL);
            deck_top = deck;
        }
        for t in &m.thrusters {
            let p = t.position.map(|v| v as f32);
            b.thruster(t, h * 0.13, [p[0], p[1], p[2] + h * 0.22]);
        }
    }
    for s in &m.sensors {
        b.sensor(s, deck_top, unit);
    }
    BuiltModel { body: b.vertices, rudder }
}

/// The place on a boat where an aircraft lands: a plate on struts with markings, a rail that folds out, contacts and lights.
fn landing_deck(b: &mut MeshBuilder, d: &DeckModel, hull_y: f32, low: f32) {
    let (l, w, z) = (d.length_m as f32, d.width_m as f32, d.height_m as f32);
    let white = [0.95, 0.95, 0.93, 0.2];
    b.cuboid([0., 0., z - 0.035], [l, w, 0.07], DECK);
    for s in [-1., 1.] {
        for x in [-0.42f32, -0.14, 0.14, 0.42] {
            b.cylinder([l * x, s * hull_y, low], [l * x, s * w * 0.42, z - 0.05], 0.028, METAL);
        }
        b.cuboid([0., s * (w * 0.5 - 0.03), z + 0.004], [l, 0.05, 0.008], ACCENT);
        b.cuboid([s * (l * 0.5 - 0.03), 0., z + 0.004], [0.05, w, 0.008], ACCENT);
        // Safety net outside the edge.
        for k in 0..9 {
            let x = l * (k as f32 / 8. - 0.5);
            b.cylinder([x, s * w * 0.5, z - 0.03], [x, s * (w * 0.5 + 0.16), z + 0.03], 0.008, DARK);
        }
        b.cylinder([-l * 0.5, s * (w * 0.5 + 0.16), z + 0.03], [l * 0.5, s * (w * 0.5 + 0.16), z + 0.03], 0.01, DARK);
        for x in [-1f32, 1.] {
            b.sphere([x * (l * 0.5 - 0.06), s * (w * 0.5 - 0.06), z + 0.02], [0.035, 0.035, 0.02], [0.35, 0.95, 0.45, 0.95]);
        }
    }
    let r = l.min(w) * 0.38;
    for k in 0..48 {
        let (s0, c0) = (k as f32 / 48. * std::f32::consts::TAU).sin_cos();
        let (s1, c1) = ((k + 1) as f32 / 48. * std::f32::consts::TAU).sin_cos();
        let at = |s: f32, c: f32, q: f32| [c * q, s * q, z + 0.006];
        b.quad(at(s0, c0, r - 0.05), at(s0, c0, r), at(s1, c1, r), at(s1, c1, r - 0.05), white);
    }
    b.cuboid([0., 0., z + 0.003], [0.08, r * 0.8, 0.008], white);
    for s in [-1., 1.] {
        b.cuboid([0., s * r * 0.4, z + 0.003], [r * 0.95, 0.08, 0.008], white);
        // Contact rails of the charger, where the gear of the aircraft stands, and the clamps beside them.
        b.cuboid([0., s * r * 0.21, z + 0.012], [r * 0.7, 0.045, 0.02], [0.80, 0.55, 0.22, 0.9]);
        b.cuboid([-r * 0.42, s * r * 0.21, z + 0.03], [0.05, 0.10, 0.06], METAL);
    }
    // Charger and radio behind the plate.
    b.rounded([-l * 0.5 - 0.22, 0., z - 0.10], [0.16, w * 0.22, 0.15], 0.25, HULL);
    b.cuboid([-l * 0.5 - 0.22, 0., z + 0.055], [0.22, w * 0.34, 0.012], PANEL);
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn every_family_builds_finite_bounded_geometry() {
        for (kind, layout) in [
            ("SurfaceVessel", "twin_catamaran_reversible"), ("SurfaceVessel", "sail_rudder"), ("SurfaceVessel", ""),
            ("UnderwaterVehicle", ""), ("GroundVehicle", ""), ("AerialVehicle", "vtol"), ("Unknown", ""),
        ] {
            let json = format!(
                r#"{{"profileId":"p","platformKind":"{kind}","layout":"{layout}","lengthM":1.35,"widthM":0.68,"heightM":0.38,
                "thrusters":[{{"id":"a","position":[-0.58,0.26,-0.08],"direction":[1,0,0]}},{{"id":"wheel_b","position":[0.4,-0.26,0],"direction":[0,0,1]}}],
                "deck":{{"lengthM":1,"widthM":0.7,"heightM":0.3}},"kitPlaces":4,
                "sensors":[{{"id":"l","kind":"Lidar","position":[0.48,0,0.28],"fovDeg":240,"rangeM":35}}]}}"#
            );
            let built = build(&VehicleModel::parse(&json).unwrap());
            assert_eq!(built.rudder.is_some(), layout.contains("sail"));
            let mesh = built.body;
            assert!(mesh.len() > 300 && mesh.len() % 3 == 0);
            for v in &mesh {
                assert!(v.iter().all(|c| c.is_finite()));
                assert!(v[..3].iter().all(|c| c.abs() < 2.), "{kind}/{layout} {v:?}");
                assert!((length([v[3], v[4], v[5]]) - 1.).abs() < 1e-3);
            }
        }
        assert!(VehicleModel::parse(r#"{"profileId":"p","lengthM":-1,"widthM":1,"heightM":1}"#).is_err());
        assert!(VehicleModel::parse(r#"{"profileId":"","lengthM":1,"widthM":1,"heightM":1}"#).is_err());
    }

    #[test]
    fn imported_mesh_is_scaled_turned_and_moved_without_touching_the_declared_size() {
        let file = std::env::temp_dir().join(format!("hydronom-model-{}.glb", std::process::id()));
        std::fs::write(&file, crate::mesh_import::tests::sample_glb()).unwrap();
        let json = |scale: f64| serde_json::json!({
            "profileId": "p", "lengthM": 1.0, "widthM": 1.0, "heightM": 1.0,
            "mesh": { "file": file.to_str().unwrap(), "scale": scale, "rotationDeg": [0, 0, 90], "offsetM": [0, 0, 1] }
        }).to_string();
        let m = VehicleModel::parse(&json(2.)).unwrap();
        let body = build(&m).body;
        // 2 m forward becomes 4 m to the left; 0.5 m up becomes 2 m.
        let reach = |k: usize| body.iter().map(|v| v[k]).fold(f32::MIN, f32::max);
        assert!((reach(1) - 4.).abs() < 1e-4 && (reach(2) - 2.).abs() < 1e-4);
        assert_eq!(m.length_m, 1.);
        assert!(VehicleModel::parse(&json(0.)).is_err());
        std::fs::remove_file(&file).unwrap();
        assert!(VehicleModel::parse(&json(1.)).is_err(), "a missing file must not pass silently");
    }
}
