//! Embedded WGSL. One uniform block feeds sky, environment, lit meshes, translucent shapes and lines.
//! Waves, fog, sky and light are visual only and never influence simulation.

const COMMON: &str = r#"
struct Globals {
    view_proj: mat4x4<f32>,
    inv_view_proj: mat4x4<f32>,
    light_near: mat4x4<f32>,  // around the vehicle
    light_wide: mat4x4<f32>,  // around what the camera looks at
    cam_time: vec4<f32>,      // eye xyz, visual time
    sun: vec4<f32>,           // direction to sun, intensity
    env: vec4<f32>,           // domain, wave amplitude, visibility, grid switch
    viewport: vec4<f32>,      // width, height, origin offset x/y for stable patterns
    focus: vec4<f32>,         // focus xy, seabed z, surface z
    shadow: vec4<f32>,        // texel size of both shadow maps, their depth range, in metres
    ground: vec4<f32>,        // south-west corner of the ground grid, its step, its columns (0 without ground)
    more: vec4<f32>,          // ground rows, number of waves, opacity of the water surface, sight under water
    waves: array<vec4<f32>, 16>, // amplitude, wave vector, phase
};
@group(0) @binding(0) var<uniform> g: Globals;

fn hash2(p: vec2<f32>) -> f32 {
    // Integer lattice hash: neighbouring cells agree exactly, so noise has no seams.
    let q = vec2<u32>(vec2<i32>(p));
    var h = q.x * 374761393u + q.y * 668265263u;
    h = (h ^ (h >> 13u)) * 1274126177u;
    h = h ^ (h >> 16u);
    return f32(h & 0xffffffu) / 16777215.0;
}
fn noise(p: vec2<f32>) -> f32 {
    let i = floor(p);
    let f = fract(p);
    let u = f * f * (3.0 - 2.0 * f);
    return mix(mix(hash2(i), hash2(i + vec2<f32>(1.0, 0.0)), u.x),
               mix(hash2(i + vec2<f32>(0.0, 1.0)), hash2(i + vec2<f32>(1.0, 1.0)), u.x), u.y);
}
fn fbm(p0: vec2<f32>) -> f32 {
    var p = p0;
    var a = 0.5;
    var s = 0.0;
    for (var i = 0; i < 4; i = i + 1) {
        s = s + a * noise(p);
        p = vec2<f32>(p.x * 1.6 - p.y * 1.2, p.x * 1.2 + p.y * 1.6) + 7.3;
        a = a * 0.5;
    }
    return s;
}
const WORKSHOP: f32 = 4.0; // Neutral backdrop for inspecting a vehicle.
fn horizon_color() -> vec3<f32> {
    if (g.env.x == WORKSHOP) { return vec3<f32>(0.42, 0.47, 0.53); }
    let day = clamp(g.sun.z * 3.0 + 0.15, 0.05, 1.0);
    let warm = clamp(1.0 - g.sun.z * 2.5, 0.0, 1.0);
    return mix(vec3<f32>(0.56, 0.70, 0.84), vec3<f32>(0.95, 0.58, 0.36), warm * 0.75) * day;
}
fn workshop(dir: vec3<f32>) -> vec3<f32> {
    return mix(vec3<f32>(0.030, 0.038, 0.048), vec3<f32>(0.075, 0.092, 0.112), smoothstep(-0.5, 0.7, dir.z));
}
fn sky(dir: vec3<f32>, detail: bool) -> vec3<f32> {
    if (g.env.x == WORKSHOP) { return select(workshop(dir) * 5.0, workshop(dir), detail); }
    let day = clamp(g.sun.z * 3.0 + 0.15, 0.05, 1.0);
    let up = max(dir.z, 0.0);
    var c = mix(horizon_color(), vec3<f32>(0.10, 0.27, 0.56) * day, pow(up, 0.45));
    let s = max(dot(dir, g.sun.xyz), 0.0);
    c = c + vec3<f32>(1.0, 0.86, 0.66) * (0.22 * pow(s, 24.0)) * day;
    if (detail) {
        c = c + vec3<f32>(9.0, 8.4, 7.2) * smoothstep(0.99955, 0.99985, s);
        if (dir.z > 0.015) {
            let p = dir.xy / (dir.z + 0.12) * 1.5 + vec2<f32>(g.cam_time.w * 0.002, 0.0);
            let cover = smoothstep(0.50, 0.80, fbm(p));
            let lit = mix(vec3<f32>(0.70, 0.75, 0.82), vec3<f32>(1.0, 0.98, 0.95), smoothstep(0.5, 0.95, fbm(p + g.sun.xy * 0.22)));
            c = mix(c, lit * day * 1.05, cover * smoothstep(0.015, 0.22, dir.z) * 0.8);
        }
    }
    return c;
}
fn water_tint() -> vec3<f32> { return vec3<f32>(0.012, 0.115, 0.155); }
// The eye is below the water, in an underwater scene or under a surface vessel.
fn submerged() -> bool { return g.env.x == 1.0 || (g.env.x == 0.0 && g.cam_time.z < g.focus.w); }
fn visibility() -> f32 {
    if (submerged() && g.more.w > 0.0) { return g.more.w; }
    if (g.env.z > 0.0) { return g.env.z; }
    if (submerged()) { return water_sight(); }
    return 1400.0;
}
fn water_sight() -> f32 { return select(14.0, g.more.w, g.more.w > 0.0); }
// Light that the water itself sends to the eye. It belongs to the visible part of the way, so everything far fades to the colour of the background.
fn scatter(up: f32, way: f32) -> vec3<f32> {
    let depth = clamp(1.0 + (g.cam_time.z + up * way * 0.6 - g.focus.w) * 0.045, 0.15, 1.0);
    return (water_tint() * 2.3 + vec3<f32>(0.06, 0.22, 0.25) * pow(max(up, 0.0), 1.5)) * depth;
}
fn fog(color_in: vec3<f32>, world: vec3<f32>) -> vec3<f32> {
    let to = world - g.cam_time.xyz;
    let d = length(to);
    if (submerged()) {
        let t = exp(-vec3<f32>(1.9, 1.05, 0.9) * d / visibility());
        let light = clamp(1.0 + (world.z - g.focus.w) * 0.045, 0.15, 1.0);
        return color_in * t * light + scatter(to.z / max(d, 1e-3), min(d, visibility())) * (1.0 - t);
    }
    if (g.env.x == WORKSHOP) { return color_in; }
    var color = color_in;
    if (g.env.x == 0.0 && g.ground.w > 0.0 && world.z < g.focus.w && g.cam_time.z > g.focus.w) {
        // Seen through the surface: only the part of the way that lies in water takes the colour away.
        let wet = d * (g.focus.w - world.z) / max(g.cam_time.z - world.z, 1e-3);
        let t = exp(-vec3<f32>(1.9, 1.05, 0.9) * wet / max(water_sight() * 3.0, 1.0));
        color = color * t + water_tint() * 1.5 * (1.0 - t);
    }
    let v = visibility();
    let k = 1.0 - exp(-pow(d / v, 1.6) * 2.4);
    return mix(color, horizon_color(), k);
}
fn finish(linear: vec3<f32>) -> vec3<f32> {
    let x = linear * 0.92;
    let mapped = clamp((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14), vec3<f32>(0.0), vec3<f32>(1.0));
    return pow(mapped, vec3<f32>(1.0 / 2.2));
}
"#;

const SHADOW_LOOKUP: &str = r#"
@group(0) @binding(1) var shadow_map: texture_depth_2d_array;
@group(0) @binding(2) var shadow_cmp: sampler_comparison;
fn shadow_at(world: vec3<f32>, n: vec3<f32>, light: mat4x4<f32>, map: i32, texel_m: f32, range: f32) -> vec2<f32> {
    // The offsets follow the texel size: enough against self shadowing, too little to detach a shadow from its object.
    let p = light * vec4<f32>(world + n * texel_m * 1.5, 1.0);
    let edge = max(max(abs(p.x), abs(p.y)), select(1.0, 0.0, p.z > 0.0 && p.z < 1.0));
    let uv = vec2<f32>(p.x * 0.5 + 0.5, 0.5 - p.y * 0.5);
    let texel = 1.0 / vec2<f32>(textureDimensions(shadow_map));
    var s = 0.0;
    for (var i = -1; i <= 1; i = i + 1) {
        for (var j = -1; j <= 1; j = j + 1) {
            s = s + textureSampleCompareLevel(shadow_map, shadow_cmp, uv + vec2<f32>(f32(i), f32(j)) * texel, map, p.z + texel_m * 1.5 / range);
        }
    }
    return vec2<f32>(s / 9.0, 1.0 - smoothstep(0.85, 0.98, edge));
}
fn sun_visibility(world: vec3<f32>, n: vec3<f32>) -> f32 {
    let near = shadow_at(world, n, g.light_near, 0, g.shadow.x, g.shadow.z);
    if (near.y >= 1.0) { return near.x; }
    let wide = shadow_at(world, n, g.light_wide, 1, g.shadow.y, g.shadow.w);
    return mix(mix(1.0, wide.x, wide.y), near.x, near.y);
}
"#;

const SKY: &str = r#"
struct SkyOut { @builtin(position) pos: vec4<f32>, @location(0) ndc: vec2<f32> };
@vertex
fn vs_sky(@builtin(vertex_index) i: u32) -> SkyOut {
    var o: SkyOut;
    let p = vec2<f32>(f32((i << 1u) & 2u) * 2.0 - 1.0, f32(i & 2u) * 2.0 - 1.0);
    o.pos = vec4<f32>(p, 0.0, 1.0);
    o.ndc = p;
    return o;
}
@fragment
fn fs_sky(in: SkyOut) -> @location(0) vec4<f32> {
    let a = g.inv_view_proj * vec4<f32>(in.ndc, 1.0, 1.0);
    let b = g.inv_view_proj * vec4<f32>(in.ndc, 0.2, 1.0);
    let dir = normalize(b.xyz / b.w - a.xyz / a.w);
    if (submerged()) {
        return vec4<f32>(finish(scatter(dir.z, visibility())), 1.0);
    }
    return vec4<f32>(finish(sky(dir, true)), 1.0);
}
"#;

const ENVIRONMENT: &str = r#"
@group(0) @binding(3) var ground_z: texture_2d<f32>;
/// Height of the ground below a point of the picture, interpolated in the grid. Far below where there is no grid.
fn ground_at(local: vec2<f32>) -> f32 {
    if (g.ground.w < 2.0) { return -1000.0; }
    let size = vec2<f32>(g.ground.w, g.more.x);
    let q = (local - g.ground.xy) / g.ground.z;
    if (q.x < 0.0 || q.y < 0.0 || q.x >= size.x - 1.0 || q.y >= size.y - 1.0) { return -1000.0; }
    let i = vec2<i32>(floor(q));
    let f = fract(q);
    let a = textureLoad(ground_z, i, 0).x;
    let b = textureLoad(ground_z, i + vec2<i32>(1, 0), 0).x;
    let c = textureLoad(ground_z, i + vec2<i32>(0, 1), 0).x;
    let d = textureLoad(ground_z, i + vec2<i32>(1, 1), 0).x;
    return mix(mix(a, b, f.x), mix(c, d, f.x), f.y);
}
struct EnvOut { @builtin(position) pos: vec4<f32>, @location(0) world: vec3<f32>, @location(1) plane: vec2<f32> };

fn wave(p: vec2<f32>, dir: vec2<f32>, len: f32, amp: f32) -> vec3<f32> {
    let k = 6.2831853 / len;
    let phase = dot(dir, p) * k - sqrt(9.81 * k) * g.cam_time.w;
    let slope = cos(phase) * amp * k;
    return vec3<f32>(sin(phase) * amp, slope * dir.x, slope * dir.y);
}
fn swell(p: vec2<f32>) -> vec3<f32> {
    if (g.more.y > 0.5) {
        // The waves of the simulation, at its time.
        let q = p - g.viewport.zw;
        var sum = vec3<f32>(0.0);
        for (var i = 0; i < i32(g.more.y); i = i + 1) {
            let w = g.waves[i];
            let phase = dot(w.yz, q) + w.w;
            sum = sum + vec3<f32>(w.x * cos(phase), -w.x * sin(phase) * w.yz);
        }
        return sum;
    }
    let a = g.env.y;
    return wave(p, vec2<f32>(0.94, 0.34), 9.7, a * 0.55) + wave(p, vec2<f32>(0.64, 0.77), 6.1, a * 0.34)
         + wave(p, vec2<f32>(0.99, -0.12), 3.7, a * 0.20) + wave(p, vec2<f32>(0.28, 0.96), 2.3, a * 0.12);
}
fn ripples(p: vec2<f32>, fade: f32) -> vec2<f32> {
    let a = 0.35 + min(g.env.y, 0.6) * 2.2;
    let t = g.cam_time.w;
    let e = 0.09;
    let q = p * 1.9 + vec2<f32>(t * 0.42, t * 0.23);
    let r = p * 4.7 - vec2<f32>(t * 0.31, t * -0.52);
    let c = noise(q) + 0.45 * noise(r);
    let dx = noise(q + vec2<f32>(e, 0.0)) + 0.45 * noise(r + vec2<f32>(e, 0.0)) - c;
    let dy = noise(q + vec2<f32>(0.0, e)) + 0.45 * noise(r + vec2<f32>(0.0, e)) - c;
    return vec2<f32>(dx, dy) / e * 0.13 * a * fade;
}
fn grid_mask(p: vec2<f32>, cell: f32, width: f32) -> f32 {
    let q = p / cell;
    let d = abs(fract(q - 0.5) - 0.5) / max(fwidth(q), vec2<f32>(1e-6));
    let density = max(fwidth(q).x, fwidth(q).y);
    return (1.0 - min(min(d.x, d.y) / width, 1.0)) * (1.0 - smoothstep(0.15, 0.5, density));
}

fn fine_foam(d: f32) -> f32 { return 1.0 - smoothstep(250.0, 700.0, d); }

@vertex
fn vs_env(@location(0) polar: vec2<f32>) -> EnvOut {
    var o: EnvOut;
    let center = g.focus.xy;
    let xy = center + polar;
    let r = length(polar);
    var z = g.focus.w;
    if (g.env.x == 0.0) { z = z + swell(xy + g.viewport.zw).x * (1.0 - smoothstep(60.0, 220.0, r)); }
    if (g.env.x == 1.0) { z = g.focus.z + (fbm((xy + g.viewport.zw) * 0.22) - 0.5) * 0.9; }
    o.world = vec3<f32>(xy, z);
    o.plane = xy + g.viewport.zw;
    o.pos = g.view_proj * vec4<f32>(o.world, 1.0);
    return o;
}

@fragment
fn fs_env(in: EnvOut) -> @location(0) vec4<f32> {
    let v = normalize(g.cam_time.xyz - in.world);
    let d = length(g.cam_time.xyz - in.world);
    let sun_light = vec3<f32>(1.0, 0.95, 0.86) * g.sun.w;
    let fine = 1.0 - smoothstep(15.0, 90.0, d);
    var color: vec3<f32>;
    var alpha = 1.0;
    if (g.env.x == WORKSHOP) {
        let shade = sun_visibility(in.world, vec3<f32>(0.0, 0.0, 1.0));
        let line = max(grid_mask(in.plane, 0.1, 1.0) * 0.10, grid_mask(in.plane, 1.0, 1.3) * 0.35);
        let base = finish(vec3<f32>(0.055, 0.066, 0.080) * mix(0.45, 1.0, shade));
        let fade = 1.0 - smoothstep(6.0, 40.0, length(in.world.xy - g.focus.xy));
        // From below, the floor must not hide the vehicle.
        let below = select(1.0, 0.15, v.z < 0.0);
        return vec4<f32>(mix(base, vec3<f32>(0.62, 0.72, 0.80), line), fade * below);
    }
    if (g.env.x == 0.0) {
        let far = 1.0 - smoothstep(40.0, 260.0, d);
        let slope = swell(in.plane).yz * far + ripples(in.plane, mix(0.18, 1.0, far));
        let n = normalize(vec3<f32>(-slope, 1.0));
        let shade = sun_visibility(in.world, vec3<f32>(0.0, 0.0, 1.0));
        let nv = max(dot(n, v), 0.02);
        let fresnel = 0.02 + 0.98 * pow(1.0 - nv, 5.0);
        var r = reflect(-v, n);
        r.z = abs(r.z);
        let deep = vec3<f32>(0.006, 0.060, 0.095);
        let scatter = vec3<f32>(0.014, 0.115, 0.135) * (0.35 + 0.65 * max(dot(n, g.sun.xyz), 0.0));
        let body = (deep + scatter * 0.55) * mix(0.55, 1.0, shade) * clamp(g.sun.w, 0.1, 1.2);
        color = mix(body, sky(r, false), fresnel);
        let half_v = normalize(v + g.sun.xyz);
        let sparkle = pow(max(dot(n, half_v), 0.0), mix(90.0, 420.0, far));
        color = color + sun_light * sparkle * 2.6 * shade;
        alpha = mix(0.90, 1.0, clamp(fresnel + d * 0.02, 0.0, 1.0));
        let depth = in.world.z - ground_at(in.world.xy);
        if (depth < 0.0) { discard; }
        if (depth < 900.0) {
            // Shallow water lets the bottom through and turns lighter; a line of foam follows the edge of the land.
            let shallow = exp(-depth * 0.30);
            color = mix(color, vec3<f32>(0.045, 0.27, 0.27) * clamp(g.sun.w, 0.1, 1.2) * mix(0.6, 1.0, shade), shallow * 0.55 * (1.0 - fresnel));
            alpha = mix(alpha, 0.45, exp(-depth * 0.75));
            let lap = noise(in.plane * 1.7 + g.cam_time.w * 0.25) * 0.7 + noise(in.plane * 5.1 - g.cam_time.w * 0.4) * 0.5;
            let foam = (1.0 - smoothstep(0.05, 0.55, depth)) * smoothstep(0.35, 0.85, lap) * fine_foam(d);
            color = mix(color, vec3<f32>(0.85, 0.90, 0.92) * clamp(g.sun.w, 0.1, 1.0), foam);
            alpha = max(alpha, foam);
        }
        alpha = max(alpha * g.more.z, fresnel * fresnel * g.more.z);
        if (submerged()) {
            // Seen from below: the sky shows only inside the critical angle, the rest mirrors the water.
            let up = max(dot(n, -v), 0.0);
            let window = smoothstep(0.60, 0.74, up);
            color = mix(water_tint() * 2.6, sky(normalize(vec3<f32>(-v.xy * 0.75, -v.z)), false) * vec3<f32>(0.55, 0.85, 0.90), window) + sun_light * 0.10 * pow(max(dot(n, g.sun.xyz), 0.0), 24.0);
            alpha = 0.96;
        }
    } else {
        let underwater = g.env.x == 1.0;
        let large = fbm(in.plane * 0.045);
        let small = fbm(in.plane * 1.3);
        let grain = noise(in.plane * 21.0) * fine;
        var albedo: vec3<f32>;
        if (underwater) {
            albedo = mix(vec3<f32>(0.36, 0.31, 0.22), vec3<f32>(0.20, 0.21, 0.17), large) * (0.75 + 0.3 * small + 0.12 * grain);
        } else {
            let grass = mix(vec3<f32>(0.115, 0.165, 0.055), vec3<f32>(0.19, 0.215, 0.09), small);
            let soil = mix(vec3<f32>(0.25, 0.20, 0.135), vec3<f32>(0.33, 0.275, 0.195), small);
            albedo = mix(grass, soil, smoothstep(0.42, 0.60, large)) * (0.82 + 0.3 * grain);
        }
        let e = 0.12;
        let bump = vec2<f32>(fbm((in.plane + vec2<f32>(e, 0.0)) * 1.3) - small, fbm((in.plane + vec2<f32>(0.0, e)) * 1.3) - small) / e;
        let n = normalize(vec3<f32>(-bump * 0.35 * (0.2 + 0.8 * fine), 1.0));
        let shade = sun_visibility(in.world, vec3<f32>(0.0, 0.0, 1.0));
        color = albedo * (sun_light * max(dot(n, g.sun.xyz), 0.0) * shade * 1.5 + horizon_color() * 0.42);
        if (underwater) {
            let c = in.plane * 1.1;
            let t = g.cam_time.w * 0.5;
            let caustic = pow(1.0 - abs(noise(c + t) - noise(c * 1.3 - t)), 9.0);
            color = color * (0.75 + 1.1 * caustic);
        }
    }
    color = fog(color, in.world);
    var out = finish(color);
    if (g.env.w > 0.5) {
        let line = max(grid_mask(in.plane, 1.0, 1.0) * 0.16, grid_mask(in.plane, 10.0, 1.4) * 0.42);
        out = mix(out, vec3<f32>(0.78, 0.92, 0.98), line);
        alpha = max(alpha, line);
    }
    return vec4<f32>(out, alpha);
}
"#;

const MESH: &str = r#"
struct Object { model: mat4x4<f32>, tint: vec4<f32>, params: vec4<f32> };
@group(1) @binding(0) var<uniform> obj: Object;
struct MeshIn { @location(0) pos: vec3<f32>, @location(1) normal: vec3<f32>, @location(2) color: vec4<f32> };
struct MeshOut {
    @builtin(position) pos: vec4<f32>,
    @location(0) world: vec3<f32>, @location(1) normal: vec3<f32>, @location(2) color: vec4<f32>,
};
@vertex
fn vs_mesh(v: MeshIn) -> MeshOut {
    var o: MeshOut;
    let w = obj.model * vec4<f32>(v.pos, 1.0);
    o.world = w.xyz;
    // Normals of a mesh that is stretched along one axis turn the other way than its points.
    let stretch = vec3<f32>(dot(obj.model[0].xyz, obj.model[0].xyz), dot(obj.model[1].xyz, obj.model[1].xyz), dot(obj.model[2].xyz, obj.model[2].xyz));
    o.normal = (obj.model * vec4<f32>(v.normal / stretch, 0.0)).xyz;
    o.color = v.color;
    o.pos = g.view_proj * w;
    return o;
}
@fragment
fn fs_mesh(in: MeshOut) -> @location(0) vec4<f32> {
    var n = normalize(in.normal);
    let v = normalize(g.cam_time.xyz - in.world);
    if (dot(n, v) < -0.15) { n = -n; }
    var albedo = pow(in.color.rgb, vec3<f32>(2.2)) * obj.tint.rgb;
    var light = 1.0;
    if (obj.params.y > 0.5) {
        // Texture of the ground. It breaks up the 6 m grid and says nothing about the real sediment.
        let p = in.world.xy + g.viewport.zw;
        let d = length(g.cam_time.xyz - in.world);
        let near = 1.0 - smoothstep(20.0, 120.0, d);
        let small = fbm(p * 1.3);
        albedo = albedo * (0.72 + 0.34 * fbm(p * 0.11) + 0.22 * mix(0.5, small, near) + 0.10 * noise(p * 17.0) * near);
        let e = 0.15;
        let bump = vec2<f32>(fbm((p + vec2<f32>(e, 0.0)) * 1.3) - small, fbm((p + vec2<f32>(0.0, e)) * 1.3) - small) / e;
        n = normalize(n - vec3<f32>(bump * 0.30 * near, 0.0));
    }
    if (g.env.x == 0.0 && in.world.z < g.focus.w - 0.2 && g.ground.w > 0.0) {
        // Light through moving water, weaker with depth.
        let c = (in.world.xy + g.viewport.zw) * 0.9;
        let t = g.cam_time.w * 0.5;
        let caustic = pow(1.0 - abs(noise(c + t) - noise(c * 1.3 - t)), 9.0);
        light = mix(1.0, 0.70 + 1.3 * caustic, exp((in.world.z - g.focus.w) * 0.09));
    }
    if (obj.params.x > 0.5) {
        // Translucent stand-in. Rim lighting keeps the silhouette readable.
        let rim = pow(1.0 - max(dot(n, v), 0.0), 2.0);
        return vec4<f32>(obj.tint.rgb * (0.45 + 0.55 * max(n.z, 0.0) + rim * 0.5), clamp(obj.tint.a * (0.55 + rim), 0.0, 1.0));
    }
    let shade = sun_visibility(in.world, n);
    let nl = max(dot(n, g.sun.xyz), 0.0) * shade;
    let nv = max(dot(n, v), 1e-3);
    let gloss = in.color.a;
    let h = normalize(v + g.sun.xyz);
    let power = exp2(2.0 + gloss * 8.0);
    let f = 0.04 + 0.96 * pow(1.0 - nv, 5.0);
    let spec = pow(max(dot(n, h), 0.0), power) * (power + 8.0) / 25.0 * 0.05 * nl;
    let ambient = mix(vec3<f32>(0.10, 0.13, 0.14), horizon_color() * 0.75, n.z * 0.5 + 0.5);
    var r = reflect(-v, n);
    r.z = abs(r.z);
    var color = albedo * (vec3<f32>(1.0, 0.95, 0.86) * g.sun.w * nl * 1.7 + ambient);
    color = color + vec3<f32>(1.0, 0.95, 0.88) * spec * g.sun.w + sky(r, false) * f * gloss * 0.55;
    return vec4<f32>(finish(fog(color * light, in.world)), 1.0);
}
"#;

const SHADOW: &str = r#"
struct Object { model: mat4x4<f32>, tint: vec4<f32>, params: vec4<f32> };
@group(1) @binding(0) var<uniform> obj: Object;
@vertex
fn vs_shadow_near(@location(0) pos: vec3<f32>) -> @builtin(position) vec4<f32> {
    return g.light_near * obj.model * vec4<f32>(pos, 1.0);
}
@vertex
fn vs_shadow_far(@location(0) pos: vec3<f32>) -> @builtin(position) vec4<f32> {
    return g.light_wide * obj.model * vec4<f32>(pos, 1.0);
}
@fragment
fn fs_shadow() {}
"#;

const OVERLAY: &str = r#"
struct FlatOut { @builtin(position) pos: vec4<f32>, @location(0) color: vec4<f32> };
@vertex
fn vs_flat(@location(0) pos: vec3<f32>, @location(1) normal: vec3<f32>, @location(2) color: vec4<f32>) -> FlatOut {
    var o: FlatOut;
    o.pos = g.view_proj * vec4<f32>(pos, 1.0);
    o.color = color;
    return o;
}
@vertex
fn vs_line(@builtin(vertex_index) i: u32, @location(0) a: vec3<f32>, @location(1) b: vec3<f32>,
           @location(2) color: vec4<f32>, @location(3) width: f32) -> FlatOut {
    var ca = g.view_proj * vec4<f32>(a, 1.0);
    var cb = g.view_proj * vec4<f32>(b, 1.0);
    // Clip against the near plane so a segment that passes the eye keeps its direction.
    let near = 0.01;
    if (ca.w < near && cb.w > near) { ca = mix(ca, cb, (near - ca.w) / (cb.w - ca.w)); }
    if (cb.w < near && ca.w > near) { cb = mix(cb, ca, (near - cb.w) / (ca.w - cb.w)); }
    let sa = ca.xy / ca.w * g.viewport.xy;
    let sb = cb.xy / cb.w * g.viewport.xy;
    var dir = sb - sa;
    let len = length(dir);
    if (len > 1e-4) { dir = dir / len; } else { dir = vec2<f32>(1.0, 0.0); }
    let side = vec2<f32>(-dir.y, dir.x);
    let end = i == 1u || i == 2u || i == 4u;
    let left = i == 0u || i == 1u || i == 3u;
    var c = ca;
    if (end) { c = cb; }
    var s = -1.0;
    if (left) { s = 1.0; }
    var along = -0.5;
    if (end) { along = 0.5; }
    let offset = (side * s + dir * along) * width / g.viewport.xy;
    var o: FlatOut;
    o.pos = vec4<f32>(c.xy + offset * c.w, c.z, c.w);
    if (ca.w < near && cb.w < near) { o.pos = vec4<f32>(2.0, 2.0, 2.0, 1.0); }
    o.color = color;
    return o;
}
@fragment
fn fs_flat(in: FlatOut) -> @location(0) vec4<f32> { return in.color; }
"#;

pub struct ShaderModule {
    pub name: &'static str,
    pub source: String,
    pub entry_points: &'static [&'static str],
}

pub fn modules() -> [ShaderModule; 5] {
    let make = |name, parts: &[&str], entry_points| ShaderModule { name, source: parts.concat(), entry_points };
    [
        make("sky", &[COMMON, SKY], &["vs_sky", "fs_sky"]),
        make("environment", &[COMMON, SHADOW_LOOKUP, ENVIRONMENT], &["vs_env", "fs_env"]),
        make("mesh", &[COMMON, SHADOW_LOOKUP, MESH], &["vs_mesh", "fs_mesh"]),
        make("shadow", &[COMMON, SHADOW], &["vs_shadow_near", "vs_shadow_far", "fs_shadow"]),
        make("overlay", &[COMMON, OVERLAY], &["vs_flat", "vs_line", "fs_flat"]),
    ]
}

/// Structural check that needs no GPU. Real compilation is covered by the renderer tests.
pub fn validate_all_wgsl_modules() -> Result<(), &'static str> {
    for m in modules() {
        if !m.source.contains("@group(0) @binding(0)") || m.entry_points.iter().any(|e| !m.source.contains(&format!("fn {e}("))) {
            return Err(m.name);
        }
    }
    Ok(())
}
