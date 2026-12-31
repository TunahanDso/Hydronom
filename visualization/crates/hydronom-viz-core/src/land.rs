//! The land of a river basin: fine ground where the vehicles move, the mountains around it, roads, bridges, houses and trees.
//! Heights, cover, roads, bridges and houses are those of the simulated world. Trees, grass and the texture of the ground are looks:
//! the simulation knows a wood as a kind of cover and not tree by tree.
use crate::math::*;
use crate::model::{MeshBuilder, Vertex};
use crate::VizError;
use serde::Deserialize;

pub mod cover {
    pub const WATER: u8 = 0;
    pub const MEADOW: u8 = 1;
    pub const FOREST: u8 = 3;
    pub const ROCK: u8 = 4;
    pub const VILLAGE: u8 = 7;
}

#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct GridV1 {
    min_m: f64,
    step_m: f64,
    n: usize,
    heights_cm: String,
    cover: String,
}
#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct FlowV1 {
    min_m: f64,
    step_m: f64,
    n: usize,
    east_north_mmps: String,
}
#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct LandV1 {
    near: GridV1,
    far: GridV1,
    flow: FlowV1,
}

#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct Bridge {
    pub id: String,
    pub x: f64,
    pub y: f64,
    pub along_x: f64,
    pub along_y: f64,
    pub half_length_m: f64,
    pub half_width_m: f64,
    pub deck_z: f64,
    pub head_z: f64,
}
#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct Road {
    pub kind: String,
    pub width_m: f64,
    pub line: Vec<[f64; 2]>,
}
#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct Building {
    pub id: String,
    pub x: f64,
    pub y: f64,
    pub radius_m: f64,
    pub height_m: f64,
    pub base_z: f64,
}
/// What the scene of the operation says about the basin beside its heights.
#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct Works {
    #[serde(default)]
    pub bridges: Vec<Bridge>,
    #[serde(default)]
    pub roads: Vec<Road>,
    #[serde(default)]
    pub buildings: Vec<Building>,
}

/// Weather and water of the frame that is shown.
#[derive(Debug, Clone, PartialEq, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Weather {
    pub rise_m: f64,
    pub rain_mm_per_hour: f64,
    pub cloud_share: f64,
    pub flow_factor: f64,
    pub soil_water: f64,
    pub wind_east: f64,
    pub wind_north: f64,
    pub bridges_down: Vec<String>,
}
impl Default for Weather {
    fn default() -> Self {
        Self { rise_m: 0., rain_mm_per_hour: 0., cloud_share: 0.35, flow_factor: 1., soil_water: 0.3, wind_east: 0., wind_north: 0., bridges_down: vec![] }
    }
}
impl Weather {
    pub fn parse(json: &str) -> Result<Self, VizError> {
        let w: Self = serde_json::from_str(json).map_err(|_| VizError::MalformedPayload)?;
        let v = [w.rise_m, w.rain_mm_per_hour, w.cloud_share, w.flow_factor, w.soil_water, w.wind_east, w.wind_north];
        if v.iter().all(|x| x.is_finite() && x.abs() < 1e4) { Ok(w) } else { Err(VizError::NonFiniteValue) }
    }
}

/// Square grid of heights in metres over the river before the flood.
#[derive(Debug, Clone, PartialEq)]
pub struct Grid {
    pub min: f64,
    pub step: f64,
    pub n: usize,
    pub z: Vec<f32>,
    pub cover: Vec<u8>,
}
impl Grid {
    pub fn max(&self) -> f64 {
        self.min + self.step * (self.n - 1) as f64
    }
    pub fn height(&self, x: f64, y: f64) -> f32 {
        let top = (self.n - 1) as f64 - 1e-6;
        let (u, v) = (((x - self.min) / self.step).clamp(0., top), ((y - self.min) / self.step).clamp(0., top));
        let (i, j, fu, fv) = (u as usize, v as usize, u.fract() as f32, v.fract() as f32);
        let z = |i: usize, j: usize| self.z[j * self.n + i];
        (z(i, j) * (1. - fu) + z(i + 1, j) * fu) * (1. - fv) + (z(i, j + 1) * (1. - fu) + z(i + 1, j + 1) * fu) * fv
    }
    pub fn cover_at(&self, x: f64, y: f64) -> u8 {
        let at = |v: f64| ((v - self.min) / self.step).round().clamp(0., (self.n - 1) as f64) as usize;
        self.cover[at(y) * self.n + at(x)]
    }
    fn normal(&self, i: usize, j: usize) -> V3 {
        let (n, s) = (self.n, self.step as f32);
        let z = |i: usize, j: usize| self.z[j * n + i];
        let (i0, i1, j0, j1) = (i.saturating_sub(1), (i + 1).min(n - 1), j.saturating_sub(1), (j + 1).min(n - 1));
        normalize([-(z(i1, j) - z(i0, j)) / ((i1 - i0) as f32 * s), -(z(i, j1) - z(i, j0)) / ((j1 - j0) as f32 * s), 1.])
    }
}

#[derive(Debug, Clone)]
pub struct Land {
    pub near: Grid,
    pub far: Grid,
    pub flow_min: f64,
    pub flow_step: f64,
    pub flow_n: usize,
    /// East and north, metres per second on an ordinary day.
    pub flow: Vec<[f32; 2]>,
    pub works: Works,
    pub key: u64,
}

fn base64(text: &str) -> Result<Vec<u8>, VizError> {
    let mut out = Vec::with_capacity(text.len() / 4 * 3);
    let (mut acc, mut bits) = (0u32, 0);
    for c in text.bytes() {
        let v = match c {
            b'A'..=b'Z' => c - b'A',
            b'a'..=b'z' => c - b'a' + 26,
            b'0'..=b'9' => c - b'0' + 52,
            b'+' => 62,
            b'/' => 63,
            b'=' => break,
            _ => return Err(VizError::MalformedPayload),
        };
        acc = acc << 6 | v as u32;
        bits += 6;
        if bits >= 8 {
            bits -= 8;
            out.push((acc >> bits) as u8);
            acc &= (1 << bits) - 1;
        }
    }
    Ok(out)
}

/// Whole of the ground is drawn in tiles, so that what lies behind the camera costs nothing.
pub struct Tile {
    pub first: u32,
    pub count: u32,
    pub center: V3,
    pub radius: f32,
}
pub struct GroundMesh {
    /// Position from the corner of the fine land and the normal.
    pub vertices: Vec<[f32; 6]>,
    pub indices: Vec<u32>,
    pub tiles: Vec<Tile>,
}

/// Position from the corner of the fine land, size, turn, shade.
pub type Plant = [f32; 6];
pub struct Plants {
    pub plants: Vec<Plant>,
    /// Tiles for each kind of tree.
    pub tiles: Vec<(usize, Tile)>,
}
pub const CONIFER: usize = 0;
pub const BROADLEAF: usize = 1;

pub fn hash(n: u32) -> f32 {
    let mut h = n.wrapping_mul(374_761_393);
    h = (h ^ (h >> 13)).wrapping_mul(1_274_126_177);
    ((h ^ (h >> 16)) & 0xff_ffff) as f32 / 16_777_215.
}

impl Land {
    pub fn parse(land: &str, works: &str) -> Result<Self, VizError> {
        use std::hash::{Hash, Hasher};
        let l: LandV1 = serde_json::from_str(land).map_err(|_| VizError::MalformedPayload)?;
        let works: Works = serde_json::from_str(works).map_err(|_| VizError::MalformedPayload)?;
        let grid = |g: GridV1| -> Result<Grid, VizError> {
            let (z, cover) = (base64(&g.heights_cm)?, base64(&g.cover)?);
            if g.n < 8 || g.n > 2048 || z.len() != 4 * g.n * g.n || cover.len() != g.n * g.n || !(g.step_m.is_finite() && g.step_m > 0. && g.min_m.is_finite()) {
                return Err(VizError::MalformedPayload);
            }
            Ok(Grid { min: g.min_m, step: g.step_m, n: g.n, z: z.chunks_exact(4).map(|b| i32::from_le_bytes([b[0], b[1], b[2], b[3]]) as f32 / 100.).collect(), cover })
        };
        let (near, far) = (grid(l.near)?, grid(l.far)?);
        let flow = base64(&l.flow.east_north_mmps)?;
        if l.flow.n < 2 || flow.len() != 4 * l.flow.n * l.flow.n || !(l.flow.step_m.is_finite() && l.flow.step_m > 0.) {
            return Err(VizError::MalformedPayload);
        }
        let numbers = works.bridges.iter().flat_map(|b| [b.x, b.y, b.along_x, b.along_y, b.half_length_m, b.half_width_m, b.deck_z, b.head_z])
            .chain(works.buildings.iter().flat_map(|b| [b.x, b.y, b.radius_m, b.height_m, b.base_z]))
            .chain(works.roads.iter().flat_map(|r| r.line.iter().flatten().copied().chain([r.width_m])));
        if numbers.into_iter().any(|v| !v.is_finite() || v.abs() > 1e5) {
            return Err(VizError::NonFiniteValue);
        }
        let mut h = std::collections::hash_map::DefaultHasher::new();
        bytemuck::cast_slice::<_, u8>(&near.z).hash(&mut h);
        format!("{works:?}").hash(&mut h);
        let half = |b: &[u8]| i16::from_le_bytes([b[0], b[1]]) as f32 / 1000.;
        Ok(Self {
            near, far, flow_min: l.flow.min_m, flow_step: l.flow.step_m, flow_n: l.flow.n,
            flow: flow.chunks_exact(4).map(|b| [half(b), half(&b[2..])]).collect(), works, key: h.finish(),
        })
    }

    /// Height over the river before the flood, from the finer grid where there is one.
    pub fn height(&self, x: f64, y: f64) -> f32 {
        let inside = |v: f64| v > self.near.min && v < self.near.max();
        if inside(x) && inside(y) { self.near.height(x, y) } else { self.far.height(x, y) }
    }

    pub fn ground(&self) -> GroundMesh {
        let corner = self.near.min;
        let mut m = GroundMesh { vertices: vec![], indices: vec![], tiles: vec![] };
        let close = |m: &mut GroundMesh, first: usize, from: usize| {
            let v = &m.vertices[from..];
            if v.is_empty() {
                return;
            }
            let (mut lo, mut hi) = ([f32::MAX; 3], [f32::MIN; 3]);
            for p in v {
                for k in 0..3 {
                    (lo[k], hi[k]) = (lo[k].min(p[k]), hi[k].max(p[k]));
                }
            }
            let center = scale(add(lo, hi), 0.5);
            m.tiles.push(Tile { first: first as u32, count: (m.indices.len() - first) as u32, center, radius: length(sub(hi, center)) });
        };
        // Fine land in tiles of 50 cells, each with its own points: a point more at the seams, an index buffer for all.
        let tiled = |m: &mut GroundMesh, g: &Grid, tile: usize, skip: &dyn Fn(usize, usize) -> bool| {
            for tj in (0..g.n - 1).step_by(tile) {
                for ti in (0..g.n - 1).step_by(tile) {
                    let (first, from) = (m.indices.len(), m.vertices.len());
                    let (ei, ej) = ((ti + tile).min(g.n - 1), (tj + tile).min(g.n - 1));
                    let w = (ei - ti + 1) as u32;
                    for j in tj..=ej {
                        for i in ti..=ei {
                            let n = g.normal(i, j);
                            m.vertices.push([(g.min + i as f64 * g.step - corner) as f32, (g.min + j as f64 * g.step - corner) as f32, g.z[j * g.n + i], n[0], n[1], n[2]]);
                        }
                    }
                    for j in tj..ej {
                        for i in ti..ei {
                            if !skip(i, j) {
                                let a = from as u32 + (j - tj) as u32 * w + (i - ti) as u32;
                                m.indices.extend([a, a + 1, a + w + 1, a, a + w + 1, a + w]);
                            }
                        }
                    }
                    if m.indices.len() == first {
                        m.vertices.truncate(from);
                    } else {
                        close(m, first, from);
                    }
                }
            }
        };
        tiled(&mut m, &self.near, 50, &|_, _| false);
        // The wide land leaves out what the fine one covers. The seam between them is drawn with the points of the fine edge.
        let (lo, hi) = (self.near.min, self.near.max());
        let g = &self.far;
        let edge = |v: f64| ((v - g.min) / g.step).clamp(0., (g.n - 1) as f64);
        let (i0, i1) = (edge(lo).floor() as usize, edge(hi).ceil() as usize);
        tiled(&mut m, g, 25, &|i, j| i >= i0 && i < i1 && j >= i0 && j < i1);
        let (first, from) = (m.indices.len(), m.vertices.len());
        let (outer_lo, outer_hi) = (g.min + i0 as f64 * g.step, g.min + i1 as f64 * g.step);
        let n = self.near.n - 1;
        // Grids that meet exactly have no seam.
        for side in (0..4).filter(|_| lo - outer_lo > 1e-6) {
            for k in 0..=n {
                let t = k as f64 / n as f64;
                let (inner, outer) = (lo + (hi - lo) * t, outer_lo + (outer_hi - outer_lo) * t);
                let ((ax, ay), (bx, by)) = match side {
                    0 => ((inner, lo), (outer, outer_lo)),
                    1 => ((hi, inner), (outer_hi, outer)),
                    2 => ((hi - (inner - lo), hi), (outer_hi - (outer - outer_lo), outer_hi)),
                    _ => ((lo, hi - (inner - lo)), (outer_lo, outer_hi - (outer - outer_lo))),
                };
                let at = |v: f64| (((v - self.near.min) / self.near.step).round() as usize).min(n);
                let up = self.near.normal(at(ax), at(ay));
                for (x, y, z) in [(bx, by, g.height(bx, by)), (ax, ay, self.near.height(ax, ay))] {
                    m.vertices.push([(x - corner) as f32, (y - corner) as f32, z, up[0], up[1], up[2]]);
                }
                if k > 0 {
                    let a = m.vertices.len() as u32 - 4;
                    m.indices.extend([a, a + 2, a + 3, a, a + 3, a + 1]);
                }
            }
        }
        close(&mut m, first, from);
        m
    }

    /// Map of the roads in squares of one metre: how much asphalt, how much dirt road, place across the road, place along it in steps of 12 m.
    pub fn road_map(&self) -> (usize, Vec<[u8; 4]>) {
        let (lo, n) = (self.near.min, (self.near.max() - self.near.min) as usize + 1);
        let mut map = vec![[0u8, 0, 128, 0]; n * n];
        let mut best = vec![f32::MAX; n * n];
        // The lines of the roads end some metres before the bridges. The wheels go on, so the picture does too.
        let head = |p: &[f64; 2]| {
            self.works.bridges.iter().flat_map(|b| [-1., 1.].map(|s| [b.x + s * b.along_x * (b.half_length_m + 1.), b.y + s * b.along_y * (b.half_length_m + 1.)])).find(|q| (q[0] - p[0]).hypot(q[1] - p[1]) < 14.)
        };
        for r in &self.works.roads {
            let mut line = r.line.clone();
            if let Some(q) = line.first().and_then(head) {
                line.insert(0, q);
            }
            if let Some(q) = line.last().and_then(head) {
                line.push(q);
            }
            let half = (r.width_m * 0.5) as f32;
            let channel = usize::from(r.kind != "asphalt");
            let mut along = 0f64;
            for s in line.windows(2) {
                let (a, b) = (s[0], s[1]);
                let (dx, dy) = (b[0] - a[0], b[1] - a[1]);
                let len = dx.hypot(dy);
                if len < 1e-6 {
                    continue;
                }
                let reach = half as f64 + 2.;
                let cells = |u: f64, v: f64| ((u.min(v) - reach - lo).max(0.) as usize, ((u.max(v) + reach - lo).max(0.) as usize + 1).min(n));
                let ((x0, x1), (y0, y1)) = (cells(a[0], b[0]), cells(a[1], b[1]));
                for j in y0..y1 {
                    for i in x0..x1 {
                        let (px, py) = (lo + i as f64 - a[0], lo + j as f64 - a[1]);
                        let u = ((px * dx + py * dy) / (len * len)).clamp(0., 1.);
                        let d = (px - u * dx).hypot(py - u * dy) as f32;
                        let k = j * n + i;
                        if d > half + 1.5 || d >= best[k] {
                            continue;
                        }
                        best[k] = d;
                        let side = if dx * py - dy * px >= 0. { 1. } else { -1. };
                        let share = ((half + 0.5 - d) * 255.).clamp(0., 255.) as u8;
                        map[k] = [0, 0, (128. + side * 127. * (d / (half + 1.5)).min(1.)) as u8, (((along + u * len) / 12.).fract() * 255.) as u8];
                        map[k][channel] = share;
                    }
                }
                along += len;
            }
        }
        (n, map)
    }

    fn near_road(map: &(usize, Vec<[u8; 4]>), x: f64, y: f64, lo: f64) -> bool {
        let (i, j) = ((x - lo) as usize, (y - lo) as usize);
        i < map.0 && j < map.0 && (map.1[j * map.0 + i][0] > 0 || map.1[j * map.0 + i][1] > 0 || map.1[j * map.0 + i][2] != 128)
    }

    /// Trees where the cover is a wood, a few on meadows and between houses. The same land always grows the same trees.
    pub fn plants(&self, roads: &(usize, Vec<[u8; 4]>)) -> Plants {
        let mut out = Plants { plants: vec![], tiles: vec![] };
        let corner = self.near.min;
        let mut plant = |tile: f64, lo: f64, hi: f64, cell: f64, far: bool| {
            let g = if far { &self.far } else { &self.near };
            let tiles = ((hi - lo) / tile).ceil() as usize;
            for tj in 0..tiles {
                for ti in 0..tiles {
                    let mut kinds: [Vec<Plant>; 2] = [vec![], vec![]];
                    let per = (tile / cell).round() as usize;
                    for j in 0..per {
                        for i in 0..per {
                            let id = ((tj * per + j) as u32).wrapping_mul(73_856_093) ^ ((ti * per + i) as u32).wrapping_mul(19_349_663) ^ u32::from(far) << 30;
                            let (x, y) = (lo + ti as f64 * tile + (i as f64 + 0.1 + 0.8 * hash(id) as f64) * cell, lo + tj as f64 * tile + (j as f64 + 0.1 + 0.8 * hash(id ^ 0x5bd1) as f64) * cell);
                            if x >= hi || y >= hi || far && x.abs().max(y.abs()) < self.near.max() + 6. {
                                continue;
                            }
                            let density = match g.cover_at(x, y) {
                                cover::FOREST => 0.86,
                                cover::MEADOW => if far { 0.02 } else { 0.022 },
                                cover::VILLAGE => 0.03,
                                cover::ROCK => if far { 0.015 } else { 0.02 },
                                _ => 0.,
                            };
                            if hash(id ^ 0x9e37) >= density {
                                continue;
                            }
                            let z = self.height(x, y);
                            let house = |b: &Building| (b.x - x).hypot(b.y - y) < b.radius_m + 3.;
                            if z < 0.8 || !far && (Self::near_road(roads, x, y, lo) || self.works.buildings.iter().any(house)) {
                                continue;
                            }
                            // Conifers take the high and the stony ground, broadleaf trees the banks and the villages.
                            let high = (z - 14.) / 60. + 1.6 * (hash((x / 60.) as i32 as u32 ^ ((y / 60.) as i32 as u32).wrapping_mul(977)) - 0.5);
                            let kind = if hash(id ^ 0x1f35) < high.clamp(0.06, 0.96) { CONIFER } else { BROADLEAF };
                            let size = (0.62 + 0.62 * hash(id ^ 0x77)) * if far { 1.5 } else { 1. };
                            kinds[kind].push([(x - corner) as f32, (y - corner) as f32, z - 0.15, size, hash(id ^ 0x33) * std::f32::consts::TAU, hash(id ^ 0x91)]);
                        }
                    }
                    for (kind, list) in kinds.into_iter().enumerate().filter(|(_, l)| !l.is_empty()) {
                        let (mut lo, mut hi) = ([f32::MAX; 3], [f32::MIN; 3]);
                        for p in &list {
                            for k in 0..3 {
                                (lo[k], hi[k]) = (lo[k].min(p[k]), hi[k].max(p[k]));
                            }
                        }
                        let center = add(scale(add(lo, hi), 0.5), [0., 0., 6.]);
                        out.tiles.push((kind, Tile { first: out.plants.len() as u32, count: list.len() as u32, center, radius: length(sub(hi, lo)) * 0.5 + 16. }));
                        out.plants.extend(list);
                    }
                }
            }
        };
        plant(100., self.near.min, self.near.max(), 5.4, false);
        plant(400., -2600f64.max(self.far.min), 2600f64.min(self.far.max()), 13., true);
        out
    }

    /// Bridges and houses in metres from the corner of the fine land. A bridge that is down has lost its middle.
    pub fn works_mesh(&self, down: &[String]) -> Vec<Vertex> {
        let mut b = MeshBuilder::default();
        for bridge in &self.works.bridges {
            self.bridge(&mut b, bridge, down.contains(&bridge.id));
        }
        for h in &self.works.buildings {
            self.house(&mut b, h);
        }
        b.vertices
    }

    fn bridge(&self, b: &mut MeshBuilder, q: &Bridge, down: bool) {
        let old = q.id.starts_with("tas");
        let (concrete, stone, asphalt) = ([0.62, 0.61, 0.58, 0.12], [0.55, 0.50, 0.42, 0.06], [0.20, 0.20, 0.21, 0.1]);
        let body = if old { stone } else { concrete };
        let corner = self.near.min;
        let (half, wide) = (q.half_length_m, q.half_width_m);
        let deck = |u: f64| q.head_z + (q.deck_z - q.head_z) * (1. - (u / half).clamp(-1., 1.).powi(2));
        let at = |u: f64, v: f64, z: f64| -> V3 { [(q.x + u * q.along_x - v * q.along_y - corner) as f32, (q.y + u * q.along_y + v * q.along_x - corner) as f32, z as f32] };
        // Eight corners of a piece of the bridge: along from u0 to u1, across from v0 to v1, its lower and upper edge at both ends.
        let piece = |b: &mut MeshBuilder, u: [f64; 2], v: [f64; 2], low: [f64; 2], high: [f64; 2], c: [f32; 4]| {
            let p = |i: usize, j: usize, top: bool| at(u[i], v[j], if top { high[i] } else { low[i] });
            let mut face = |a: V3, b1: V3, c1: V3, d: V3, c: [f32; 4]| {
                b.triangle(a, b1, c1, c);
                b.triangle(a, c1, d, c);
            };
            face(p(0, 0, true), p(1, 0, true), p(1, 1, true), p(0, 1, true), c);
            face(p(0, 1, false), p(1, 1, false), p(1, 0, false), p(0, 0, false), c);
            face(p(0, 0, false), p(1, 0, false), p(1, 0, true), p(0, 0, true), c);
            face(p(1, 1, false), p(0, 1, false), p(0, 1, true), p(1, 1, true), c);
            face(p(0, 1, false), p(0, 0, false), p(0, 0, true), p(0, 1, true), c);
            face(p(1, 0, false), p(1, 1, false), p(1, 1, true), p(1, 0, true), c);
        };
        let spans = ((2. * half / if old { 13. } else { 19. }).round() as usize).max(2);
        let span = 2. * half / spans as f64;
        let gone = |u: f64| down && u.abs() < half * 0.3 + 1.7 * (hash((u * 2.) as i32 as u32) as f64 - 0.5);
        const PARTS: usize = 8;
        for s in 0..spans {
            for k in 0..PARTS {
                let (u0, u1) = (-half + span * (s as f64 + k as f64 / PARTS as f64), -half + span * (s as f64 + (k + 1) as f64 / PARTS as f64));
                let mid = (u0 + u1) * 0.5;
                if gone(mid) {
                    continue;
                }
                // The end of a broken deck hangs.
                let sag = |u: f64| if down { 1.1 * (1. - ((u.abs() - half * 0.3) / 5.).clamp(0., 1.)).powi(2) } else { 0. };
                let (z0, z1) = (deck(u0) - sag(u0), deck(u1) - sag(u1));
                piece(b, [u0, u1], [-wide, wide], [z0 - 0.55, z1 - 0.55], [z0 - 0.02, z1 - 0.02], body);
                piece(b, [u0, u1], [-wide + 0.45, wide - 0.45], [z0 - 0.05, z1 - 0.05], [z0, z1], if old { [0.42, 0.38, 0.32, 0.05] } else { asphalt });
                for v in [-1., 1.] {
                    let rail = if v < 0. { [-wide, -wide + 0.3] } else { [wide - 0.3, wide] };
                    if old {
                        piece(b, [u0, u1], rail, [z0, z1], [z0 + 0.85, z1 + 0.85], body);
                    } else {
                        piece(b, [u0, u1], rail, [z0, z1], [z0 + 0.22, z1 + 0.22], body);
                        b.cylinder(at(u0, v * (wide - 0.15), z0 + 0.95), at(u1, v * (wide - 0.15), z1 + 0.95), 0.035, [0.72, 0.74, 0.76, 0.6]);
                        b.cylinder(at(mid, v * (wide - 0.15), (z0 + z1) * 0.5 + 0.2), at(mid, v * (wide - 0.15), (z0 + z1) * 0.5 + 0.97), 0.03, [0.72, 0.74, 0.76, 0.6]);
                    }
                }
                if old {
                    // Arches of stone below the deck.
                    let arch = |u: f64| {
                        let x = ((u + half) / span).fract() * 2. - 1.;
                        let foot = -1.2;
                        foot + (deck(u) - 1.1 - foot) * (1. - (x.abs() / 0.88).min(1.).powi(2)).max(0.).sqrt()
                    };
                    let (e0, e1) = (arch(u0 + 1e-6), arch(u1 - 1e-6));
                    piece(b, [u0, u1], [-wide, wide], [e0, e1], [z0 - 0.5, z1 - 0.5], stone);
                }
            }
        }
        for s in 1..spans {
            let u = -half + span * s as f64;
            let c = at(u, 0., 0.);
            let bed = self.height(c[0] as f64 + corner, c[1] as f64 + corner) as f64 - 1.;
            let broken = gone(u);
            let top = if broken { bed.max(-1.5) + 1. + 2. * hash(s as u32 * 31) as f64 } else { deck(u) - 0.5 };
            if top > bed {
                let thick = if old { 1.0 } else { 0.55 };
                piece(b, [u - thick, u + thick], [-wide + 0.6, wide - 0.6], [bed; 2], [top; 2], body);
                // A foot that parts the water.
                piece(b, [u - thick - 0.4, u + thick + 0.4], [-wide + 0.1, wide - 0.1], [bed; 2], [(bed + 1.6).min(top); 2], body);
            }
        }
        // Abutments under both ends.
        for e in [-1., 1.] {
            let u = e * half;
            let bed = self.height(at(u, 0., 0.)[0] as f64 + corner, at(u, 0., 0.)[1] as f64 + corner) as f64 - 2.;
            let z = deck(u);
            piece(b, [u.min(u + e * 2.5), u.max(u + e * 2.5)], [-wide, wide], [bed; 2], [z - 0.02; 2], body);
        }
    }

    fn house(&self, b: &mut MeshBuilder, h: &Building) {
        let id = h.id.bytes().fold(17u32, |a, c| a.wrapping_mul(31).wrapping_add(c as u32));
        let corner = self.near.min;
        let turn = self.facing(h.x, h.y).unwrap_or(hash(id) as f64 * std::f64::consts::PI);
        let (s, c) = (turn.sin() as f32, turn.cos() as f32);
        let o = [(h.x - corner) as f32, (h.y - corner) as f32, h.base_z as f32];
        let at = |x: f32, y: f32, z: f32| -> V3 { [o[0] + c * x - s * y, o[1] + s * x + c * y, o[2] + z] };
        let r = h.radius_m as f32;
        let (l, w) = (r * 0.80, r * (0.50 + 0.10 * hash(id ^ 5)));
        let (top, eaves) = (h.height_m as f32, h.height_m as f32 * 0.62);
        let walls = [[0.93, 0.90, 0.83, 0.08], [0.88, 0.83, 0.72, 0.08], [0.94, 0.94, 0.92, 0.08], [0.70, 0.62, 0.52, 0.05], [0.86, 0.75, 0.62, 0.08]][(hash(id ^ 9) * 4.99) as usize];
        let roof = [[0.62, 0.27, 0.17, 0.08], [0.55, 0.24, 0.16, 0.08], [0.47, 0.31, 0.24, 0.06]][(hash(id ^ 11) * 2.99) as usize];
        let quad = |b: &mut MeshBuilder, p: [V3; 4], c: [f32; 4]| {
            b.triangle(p[0], p[1], p[2], c);
            b.triangle(p[0], p[2], p[3], c);
        };
        let boxy = |b: &mut MeshBuilder, lo: V3, hi: V3, c: [f32; 4]| {
            let p = |x: usize, y: usize, z: usize| at([lo[0], hi[0]][x], [lo[1], hi[1]][y], [lo[2], hi[2]][z]);
            quad(b, [p(0, 0, 1), p(1, 0, 1), p(1, 1, 1), p(0, 1, 1)], c);
            quad(b, [p(0, 0, 0), p(1, 0, 0), p(1, 0, 1), p(0, 0, 1)], c);
            quad(b, [p(1, 1, 0), p(0, 1, 0), p(0, 1, 1), p(1, 1, 1)], c);
            quad(b, [p(0, 1, 0), p(0, 0, 0), p(0, 0, 1), p(0, 1, 1)], c);
            quad(b, [p(1, 0, 0), p(1, 1, 0), p(1, 1, 1), p(1, 0, 1)], c);
        };
        // The foundation reaches down the slope.
        boxy(b, [-l - 0.1, -w - 0.1, -2.5], [l + 0.1, w + 0.1, 0.35], [0.45, 0.42, 0.38, 0.05]);
        boxy(b, [-l, -w, 0.], [l, w, eaves], walls);
        for x in [-l, l] {
            let p = [at(x, -w, eaves), at(x, w, eaves), at(x, 0., top)];
            if x > 0. { b.triangle(p[0], p[1], p[2], walls) } else { b.triangle(p[1], p[0], p[2], walls) }
        }
        let (over, drop) = (0.45, 0.45 * (top - eaves) / w);
        for side in [-1f32, 1.] {
            let (e0, e1) = (at(-l - over, side * (w + over), eaves - drop), at(l + over, side * (w + over), eaves - drop));
            let (r0, r1) = (at(-l - over, 0., top + 0.05), at(l + over, 0., top + 0.05));
            let up = |p: V3| add(p, [0., 0., 0.16]);
            let (a, d) = if side < 0. { ((e0, e1), (r1, r0)) } else { ((e1, e0), (r0, r1)) };
            quad(b, [up(a.0), up(a.1), up(d.0), up(d.1)], roof);
            quad(b, [a.1, a.0, d.1, d.0], [0.35, 0.25, 0.18, 0.05]);
            quad(b, [a.0, a.1, up(a.1), up(a.0)], [0.35, 0.25, 0.18, 0.05]);
        }
        boxy(b, [l * 0.35, w * 0.18, eaves], [l * 0.35 + 0.6, w * 0.18 + 0.6, top + 0.7], [0.55, 0.35, 0.28, 0.05]);
        let (glass, frame) = ([0.05, 0.08, 0.11, 0.95], [0.95, 0.94, 0.90, 0.2]);
        let floors = if eaves > 4.2 { 2 } else { 1 };
        for f in 0..floors {
            let z = 1.0 + f as f32 * 2.6;
            for side in [-1f32, 1.] {
                for i in 0..3 {
                    let x = (i as f32 - 1.) * l * 0.62;
                    if f == 0 && i == 1 && side < 0. {
                        boxy(b, [x - 0.5, -w - 0.05, 0.3], [x + 0.5, -w, 2.3], [0.36, 0.22, 0.13, 0.2]);
                        continue;
                    }
                    let (y0, y1) = if side < 0. { (-w - 0.04, -w) } else { (w, w + 0.04) };
                    boxy(b, [x - 0.62, y0, z - 0.08], [x + 0.62, y1, z + 1.28], frame);
                    let (g0, g1) = if side < 0. { (-w - 0.07, -w) } else { (w, w + 0.07) };
                    boxy(b, [x - 0.5, g0, z], [x + 0.5, g1, z + 1.2], glass);
                }
            }
        }
    }

    /// Direction of the nearest road, for houses that stand along it.
    fn facing(&self, x: f64, y: f64) -> Option<f64> {
        let mut best = (60f64, None);
        for r in &self.works.roads {
            for s in r.line.windows(2) {
                let d = ((s[0][0] + s[1][0]) * 0.5 - x).hypot((s[0][1] + s[1][1]) * 0.5 - y);
                if d < best.0 {
                    best = (d, Some((s[1][1] - s[0][1]).atan2(s[1][0] - s[0][0])));
                }
            }
        }
        best.1
    }
}

/// A tree of about 9 m with its foot at zero. `near` has more faces. The gloss channel says how far the wind moves a point.
pub fn tree(kind: usize, near: bool) -> Vec<Vertex> {
    let mut v: Vec<Vertex> = vec![];
    let mut tri = |p: [V3; 3], n: [V3; 3], c: [f32; 3]| {
        for k in 0..3 {
            v.push([p[k][0], p[k][1], p[k][2], n[k][0], n[k][1], n[k][2], c[0], c[1], c[2], (p[k][2] / 10.).clamp(0., 1.).powi(2)]);
        }
    };
    let ring = |i: usize, n: usize, r: f32, z: f32, twist: f32| {
        let (s, c) = ((i as f32 + twist) / n as f32 * std::f32::consts::TAU).sin_cos();
        [r * c, r * s, z]
    };
    let trunk = [0.23, 0.16, 0.11];
    let sides = if near { 6 } else { 3 };
    let height = if kind == CONIFER { 2.4 } else { 3.4 };
    for i in 0..sides {
        let (a, b, c, d) = (ring(i, sides, 0.20, 0., 0.), ring(i + 1, sides, 0.20, 0., 0.), ring(i + 1, sides, 0.13, height, 0.), ring(i, sides, 0.13, height, 0.));
        let out = |p: V3| normalize([p[0], p[1], 0.]);
        tri([a, b, c], [out(a), out(b), out(c)], trunk);
        tri([a, c, d], [out(a), out(c), out(d)], trunk);
    }
    if kind == CONIFER {
        let (layers, n) = if near { (6, 11) } else { (2, 6) };
        for k in 0..layers {
            let t = k as f32 / layers as f32;
            let (z0, z1) = (1.3 + 8.2 * t, (1.3 + 8.2 * (t + if near { 1.75 } else { 1.4 } / layers as f32)).min(10.));
            let r = 2.1 * (1. - t * 0.84);
            for i in 0..n {
                let jag = |i: usize| if near { 0.80 + 0.28 * ((i % 2) as f32) + 0.10 * hash((i % n) as u32 * 7 + k as u32) } else { 1. };
                let (a, b) = (ring(i, n, r * jag(i), z0 - 0.25 * jag(i), k as f32 * 0.37), ring(i + 1, n, r * jag(i + 1), z0 - 0.25 * jag(i + 1), k as f32 * 0.37));
                let tip = [0., 0., z1];
                let out = |p: V3| normalize([p[0], p[1], r * 0.75]);
                let shade = 0.80 + 0.35 * t;
                let green = [0.17 * shade, 0.27 * shade, 0.15 * shade];
                tri([a, b, tip], [out(a), out(b), normalize(add(out(a), out(b)))], green);
                if near {
                    let dark = [0.07, 0.11, 0.06];
                    tri([b, a, [0., 0., z0 + 0.5]], [[0., 0., -1.]; 3], dark);
                }
            }
        }
    } else {
        let blobs: &[([f32; 3], f32)] = if near {
            &[([0., 0., 6.1], 2.35), ([1.35, 0.5, 5.0], 1.65), ([-1.2, 0.9, 5.2], 1.7), ([-0.2, -1.45, 5.0], 1.7), ([0.5, 0.3, 7.7], 1.5)]
        } else {
            &[([0., 0., 5.9], 2.75)]
        };
        let (a, bn) = if near { (9, 6) } else { (6, 4) };
        for (k, (c, r)) in blobs.iter().enumerate() {
            let at = |i: usize, j: usize| {
                let (st, ct) = (j as f32 / bn as f32 * std::f32::consts::PI).sin_cos();
                let (sp, cp) = ((i % a) as f32 / a as f32 * std::f32::consts::TAU).sin_cos();
                let lump = if j == 0 || j == bn { 1. } else { 0.80 + 0.36 * hash((i % a) as u32 * 13 + j as u32 * 101 + k as u32 * 977) };
                let d = [st * cp, st * sp, ct];
                (add(*c, scale([d[0], d[1], d[2] * 0.86], r * lump)), d)
            };
            for i in 0..a {
                for j in 0..bn {
                    let q = [at(i, j), at(i, j + 1), at(i + 1, j + 1), at(i + 1, j)];
                    let light = 0.62 + 0.42 * (q[0].0[2] - 3.2).max(0.) / 5.5;
                    let green = [0.26 * light, 0.36 * light, 0.13 * light];
                    // The crown is lit as a whole, a little by each lump.
                    let out = |p: (V3, V3)| normalize(add(scale(normalize(sub(p.0, [0., 0., 4.6])), 0.6), scale(p.1, 0.4)));
                    if j > 0 {
                        tri([q[0].0, q[1].0, q[3].0], [out(q[0]), out(q[1]), out(q[3])], green);
                    }
                    if j < bn - 1 {
                        tri([q[1].0, q[2].0, q[3].0], [out(q[1]), out(q[2]), out(q[3])], green);
                    }
                }
            }
        }
    }
    v
}

#[cfg(test)]
pub(crate) mod tests {
    use super::*;

    fn encode(bytes: &[u8]) -> String {
        const A: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
        bytes.chunks(3).flat_map(|c| {
            let n = (c[0] as u32) << 16 | (*c.get(1).unwrap_or(&0) as u32) << 8 | *c.get(2).unwrap_or(&0) as u32;
            (0..4).map(move |i| if i <= c.len() { A[(n >> (18 - 6 * i) & 63) as usize] as char } else { '=' })
        }).collect()
    }

    /// A valley of 400 m whose river runs north, inside 2 km of hills.
    pub(crate) fn valley() -> Land {
        let grid = |min: f64, step: f64, n: usize| {
            let z = |x: f64| ((x.abs() - 40.) * 0.25).max(-6.);
            let xs = || (0..n * n).map(move |i| min + (i % n) as f64 * step);
            let heights: Vec<u8> = xs().flat_map(|x| ((z(x) * 100.) as i32).to_le_bytes()).collect();
            let cover: Vec<u8> = xs().map(|x| if z(x) < 0. { cover::WATER } else if x > 0. { cover::FOREST } else { cover::MEADOW }).collect();
            format!(r#"{{"MinM":{min},"StepM":{step},"N":{n},"HeightsCm":"{}","Cover":"{}"}}"#, encode(&heights), encode(&cover))
        };
        let flow: Vec<u8> = (0..41 * 41).flat_map(|_| [0i16, 800]).flat_map(|v| v.to_le_bytes()).collect();
        let land = format!(r#"{{"Seed":1,"Near":{},"Far":{},"Flow":{{"MinM":-200,"StepM":10,"N":41,"EastNorthMmps":"{}"}}}}"#, grid(-200., 4., 101), grid(-1010., 40., 51), encode(&flow));
        let works = r#"{"Bridges":[{"Id":"kirik","X":0,"Y":60,"AlongX":1,"AlongY":0,"HalfLengthM":60,"HalfWidthM":3.8,"DeckZ":7.6,"HeadZ":5.2}],"Roads":[{"Kind":"asphalt","WidthM":6,"Line":[[-190,60],[-60,60]]}],"Buildings":[{"Id":"ev-1","X":-110,"Y":80,"RadiusM":5,"HeightM":6,"BaseZ":17.5}]}"#;
        Land::parse(&land, works).unwrap()
    }

    #[test]
    fn land_keeps_its_heights_and_has_no_hole_at_the_seam() {
        let l = valley();
        assert!((l.height(0., 0.) + 6.).abs() < 0.02 && (l.height(100., 10.) - 15.).abs() < 0.02 && (l.height(500., 0.) - 115.).abs() < 0.05);
        let g = l.ground();
        assert!(g.indices.iter().all(|&i| (i as usize) < g.vertices.len()));
        // Seen from above every place is covered once: the triangles add up to the whole square and all look up.
        let area: f64 = g.indices.chunks_exact(3).map(|t| {
            let p = |k: usize| g.vertices[t[k] as usize];
            let (a, b, c) = (p(0), p(1), p(2));
            let twice = (b[0] - a[0]) as f64 * (c[1] - a[1]) as f64 - (b[1] - a[1]) as f64 * (c[0] - a[0]) as f64;
            assert!(twice > 0.);
            twice * 0.5
        }).sum();
        assert!((area - 2000. * 2000.).abs() < 20., "{area}");
        assert_eq!(g.tiles.iter().map(|t| t.count as usize).sum::<usize>(), g.indices.len());
    }

    #[test]
    fn trees_stand_in_the_wood_and_never_on_a_road_or_in_the_river() {
        let l = valley();
        let roads = l.road_map();
        assert_eq!(roads.1[(260 * roads.0) + 100], [255, 0, roads.1[260 * roads.0 + 100][2], roads.1[260 * roads.0 + 100][3]]);
        let p = l.plants(&roads);
        let near: Vec<_> = p.plants.iter().map(|t| (t[0] as f64 - 200., t[1] as f64 - 200.)).filter(|(x, y)| x.abs() < 200. && y.abs() < 200.).collect();
        let (wood, meadow) = (near.iter().filter(|(x, _)| *x > 40.).count(), near.iter().filter(|(x, _)| *x < -40.).count());
        assert!(wood > 20 * meadow && meadow > 0, "{wood} {meadow}");
        assert!(near.iter().all(|(x, y)| x.abs() > 42. && !(*x < -57. && (y - 60.).abs() < 3.)));
        assert_eq!(p.plants, l.plants(&roads).plants);
    }

    #[test]
    fn a_bridge_that_is_down_has_lost_its_middle_and_keeps_its_ends() {
        let l = valley();
        let deck = |v: &[Vertex], x: f32| v.iter().any(|p| (p[0] - 200. - x).abs() < 1.5 && p[2] > 4.);
        let (whole, broken) = (l.works_mesh(&[]), l.works_mesh(&["kirik".into()]));
        assert!(deck(&whole, 0.) && deck(&whole, 50.) && !deck(&broken, 0.) && deck(&broken, 50.));
    }

    #[test]
    fn broken_input_is_refused() {
        assert!(Land::parse("{}", "{}").is_err());
        assert!(Weather::parse(r#"{"riseM":1e9}"#).is_err());
        assert_eq!(Weather::parse(r#"{"riseM":1.5}"#).unwrap().rise_m, 1.5);
    }
}
