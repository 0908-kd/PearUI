use std::collections::VecDeque;
use std::ffi::c_void;
use std::mem::size_of;
use std::ptr::copy_nonoverlapping;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Mutex, OnceLock};
use std::thread::{self, JoinHandle};
use std::time::Instant;

use windows::core::{s, w, Interface, PCSTR};
use windows::Win32::Foundation::{HANDLE, HINSTANCE, HWND, LPARAM, LRESULT, RECT, WAIT_OBJECT_0, WPARAM};
use windows::Win32::Graphics::Direct3D::Fxc::D3DCompile;
use windows::Win32::Graphics::Direct3D::{
    ID3DBlob, D3D11_SRV_DIMENSION_TEXTURE2D, D3D_DRIVER_TYPE_HARDWARE, D3D_FEATURE_LEVEL_11_0,
    D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST,
};
use windows::Win32::Graphics::Direct3D11::{
    D3D11CreateDevice, ID3D11BlendState, ID3D11Buffer, ID3D11Device, ID3D11DeviceContext,
    ID3D11InputLayout, ID3D11PixelShader, ID3D11RasterizerState, ID3D11RenderTargetView,
    ID3D11SamplerState, ID3D11ShaderResourceView, ID3D11Texture2D, ID3D11VertexShader,
    D3D11_BIND_CONSTANT_BUFFER, D3D11_BIND_INDEX_BUFFER, D3D11_BIND_SHADER_RESOURCE,
    D3D11_BIND_VERTEX_BUFFER, D3D11_BLEND_DESC, D3D11_BLEND_INV_SRC_ALPHA, D3D11_BLEND_ONE,
    D3D11_BLEND_OP_ADD, D3D11_BUFFER_DESC, D3D11_COLOR_WRITE_ENABLE_ALL, D3D11_COMPARISON_NEVER,
    D3D11_CPU_ACCESS_WRITE, D3D11_CREATE_DEVICE_BGRA_SUPPORT, D3D11_CULL_NONE, D3D11_FILL_SOLID,
    D3D11_FILTER_MIN_MAG_MIP_LINEAR, D3D11_INPUT_ELEMENT_DESC, D3D11_INPUT_PER_VERTEX_DATA,
    D3D11_MAPPED_SUBRESOURCE, D3D11_MAP_WRITE_DISCARD, D3D11_RASTERIZER_DESC,
    D3D11_RENDER_TARGET_BLEND_DESC, D3D11_SAMPLER_DESC, D3D11_SDK_VERSION,
    D3D11_SHADER_RESOURCE_VIEW_DESC, D3D11_SUBRESOURCE_DATA, D3D11_TEXTURE2D_DESC,
    D3D11_TEXTURE_ADDRESS_CLAMP, D3D11_USAGE_DYNAMIC, D3D11_USAGE_IMMUTABLE, D3D11_VIEWPORT,
};
use windows::Win32::Graphics::DirectComposition::{
    DCompositionCreateDevice, IDCompositionDevice, IDCompositionTarget, IDCompositionVisual,
};
use windows::Win32::Graphics::Dxgi::Common::{
    DXGI_ALPHA_MODE_PREMULTIPLIED, DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_FORMAT_R32G32B32A32_FLOAT,
    DXGI_FORMAT_R32G32_FLOAT, DXGI_FORMAT_R32_UINT, DXGI_SAMPLE_DESC,
};
use windows::Win32::Graphics::Dxgi::{
    CreateDXGIFactory2, IDXGIDevice, IDXGIFactory2, IDXGISwapChain1, DXGI_CREATE_FACTORY_FLAGS,
    DXGI_PRESENT, DXGI_SWAP_CHAIN_DESC1, DXGI_SWAP_CHAIN_FLAG, DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL,
    DXGI_USAGE_RENDER_TARGET_OUTPUT,
};
use windows::Win32::System::Com::{CoInitializeEx, CoUninitialize, COINIT_MULTITHREADED};
use windows::Win32::System::LibraryLoader::GetModuleHandleW;
use windows::Win32::System::Threading::{CreateEventW, ResetEvent, SetEvent, INFINITE};
use windows::Win32::UI::WindowsAndMessaging::{
    CreateWindowExW, DefWindowProcW, DestroyWindow, DispatchMessageW, GetSystemMetrics,
    MsgWaitForMultipleObjects, PeekMessageW, RegisterClassExW, SetWindowPos, ShowWindow,
    TranslateMessage, CS_HREDRAW, CS_VREDRAW, HTTRANSPARENT, HWND_TOPMOST, MSG, PM_REMOVE,
    QS_ALLINPUT, SM_CXVIRTUALSCREEN, SM_CYVIRTUALSCREEN, SM_XVIRTUALSCREEN, SM_YVIRTUALSCREEN,
    SWP_NOACTIVATE, SWP_SHOWWINDOW, SW_HIDE, WM_DISPLAYCHANGE, WM_NCHITTEST, WNDCLASSEXW,
    WS_EX_NOACTIVATE, WS_EX_NOREDIRECTIONBITMAP, WS_EX_TOOLWINDOW, WS_EX_TOPMOST,
    WS_EX_TRANSPARENT, WS_POPUP,
};

use crate::anim::{
    build_genie_indices, build_genie_vertices, build_stage_card_quad, Vertex, GENIE_COLS,
    GENIE_ROWS,
};
use crate::capture::CachedFrame;

pub const EVENT_REVEAL: u32 = 1;
pub const EVENT_COMPLETE: u32 = 2;

pub type AnimCallback = extern "system" fn(u64, u32);

#[derive(Clone)]
pub enum AnimKind {
    Genie {
        from: RECT,
        target_x: f32,
        target_y: f32,
        target_w: f32,
        reverse: bool,
    },
    StageCard {
        from: RECT,
        to: RECT,
        from_tilt_deg: f32,
        to_tilt_deg: f32,
        z_peak: f32,
        easing_kind: i32,
        fade_on_reveal: bool,
    },
}

pub struct AnimRequest {
    pub frame: CachedFrame,
    pub kind: AnimKind,
    pub z_order: i32,
    pub duration_ms: u32,
    pub delay_ms: u32,
    pub callback_id: u64,
}

struct ActiveAnim {
    req: AnimRequest,
    started_at: Instant,
    reveal_sent: bool,
    srv: ID3D11ShaderResourceView,
}

#[repr(C)]
#[derive(Clone, Copy)]
struct CardConstants {
    card_size: [f32; 2],
    corner_radius: f32,
    opacity: f32,
    draw_shadow: f32,
    shadow_pad: f32,
    _pad: [f32; 2],
}

const HLSL_SRC: &str = r#"
cbuffer CardCB : register(b0)
{
    float2 card_size;
    float corner_radius;
    float opacity;
    float draw_shadow;
    float shadow_pad;
    float2 _pad;
};

struct VSIn
{
    float4 pos : POSITION;
    float2 uv  : TEXCOORD0;
};

struct PSIn
{
    float4 pos : SV_POSITION;
    float2 uv  : TEXCOORD0;
};

PSIn VSMain(VSIn input)
{
    PSIn o;
    o.pos = input.pos;
    o.uv = input.uv;
    return o;
}

Texture2D cardTex : register(t0);
SamplerState cardSamp : register(s0);

float roundedRectSDF(float2 p, float2 halfSize, float radius)
{
    float2 q = abs(p) - halfSize + radius;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - radius;
}

float4 PSMain(PSIn input) : SV_TARGET
{
    float2 uv = input.uv;
    float2 halfSize = card_size * 0.5;
    float2 p = (uv - 0.5) * card_size;
    float r = min(corner_radius, min(halfSize.x, halfSize.y));
    float d = roundedRectSDF(p, halfSize, r);

    // Anti-aliased card mask
    float mask = 1.0 - smoothstep(-0.75, 0.75, d);

    float4 tex = cardTex.Sample(cardSamp, saturate(uv));
    // Subtle macOS glass rim highlight along rounded edge
    float edge = smoothstep(-2.0, -0.5, d) * (1.0 - smoothstep(-0.5, 0.75, d));
    float3 cardRgb = saturate(tex.rgb + edge * 0.14);

    float4 result = float4(cardRgb * mask * opacity, mask * opacity);

    if (draw_shadow > 0.5)
    {
        float2 sp = p - float2(0.0, 5.0);
        float sd = roundedRectSDF(sp, halfSize, r);
        float shadowAlpha = exp(-max(sd, 0.0) * 0.14) * (1.0 - mask) * 0.42 * opacity;
        // Shadow is pure black premultiplied
        result.a = saturate(result.a + shadowAlpha);
    }

    return result;
}
"#;

static CALLBACK: Mutex<Option<AnimCallback>> = Mutex::new(None);
static QUEUE: OnceLock<Mutex<VecDeque<AnimRequest>>> = OnceLock::new();
static DRAG_CMD: OnceLock<Mutex<VecDeque<DragCommand>>> = OnceLock::new();
static ENGINE: OnceLock<Mutex<Option<EngineHandle>>> = OnceLock::new();

#[derive(Clone)]
enum DragCommand {
    Begin {
        frame: CachedFrame,
        rect: RECT,
        tilt_deg: f32,
    },
    Update {
        rect: RECT,
        tilt_deg: f32,
        opacity: f32,
    },
    End,
}

struct LiveDrag {
    srv: ID3D11ShaderResourceView,
    rect: RECT,
    tilt_deg: f32,
    opacity: f32,
}

fn queue() -> &'static Mutex<VecDeque<AnimRequest>> {
    QUEUE.get_or_init(|| Mutex::new(VecDeque::new()))
}

fn drag_queue() -> &'static Mutex<VecDeque<DragCommand>> {
    DRAG_CMD.get_or_init(|| Mutex::new(VecDeque::new()))
}

fn engine() -> &'static Mutex<Option<EngineHandle>> {
    ENGINE.get_or_init(|| Mutex::new(None))
}

struct EngineHandle {
    wake_event: isize,
    shutdown: std::sync::Arc<AtomicBool>,
    join: Option<JoinHandle<()>>,
}

pub fn set_callback(cb: Option<AnimCallback>) {
    if let Ok(mut g) = CALLBACK.lock() {
        *g = cb;
    }
}

fn emit_event(callback_id: u64, kind: u32) {
    if callback_id == 0 {
        return;
    }
    if let Ok(g) = CALLBACK.lock() {
        if let Some(cb) = *g {
            cb(callback_id, kind);
        }
    }
}

pub fn init() -> bool {
    let Ok(mut guard) = engine().lock() else {
        return false;
    };
    if guard.is_some() {
        return true;
    }

    let wake_event = unsafe { CreateEventW(None, true, false, None) };
    let Ok(wake_handle) = wake_event else {
        return false;
    };
    let wake_raw = wake_handle.0 as isize;

    let shutdown = std::sync::Arc::new(AtomicBool::new(false));
    let (tx, rx) = std::sync::mpsc::channel::<bool>();
    let shutdown_clone = shutdown.clone();

    let join = thread::Builder::new()
        .name("PearAnimRender".to_string())
        .spawn(move || {
            let wake = HANDLE(wake_raw as *mut c_void);
            run_render_thread(wake, shutdown_clone, tx);
        });

    let Ok(join) = join else {
        unsafe {
            let _ = windows::Win32::Foundation::CloseHandle(wake_handle);
        }
        return false;
    };

    match rx.recv() {
        Ok(true) => {
            *guard = Some(EngineHandle {
                wake_event: wake_raw,
                shutdown,
                join: Some(join),
            });
            true
        }
        _ => {
            shutdown.store(true, Ordering::SeqCst);
            unsafe {
                let _ = SetEvent(wake_handle);
            }
            let _ = join.join();
            unsafe {
                let _ = windows::Win32::Foundation::CloseHandle(wake_handle);
            }
            false
        }
    }
}

pub fn shutdown() {
    let handle = if let Ok(mut guard) = engine().lock() {
        guard.take()
    } else {
        None
    };
    if let Some(mut h) = handle {
        h.shutdown.store(true, Ordering::SeqCst);
        unsafe {
            let _ = SetEvent(HANDLE(h.wake_event as *mut c_void));
        }
        if let Some(j) = h.join.take() {
            let _ = j.join();
        }
        unsafe {
            let _ = windows::Win32::Foundation::CloseHandle(HANDLE(h.wake_event as *mut c_void));
        }
    }
}

fn wake_render_thread() {
    if let Ok(g) = engine().lock() {
        if let Some(h) = g.as_ref() {
            unsafe {
                let _ = SetEvent(HANDLE(h.wake_event as *mut c_void));
            }
        }
    }
}

pub fn enqueue(req: AnimRequest) -> bool {
    if !init() {
        return false;
    }
    if let Ok(mut q) = queue().lock() {
        q.push_back(req);
    } else {
        return false;
    }
    wake_render_thread();
    true
}

pub fn drag_begin(frame: CachedFrame, rect: RECT, tilt_deg: f32) -> bool {
    if !init() {
        return false;
    }
    if let Ok(mut q) = drag_queue().lock() {
        q.push_back(DragCommand::Begin {
            frame,
            rect,
            tilt_deg,
        });
    } else {
        return false;
    }
    wake_render_thread();
    true
}

pub fn drag_update(rect: RECT, tilt_deg: f32, opacity: f32) {
    if let Ok(mut q) = drag_queue().lock() {
        q.push_back(DragCommand::Update {
            rect,
            tilt_deg,
            opacity,
        });
    }
    wake_render_thread();
}

pub fn drag_end() {
    if let Ok(mut q) = drag_queue().lock() {
        q.push_back(DragCommand::End);
    }
    wake_render_thread();
}

static DISPLAY_CHANGED: AtomicBool = AtomicBool::new(false);

unsafe extern "system" fn wnd_proc(hwnd: HWND, msg: u32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    match msg {
        WM_NCHITTEST => LRESULT(HTTRANSPARENT as isize),
        WM_DISPLAYCHANGE => {
            DISPLAY_CHANGED.store(true, Ordering::SeqCst);
            DefWindowProcW(hwnd, msg, wparam, lparam)
        }
        _ => DefWindowProcW(hwnd, msg, wparam, lparam),
    }
}

struct GpuState {
    hwnd: HWND,
    vx: i32,
    vy: i32,
    vw: i32,
    vh: i32,
    device: ID3D11Device,
    ctx: ID3D11DeviceContext,
    swapchain: IDXGISwapChain1,
    rtv: Option<ID3D11RenderTargetView>,
    _dcomp: IDCompositionDevice,
    _target: IDCompositionTarget,
    _visual: IDCompositionVisual,
    vs: ID3D11VertexShader,
    ps: ID3D11PixelShader,
    layout: ID3D11InputLayout,
    blend: ID3D11BlendState,
    raster: ID3D11RasterizerState,
    sampler: ID3D11SamplerState,
    cbuffer: ID3D11Buffer,
    genie_vb: ID3D11Buffer,
    genie_ib: ID3D11Buffer,
    genie_index_count: u32,
    quad_vb: ID3D11Buffer,
    quad_ib: ID3D11Buffer,
}

unsafe fn compile_shader(entry: PCSTR, target: PCSTR) -> Option<ID3DBlob> {
    let mut blob: Option<ID3DBlob> = None;
    let mut err: Option<ID3DBlob> = None;
    let res = D3DCompile(
        HLSL_SRC.as_ptr().cast::<c_void>(),
        HLSL_SRC.len(),
        None,
        None,
        None,
        entry,
        target,
        1 << 15, // D3DCOMPILE_OPTIMIZATION_LEVEL3
        0,
        &mut blob,
        Some(&mut err),
    );
    if res.is_ok() {
        blob
    } else {
        None
    }
}

unsafe fn create_gpu_state() -> Option<GpuState> {
    let hinst: HINSTANCE = GetModuleHandleW(None).ok()?.into();
    let cls_name = w!("PearAnimOverlay");
    let wc = WNDCLASSEXW {
        cbSize: size_of::<WNDCLASSEXW>() as u32,
        style: CS_HREDRAW | CS_VREDRAW,
        lpfnWndProc: Some(wnd_proc),
        hInstance: hinst,
        lpszClassName: cls_name,
        ..Default::default()
    };
    RegisterClassExW(&wc);

    let vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
    let vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
    let vw = GetSystemMetrics(SM_CXVIRTUALSCREEN).max(1);
    let vh = GetSystemMetrics(SM_CYVIRTUALSCREEN).max(1);

    let hwnd = CreateWindowExW(
        WS_EX_NOREDIRECTIONBITMAP
            | WS_EX_TOPMOST
            | WS_EX_TRANSPARENT
            | WS_EX_TOOLWINDOW
            | WS_EX_NOACTIVATE,
        cls_name,
        w!("PearAnimOverlay"),
        WS_POPUP,
        vx,
        vy,
        vw,
        vh,
        None,
        None,
        hinst,
        None,
    )
    .ok()?;

    let mut device: Option<ID3D11Device> = None;
    let mut ctx: Option<ID3D11DeviceContext> = None;
    let levels = [D3D_FEATURE_LEVEL_11_0];
    D3D11CreateDevice(
        None,
        D3D_DRIVER_TYPE_HARDWARE,
        None,
        D3D11_CREATE_DEVICE_BGRA_SUPPORT,
        Some(&levels),
        D3D11_SDK_VERSION,
        Some(&mut device),
        None,
        Some(&mut ctx),
    )
    .ok()?;
    let device = device?;
    let ctx = ctx?;

    let dxgi_device: IDXGIDevice = device.cast().ok()?;
    let factory: IDXGIFactory2 = CreateDXGIFactory2(DXGI_CREATE_FACTORY_FLAGS(0)).ok()?;

    let sc_desc = DXGI_SWAP_CHAIN_DESC1 {
        Width: vw as u32,
        Height: vh as u32,
        Format: DXGI_FORMAT_B8G8R8A8_UNORM,
        SampleDesc: DXGI_SAMPLE_DESC {
            Count: 1,
            Quality: 0,
        },
        BufferUsage: DXGI_USAGE_RENDER_TARGET_OUTPUT,
        BufferCount: 2,
        SwapEffect: DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL,
        AlphaMode: DXGI_ALPHA_MODE_PREMULTIPLIED,
        ..Default::default()
    };
    let swapchain = factory
        .CreateSwapChainForComposition(&device, &sc_desc, None)
        .ok()?;

    let backbuf: ID3D11Texture2D = swapchain.GetBuffer(0).ok()?;
    let mut rtv: Option<ID3D11RenderTargetView> = None;
    device
        .CreateRenderTargetView(&backbuf, None, Some(&mut rtv))
        .ok()?;
    let rtv = Some(rtv?);

    let dcomp: IDCompositionDevice = DCompositionCreateDevice(&dxgi_device).ok()?;
    let target = dcomp.CreateTargetForHwnd(hwnd, true).ok()?;
    let visual = dcomp.CreateVisual().ok()?;
    visual.SetContent(&swapchain).ok()?;
    target.SetRoot(&visual).ok()?;
    dcomp.Commit().ok()?;

    let vs_blob = compile_shader(s!("VSMain"), s!("vs_5_0"))?;
    let ps_blob = compile_shader(s!("PSMain"), s!("ps_5_0"))?;
    let vs_slice = std::slice::from_raw_parts(
        vs_blob.GetBufferPointer().cast::<u8>(),
        vs_blob.GetBufferSize(),
    );
    let ps_slice = std::slice::from_raw_parts(
        ps_blob.GetBufferPointer().cast::<u8>(),
        ps_blob.GetBufferSize(),
    );

    let mut vs: Option<ID3D11VertexShader> = None;
    device.CreateVertexShader(vs_slice, None, Some(&mut vs)).ok()?;
    let vs = vs?;

    let mut ps: Option<ID3D11PixelShader> = None;
    device.CreatePixelShader(ps_slice, None, Some(&mut ps)).ok()?;
    let ps = ps?;

    let input_elems = [
        D3D11_INPUT_ELEMENT_DESC {
            SemanticName: s!("POSITION"),
            SemanticIndex: 0,
            Format: DXGI_FORMAT_R32G32B32A32_FLOAT,
            InputSlot: 0,
            AlignedByteOffset: 0,
            InputSlotClass: D3D11_INPUT_PER_VERTEX_DATA,
            InstanceDataStepRate: 0,
        },
        D3D11_INPUT_ELEMENT_DESC {
            SemanticName: s!("TEXCOORD"),
            SemanticIndex: 0,
            Format: DXGI_FORMAT_R32G32_FLOAT,
            InputSlot: 0,
            AlignedByteOffset: 16,
            InputSlotClass: D3D11_INPUT_PER_VERTEX_DATA,
            InstanceDataStepRate: 0,
        },
    ];
    let mut layout: Option<ID3D11InputLayout> = None;
    device
        .CreateInputLayout(&input_elems, vs_slice, Some(&mut layout))
        .ok()?;
    let layout = layout?;

    let mut blend_desc = D3D11_BLEND_DESC::default();
    blend_desc.RenderTarget[0] = D3D11_RENDER_TARGET_BLEND_DESC {
        BlendEnable: true.into(),
        SrcBlend: D3D11_BLEND_ONE,
        DestBlend: D3D11_BLEND_INV_SRC_ALPHA,
        BlendOp: D3D11_BLEND_OP_ADD,
        SrcBlendAlpha: D3D11_BLEND_ONE,
        DestBlendAlpha: D3D11_BLEND_INV_SRC_ALPHA,
        BlendOpAlpha: D3D11_BLEND_OP_ADD,
        RenderTargetWriteMask: D3D11_COLOR_WRITE_ENABLE_ALL.0 as u8,
    };
    let mut blend: Option<ID3D11BlendState> = None;
    device.CreateBlendState(&blend_desc, Some(&mut blend)).ok()?;
    let blend = blend?;

    let raster_desc = D3D11_RASTERIZER_DESC {
        FillMode: D3D11_FILL_SOLID,
        CullMode: D3D11_CULL_NONE,
        DepthClipEnable: false.into(),
        ..Default::default()
    };
    let mut raster: Option<ID3D11RasterizerState> = None;
    device
        .CreateRasterizerState(&raster_desc, Some(&mut raster))
        .ok()?;
    let raster = raster?;

    let samp_desc = D3D11_SAMPLER_DESC {
        Filter: D3D11_FILTER_MIN_MAG_MIP_LINEAR,
        AddressU: D3D11_TEXTURE_ADDRESS_CLAMP,
        AddressV: D3D11_TEXTURE_ADDRESS_CLAMP,
        AddressW: D3D11_TEXTURE_ADDRESS_CLAMP,
        ComparisonFunc: D3D11_COMPARISON_NEVER,
        MaxLOD: f32::MAX,
        ..Default::default()
    };
    let mut sampler: Option<ID3D11SamplerState> = None;
    device
        .CreateSamplerState(&samp_desc, Some(&mut sampler))
        .ok()?;
    let sampler = sampler?;

    let cb_desc = D3D11_BUFFER_DESC {
        ByteWidth: size_of::<CardConstants>() as u32,
        Usage: D3D11_USAGE_DYNAMIC,
        BindFlags: D3D11_BIND_CONSTANT_BUFFER.0 as u32,
        CPUAccessFlags: D3D11_CPU_ACCESS_WRITE.0 as u32,
        ..Default::default()
    };
    let mut cbuffer: Option<ID3D11Buffer> = None;
    device
        .CreateBuffer(&cb_desc, None, Some(&mut cbuffer))
        .ok()?;
    let cbuffer = cbuffer?;

    let genie_vert_count = (GENIE_COLS + 1) * (GENIE_ROWS + 1);
    let genie_vb_desc = D3D11_BUFFER_DESC {
        ByteWidth: (genie_vert_count * size_of::<Vertex>()) as u32,
        Usage: D3D11_USAGE_DYNAMIC,
        BindFlags: D3D11_BIND_VERTEX_BUFFER.0 as u32,
        CPUAccessFlags: D3D11_CPU_ACCESS_WRITE.0 as u32,
        ..Default::default()
    };
    let mut genie_vb: Option<ID3D11Buffer> = None;
    device
        .CreateBuffer(&genie_vb_desc, None, Some(&mut genie_vb))
        .ok()?;
    let genie_vb = genie_vb?;

    let genie_indices = build_genie_indices();
    let genie_ib_desc = D3D11_BUFFER_DESC {
        ByteWidth: (genie_indices.len() * size_of::<u32>()) as u32,
        Usage: D3D11_USAGE_IMMUTABLE,
        BindFlags: D3D11_BIND_INDEX_BUFFER.0 as u32,
        ..Default::default()
    };
    let genie_ib_init = D3D11_SUBRESOURCE_DATA {
        pSysMem: genie_indices.as_ptr().cast::<c_void>(),
        ..Default::default()
    };
    let mut genie_ib: Option<ID3D11Buffer> = None;
    device
        .CreateBuffer(&genie_ib_desc, Some(&genie_ib_init), Some(&mut genie_ib))
        .ok()?;
    let genie_ib = genie_ib?;

    let quad_vb_desc = D3D11_BUFFER_DESC {
        ByteWidth: (4 * size_of::<Vertex>()) as u32,
        Usage: D3D11_USAGE_DYNAMIC,
        BindFlags: D3D11_BIND_VERTEX_BUFFER.0 as u32,
        CPUAccessFlags: D3D11_CPU_ACCESS_WRITE.0 as u32,
        ..Default::default()
    };
    let mut quad_vb: Option<ID3D11Buffer> = None;
    device
        .CreateBuffer(&quad_vb_desc, None, Some(&mut quad_vb))
        .ok()?;
    let quad_vb = quad_vb?;

    let quad_indices: [u32; 6] = [0, 1, 2, 1, 3, 2];
    let quad_ib_desc = D3D11_BUFFER_DESC {
        ByteWidth: (6 * size_of::<u32>()) as u32,
        Usage: D3D11_USAGE_IMMUTABLE,
        BindFlags: D3D11_BIND_INDEX_BUFFER.0 as u32,
        ..Default::default()
    };
    let quad_ib_init = D3D11_SUBRESOURCE_DATA {
        pSysMem: quad_indices.as_ptr().cast::<c_void>(),
        ..Default::default()
    };
    let mut quad_ib: Option<ID3D11Buffer> = None;
    device
        .CreateBuffer(&quad_ib_desc, Some(&quad_ib_init), Some(&mut quad_ib))
        .ok()?;
    let quad_ib = quad_ib?;

    Some(GpuState {
        hwnd,
        vx,
        vy,
        vw,
        vh,
        device,
        ctx,
        swapchain,
        rtv,
        _dcomp: dcomp,
        _target: target,
        _visual: visual,
        vs,
        ps,
        layout,
        blend,
        raster,
        sampler,
        cbuffer,
        genie_vb,
        genie_ib,
        genie_index_count: genie_indices.len() as u32,
        quad_vb,
        quad_ib,
    })
}

unsafe fn resize_if_needed(gpu: &mut GpuState) {
    if !DISPLAY_CHANGED.swap(false, Ordering::SeqCst) {
        return;
    }
    let vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
    let vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
    let vw = GetSystemMetrics(SM_CXVIRTUALSCREEN).max(1);
    let vh = GetSystemMetrics(SM_CYVIRTUALSCREEN).max(1);
    if vx == gpu.vx && vy == gpu.vy && vw == gpu.vw && vh == gpu.vh {
        return;
    }
    gpu.vx = vx;
    gpu.vy = vy;
    gpu.vw = vw;
    gpu.vh = vh;
    let empty: [Option<ID3D11RenderTargetView>; 1] = [None];
    gpu.ctx.OMSetRenderTargets(Some(&empty), None);
    gpu.rtv = None;
    if gpu
        .swapchain
        .ResizeBuffers(2, vw as u32, vh as u32, DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_SWAP_CHAIN_FLAG(0))
        .is_ok()
    {
        if let Ok(backbuf) = gpu.swapchain.GetBuffer::<ID3D11Texture2D>(0) {
            let mut rtv: Option<ID3D11RenderTargetView> = None;
            if gpu
                .device
                .CreateRenderTargetView(&backbuf, None, Some(&mut rtv))
                .is_ok()
            {
                gpu.rtv = rtv;
            }
        }
    }
}

unsafe fn create_srv_from_frame(
    device: &ID3D11Device,
    frame: &CachedFrame,
) -> Option<ID3D11ShaderResourceView> {
    let tex_desc = D3D11_TEXTURE2D_DESC {
        Width: frame.width,
        Height: frame.height,
        MipLevels: 1,
        ArraySize: 1,
        Format: DXGI_FORMAT_B8G8R8A8_UNORM,
        SampleDesc: DXGI_SAMPLE_DESC {
            Count: 1,
            Quality: 0,
        },
        Usage: D3D11_USAGE_IMMUTABLE,
        BindFlags: D3D11_BIND_SHADER_RESOURCE.0 as u32,
        ..Default::default()
    };
    let init = D3D11_SUBRESOURCE_DATA {
        pSysMem: frame.bgra.as_ptr().cast::<c_void>(),
        SysMemPitch: frame.width * 4,
        ..Default::default()
    };
    let mut tex: Option<ID3D11Texture2D> = None;
    device
        .CreateTexture2D(&tex_desc, Some(&init), Some(&mut tex))
        .ok()?;
    let tex = tex?;

    let srv_desc = D3D11_SHADER_RESOURCE_VIEW_DESC {
        Format: DXGI_FORMAT_B8G8R8A8_UNORM,
        ViewDimension: D3D11_SRV_DIMENSION_TEXTURE2D,
        Anonymous: windows::Win32::Graphics::Direct3D11::D3D11_SHADER_RESOURCE_VIEW_DESC_0 {
            Texture2D: windows::Win32::Graphics::Direct3D11::D3D11_TEX2D_SRV {
                MostDetailedMip: 0,
                MipLevels: 1,
            },
        },
    };
    let mut srv: Option<ID3D11ShaderResourceView> = None;
    device
        .CreateShaderResourceView(&tex, Some(&srv_desc), Some(&mut srv))
        .ok()?;
    srv
}

unsafe fn update_dynamic_buffer<T: Copy>(
    ctx: &ID3D11DeviceContext,
    buf: &ID3D11Buffer,
    data: &[T],
) {
    let mut mapped = D3D11_MAPPED_SUBRESOURCE::default();
    if ctx
        .Map(buf, 0, D3D11_MAP_WRITE_DISCARD, 0, Some(&mut mapped))
        .is_ok()
    {
        copy_nonoverlapping(data.as_ptr(), mapped.pData.cast::<T>(), data.len());
        ctx.Unmap(buf, 0);
    }
}

fn pump_messages() {
    unsafe {
        let mut msg = MSG::default();
        while PeekMessageW(&mut msg, None, 0, 0, PM_REMOVE).as_bool() {
            let _ = TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }
}

fn run_render_thread(
    wake_event: HANDLE,
    shutdown: std::sync::Arc<AtomicBool>,
    init_tx: std::sync::mpsc::Sender<bool>,
) {
    unsafe {
        let _ = CoInitializeEx(None, COINIT_MULTITHREADED);
        let Some(mut gpu) = create_gpu_state() else {
            let _ = init_tx.send(false);
            CoUninitialize();
            return;
        };
        let _ = init_tx.send(true);

        let mut active: Vec<ActiveAnim> = Vec::new();
        let mut live_drag: Option<LiveDrag> = None;
        let mut verts: Vec<Vertex> = Vec::with_capacity((GENIE_COLS + 1) * (GENIE_ROWS + 1));
        let mut overlay_visible = false;

        while !shutdown.load(Ordering::SeqCst) {
            pump_messages();

            // Drain queued animations
            if let Ok(mut q) = queue().lock() {
                let now_enqueue = Instant::now();
                while let Some(req) = q.pop_front() {
                    if let Some(srv) = create_srv_from_frame(&gpu.device, &req.frame) {
                        let start = now_enqueue + std::time::Duration::from_millis(req.delay_ms as u64);
                        active.push(ActiveAnim {
                            req,
                            started_at: start,
                            reveal_sent: false,
                            srv,
                        });
                    } else {
                        emit_event(req.callback_id, EVENT_REVEAL);
                        emit_event(req.callback_id, EVENT_COMPLETE);
                    }
                }
            }

            // Drain live drag commands
            if let Ok(mut dq) = drag_queue().lock() {
                while let Some(cmd) = dq.pop_front() {
                    match cmd {
                        DragCommand::Begin { frame, rect, tilt_deg } => {
                            if let Some(srv) = create_srv_from_frame(&gpu.device, &frame) {
                                live_drag = Some(LiveDrag {
                                    srv,
                                    rect,
                                    tilt_deg,
                                    opacity: 1.0,
                                });
                            }
                        }
                        DragCommand::Update { rect, tilt_deg, opacity } => {
                            if let Some(d) = live_drag.as_mut() {
                                d.rect = rect;
                                d.tilt_deg = tilt_deg;
                                d.opacity = opacity;
                            }
                        }
                        DragCommand::End => {
                            live_drag = None;
                        }
                    }
                }
            }

            if active.is_empty() && live_drag.is_none() {
                if overlay_visible {
                    if let Some(rtv) = gpu.rtv.as_ref() {
                        let clear = [0.0_f32, 0.0, 0.0, 0.0];
                        gpu.ctx.ClearRenderTargetView(rtv, &clear);
                    }
                    let _ = gpu.swapchain.Present(0, DXGI_PRESENT(0));
                    let _ = ShowWindow(gpu.hwnd, SW_HIDE);
                    overlay_visible = false;
                }
                let _ = ResetEvent(wake_event);
                // Re-check queues before sleeping so we never miss a signal
                let has_more = queue().lock().map(|q| !q.is_empty()).unwrap_or(false)
                    || drag_queue().lock().map(|q| !q.is_empty()).unwrap_or(false);
                if !has_more && !shutdown.load(Ordering::SeqCst) {
                    let handles = [wake_event];
                    let res = MsgWaitForMultipleObjects(Some(&handles), false, INFINITE, QS_ALLINPUT);
                    if res == WAIT_OBJECT_0 {
                        let _ = ResetEvent(wake_event);
                    }
                }
                continue;
            }

            resize_if_needed(&mut gpu);

            if !overlay_visible {
                let _ = SetWindowPos(
                    gpu.hwnd,
                    HWND_TOPMOST,
                    gpu.vx,
                    gpu.vy,
                    gpu.vw,
                    gpu.vh,
                    SWP_NOACTIVATE | SWP_SHOWWINDOW,
                );
                overlay_visible = true;
            }

            active.sort_by_key(|a| a.req.z_order);

            let vp = D3D11_VIEWPORT {
                TopLeftX: 0.0,
                TopLeftY: 0.0,
                Width: gpu.vw as f32,
                Height: gpu.vh as f32,
                MinDepth: 0.0,
                MaxDepth: 1.0,
            };
            let Some(rtv) = gpu.rtv.as_ref() else {
                continue;
            };
            let clear = [0.0_f32, 0.0, 0.0, 0.0];
            gpu.ctx.ClearRenderTargetView(rtv, &clear);
            let rtvs = [Some(rtv.clone())];
            gpu.ctx.OMSetRenderTargets(Some(&rtvs), None);
            gpu.ctx.OMSetBlendState(&gpu.blend, None, 0xffffffff);
            gpu.ctx.RSSetState(&gpu.raster);
            gpu.ctx.RSSetViewports(Some(&[vp]));
            gpu.ctx.IASetInputLayout(&gpu.layout);
            gpu.ctx.IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            gpu.ctx.VSSetShader(&gpu.vs, None);
            gpu.ctx.PSSetShader(&gpu.ps, None);
            let samps = [Some(gpu.sampler.clone())];
            gpu.ctx.PSSetSamplers(0, Some(&samps));
            let cbs = [Some(gpu.cbuffer.clone())];
            gpu.ctx.PSSetConstantBuffers(0, Some(&cbs));

            let now = Instant::now();
            let mut completed_ids = Vec::new();

            for anim in active.iter_mut() {
                let elapsed_ms = if now < anim.started_at {
                    0.0
                } else {
                    now.duration_since(anim.started_at).as_secs_f32() * 1000.0
                };
                let dur = (anim.req.duration_ms.max(1)) as f32;
                let raw_t = (elapsed_ms / dur).clamp(0.0, 1.0);

                match &anim.req.kind {
                    AnimKind::Genie {
                        from,
                        target_x,
                        target_y,
                        target_w,
                        reverse,
                    } => {
                        if *reverse && !anim.reveal_sent && raw_t >= 0.86 {
                            anim.reveal_sent = true;
                            emit_event(anim.req.callback_id, EVENT_REVEAL);
                        }
                        let (opacity, cw, ch) = build_genie_vertices(
                            *from,
                            *target_x,
                            *target_y,
                            *target_w,
                            gpu.vx as f32,
                            gpu.vy as f32,
                            gpu.vw as f32,
                            gpu.vh as f32,
                            raw_t,
                            *reverse,
                            &mut verts,
                        );
                        update_dynamic_buffer(&gpu.ctx, &gpu.genie_vb, &verts);
                        let cb_data = CardConstants {
                            card_size: [cw, ch],
                            corner_radius: 10.0,
                            opacity,
                            draw_shadow: 0.0,
                            shadow_pad: 0.0,
                            _pad: [0.0, 0.0],
                        };
                        update_dynamic_buffer(&gpu.ctx, &gpu.cbuffer, &[cb_data]);

                        let stride = size_of::<Vertex>() as u32;
                        let offset = 0_u32;
                        let vbs = [Some(gpu.genie_vb.clone())];
                        gpu.ctx.IASetVertexBuffers(0, 1, Some(vbs.as_ptr()), Some(&stride), Some(&offset));
                        gpu.ctx.IASetIndexBuffer(&gpu.genie_ib, DXGI_FORMAT_R32_UINT, 0);
                        let srvs = [Some(anim.srv.clone())];
                        gpu.ctx.PSSetShaderResources(0, Some(&srvs));
                        gpu.ctx.DrawIndexed(gpu.genie_index_count, 0, 0);
                    }
                    AnimKind::StageCard {
                        from,
                        to,
                        from_tilt_deg,
                        to_tilt_deg,
                        z_peak,
                        easing_kind,
                        fade_on_reveal,
                    } => {
                        if *fade_on_reveal && !anim.reveal_sent && raw_t >= 0.84 {
                            anim.reveal_sent = true;
                            emit_event(anim.req.callback_id, EVENT_REVEAL);
                        }
                        let (opacity, cw, ch, shadow_pad) = build_stage_card_quad(
                            *from,
                            *to,
                            *from_tilt_deg,
                            *to_tilt_deg,
                            *z_peak,
                            *easing_kind,
                            *fade_on_reveal,
                            gpu.vx as f32,
                            gpu.vy as f32,
                            gpu.vw as f32,
                            gpu.vh as f32,
                            raw_t,
                            &mut verts,
                        );
                        update_dynamic_buffer(&gpu.ctx, &gpu.quad_vb, &verts);
                        let cb_data = CardConstants {
                            card_size: [cw, ch],
                            corner_radius: 10.0,
                            opacity,
                            draw_shadow: 1.0,
                            shadow_pad,
                            _pad: [0.0, 0.0],
                        };
                        update_dynamic_buffer(&gpu.ctx, &gpu.cbuffer, &[cb_data]);

                        let stride = size_of::<Vertex>() as u32;
                        let offset = 0_u32;
                        let vbs = [Some(gpu.quad_vb.clone())];
                        gpu.ctx.IASetVertexBuffers(0, 1, Some(vbs.as_ptr()), Some(&stride), Some(&offset));
                        gpu.ctx.IASetIndexBuffer(&gpu.quad_ib, DXGI_FORMAT_R32_UINT, 0);
                        let srvs = [Some(anim.srv.clone())];
                        gpu.ctx.PSSetShaderResources(0, Some(&srvs));
                        gpu.ctx.DrawIndexed(6, 0, 0);
                    }
                }

                if raw_t >= 1.0 {
                    if !anim.reveal_sent {
                        anim.reveal_sent = true;
                        emit_event(anim.req.callback_id, EVENT_REVEAL);
                    }
                    completed_ids.push(anim.req.callback_id);
                }
            }

            if let Some(d) = &live_drag {
                let (_, cw, ch, shadow_pad) = build_stage_card_quad(
                    d.rect,
                    d.rect,
                    d.tilt_deg,
                    d.tilt_deg,
                    0.04,
                    0,
                    false,
                    gpu.vx as f32,
                    gpu.vy as f32,
                    gpu.vw as f32,
                    gpu.vh as f32,
                    0.0,
                    &mut verts,
                );
                update_dynamic_buffer(&gpu.ctx, &gpu.quad_vb, &verts);
                let cb_data = CardConstants {
                    card_size: [cw, ch],
                    corner_radius: 12.0,
                    opacity: d.opacity.clamp(0.0, 1.0),
                    draw_shadow: 1.0,
                    shadow_pad,
                    _pad: [0.0, 0.0],
                };
                update_dynamic_buffer(&gpu.ctx, &gpu.cbuffer, &[cb_data]);

                let stride = size_of::<Vertex>() as u32;
                let offset = 0_u32;
                let vbs = [Some(gpu.quad_vb.clone())];
                gpu.ctx.IASetVertexBuffers(0, 1, Some(vbs.as_ptr()), Some(&stride), Some(&offset));
                gpu.ctx.IASetIndexBuffer(&gpu.quad_ib, DXGI_FORMAT_R32_UINT, 0);
                let srvs = [Some(d.srv.clone())];
                gpu.ctx.PSSetShaderResources(0, Some(&srvs));
                gpu.ctx.DrawIndexed(6, 0, 0);
            }

            let _ = gpu.swapchain.Present(1, DXGI_PRESENT(0));

            active.retain(|a| {
                if now < a.started_at {
                    return true;
                }
                let elapsed_ms = now.duration_since(a.started_at).as_secs_f32() * 1000.0;
                let dur = (a.req.duration_ms.max(1)) as f32;
                elapsed_ms < dur
            });

            for id in completed_ids {
                emit_event(id, EVENT_COMPLETE);
            }
        }

        let _ = DestroyWindow(gpu.hwnd);
        CoUninitialize();
    }
}
