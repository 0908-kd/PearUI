use std::f32::consts::PI;
use windows::Win32::Foundation::RECT;

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Vertex {
    pub pos: [f32; 4], // clip-space (x, y, z, w)
    pub uv: [f32; 2],
}

pub const GENIE_COLS: usize = 32;
pub const GENIE_ROWS: usize = 32;

#[inline]
fn lerp(a: f32, b: f32, t: f32) -> f32 {
    a + (b - a) * t
}

#[inline]
pub fn ease_in_out_cubic(t: f32) -> f32 {
    let t = t.clamp(0.0, 1.0);
    if t < 0.5 {
        4.0 * t * t * t
    } else {
        1.0 - (-2.0 * t + 2.0).powi(3) / 2.0
    }
}

#[inline]
pub fn ease_in_cubic(t: f32) -> f32 {
    let t = t.clamp(0.0, 1.0);
    t * t * t
}

#[inline]
pub fn ease_out_cubic(t: f32) -> f32 {
    let t = t.clamp(0.0, 1.0);
    1.0 - (1.0 - t).powi(3)
}

#[inline]
pub fn ease_out_quint(t: f32) -> f32 {
    let t = t.clamp(0.0, 1.0);
    1.0 - (1.0 - t).powi(5)
}

#[inline]
pub fn ease_spring_settle(t: f32) -> f32 {
    let t = t.clamp(0.0, 1.0);
    (1.0 - (1.0 - t).powi(4) * (t * 1.15).cos()).clamp(0.0, 1.04)
}

#[inline]
fn screen_to_ndc(sx: f32, sy: f32, vx: f32, vy: f32, vw: f32, vh: f32) -> (f32, f32) {
    let nx = ((sx - vx) / vw.max(1.0)) * 2.0 - 1.0;
    let ny = 1.0 - ((sy - vy) / vh.max(1.0)) * 2.0;
    (nx, ny)
}

/// Builds the 33x33 vertex grid for the macOS Genie effect.
/// Returns `(opacity, card_w, card_h)`.
pub fn build_genie_vertices(
    from: RECT,
    target_x: f32,
    target_y: f32,
    target_w: f32,
    vx: f32,
    vy: f32,
    vw: f32,
    vh: f32,
    raw_t: f32,
    reverse: bool,
    out_verts: &mut Vec<Vertex>,
) -> (f32, f32, f32) {
    out_verts.clear();
    let x0 = from.left as f32;
    let y0 = from.top as f32;
    let x1 = from.right as f32;
    let y1 = from.bottom as f32;
    let card_w = (x1 - x0).max(1.0);
    let card_h = (y1 - y0).max(1.0);

    let p = if reverse {
        1.0 - ease_out_cubic(raw_t)
    } else {
        raw_t.clamp(0.0, 1.0)
    };

    let t_bottom = ease_in_out_cubic((p / 0.62).clamp(0.0, 1.0));
    let t_top = ease_in_cubic(((p - 0.26) / 0.74).clamp(0.0, 1.0));
    let cur_top = lerp(y0, target_y, t_top);
    let cur_bot = lerp(y1, target_y, t_bottom);
    let pinch = ease_out_cubic((p / 0.38).clamp(0.0, 1.0));

    let span_y = (target_y - y0).max(80.0);

    for iy in 0..=GENIE_ROWS {
        let v = iy as f32 / GENIE_ROWS as f32;
        let sy = lerp(cur_top, cur_bot, v);
        let h_norm = ((sy - y0) / span_y).clamp(0.0, 1.0);
        let curve = 0.5 - 0.5 * (PI * h_norm).cos();
        let w_factor = curve * pinch;

        let left_x = lerp(x0, target_x - target_w * 0.5, w_factor);
        let right_x = lerp(x1, target_x + target_w * 0.5, w_factor);

        for ix in 0..=GENIE_COLS {
            let u = ix as f32 / GENIE_COLS as f32;
            let sx = lerp(left_x, right_x, u);
            let (nx, ny) = screen_to_ndc(sx, sy, vx, vy, vw, vh);
            out_verts.push(Vertex {
                pos: [nx, ny, 0.0, 1.0],
                uv: [u, v],
            });
        }
    }

    let opacity = if reverse {
        if raw_t > 0.88 {
            ((1.0 - raw_t) / 0.12).clamp(0.0, 1.0)
        } else {
            1.0
        }
    } else if p > 0.88 {
        ((1.0 - p) / 0.12).clamp(0.0, 1.0)
    } else {
        1.0
    };

    (opacity, card_w, card_h)
}

pub fn build_genie_indices() -> Vec<u32> {
    let mut indices = Vec::with_capacity(GENIE_COLS * GENIE_ROWS * 6);
    let stride = GENIE_COLS + 1;
    for iy in 0..GENIE_ROWS {
        for ix in 0..GENIE_COLS {
            let i0 = (iy * stride + ix) as u32;
            let i1 = i0 + 1;
            let i2 = i0 + stride as u32;
            let i3 = i2 + 1;
            indices.extend_from_slice(&[i0, i1, i2, i1, i3, i2]);
        }
    }
    indices
}

/// Builds a 4-vertex perspective-correct 3D quad (with shadow padding) for Stage Manager.
/// Returns `(opacity, card_w, card_h, shadow_pad_px)`.
pub fn build_stage_card_quad(
    from: RECT,
    to: RECT,
    from_tilt_deg: f32,
    to_tilt_deg: f32,
    z_peak: f32,
    easing_kind: i32,
    fade_on_reveal: bool,
    vx: f32,
    vy: f32,
    vw: f32,
    vh: f32,
    raw_t: f32,
    out_verts: &mut Vec<Vertex>,
) -> (f32, f32, f32, f32) {
    out_verts.clear();
    let e = match easing_kind {
        0 => ease_out_quint(raw_t),
        2 => ease_spring_settle(raw_t),
        _ => ease_in_out_cubic(raw_t),
    };

    let fw = (from.right - from.left).max(1) as f32;
    let fh = (from.bottom - from.top).max(1) as f32;
    let tw = (to.right - to.left).max(1) as f32;
    let th = (to.bottom - to.top).max(1) as f32;

    let fcx = from.left as f32 + fw * 0.5;
    let fcy = from.top as f32 + fh * 0.5;
    let tcx = to.left as f32 + tw * 0.5;
    let tcy = to.top as f32 + th * 0.5;

    let cx = lerp(fcx, tcx, e);
    let cy = lerp(fcy, tcy, e);
    let w = lerp(fw, tw, e);
    let h = lerp(fh, th, e);
    let tilt_rad = lerp(from_tilt_deg, to_tilt_deg, e).to_radians();

    // Subtle 3D depth arc during transition
    let z_arc = (PI * raw_t.clamp(0.0, 1.0)).sin() * z_peak * vh;
    let shadow_pad = 24.0_f32;
    let fov_d = (vh * 1.65).max(800.0);

    // Pivot around u = 0.28 for natural macOS Stage Manager left-strip tilt
    let pivot_x = cx + (0.28 - 0.5) * w;
    let cos_a = tilt_rad.cos();
    let sin_a = tilt_rad.sin();

    let pad_u = shadow_pad / w.max(1.0);
    let pad_v = shadow_pad / h.max(1.0);

    let corners = [
        (-w * 0.5 - shadow_pad, -h * 0.5 - shadow_pad, -pad_u, -pad_v),
        (w * 0.5 + shadow_pad, -h * 0.5 - shadow_pad, 1.0 + pad_u, -pad_v),
        (-w * 0.5 - shadow_pad, h * 0.5 + shadow_pad, -pad_u, 1.0 + pad_v),
        (w * 0.5 + shadow_pad, h * 0.5 + shadow_pad, 1.0 + pad_u, 1.0 + pad_v),
    ];

    for &(local_x, local_y, u, v) in &corners {
        let world_x = cx + local_x;
        let dx = world_x - pivot_x;
        let rx = pivot_x + dx * cos_a;
        let ry = cy + local_y;
        let rz = -dx * sin_a + z_arc;

        let persp_w = ((fov_d + rz) / fov_d).max(0.25);
        let (nx, ny) = screen_to_ndc(rx, ry, vx, vy, vw, vh);
        out_verts.push(Vertex {
            pos: [nx * persp_w, ny * persp_w, 0.0, persp_w],
            uv: [u, v],
        });
    }

    let opacity = if fade_on_reveal {
        if raw_t > 0.84 {
            ((1.0 - raw_t) / 0.16).clamp(0.0, 1.0)
        } else {
            1.0
        }
    } else if raw_t > 0.88 {
        ((1.0 - raw_t) / 0.12).clamp(0.0, 1.0)
    } else {
        1.0
    };

    (opacity, w, h, shadow_pad)
}
