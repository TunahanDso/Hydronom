//! Minimal column-major f32 math for the renderer. ENU world: x east, y north, z up.

pub type V3 = [f32; 3];
/// Column-major 4x4 matrix, matching WGSL `mat4x4<f32>`.
pub type Mat4 = [[f32; 4]; 4];

pub const IDENTITY: Mat4 = [[1., 0., 0., 0.], [0., 1., 0., 0.], [0., 0., 1., 0.], [0., 0., 0., 1.]];

pub fn add(a: V3, b: V3) -> V3 {
    [a[0] + b[0], a[1] + b[1], a[2] + b[2]]
}
pub fn sub(a: V3, b: V3) -> V3 {
    [a[0] - b[0], a[1] - b[1], a[2] - b[2]]
}
pub fn scale(a: V3, s: f32) -> V3 {
    [a[0] * s, a[1] * s, a[2] * s]
}
pub fn dot(a: V3, b: V3) -> f32 {
    a[0] * b[0] + a[1] * b[1] + a[2] * b[2]
}
pub fn cross(a: V3, b: V3) -> V3 {
    [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]]
}
pub fn length(a: V3) -> f32 {
    dot(a, a).sqrt()
}
pub fn normalize(a: V3) -> V3 {
    let l = length(a);
    if l > 1e-9 { scale(a, 1. / l) } else { [0., 0., 1.] }
}
/// Two unit vectors that complete `axis` to an orthonormal basis.
pub fn basis(axis: V3) -> (V3, V3) {
    let helper = if axis[2].abs() < 0.9 { [0., 0., 1.] } else { [1., 0., 0.] };
    let u = normalize(cross(helper, axis));
    (u, cross(axis, u))
}

pub fn mul(a: &Mat4, b: &Mat4) -> Mat4 {
    let mut m = [[0.; 4]; 4];
    for c in 0..4 {
        for r in 0..4 {
            m[c][r] = (0..4).map(|k| a[k][r] * b[c][k]).sum();
        }
    }
    m
}

pub fn transform(m: &Mat4, v: [f32; 4]) -> [f32; 4] {
    let mut out = [0.; 4];
    for (r, o) in out.iter_mut().enumerate() {
        *o = (0..4).map(|c| m[c][r] * v[c]).sum();
    }
    out
}
pub fn transform_point(m: &Mat4, p: V3) -> V3 {
    let v = transform(m, [p[0], p[1], p[2], 1.]);
    [v[0], v[1], v[2]]
}
pub fn transform_dir(m: &Mat4, p: V3) -> V3 {
    let v = transform(m, [p[0], p[1], p[2], 0.]);
    [v[0], v[1], v[2]]
}

pub fn look_at(eye: V3, target: V3, up: V3) -> Mat4 {
    let f = normalize(sub(target, eye));
    let s = normalize(cross(f, up));
    let u = cross(s, f);
    [
        [s[0], u[0], -f[0], 0.],
        [s[1], u[1], -f[1], 0.],
        [s[2], u[2], -f[2], 0.],
        [-dot(s, eye), -dot(u, eye), dot(f, eye), 1.],
    ]
}

/// Reverse-Z perspective: near maps to 1 and far to 0, which keeps depth precision over a kilometre.
pub fn perspective(fov_y: f32, aspect: f32, near: f32, far: f32) -> Mat4 {
    let t = 1. / (fov_y * 0.5).tan();
    let a = near / (far - near);
    [[t / aspect, 0., 0., 0.], [0., t, 0., 0.], [0., 0., a, -1.], [0., 0., a * far, 0.]]
}

/// Reverse-Z orthographic projection.
pub fn orthographic(half_w: f32, half_h: f32, near: f32, far: f32) -> Mat4 {
    let a = 1. / (far - near);
    [[1. / half_w, 0., 0., 0.], [0., 1. / half_h, 0., 0.], [0., 0., a, 0.], [0., 0., a * far, 1.]]
}

/// Body FLU to world ENU using the Runtime convention: positive pitch lowers the bow axis.
pub fn scaling(s: V3) -> Mat4 {
    [[s[0], 0., 0., 0.], [0., s[1], 0., 0.], [0., 0., s[2], 0.], [0., 0., 0., 1.]]
}
pub fn pose(position: V3, roll_deg: f64, pitch_deg: f64, yaw_deg: f64) -> Mat4 {
    let (sr, cr) = (roll_deg.to_radians().sin() as f32, roll_deg.to_radians().cos() as f32);
    let (sp, cp) = (pitch_deg.to_radians().sin() as f32, pitch_deg.to_radians().cos() as f32);
    let (sy, cy) = (yaw_deg.to_radians().sin() as f32, yaw_deg.to_radians().cos() as f32);
    [
        [cy * cp, sy * cp, -sp, 0.],
        [cy * sp * sr - sy * cr, sy * sp * sr + cy * cr, cp * sr, 0.],
        [cy * sp * cr + sy * sr, sy * sp * cr - cy * sr, cp * cr, 0.],
        [position[0], position[1], position[2], 1.],
    ]
}

pub fn inverse(m: &Mat4) -> Option<Mat4> {
    // Gauss-Jordan in f64 with partial pivoting. Rows are r, columns are c.
    let mut a = [[0f64; 8]; 4];
    for r in 0..4 {
        for c in 0..4 {
            a[r][c] = m[c][r] as f64;
        }
        a[r][4 + r] = 1.;
    }
    for i in 0..4 {
        let p = (i..4).max_by(|&x, &y| a[x][i].abs().total_cmp(&a[y][i].abs()))?;
        if a[p][i].abs() < 1e-14 {
            return None;
        }
        a.swap(i, p);
        let d = a[i][i];
        a[i].iter_mut().for_each(|v| *v /= d);
        for r in 0..4 {
            if r != i {
                let k = a[r][i];
                let row = a[i];
                a[r].iter_mut().zip(row).for_each(|(v, x)| *v -= k * x);
            }
        }
    }
    let mut out = [[0f32; 4]; 4];
    for r in 0..4 {
        for c in 0..4 {
            out[c][r] = a[r][4 + c] as f32;
        }
    }
    Some(out)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn inverse_and_pose_are_consistent() {
        let m = mul(&perspective(1., 1.7, 0.05, 900.), &look_at([4., -3., 2.], [0., 0., 0.], [0., 0., 1.]));
        let id = mul(&m, &inverse(&m).unwrap());
        for c in 0..4 {
            for r in 0..4 {
                assert!((id[c][r] - IDENTITY[c][r]).abs() < 1e-3, "{id:?}");
            }
        }
        // Yaw 90 degrees turns the bow (body +x) to north (+y). Port (body +y) becomes west.
        let p = pose([1., 2., 0.], 0., 0., 90.);
        let bow = transform_point(&p, [1., 0., 0.]);
        let port = transform_point(&p, [0., 1., 0.]);
        assert!((bow[0] - 1.).abs() < 1e-5 && (bow[1] - 3.).abs() < 1e-5);
        assert!((port[0]).abs() < 1e-5 && (port[1] - 2.).abs() < 1e-5);
    }
}
