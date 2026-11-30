use std::collections::VecDeque;
use std::ffi::c_void;
use std::mem::size_of;
use std::ptr::null_mut;
use std::sync::{Mutex, OnceLock};
use std::time::Instant;

use windows::Win32::Foundation::{BOOL, HWND, RECT};
use windows::Win32::Graphics::Dwm::{DwmGetWindowAttribute, DWMWA_EXTENDED_FRAME_BOUNDS};
use windows::Win32::Graphics::Gdi::{
    BitBlt, CreateCompatibleDC, CreateDIBSection, DeleteDC, DeleteObject, GetDC, ReleaseDC,
    SelectObject, BITMAPINFO, BITMAPINFOHEADER, BI_RGB, DIB_RGB_COLORS, HBITMAP, HDC, SRCCOPY,
};
use windows::Win32::UI::WindowsAndMessaging::{
    GetForegroundWindow, GetWindowRect, IsIconic, IsWindow,
};

extern "system" {
    fn PrintWindow(hwnd: HWND, hdcblt: HDC, nflags: u32) -> BOOL;
}

const PW_RENDERFULLCONTENT: u32 = 2;
const MAX_CACHED_FRAMES: usize = 16;

#[derive(Clone)]
pub struct CachedFrame {
    pub width: u32,
    pub height: u32,
    pub bgra: Vec<u8>,
    pub rect: RECT,
    #[allow(dead_code)]
    pub captured_at: Instant,
}

struct FrameLru {
    entries: VecDeque<(isize, CachedFrame)>,
}

impl FrameLru {
    fn new() -> Self {
        Self {
            entries: VecDeque::with_capacity(MAX_CACHED_FRAMES),
        }
    }

    fn insert(&mut self, hwnd: isize, frame: CachedFrame) {
        if let Some(pos) = self.entries.iter().position(|(k, _)| *k == hwnd) {
            self.entries.remove(pos);
        }
        if self.entries.len() >= MAX_CACHED_FRAMES {
            self.entries.pop_back();
        }
        self.entries.push_front((hwnd, frame));
    }

    fn get(&self, hwnd: isize) -> Option<CachedFrame> {
        self.entries
            .iter()
            .find(|(k, _)| *k == hwnd)
            .map(|(_, v)| v.clone())
    }

    fn contains(&self, hwnd: isize) -> bool {
        self.entries.iter().any(|(k, _)| *k == hwnd)
    }
}

static CACHE: OnceLock<Mutex<FrameLru>> = OnceLock::new();

fn cache() -> &'static Mutex<FrameLru> {
    CACHE.get_or_init(|| Mutex::new(FrameLru::new()))
}

pub fn get_frame_bounds(hwnd: HWND) -> Option<RECT> {
    unsafe {
        if !IsWindow(hwnd).as_bool() {
            return None;
        }
        let mut r = RECT::default();
        if DwmGetWindowAttribute(
            hwnd,
            DWMWA_EXTENDED_FRAME_BOUNDS,
            (&mut r as *mut RECT).cast::<c_void>(),
            size_of::<RECT>() as u32,
        )
        .is_ok()
        {
            if r.right - r.left >= 32 && r.bottom - r.top >= 32 {
                return Some(r);
            }
        }
        if GetWindowRect(hwnd, &mut r).is_ok() && r.right - r.left >= 32 && r.bottom - r.top >= 32 {
            return Some(r);
        }
        None
    }
}

unsafe fn create_topdown_dib(hdc_ref: HDC, w: i32, h: i32) -> Option<(HDC, HBITMAP, *mut u8)> {
    let mem_dc = CreateCompatibleDC(hdc_ref);
    if mem_dc.is_invalid() {
        return None;
    }
    let mut bmi = BITMAPINFO::default();
    bmi.bmiHeader.biSize = size_of::<BITMAPINFOHEADER>() as u32;
    bmi.bmiHeader.biWidth = w;
    bmi.bmiHeader.biHeight = -h; // top-down
    bmi.bmiHeader.biPlanes = 1;
    bmi.bmiHeader.biBitCount = 32;
    bmi.bmiHeader.biCompression = BI_RGB.0;

    let mut bits: *mut c_void = null_mut();
    let hbmp = CreateDIBSection(mem_dc, &bmi, DIB_RGB_COLORS, &mut bits, None, 0).ok()?;
    if hbmp.is_invalid() || bits.is_null() {
        let _ = DeleteDC(mem_dc);
        return None;
    }
    SelectObject(mem_dc, hbmp);
    Some((mem_dc, hbmp, bits.cast::<u8>()))
}

fn has_valid_variance(bgra: &[u8], w: u32, h: u32) -> bool {
    if w < 8 || h < 8 || bgra.len() < (w as usize * h as usize * 4) {
        return false;
    }
    let step_x = (w / 8).max(1);
    let step_y = (h / 8).max(1);
    let mut sum = 0.0_f64;
    let mut sum2 = 0.0_f64;
    let mut count = 0_u32;

    let mut y = step_y / 2;
    while y < h {
        let mut x = step_x / 2;
        while x < w {
            let idx = ((y * w + x) * 4) as usize;
            let b = bgra[idx] as f64;
            let g = bgra[idx + 1] as f64;
            let r = bgra[idx + 2] as f64;
            let lum = 0.299 * r + 0.587 * g + 0.114 * b;
            sum += lum;
            sum2 += lum * lum;
            count += 1;
            x += step_x;
        }
        y += step_y;
    }

    if count == 0 {
        return false;
    }
    let mean = sum / count as f64;
    let var = (sum2 / count as f64 - mean * mean).max(0.0);
    var.sqrt() >= 2.0
}

unsafe fn capture_screen_rect(rect: RECT) -> Option<(u32, u32, Vec<u8>)> {
    let w = rect.right - rect.left;
    let h = rect.bottom - rect.top;
    if w < 32 || h < 32 {
        return None;
    }
    let screen_dc = GetDC(HWND::default());
    if screen_dc.is_invalid() {
        return None;
    }
    let dib = create_topdown_dib(screen_dc, w, h);
    let Some((mem_dc, hbmp, bits)) = dib else {
        ReleaseDC(HWND::default(), screen_dc);
        return None;
    };

    let ok = BitBlt(mem_dc, 0, 0, w, h, screen_dc, rect.left, rect.top, SRCCOPY).is_ok();
    let len = (w as usize) * (h as usize) * 4;
    let mut buf = Vec::new();
    if ok {
        buf = std::slice::from_raw_parts(bits, len).to_vec();
        // Ensure alpha channel is 255 for clean D3D11 / WPF sampling
        for px in buf.chunks_exact_mut(4) {
            px[3] = 255;
        }
    }

    let _ = DeleteObject(hbmp);
    let _ = DeleteDC(mem_dc);
    ReleaseDC(HWND::default(), screen_dc);

    if ok && has_valid_variance(&buf, w as u32, h as u32) {
        Some((w as u32, h as u32, buf))
    } else {
        None
    }
}

unsafe fn capture_print_window(hwnd: HWND, frame_rect: RECT) -> Option<(u32, u32, Vec<u8>)> {
    let mut full = RECT::default();
    if GetWindowRect(hwnd, &mut full).is_err() {
        return None;
    }
    let fw = full.right - full.left;
    let fh = full.bottom - full.top;
    if fw < 32 || fh < 32 {
        return None;
    }

    let screen_dc = GetDC(HWND::default());
    if screen_dc.is_invalid() {
        return None;
    }
    let dib = create_topdown_dib(screen_dc, fw, fh);
    let Some((mem_dc, hbmp, bits)) = dib else {
        ReleaseDC(HWND::default(), screen_dc);
        return None;
    };

    let mut ok = PrintWindow(hwnd, mem_dc, PW_RENDERFULLCONTENT).as_bool();
    if !ok {
        ok = PrintWindow(hwnd, mem_dc, 0).as_bool();
    }

    let result = if ok {
        let crop_x = (frame_rect.left - full.left).max(0);
        let crop_y = (frame_rect.top - full.top).max(0);
        let crop_w = (frame_rect.right - frame_rect.left).min(fw - crop_x);
        let crop_h = (frame_rect.bottom - frame_rect.top).min(fh - crop_y);

        if crop_w >= 32 && crop_h >= 32 {
            let full_slice = std::slice::from_raw_parts(bits, (fw as usize) * (fh as usize) * 4);
            let mut out = vec![0u8; (crop_w as usize) * (crop_h as usize) * 4];
            let row_bytes = (crop_w as usize) * 4;
            let full_stride = (fw as usize) * 4;
            for row in 0..(crop_h as usize) {
                let src_off = ((crop_y as usize + row) * full_stride) + (crop_x as usize) * 4;
                let dst_off = row * row_bytes;
                out[dst_off..dst_off + row_bytes]
                    .copy_from_slice(&full_slice[src_off..src_off + row_bytes]);
            }
            for px in out.chunks_exact_mut(4) {
                px[3] = 255;
            }
            if has_valid_variance(&out, crop_w as u32, crop_h as u32) {
                Some((crop_w as u32, crop_h as u32, out))
            } else {
                None
            }
        } else {
            None
        }
    } else {
        None
    };

    let _ = DeleteObject(hbmp);
    let _ = DeleteDC(mem_dc);
    ReleaseDC(HWND::default(), screen_dc);
    result
}

pub fn capture_window(hwnd: HWND) -> bool {
    unsafe {
        if hwnd.0.is_null() || !IsWindow(hwnd).as_bool() || IsIconic(hwnd).as_bool() {
            return false;
        }
        let Some(frame_rect) = get_frame_bounds(hwnd) else {
            return false;
        };

        let is_fg = GetForegroundWindow() == hwnd;
        let captured = if is_fg {
            capture_screen_rect(frame_rect).or_else(|| capture_print_window(hwnd, frame_rect))
        } else {
            capture_print_window(hwnd, frame_rect)
        };

        let Some((width, height, bgra)) = captured else {
            return false;
        };

        let frame = CachedFrame {
            width,
            height,
            bgra,
            rect: frame_rect,
            captured_at: Instant::now(),
        };
        if let Ok(mut guard) = cache().lock() {
            guard.insert(hwnd.0 as isize, frame);
            true
        } else {
            false
        }
    }
}

pub fn get_cached_frame(hwnd: HWND) -> Option<CachedFrame> {
    let guard = cache().lock().ok()?;
    guard.get(hwnd.0 as isize)
}

pub fn has_cached_frame(hwnd: HWND) -> bool {
    cache()
        .lock()
        .map(|g| g.contains(hwnd.0 as isize))
        .unwrap_or(false)
}

pub fn get_thumbnail(hwnd: HWND, max_width: u32) -> Option<(u32, u32, Vec<u8>)> {
    let frame = get_cached_frame(hwnd)?;
    if frame.width == 0 || frame.height == 0 {
        return None;
    }
    let target_w = frame.width.min(max_width.max(16));
    let target_h = ((frame.height as f64) * (target_w as f64) / (frame.width as f64))
        .round()
        .max(1.0) as u32;

    if target_w == frame.width && target_h == frame.height {
        return Some((target_w, target_h, frame.bgra));
    }

    let mut out = vec![0u8; (target_w as usize) * (target_h as usize) * 4];
    let sw = frame.width as usize;
    let sh = frame.height as usize;
    let tw = target_w as usize;
    let th = target_h as usize;

    // Fast bilinear downscale in BGRA
    let scale_x = sw as f32 / tw as f32;
    let scale_y = sh as f32 / th as f32;

    for dy in 0..th {
        let fy = ((dy as f32 + 0.5) * scale_y - 0.5).clamp(0.0, (sh - 1) as f32);
        let y0 = fy.floor() as usize;
        let y1 = (y0 + 1).min(sh - 1);
        let wy = fy - y0 as f32;

        for dx in 0..tw {
            let fx = ((dx as f32 + 0.5) * scale_x - 0.5).clamp(0.0, (sw - 1) as f32);
            let x0 = fx.floor() as usize;
            let x1 = (x0 + 1).min(sw - 1);
            let wx = fx - x0 as f32;

            let i00 = (y0 * sw + x0) * 4;
            let i10 = (y0 * sw + x1) * 4;
            let i01 = (y1 * sw + x0) * 4;
            let i11 = (y1 * sw + x1) * 4;

            let w00 = (1.0 - wx) * (1.0 - wy);
            let w10 = wx * (1.0 - wy);
            let w01 = (1.0 - wx) * wy;
            let w11 = wx * wy;

            let dst = (dy * tw + dx) * 4;
            for c in 0..3 {
                let v = frame.bgra[i00 + c] as f32 * w00
                    + frame.bgra[i10 + c] as f32 * w10
                    + frame.bgra[i01 + c] as f32 * w01
                    + frame.bgra[i11 + c] as f32 * w11;
                out[dst + c] = v.round().clamp(0.0, 255.0) as u8;
            }
            out[dst + 3] = 255;
        }
    }

    Some((target_w, target_h, out))
}
