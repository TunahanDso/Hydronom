//! What a scene with several vehicles needs besides the vehicles: the ground, coloured paths and the scenery of a coast.
//! Everything here is drawn from data that a producer sent. Nothing moves by itself.
use crate::math::*;
use crate::model::{MeshBuilder, Vertex};
use crate::VizError;
use serde::Deserialize;

/// Regular grid of ground heights in world ENU metres. Heights below zero lie under water.
#[derive(Debug, Clone, PartialEq)]
pub struct Terrain {
    pub min: [f64; 2],
    pub step_m: f64,
    pub columns: usize,
    pub rows: usize,
    pub heights: Vec<f32>,
    pub key: u64,
}

pub const MAX_TERRAIN_POINTS: usize = 1024 * 1024;

impl Terrain {
    pub fn new(min: [f64; 2], step_m: f64, columns: usize, rows: usize, heights: &[f32]) -> Result<Self, VizError> {
        use std::hash::{Hash, Hasher};
        if columns < 2 || rows < 2 || columns > 2048 || rows > 2048 || columns * rows > MAX_TERRAIN_POINTS || heights.len() != columns * rows {
            return Err(VizError::MalformedPayload);
        }
        if !(step_m.is_finite() && step_m > 0. && min.iter().all(|v| v.is_finite()) && heights.iter().all(|h| h.is_finite())) {
            return Err(VizError::NonFiniteValue);
        }
        let mut h = std::collections::hash_map::DefaultHasher::new();
        bytemuck::cast_slice::<_, u8>(heights).hash(&mut h);
        (min[0].to_bits(), min[1].to_bits(), step_m.to_bits(), columns, "terrain").hash(&mut h);
        Ok(Self { min, step_m, columns, rows, heights: heights.to_vec(), key: h.finish() })
    }

    /// Triangles relative to the south-west corner of the grid, with normals from the neighbouring heights.
    pub fn mesh(&self) -> Vec<Vertex> {
        let (n, m, s) = (self.columns, self.rows, self.step_m as f32);
        let z = |i: usize, j: usize| self.heights[j.min(m - 1) * n + i.min(n - 1)];
        let vertex = |i: usize, j: usize| -> Vertex {
            let across = |a: usize, b: usize| (b - a).max(1) as f32 * s;
            let (i0, i1, j0, j1) = (i.saturating_sub(1), (i + 1).min(n - 1), j.saturating_sub(1), (j + 1).min(m - 1));
            let g = normalize([-(z(i1, j) - z(i0, j)) / across(i0, i1), -(z(i, j1) - z(i, j0)) / across(j0, j1), 1.]);
            let c = ground_color(z(i, j), g[2]);
            [i as f32 * s, j as f32 * s, z(i, j), g[0], g[1], g[2], c[0], c[1], c[2], 0.02]
        };
        let mut v = Vec::with_capacity((n - 1) * (m - 1) * 6);
        for j in 0..m - 1 {
            for i in 0..n - 1 {
                let (a, b, c, d) = (vertex(i, j), vertex(i + 1, j), vertex(i + 1, j + 1), vertex(i, j + 1));
                v.extend([a, b, c, a, c, d]);
            }
        }
        v
    }
}

/// Sand, rock and grass by height and slope. A reading aid, not a survey of the sediment.
fn ground_color(z: f32, up: f32) -> [f32; 3] {
    let mix = |a: [f32; 3], b: [f32; 3], t: f32| [0, 1, 2].map(|i| a[i] + (b[i] - a[i]) * t.clamp(0., 1.));
    let (sand, wet, deep, grass, rock) = ([0.80, 0.73, 0.57], [0.66, 0.61, 0.48], [0.42, 0.45, 0.40], [0.36, 0.45, 0.24], [0.45, 0.43, 0.40]);
    let flat = if z < 0. { mix(wet, deep, -z / 28.) } else { mix(sand, grass, (z - 1.2) / 2.5) };
    mix(rock, flat, (up - 0.62) / 0.22)
}

#[derive(Debug, Clone, PartialEq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PathV1 {
    /// Consecutive x, y, z in world ENU metres.
    pub points: Vec<f64>,
    pub color: [f32; 4],
    #[serde(default = "one")]
    pub width: f32,
    /// Pairs of points that are not connected to each other.
    #[serde(default)]
    pub pairs: bool,
    /// Shows, fainter, through what lies in front of it.
    #[serde(default)]
    pub through: bool,
    /// Draws the foam that a hull of this beam leaves behind. The last point is the stern.
    #[serde(default)]
    pub wake_beam_m: f64,
    /// Share of the full foam, from the reported speed.
    #[serde(default)]
    pub wake_strength: f64,
    /// Fills the polygon with this opacity.
    #[serde(default)]
    pub fill: f32,
}
fn one() -> f32 {
    1.
}

/// Separate lists let a producer send what never changes only once.
pub const PATH_SLOTS: usize = 4;
pub const MAX_PATH_POINTS: usize = 400_000;

pub fn parse_paths(json: &str) -> Result<Vec<PathV1>, VizError> {
    let paths: Vec<PathV1> = serde_json::from_str(json).map_err(|_| VizError::MalformedPayload)?;
    if paths.iter().map(|p| p.points.len()).sum::<usize>() > MAX_PATH_POINTS * 3 || paths.iter().any(|p| p.points.len() % 3 != 0) {
        return Err(VizError::MalformedPayload);
    }
    let good = |p: &PathV1| {
        p.points.iter().all(|v| v.is_finite()) && p.color.iter().chain([&p.width, &p.fill]).all(|v| v.is_finite()) && p.wake_beam_m.is_finite() && p.wake_strength.is_finite()
    };
    if paths.iter().all(good) { Ok(paths) } else { Err(VizError::NonFiniteValue) }
}

/// One regular wave of the simulated sea. The phase belongs to the world origin at simulation time zero.
#[derive(Debug, Clone, Copy, PartialEq, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct WaveV1 {
    pub amplitude_m: f64,
    pub wavelength_m: f64,
    pub direction_rad: f64,
    pub phase_rad: f64,
}
pub const MAX_WAVES: usize = 16;

// ---- Scenery ---------------------------------------------------------------------------------------------------

/// Every shape stands on z = 0, reaches z = 1 and has radius 1, unless `true_size` says that it is in metres.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum Scenery {
    Rock(u8),
    Rubble,
    Tower,
    Beacon,
    Pile,
    SeaBuoy,
    SmallBuoy,
    Container,
    Pad,
    Dock,
    House,
    Pipe,
    Anchor,
    Net,
    Drum,
    Cable,
    /// Slabs, beams and bent bars of a bridge that fell.
    Wreck(u8),
    /// Earth, boulders and torn trees of a slide.
    Slide(u8),
    Person,
    /// One metre long, wide and high.
    Kit,
    Raft,
    /// Boats are 1 m long, 1 m wide and 1 m high from the waterline, so that the declared sizes scale them.
    Boat(BoatKind),
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum BoatKind {
    Ferry,
    Trawler,
    Sail,
    Rib,
    Coaster,
    Small,
    /// A trunk that the flood carries.
    Log,
}

impl Scenery {
    /// `None` for kinds that the renderer draws in another way or does not know.
    pub fn of(kind: &str, id: &str) -> Option<Self> {
        let pick = id.bytes().fold(7u8, |a, b| a.wrapping_mul(31).wrapping_add(b));
        Some(match kind {
            "rock" | "pinnacle" => Self::Rock(pick % 4),
            "breakwater" => Self::Rubble,
            "tower" => Self::Tower,
            "beacon" => Self::Beacon,
            "pile" => Self::Pile,
            "sea_buoy" => Self::SeaBuoy,
            "small_buoy" => Self::SmallBuoy,
            "debris" => Self::Container,
            "pad" => Self::Pad,
            "dock" => Self::Dock,
            "house" => Self::House,
            "pipe-joint" => Self::Pipe,
            "lost-anchor" => Self::Anchor,
            "sunken-net" => Self::Net,
            "drum" => Self::Drum,
            "cable-end" => Self::Cable,
            "wreck" => Self::Wreck(pick % 4),
            "landslide" => Self::Slide(pick % 4),
            "person" => Self::Person,
            "kit" => Self::Kit,
            "raft" => Self::Raft,
            "boat_log" => Self::Boat(BoatKind::Log),
            "boat_ferry" => Self::Boat(BoatKind::Ferry),
            "boat_trawler" => Self::Boat(BoatKind::Trawler),
            "boat_sailboat" => Self::Boat(BoatKind::Sail),
            "boat_rib" => Self::Boat(BoatKind::Rib),
            "boat_coaster" => Self::Boat(BoatKind::Coaster),
            "boat_small" => Self::Boat(BoatKind::Small),
            _ => return None,
        })
    }

    pub fn mesh(self) -> Vec<Vertex> {
        let mut b = MeshBuilder::default();
        match self {
            Self::Rock(seed) => rock(&mut b, seed as f32 * 3.7 + 1.),
            Self::Rubble => {
                for i in 0..46 {
                    let (a, r) = (i as f32 * 2.399, (i as f32 / 46.).sqrt() * 0.86);
                    let size = 0.2 + 0.1 * hash(i as f32);
                    let top = 0.98 - r.powi(3) * 0.22 - 0.05 * hash(i as f32 + 9.);
                    let c = 0.40 + 0.14 * hash(i as f32 + 4.);
                    stone(&mut b, [r * a.cos(), r * a.sin(), top - 0.04], [size, size * 0.9, 0.05 + 0.03 * hash(i as f32 + 2.)], i as f32, [c, c * 0.98, c * 0.94, 0.05]);
                }
                b.cone([0.; 3], [0., 0., 0.86], 1., 0.9, [0.34, 0.33, 0.31, 0.05]);
            }
            Self::Tower => {
                let (white, red) = ([0.93, 0.93, 0.91, 0.3], [0.78, 0.16, 0.13, 0.3]);
                for i in 0..6 {
                    let (z0, z1) = (i as f32 * 0.14, (i + 1) as f32 * 0.14);
                    b.cone([0., 0., z0], [0., 0., z1], 1. - 0.45 * z0, 1. - 0.45 * z1, if i % 2 == 0 { white } else { red });
                }
                b.cylinder([0., 0., 0.84], [0., 0., 0.86], 0.95, DARK);
                b.cylinder([0., 0., 0.86], [0., 0., 0.95], 0.42, [0.98, 0.92, 0.6, 0.95]);
                b.cone([0., 0., 0.95], [0., 0., 1.], 0.56, 0.05, red);
            }
            Self::Beacon => {
                b.cylinder([0.; 3], [0., 0., 0.93], 0.55, [0.62, 0.60, 0.55, 0.1]);
                b.cylinder([0., 0., 0.84], [0., 0., 0.955], 1., [0.95, 0.78, 0.10, 0.4]);
                b.cone([0., 0., 0.955], [0., 0., 1.], 0.35, 0.2, [0.98, 0.95, 0.7, 0.9]);
            }
            Self::Pile => b.cylinder([0.; 3], [0., 0., 1.], 1., [0.36, 0.22, 0.14, 0.1]),
            Self::SeaBuoy => {
                let (red, light) = ([0.85, 0.12, 0.10, 0.5], [0.98, 0.85, 0.35, 0.95]);
                b.cone([0., 0., 0.05], [0., 0., 0.33], 0.75, 1., red);
                b.cone([0., 0., 0.33], [0., 0., 0.42], 1., 0.7, [0.94, 0.94, 0.92, 0.5]);
                for k in 0..4 {
                    let (s, c) = (k as f32 * std::f32::consts::FRAC_PI_2).sin_cos();
                    b.cylinder([0.55 * c, 0.55 * s, 0.42], [0.22 * c, 0.22 * s, 0.86], 0.06, red);
                }
                b.cylinder([0., 0., 0.60], [0., 0., 0.84], 0.36, red);
                b.cylinder([0., 0., 0.86], [0., 0., 1.], 0.17, light);
            }
            Self::SmallBuoy => b.sphere([0., 0., 0.55], [1., 1., 0.45], [0.95, 0.45, 0.10, 0.5]),
            Self::Container => {
                b.cuboid([0., 0., 0.5], [1.75, 0.85, 0.98], [0.62, 0.24, 0.16, 0.2]);
                for i in 0..9 {
                    b.cuboid([-0.8 + i as f32 * 0.2, 0., 0.5], [0.05, 0.9, 1.], [0.50, 0.19, 0.13, 0.2]);
                }
            }
            Self::Pad => {
                b.cylinder([0.; 3], [0., 0., 1.], 1., [0.27, 0.29, 0.31, 0.1]);
                let white = [0.95, 0.95, 0.95, 0.2];
                for k in 0..40 {
                    let a = k as f32 / 40. * std::f32::consts::TAU;
                    b.cuboid([0.86 * a.cos(), 0.86 * a.sin(), 1.], [0.06, 0.06, 0.08], white);
                }
                b.cuboid([0., 0., 1.], [0.12, 0.9, 0.08], white);
                for s in [-0.42, 0.42] {
                    b.cuboid([0., s, 1.], [0.7, 0.12, 0.08], white);
                }
            }
            Self::Dock => {
                b.cuboid([0., 0., 0.93], [2., 2., 0.14], [0.50, 0.38, 0.26, 0.1]);
                for x in [-0.85f32, 0., 0.85] {
                    for y in [-0.85f32, 0.85] {
                        b.cylinder([x, y, 0.], [x, y, 1.08], 0.07, [0.33, 0.25, 0.18, 0.1]);
                    }
                }
            }
            Self::House => {
                b.cuboid([0., 0., 0.34], [2., 1.4, 0.68], [0.86, 0.85, 0.81, 0.15]);
                b.cuboid([0., 0., 0.70], [2.1, 1.5, 0.06], [0.24, 0.31, 0.38, 0.2]);
                b.cuboid([-0.4, 0., 0.85], [0.9, 0.8, 0.28], [0.80, 0.80, 0.78, 0.15]);
                for i in 0..5 {
                    b.cuboid([-0.8 + 0.4 * i as f32, 0.705, 0.42], [0.24, 0.02, 0.2], [0.06, 0.12, 0.18, 0.95]);
                }
            }
            Self::Pipe => {
                b.cylinder([-1., 0., 0.4], [1., 0., 0.4], 0.32, [0.36, 0.38, 0.40, 0.2]);
                b.cylinder([-0.16, 0., 0.4], [0.16, 0., 0.4], 0.46, [0.72, 0.36, 0.14, 0.15]);
                for k in 0..8 {
                    let (s, c) = (k as f32 * std::f32::consts::FRAC_PI_4).sin_cos();
                    b.cylinder([-0.22, 0.40 * c, 0.4 + 0.40 * s], [0.22, 0.40 * c, 0.4 + 0.40 * s], 0.05, DARK);
                }
            }
            Self::Anchor => {
                let iron = [0.30, 0.24, 0.20, 0.15];
                b.cylinder([-0.9, 0., 0.12], [0.8, 0., 0.62], 0.09, iron);
                b.cylinder([0.72, -0.6, 0.6], [0.72, 0.6, 0.6], 0.06, iron);
                for s in [-1., 1.] {
                    b.cone([-0.9, 0., 0.12], [-0.45, s * 0.75, 0.3], 0.1, 0.05, iron);
                    b.cuboid([-0.42, s * 0.72, 0.32], [0.3, 0.12, 0.22], iron);
                }
            }
            Self::Net => {
                for i in 0..14 {
                    let t = i as f32 / 13. * 2. - 1.;
                    let h = |u: f32| 0.35 + 0.3 * ((t * 3.1 + u * 2.3).sin() * (u * 4.).cos());
                    let green = [0.16, 0.36, 0.28, 0.1];
                    for k in 0..12 {
                        let (u0, u1) = (k as f32 / 6. - 1., (k + 1) as f32 / 6. - 1.);
                        b.cylinder([t, u0, h(u0)], [t, u1, h(u1)], 0.018, green);
                        b.cylinder([u0, t, h(u0)], [u1, t, h(u1)], 0.018, green);
                    }
                }
                for k in 0..6 {
                    b.sphere([-1. + k as f32 * 0.4, 0.96, 0.4], [0.09; 3], [0.92, 0.55, 0.12, 0.3]);
                }
            }
            Self::Drum => {
                let paint = [0.16, 0.30, 0.52, 0.3];
                b.cylinder([-0.9, 0., 0.5], [0.9, 0., 0.5], 0.5, paint);
                for x in [-0.88, -0.3, 0.3, 0.88] {
                    b.cylinder([x - 0.04, 0., 0.5], [x + 0.04, 0., 0.5], 0.54, [0.22, 0.24, 0.27, 0.4]);
                }
            }
            Self::Cable => {
                let mut last: Option<V3> = None;
                for i in 0..=60 {
                    let a = i as f32 * 0.32;
                    let r = 0.25 + 0.012 * i as f32;
                    let p = [r * a.cos(), r * a.sin(), 0.12 + 0.05 * (a * 0.7).sin()];
                    if let Some(q) = last {
                        b.cylinder(q, p, 0.07, [0.08, 0.08, 0.09, 0.4]);
                    }
                    last = Some(p);
                }
            }
            Self::Wreck(seed) => {
                let s = seed as f32 * 5.3;
                for i in 0..7 {
                    let q = i as f32 + s;
                    let (a, r) = (hash(q) * std::f32::consts::TAU, 0.55 * hash(q + 3.).sqrt());
                    let z = 0.12 + 0.72 * i as f32 / 6.;
                    let c = 0.44 + 0.12 * hash(q + 1.);
                    let turn = hash(q + 7.) * std::f32::consts::TAU;
                    slab(&mut b, [r * a.cos(), r * a.sin(), z], [0.62 - 0.05 * i as f32, 0.30, 0.09], turn, (hash(q + 9.) - 0.5) * 1.1, [c, c * 0.98, c * 0.93, 0.08]);
                    for k in 0..3 {
                        let (sn, cs) = turn.sin_cos();
                        let from = [r * a.cos() + cs * 0.55, r * a.sin() + sn * 0.55, z];
                        b.cylinder(from, add(from, [cs * 0.22, sn * 0.22 + 0.06 * k as f32, 0.05 * k as f32 - 0.02]), 0.012, [0.36, 0.20, 0.12, 0.3]);
                    }
                }
            }
            Self::Slide(seed) => {
                let s = seed as f32 * 7.7;
                let earth = [0.36, 0.27, 0.18, 0.05];
                mound(&mut b, s, earth);
                for i in 0..16 {
                    let q = i as f32 * 1.7 + s;
                    let (a, r) = (hash(q) * std::f32::consts::TAU, 0.85 * hash(q + 3.).sqrt());
                    let size = 0.07 + 0.11 * hash(q + 5.);
                    let c = 0.34 + 0.14 * hash(q + 2.);
                    stone(&mut b, [r * a.cos(), r * a.sin(), (1. - r * r) * 0.72 + 0.05], [size, size * 0.8, size * 0.5], q, [c, c * 0.95, c * 0.86, 0.05]);
                }
                for i in 0..2 {
                    let a = hash(s + i as f32) * std::f32::consts::TAU;
                    let (sn, cs) = a.sin_cos();
                    b.cone([-0.7 * cs, -0.7 * sn, 0.38], [0.8 * cs, 0.8 * sn, 0.66], 0.06, 0.03, [0.33, 0.24, 0.16, 0.05]);
                }
            }
            Self::Person => {
                // In a bright vest, one arm up.
                let (skin, vest, cloth) = ([0.76, 0.57, 0.45, 0.1], [0.98, 0.42, 0.06, 0.2], [0.14, 0.18, 0.28, 0.1]);
                for s in [-1., 1.] {
                    b.cone([0., s * 0.28, 0.], [0., s * 0.18, 0.48], 0.14, 0.2, cloth);
                }
                b.sphere([0., 0., 0.63], [0.3, 0.46, 0.19], vest);
                b.cylinder([-0.02, 0., 0.60], [-0.02, 0., 0.64], 0.44, [0.90, 0.92, 0.80, 0.6]);
                b.cone([0., 0.42, 0.75], [0.1, 0.66, 1.04], 0.12, 0.09, vest);
                b.sphere([0.1, 0.68, 1.06], [0.1, 0.1, 0.04], skin);
                b.cone([0., -0.42, 0.75], [0.12, -0.56, 0.48], 0.12, 0.09, vest);
                b.sphere([0., 0., 0.91], [0.24, 0.24, 0.085], skin);
                b.sphere([-0.04, 0., 0.94], [0.26, 0.26, 0.07], [0.12, 0.08, 0.05, 0.1]);
            }
            Self::Raft => {
                // What is left of a wooden boat: planks of the side, two ribs and a fuel can that keeps it up.
                let wood = [0.40, 0.27, 0.15, 0.1];
                for i in 0..6 {
                    let (y, l) = ((i as f32 - 2.5) * 0.165, 0.86 + 0.14 * hash(i as f32 + 3.));
                    let c = 0.8 + 0.35 * hash(i as f32);
                    b.cuboid([0.06 * (hash(i as f32 + 9.) - 0.5), y, 0.45], [l, 0.15, 0.3], [wood[0] * c, wood[1] * c, wood[2] * c, 0.1]);
                }
                for x in [-0.28, 0.3] {
                    b.cuboid([x, 0., 0.72], [0.07, 1., 0.3], [0.27, 0.18, 0.1, 0.1]);
                }
                b.cylinder([-0.44, -0.3, 0.55], [-0.44, 0.3, 0.55], 0.2, [0.15, 0.30, 0.52, 0.3]);
            }
            Self::Kit => {
                b.cuboid([0., 0., 0.5], [1., 1., 1.], [0.86, 0.33, 0.08, 0.2]);
                b.cuboid([0., 0., 0.5], [1.02, 0.16, 1.02], [0.92, 0.92, 0.88, 0.2]);
                b.cuboid([0., 0., 1.012], [0.6, 0.2, 0.02], [0.95, 0.95, 0.95, 0.2]);
                b.cuboid([0., 0., 1.013], [0.2, 0.6, 0.02], [0.95, 0.95, 0.95, 0.2]);
            }
            Self::Boat(kind) => boat(&mut b, kind),
        }
        b.vertices
    }
}

const DARK: [f32; 4] = [0.12, 0.13, 0.15, 0.4];
const GLASS: [f32; 4] = [0.04, 0.08, 0.12, 0.95];

fn hash(n: f32) -> f32 {
    ((n * 12.9898).sin() * 43758.547).rem_euclid(1.)
}

/// Lumpy column with a rounded top. The declared circle stays its outer edge.
fn rock(b: &mut MeshBuilder, seed: f32) {
    const A: usize = 30;
    const L: usize = 14;
    let at = |i: usize, k: usize| -> V3 {
        let a = (i % A) as f32 / A as f32 * std::f32::consts::TAU;
        let t = k as f32 / L as f32;
        let bumps = 0.10 * (a * 3. + seed).sin() + 0.07 * (a * 5. - seed * 2. + t * 6.).sin() + 0.05 * (a * 9. + t * 11. + seed).sin();
        let top = 1. - ((t - 0.72) / 0.28).max(0.).powi(2) * 0.96;
        let r = (0.80 + bumps * 0.9).min(1.) * (1. - 0.22 * t) * top;
        [r * a.cos(), r * a.sin(), t + if k == L { 0. } else { 0.012 * (a * 4. + seed + t * 20.).sin() }]
    };
    let center = |k: usize| [0., 0., k as f32 / L as f32];
    for k in 0..L {
        for i in 0..A {
            let (p, q, r, s) = (at(i, k), at(i + 1, k), at(i + 1, k + 1), at(i, k + 1));
            let shade = 0.36 + 0.10 * hash(i as f32 * 1.7 + k as f32 * 7.1 + seed);
            let c = [shade * 1.04, shade, shade * 0.92, 0.04];
            for (x, y, z) in [(p, q, r), (p, r, s)] {
                let n = cross(sub(y, x), sub(z, x));
                let out = sub(x, center(k));
                if dot(n, out) >= 0. { b.triangle(x, y, z, c) } else { b.triangle(x, z, y, c) }
            }
        }
    }
}

fn stone(b: &mut MeshBuilder, at: V3, r: V3, seed: f32, c: [f32; 4]) {
    let p = |x: f32, y: f32, z: f32| {
        let j = 0.75 + 0.5 * hash(seed * 3.1 + x * 5. + y * 11. + z * 17.);
        add(at, [x * r[0] * j, y * r[1] * j, z * r[2] * (0.8 + 0.4 * j)])
    };
    let v = [p(-1., -1., -1.), p(1., -1., -1.), p(1., 1., -1.), p(-1., 1., -1.), p(-1., -1., 1.), p(1., -1., 1.), p(1., 1., 1.), p(-1., 1., 1.)];
    for f in [[4, 5, 6, 7], [0, 1, 5, 4], [1, 2, 6, 5], [2, 3, 7, 6], [3, 0, 4, 7]] {
        b.triangle(v[f[0]], v[f[1]], v[f[2]], c);
        b.triangle(v[f[0]], v[f[2]], v[f[3]], c);
    }
}

/// A box that is turned around the vertical and tilted along its length.
fn slab(b: &mut MeshBuilder, at: V3, half: V3, turn: f32, tilt: f32, c: [f32; 4]) {
    let ((s, cs), (st, ct)) = (turn.sin_cos(), tilt.sin_cos());
    let p = |x: f32, y: f32, z: f32| {
        let (x, y, z) = (x * half[0], y * half[1], z * half[2]);
        let (u, h) = (x * ct - z * st, (x * st + z * ct) * 0.6);
        [at[0] + u * cs - y * s, at[1] + u * s + y * cs, (at[2] + h).clamp(0., 1.)]
    };
    let v = [p(-1., -1., -1.), p(1., -1., -1.), p(1., 1., -1.), p(-1., 1., -1.), p(-1., -1., 1.), p(1., -1., 1.), p(1., 1., 1.), p(-1., 1., 1.)];
    for f in [[4, 5, 6, 7], [3, 2, 1, 0], [0, 1, 5, 4], [1, 2, 6, 5], [2, 3, 7, 6], [3, 0, 4, 7]] {
        b.triangle(v[f[0]], v[f[1]], v[f[2]], c);
        b.triangle(v[f[0]], v[f[2]], v[f[3]], c);
    }
}

/// A low heap whose foot is the declared circle.
fn mound(b: &mut MeshBuilder, seed: f32, c: [f32; 4]) {
    const A: usize = 28;
    const L: usize = 7;
    let at = |i: usize, k: usize| -> V3 {
        let a = (i % A) as f32 / A as f32 * std::f32::consts::TAU;
        let r = 1. - k as f32 / L as f32;
        let bump = 0.10 * (a * 3. + seed).sin() + 0.07 * (a * 7. + seed * 2. + r * 5.).sin();
        [r * a.cos() * (1. + bump * r), r * a.sin() * (1. + bump * r), (1. - r * r) * 0.72 + if k > 0 { bump * 0.5 * r } else { 0. }]
    };
    for k in 0..L {
        for i in 0..A {
            let (p, q, r, s) = (at(i, k), at(i + 1, k), at(i + 1, k + 1), at(i, k + 1));
            let shade = 0.85 + 0.3 * hash(i as f32 * 2.3 + k as f32 * 5.9 + seed);
            let col = [c[0] * shade, c[1] * shade, c[2] * shade, c[3]];
            b.triangle(p, q, r, col);
            b.triangle(p, r, s, col);
        }
    }
}

fn boat(b: &mut MeshBuilder, kind: BoatKind) {
    let white = [0.93, 0.94, 0.95, 0.6];
    // The keel lies below the waterline; its depth is a proportion for looks, the draught in the physics is a separate number.
    let mut hull = |deck: f32, keel: f32, color: [f32; 4]| b.boat_hull(1., 0.5, keel, deck, color);
    match kind {
        BoatKind::Ferry => {
            hull(0.28, -0.2, [0.10, 0.22, 0.42, 0.6]);
            b.cuboid([-0.02, 0., 0.43], [0.72, 0.84, 0.3], white);
            b.cuboid([-0.02, 0., 0.45], [0.725, 0.85, 0.08], GLASS);
            b.cuboid([-0.05, 0., 0.68], [0.52, 0.74, 0.2], white);
            b.cuboid([-0.05, 0., 0.70], [0.525, 0.75, 0.07], GLASS);
            b.cuboid([0.16, 0., 0.84], [0.12, 0.6, 0.12], white);
            b.cylinder([-0.22, 0., 0.78], [-0.24, 0., 0.96], 0.045, [0.85, 0.35, 0.12, 0.4]);
            b.cylinder([0.1, 0., 0.9], [0.1, 0., 1.], 0.008, DARK);
        }
        BoatKind::Trawler => {
            hull(0.30, -0.28, [0.14, 0.42, 0.40, 0.5]);
            b.cuboid([0.18, 0., 0.45], [0.22, 0.6, 0.32], white);
            b.cuboid([0.24, 0., 0.52], [0.105, 0.61, 0.1], GLASS);
            b.cylinder([-0.12, 0., 0.3], [-0.12, 0., 1.], 0.014, [0.75, 0.6, 0.2, 0.3]);
            for s in [-1., 1.] {
                b.cylinder([-0.12, 0., 0.42], [-0.34, s * 0.55, 0.85], 0.009, [0.75, 0.6, 0.2, 0.3]);
            }
            b.cylinder([-0.36, -0.3, 0.38], [-0.36, 0.3, 0.38], 0.05, DARK);
        }
        BoatKind::Sail => {
            hull(0.10, -0.12, white);
            b.cuboid([-0.05, 0., 0.12], [0.36, 0.4, 0.05], [0.88, 0.88, 0.85, 0.4]);
            b.cylinder([0.06, 0., 0.1], [0.06, 0., 1.], 0.008, [0.7, 0.72, 0.75, 0.8]);
            let cloth = [0.97, 0.96, 0.92, 0.05];
            for (p, q, r) in [([0.045, 0., 0.17], [-0.38, 0.12, 0.17], [0.045, 0., 0.97]), ([0.48, 0., 0.11], [0.08, 0.16, 0.14], [0.07, 0., 0.86])] {
                b.triangle(p, q, r, cloth);
                b.triangle(p, r, q, cloth);
            }
            b.cylinder([0.045, 0., 0.16], [-0.39, 0.12, 0.16], 0.007, [0.7, 0.72, 0.75, 0.8]);
        }
        BoatKind::Rib => {
            hull(0.28, -0.2, [0.2, 0.22, 0.25, 0.4]);
            for s in [-1., 1.] {
                b.cylinder([-0.48, s * 0.40, 0.32], [0.26, s * 0.40, 0.32], 0.05, [0.92, 0.42, 0.10, 0.4]);
                b.cylinder([0.26, s * 0.40, 0.32], [0.49, 0., 0.42], 0.05, [0.92, 0.42, 0.10, 0.4]);
            }
            b.cuboid([-0.06, 0., 0.5], [0.12, 0.34, 0.4], white);
            b.cuboid([-0.01, 0., 0.74], [0.02, 0.34, 0.16], GLASS);
            b.cuboid([-0.47, 0., 0.36], [0.07, 0.2, 0.5], DARK);
        }
        BoatKind::Coaster => {
            hull(0.30, -0.25, [0.50, 0.13, 0.11, 0.5]);
            b.cuboid([0.08, 0., 0.33], [0.56, 0.74, 0.08], [0.36, 0.42, 0.40, 0.2]);
            for i in 0..4 {
                b.cuboid([-0.13 + i as f32 * 0.14, 0., 0.39], [0.12, 0.68, 0.06], [0.30, 0.45, 0.40, 0.2]);
            }
            b.cuboid([-0.34, 0., 0.52], [0.13, 0.84, 0.44], white);
            b.cuboid([-0.30, 0., 0.68], [0.06, 0.86, 0.07], GLASS);
            b.cylinder([-0.40, 0., 0.7], [-0.40, 0., 0.92], 0.03, [0.2, 0.25, 0.5, 0.3]);
            b.cylinder([0.40, 0., 0.3], [0.40, 0., 0.8], 0.006, DARK);
            b.cylinder([-0.33, 0., 0.74], [-0.33, 0., 1.], 0.005, DARK);
        }
        BoatKind::Log => {
            // Mostly under water. The declared sizes scale it.
            let bark = [0.30, 0.22, 0.15, 0.05];
            for i in 0..8 {
                let (x0, x1) = (-0.5 + i as f32 / 8., -0.5 + (i + 1) as f32 / 8.);
                let r = |x: f32| 0.40 - 0.16 * (x + 0.5);
                b.cone([x0, 0.05 * (x0 * 7.).sin(), 0.1], [x1, 0.05 * (x1 * 7.).sin(), 0.1], r(x0), r(x1), bark);
            }
            for (x, y, z) in [(-0.2, 0.42, 0.9), (0.12, -0.45, 0.7), (0.3, 0.3, 0.95)] {
                b.cone([x, 0., 0.2], [x + 0.08, y, z], 0.05, 0.015, bark);
            }
            for k in 0..5 {
                let a = k as f32 * 1.26;
                b.cone([-0.48, 0., 0.1], [-0.56, 0.5 * a.cos(), 0.1 + 0.6 * a.sin()], 0.07, 0.02, bark);
            }
        }
        BoatKind::Small => {
            hull(0.42, -0.2, [0.55, 0.33, 0.17, 0.3]);
            for x in [-0.18, 0.12] {
                b.cuboid([x, 0., 0.44], [0.07, 0.8, 0.05], [0.68, 0.48, 0.28, 0.2]);
            }
            b.cylinder([-0.16, 0., 0.45], [-0.14, 0., 0.86], 0.05, [0.80, 0.30, 0.12, 0.1]);
            b.sphere([-0.14, 0., 0.93], [0.028, 0.07, 0.07], [0.75, 0.56, 0.44, 0.1]);
            for s in [-1., 1.] {
                b.cylinder([-0.02, s * 0.1, 0.55], [0.05, s * 0.95, 0.2], 0.008, [0.8, 0.65, 0.4, 0.2]);
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn terrain_keeps_its_heights_and_rejects_broken_grids() {
        let t = Terrain::new([-10., -10.], 5., 3, 3, &[-4., -4., -4., 0., 0., 0., 4., 4., 4.]).unwrap();
        let mesh = t.mesh();
        assert_eq!(mesh.len(), 2 * 2 * 6);
        for v in &mesh {
            assert!((v[2] - (v[1] - 5.) * 0.8).abs() < 1e-5, "{v:?}");
            assert!((length([v[3], v[4], v[5]]) - 1.).abs() < 1e-4 && v[4] < 0. && v[5] > 0.);
        }
        assert!(Terrain::new([0., 0.], 5., 3, 3, &[0.; 8]).is_err());
        assert!(Terrain::new([0., 0.], 0., 2, 2, &[0.; 4]).is_err());
        assert!(Terrain::new([0., 0.], 1., 2, 2, &[0., 0., f32::NAN, 0.]).is_err());
    }

    #[test]
    fn scenery_stays_inside_its_declared_size() {
        for kind in [
            "rock", "breakwater", "tower", "beacon", "pile", "sea_buoy", "small_buoy", "debris", "pad", "dock", "house", "pipe-joint", "lost-anchor",
            "sunken-net", "drum", "cable-end", "boat_ferry", "boat_trawler", "boat_sailboat", "boat_rib", "boat_coaster", "boat_small",
        ] {
            let mesh = Scenery::of(kind, "a").unwrap().mesh();
            assert!(!mesh.is_empty() && mesh.len() % 3 == 0, "{kind}");
            for v in &mesh {
                assert!(v.iter().all(|c| c.is_finite()), "{kind}");
                assert!(v[0].abs() < 1.2 && v[1].abs() < 1.2 && v[2] > -0.5 && v[2] < 1.15, "{kind} {v:?}");
            }
        }
        assert!(Scenery::of("something", "a").is_none());
        for seed in 0..4 {
            assert!(Scenery::Rock(seed).mesh().iter().all(|v| v[0].hypot(v[1]) <= 1.), "the circle of the physics is the outer edge");
        }
    }

    #[test]
    fn paths_need_whole_finite_points() {
        assert_eq!(parse_paths(r#"[{"points":[0,0,0,1,1,1],"color":[1,1,1,1]}]"#).unwrap()[0].width, 1.);
        assert!(parse_paths(r#"[{"points":[0,0],"color":[1,1,1,1]}]"#).is_err());
        assert!(parse_paths("nope").is_err());
    }
}
