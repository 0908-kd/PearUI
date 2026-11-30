mod anim;
mod capture;
mod renderer;

use std::ptr::copy_nonoverlapping;
use windows::Win32::Foundation::{HWND, RECT};

use crate::renderer::{AnimCallback, AnimKind, AnimRequest};

#[inline]
fn to_hwnd(raw: isize) -> HWND {
    HWND(raw as *mut std::ffi::c_void)
}

#[no_mangle]
pub extern "system" fn pear_anim_init() -> i32 {
    if renderer::init() { 1 } else { 0 }
}

#[no_mangle]
pub extern "system" fn pear_anim_shutdown() {
    renderer::shutdown();
}

#[no_mangle]
pub extern "system" fn pear_anim_set_callback(cb: Option<AnimCallback>) {
    renderer::set_callback(cb);
}

#[no_mangle]
pub extern "system" fn pear_anim_capture_window(hwnd: isize) -> i32 {
    if capture::capture_window(to_hwnd(hwnd)) { 1 } else { 0 }
}

#[no_mangle]
pub extern "system" fn pear_anim_has_cache(hwnd: isize) -> i32 {
    if capture::has_cached_frame(to_hwnd(hwnd)) { 1 } else { 0 }
}

#[no_mangle]
pub extern "system" fn pear_anim_get_cached_rect(hwnd: isize, out_rect: *mut RECT) -> i32 {
    if out_rect.is_null() {
        return 0;
    }
    if let Some(frame) = capture::get_cached_frame(to_hwnd(hwnd)) {
        unsafe {
            *out_rect = frame.rect;
        }
        1
    } else {
        0
    }
}

#[no_mangle]
pub extern "system" fn pear_anim_get_thumbnail(
    hwnd: isize,
    max_width: i32,
    out_buf: *mut u8,
    buf_len: i32,
    out_w: *mut i32,
    out_h: *mut i32,
) -> i32 {
    if out_buf.is_null() || out_w.is_null() || out_h.is_null() || max_width <= 0 || buf_len <= 0 {
        return 0;
    }
    let Some((w, h, bytes)) = capture::get_thumbnail(to_hwnd(hwnd), max_width as u32) else {
        return 0;
    };
    if bytes.len() > buf_len as usize {
        return 0;
    }
    unsafe {
        copy_nonoverlapping(bytes.as_ptr(), out_buf, bytes.len());
        *out_w = w as i32;
        *out_h = h as i32;
    }
    1
}

#[no_mangle]
pub extern "system" fn pear_anim_play_genie(
    hwnd: isize,
    from_l: i32,
    from_t: i32,
    from_r: i32,
    from_b: i32,
    target_x: i32,
    target_y: i32,
    target_w: i32,
    duration_ms: i32,
    reverse: i32,
    callback_id: u64,
) -> i32 {
    let h = to_hwnd(hwnd);
    let mut frame = capture::get_cached_frame(h);
    if frame.is_none() && capture::capture_window(h) {
        frame = capture::get_cached_frame(h);
    }
    let Some(frame) = frame else {
        return 0;
    };

    let from = if from_r > from_l && from_b > from_t {
        RECT {
            left: from_l,
            top: from_t,
            right: from_r,
            bottom: from_b,
        }
    } else {
        frame.rect
    };

    let req = AnimRequest {
        frame,
        kind: AnimKind::Genie {
            from,
            target_x: target_x as f32,
            target_y: target_y as f32,
            target_w: target_w.max(16) as f32,
            reverse: reverse != 0,
        },
        z_order: 2,
        duration_ms: duration_ms.max(80) as u32,
        delay_ms: 0,
        callback_id,
    };
    if renderer::enqueue(req) { 1 } else { 0 }
}

#[no_mangle]
pub extern "system" fn pear_anim_play_stage_card(
    hwnd: isize,
    from_l: i32,
    from_t: i32,
    from_r: i32,
    from_b: i32,
    to_l: i32,
    to_t: i32,
    to_r: i32,
    to_b: i32,
    from_tilt_deg: f32,
    to_tilt_deg: f32,
    z_peak: f32,
    z_order: i32,
    duration_ms: i32,
    easing_kind: i32,
    fade_on_reveal: i32,
    delay_ms: i32,
    callback_id: u64,
) -> i32 {
    let h = to_hwnd(hwnd);
    let mut frame = capture::get_cached_frame(h);
    if frame.is_none() && capture::capture_window(h) {
        frame = capture::get_cached_frame(h);
    }
    let Some(frame) = frame else {
        return 0;
    };

    let req = AnimRequest {
        frame,
        kind: AnimKind::StageCard {
            from: RECT {
                left: from_l,
                top: from_t,
                right: from_r,
                bottom: from_b,
            },
            to: RECT {
                left: to_l,
                top: to_t,
                right: to_r,
                bottom: to_b,
            },
            from_tilt_deg,
            to_tilt_deg,
            z_peak,
            easing_kind,
            fade_on_reveal: fade_on_reveal != 0,
        },
        z_order,
        duration_ms: duration_ms.max(80) as u32,
        delay_ms: delay_ms.max(0) as u32,
        callback_id,
    };
    if renderer::enqueue(req) { 1 } else { 0 }
}

#[no_mangle]
pub extern "system" fn pear_anim_drag_begin(
    hwnd: isize,
    x: i32,
    y: i32,
    w: i32,
    h: i32,
    tilt_deg: f32,
) -> i32 {
    let win = to_hwnd(hwnd);
    let mut frame = capture::get_cached_frame(win);
    if frame.is_none() && capture::capture_window(win) {
        frame = capture::get_cached_frame(win);
    }
    let Some(frame) = frame else {
        return 0;
    };
    let rect = RECT {
        left: x,
        top: y,
        right: x + w.max(16),
        bottom: y + h.max(16),
    };
    if renderer::drag_begin(frame, rect, tilt_deg) { 1 } else { 0 }
}

#[no_mangle]
pub extern "system" fn pear_anim_drag_update(
    x: i32,
    y: i32,
    w: i32,
    h: i32,
    tilt_deg: f32,
    opacity: f32,
) {
    let rect = RECT {
        left: x,
        top: y,
        right: x + w.max(16),
        bottom: y + h.max(16),
    };
    renderer::drag_update(rect, tilt_deg, opacity);
}

#[no_mangle]
pub extern "system" fn pear_anim_drag_end() {
    renderer::drag_end();
}
