//! Measure the Studio C ABI against the first five seconds of a concurrent SIL recording.
use hydronom_viz_ffi::*;
use std::{
    env, fs,
    io::Write,
    path::PathBuf,
    time::{Duration, Instant},
};

fn main() -> Result<(), Box<dyn std::error::Error>> {
    let dir = PathBuf::from(
        env::args_os()
            .nth(1)
            .ok_or("Expected SIL output directory")?,
    );
    let timeout = Duration::from_secs(
        env::args()
            .nth(2)
            .ok_or("Expected timeout in seconds")?
            .parse()?,
    );
    let start = Instant::now();
    let input = dir.join("scene.ndjson");
    let data = loop {
        if let Ok(data) = fs::read_to_string(&input) {
            if data.lines().count() >= 101 && data.ends_with('\n') {
                break data;
            }
        }
        if start.elapsed() >= timeout {
            return Err("Recording timeout".into());
        }
        std::thread::sleep(Duration::from_millis(100));
    };
    let frames: Vec<_> = data.lines().collect();
    let mut times = Vec::new();
    let mut pixels = vec![0; 800 * 450 * 4];
    let mut out = fs::File::create_new(dir.join("render.csv"))?;
    writeln!(out, "frame,elapsed_s,render_ms")?;
    let render_start = Instant::now();
    while !dir.join("summary.json").exists() {
        if start.elapsed() >= timeout {
            return Err("Runtime timeout".into());
        }
        let i = times.len();
        let frame = frames[i % frames.len()].as_bytes();
        let tick = Instant::now();
        let ctx = viz_create(1, 800, 450, 128);
        if ctx.is_null() {
            return Err("Renderer unavailable".into());
        }
        // SAFETY: exclusive context, valid full slices and exactly one destroy per create.
        let ok = unsafe {
            let ok = viz_apply_delta(ctx, frame.as_ptr(), frame.len()) == VIZ_OK
                && viz_render_frame(ctx, pixels.as_mut_ptr(), pixels.len()) == VIZ_OK;
            viz_destroy(ctx);
            ok
        };
        if !ok {
            return Err("Render failed".into());
        }
        let ms = tick.elapsed().as_secs_f64() * 1000.;
        times.push(ms);
        writeln!(out, "{i},{},{ms}", render_start.elapsed().as_secs_f64())?;
        std::thread::sleep(Duration::from_millis(50).saturating_sub(tick.elapsed()));
    }
    if times.len() < 100 {
        return Err("Insufficient concurrent samples".into());
    }
    times.sort_by(f64::total_cmp);
    let q = |n: usize| times[times.len() * n / 100];
    println!(
        "frames={} p50_ms={} p95_ms={} p99_ms={} max_ms={}",
        times.len(),
        q(50),
        q(95),
        q(99),
        times.last().unwrap()
    );
    Ok(())
}
