use crate::models::ScreenPoint;
use crossbeam_channel::Sender;
use std::sync::atomic::{AtomicBool, AtomicIsize, AtomicU32, Ordering};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum TriggerKind {
    MouseDrag,
    MouseDoubleClick,
    HotKey,
}

#[derive(Debug, Clone)]
pub struct RawTriggerEvent {
    pub kind: TriggerKind,
    pub hwnd: isize,
    pub pid: u32,
    pub tid: u32,
    pub process_name: String,
    pub mouse: ScreenPoint,
}

#[derive(Debug, Clone, Copy)]
pub enum HookSignal {
    MouseGesture { kind: TriggerKind, mouse: ScreenPoint },
    HotKeyPressed,
    DismissToolbar,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct ParsedHotKey {
    pub modifiers: u32,
    pub vk: u32,
}

pub fn parse_hotkey(spec: &str) -> Result<ParsedHotKey, String> {
    let mut modifiers: u32 = 0;
    let mut vk: Option<u32> = None;

    for raw in spec.split('+') {
        let token = raw.trim();
        if token.is_empty() {
            continue;
        }
        match token.to_ascii_uppercase().as_str() {
            "CTRL" | "CONTROL" => modifiers |= 0x0002,
            "ALT" => modifiers |= 0x0001,
            "SHIFT" => modifiers |= 0x0004,
            "WIN" | "SUPER" | "META" => modifiers |= 0x0008,
            other => {
                if vk.is_some() {
                    return Err("快捷键只能包含一个主键".to_string());
                }
                vk = Some(parse_vk(other)?);
            }
        }
    }

    if modifiers == 0 {
        return Err("全局快捷键至少需要一个修饰键（Ctrl / Alt / Shift / Win）".to_string());
    }
    let key = vk.ok_or_else(|| "快捷键缺少主键（例如 Q、T、Space）".to_string())?;
    Ok(ParsedHotKey { modifiers, vk: key })
}

fn parse_vk(token: &str) -> Result<u32, String> {
    if token.len() == 1 {
        let b = token.as_bytes()[0];
        if b.is_ascii_uppercase() || b.is_ascii_digit() {
            return Ok(b as u32);
        }
    }
    match token {
        "SPACE" => Ok(0x20),
        "TAB" => Ok(0x09),
        "ENTER" | "RETURN" => Ok(0x0D),
        "ESC" | "ESCAPE" => Ok(0x1B),
        "BACKSPACE" => Ok(0x08),
        "DELETE" | "DEL" => Ok(0x2E),
        "INSERT" | "INS" => Ok(0x2D),
        "HOME" => Ok(0x24),
        "END" => Ok(0x23),
        "PAGEUP" | "PGUP" => Ok(0x21),
        "PAGEDOWN" | "PGDN" => Ok(0x22),
        "UP" => Ok(0x26),
        "DOWN" => Ok(0x28),
        "LEFT" => Ok(0x25),
        "RIGHT" => Ok(0x27),
        "F1" => Ok(0x70),
        "F2" => Ok(0x71),
        "F3" => Ok(0x72),
        "F4" => Ok(0x73),
        "F5" => Ok(0x74),
        "F6" => Ok(0x75),
        "F7" => Ok(0x76),
        "F8" => Ok(0x77),
        "F9" => Ok(0x78),
        "F10" => Ok(0x79),
        "F11" => Ok(0x7A),
        "F12" => Ok(0x7B),
        ";" | "OEM_1" => Ok(0xBA),
        "/" | "OEM_2" => Ok(0xBF),
        "`" | "OEM_3" => Ok(0xC0),
        "[" | "OEM_4" => Ok(0xDB),
        "\\" | "OEM_5" => Ok(0xDC),
        "]" | "OEM_6" => Ok(0xDD),
        "'" | "OEM_7" => Ok(0xDE),
        "," | "OEM_COMMA" => Ok(0xBC),
        "." | "OEM_PERIOD" => Ok(0xBE),
        "-" | "OEM_MINUS" => Ok(0xBD),
        "=" | "OEM_PLUS" => Ok(0xBB),
        _ => Err(format!("不支持的快捷键主键: {token}")),
    }
}

pub struct InputHookHandle {
    thread_id: AtomicU32,
    toolbar_visible: AtomicBool,
    toolbar_hwnd: AtomicIsize,
    enabled: AtomicBool,
    auto_popup: AtomicBool,
}

impl InputHookHandle {
    pub fn set_toolbar_state(&self, visible: bool, hwnd: isize) {
        self.toolbar_hwnd.store(hwnd, Ordering::Relaxed);
        self.toolbar_visible.store(visible, Ordering::Release);
    }

    pub fn set_enabled(&self, enabled: bool, auto_popup: bool) {
        self.enabled.store(enabled, Ordering::Release);
        self.auto_popup.store(auto_popup, Ordering::Release);
    }

    #[cfg(windows)]
    pub fn update_hotkey(&self, hotkey: Option<ParsedHotKey>) -> Result<(), String> {
        platform::update_hotkey(self.thread_id.load(Ordering::Acquire), hotkey)
    }

    #[cfg(not(windows))]
    pub fn update_hotkey(&self, _hotkey: Option<ParsedHotKey>) -> Result<(), String> {
        Ok(())
    }

    #[cfg(windows)]
    pub fn shutdown(&self) {
        platform::shutdown(self.thread_id.load(Ordering::Acquire));
    }

    #[cfg(not(windows))]
    pub fn shutdown(&self) {}
}

#[cfg(windows)]
pub fn start_input_hook(
    tx: Sender<HookSignal>,
    enabled: bool,
    auto_popup: bool,
    initial_hotkey: Option<ParsedHotKey>,
) -> Result<std::sync::Arc<InputHookHandle>, String> {
    platform::start(tx, enabled, auto_popup, initial_hotkey)
}

#[cfg(not(windows))]
pub fn start_input_hook(
    _tx: Sender<HookSignal>,
    enabled: bool,
    auto_popup: bool,
    _initial_hotkey: Option<ParsedHotKey>,
) -> Result<std::sync::Arc<InputHookHandle>, String> {
    Ok(std::sync::Arc::new(InputHookHandle {
        thread_id: AtomicU32::new(0),
        toolbar_visible: AtomicBool::new(false),
        toolbar_hwnd: AtomicIsize::new(0),
        enabled: AtomicBool::new(enabled),
        auto_popup: AtomicBool::new(auto_popup),
    }))
}

/// Runs safely OFF the low-level hook callback (inside the capture worker thread)
/// so Windows NEVER times out or silently removes WH_MOUSE_LL!
#[cfg(windows)]
pub fn resolve_trigger_context(
    kind: TriggerKind,
    mouse_override: Option<ScreenPoint>,
) -> Option<RawTriggerEvent> {
    platform::resolve_trigger_context(kind, mouse_override)
}

#[cfg(not(windows))]
pub fn resolve_trigger_context(
    _kind: TriggerKind,
    _mouse_override: Option<ScreenPoint>,
) -> Option<RawTriggerEvent> {
    None
}

#[cfg(windows)]
mod platform {
    use super::*;
    use parking_lot::Mutex;
    use std::path::Path;
    use std::sync::{Arc, OnceLock};
    use windows::core::PWSTR;
    use windows::Win32::Foundation::{CloseHandle, HWND, LPARAM, LRESULT, POINT, RECT, WPARAM};
    use windows::Win32::System::Threading::{
        GetCurrentProcessId, GetCurrentThreadId, OpenProcess, QueryFullProcessImageNameW,
        PROCESS_NAME_FORMAT, PROCESS_QUERY_LIMITED_INFORMATION,
    };
    use windows::Win32::UI::Input::KeyboardAndMouse::{
        RegisterHotKey, UnregisterHotKey, HOT_KEY_MODIFIERS, MOD_NOREPEAT,
    };
    use windows::Win32::UI::WindowsAndMessaging::{
        CallNextHookEx, DispatchMessageW, GetAncestor, GetCursorPos, GetForegroundWindow,
        GetMessageW, GetWindowRect, GetWindowThreadProcessId, PostThreadMessageW,
        SendMessageTimeoutW, SetWindowsHookExW, TranslateMessage, UnhookWindowsHookEx,
        WindowFromPoint, GA_ROOT, HHOOK, HTBOTTOM, HTBOTTOMLEFT, HTBOTTOMRIGHT, HTCAPTION,
        HTCLOSE, HTHSCROLL, HTLEFT, HTMAXBUTTON, HTMINBUTTON, HTRIGHT, HTSYSMENU, HTTOP,
        HTTOPLEFT, HTTOPRIGHT, HTVSCROLL, KBDLLHOOKSTRUCT, MSG, MSLLHOOKSTRUCT, SMTO_ABORTIFHUNG,
        WH_KEYBOARD_LL, WH_MOUSE_LL, WM_HOTKEY, WM_KEYDOWN, WM_LBUTTONDOWN, WM_LBUTTONUP,
        WM_MBUTTONDOWN, WM_MOUSEMOVE, WM_NCHITTEST, WM_QUIT, WM_RBUTTONDOWN, WM_USER,
    };

    const HOTKEY_ID: i32 = 0x5A54;
    const WM_RECONFIG_HOTKEY: u32 = WM_USER + 101;
    const DRAG_THRESHOLD_PX: i32 = 4;
    const DOUBLE_CLICK_MS: u32 = 500;

    struct HookShared {
        tx: Sender<HookSignal>,
        handle: Arc<InputHookHandle>,
        gesture: Mutex<GestureState>,
        hotkey_reply: Mutex<Option<crossbeam_channel::Sender<Result<(), String>>>>,
        pending_hotkey: Mutex<Option<ParsedHotKey>>,
    }

    #[derive(Default)]
    struct GestureState {
        down_pt: Option<POINT>,
        dragged: bool,
        last_up_pt: Option<POINT>,
        last_up_time: u32,
    }

    static SHARED: OnceLock<Arc<HookShared>> = OnceLock::new();
    static MOUSE_HOOK: AtomicIsize = AtomicIsize::new(0);
    static KEY_HOOK: AtomicIsize = AtomicIsize::new(0);

    pub fn start(
        tx: Sender<HookSignal>,
        enabled: bool,
        auto_popup: bool,
        initial_hotkey: Option<ParsedHotKey>,
    ) -> Result<Arc<InputHookHandle>, String> {
        let handle = Arc::new(InputHookHandle {
            thread_id: AtomicU32::new(0),
            toolbar_visible: AtomicBool::new(false),
            toolbar_hwnd: AtomicIsize::new(0),
            enabled: AtomicBool::new(enabled),
            auto_popup: AtomicBool::new(auto_popup),
        });

        let shared = Arc::new(HookShared {
            tx,
            handle: Arc::clone(&handle),
            gesture: Mutex::new(GestureState::default()),
            hotkey_reply: Mutex::new(None),
            pending_hotkey: Mutex::new(initial_hotkey),
        });
        let _ = SHARED.set(Arc::clone(&shared));

        let (ready_tx, ready_rx) = crossbeam_channel::bounded::<Result<u32, String>>(1);

        std::thread::Builder::new()
            .name("zealtools-input-hook".to_string())
            .spawn(move || unsafe {
                let tid = GetCurrentThreadId();
                shared.handle.thread_id.store(tid, Ordering::Release);

                let mut msg = MSG::default();
                let _ = PostThreadMessageW(tid, WM_USER, WPARAM(0), LPARAM(0));

                let mhook = match SetWindowsHookExW(WH_MOUSE_LL, Some(mouse_proc), None, 0) {
                    Ok(h) => h,
                    Err(e) => {
                        let _ = ready_tx.send(Err(format!("安装鼠标钩子失败: {e}")));
                        return;
                    }
                };
                MOUSE_HOOK.store(mhook.0 as isize, Ordering::Release);

                let khook = SetWindowsHookExW(WH_KEYBOARD_LL, Some(keyboard_proc), None, 0).ok();
                if let Some(h) = khook {
                    KEY_HOOK.store(h.0 as isize, Ordering::Release);
                }

                if let Some(hk) = *shared.pending_hotkey.lock() {
                    if let Err(e) = register_hk(hk) {
                        tracing::warn!("Initial hotkey registration failed: {e}");
                    }
                }

                let _ = ready_tx.send(Ok(tid));

                while GetMessageW(&mut msg, None, 0, 0).as_bool() {
                    if msg.message == WM_HOTKEY && msg.wParam.0 as i32 == HOTKEY_ID {
                        if shared.handle.enabled.load(Ordering::Acquire) {
                            let _ = shared.tx.try_send(HookSignal::HotKeyPressed);
                        }
                    } else if msg.message == WM_RECONFIG_HOTKEY {
                        let _ = UnregisterHotKey(None, HOTKEY_ID);
                        let target = *shared.pending_hotkey.lock();
                        let res = match target {
                            Some(hk) => register_hk(hk),
                            None => Ok(()),
                        };
                        if let Some(reply) = shared.hotkey_reply.lock().take() {
                            let _ = reply.send(res);
                        }
                    } else {
                        let _ = TranslateMessage(&msg);
                        DispatchMessageW(&msg);
                    }
                }

                let _ = UnregisterHotKey(None, HOTKEY_ID);
                let _ = UnhookWindowsHookEx(mhook);
                if let Some(h) = khook {
                    let _ = UnhookWindowsHookEx(h);
                }
            })
            .map_err(|e| format!("无法启动输入钩子线程: {e}"))?;

        ready_rx
            .recv()
            .map_err(|_| "输入钩子线程初始化意外退出".to_string())??;

        Ok(handle)
    }

    pub fn update_hotkey(tid: u32, hotkey: Option<ParsedHotKey>) -> Result<(), String> {
        if tid == 0 {
            return Ok(());
        }
        let Some(shared) = SHARED.get() else {
            return Ok(());
        };
        let (tx, rx) = crossbeam_channel::bounded(1);
        *shared.pending_hotkey.lock() = hotkey;
        *shared.hotkey_reply.lock() = Some(tx);
        unsafe {
            let _ = PostThreadMessageW(tid, WM_RECONFIG_HOTKEY, WPARAM(0), LPARAM(0));
        }
        rx.recv_timeout(std::time::Duration::from_secs(2))
            .map_err(|_| "更新快捷键超时".to_string())?
    }

    pub fn shutdown(tid: u32) {
        if tid != 0 {
            unsafe {
                let _ = PostThreadMessageW(tid, WM_QUIT, WPARAM(0), LPARAM(0));
            }
        }
    }

    unsafe fn register_hk(hk: ParsedHotKey) -> Result<(), String> {
        RegisterHotKey(
            None,
            HOTKEY_ID,
            HOT_KEY_MODIFIERS(hk.modifiers) | MOD_NOREPEAT,
            hk.vk,
        )
        .map_err(|_| "快捷键已被其他程序占用，请更换组合键".to_string())
    }

    unsafe extern "system" fn keyboard_proc(
        ncode: i32,
        wparam: WPARAM,
        lparam: LPARAM,
    ) -> LRESULT {
        if ncode >= 0 && wparam.0 as u32 == WM_KEYDOWN {
            if let Some(shared) = SHARED.get() {
                if shared.handle.toolbar_visible.load(Ordering::Acquire) {
                    let kb = &*(lparam.0 as *const KBDLLHOOKSTRUCT);
                    if kb.vkCode == 0x1B {
                        let _ = shared.tx.try_send(HookSignal::DismissToolbar);
                    }
                }
            }
        }
        CallNextHookEx(
            HHOOK(KEY_HOOK.load(Ordering::Relaxed) as *mut _),
            ncode,
            wparam,
            lparam,
        )
    }

    /// Ultra-lightweight WH_MOUSE_LL callback: ZERO cross-process Win32 calls!
    /// Always finishes in < 1 microsecond so Windows never silently removes the hook.
    unsafe extern "system" fn mouse_proc(
        ncode: i32,
        wparam: WPARAM,
        lparam: LPARAM,
    ) -> LRESULT {
        if ncode >= 0 {
            if let Some(shared) = SHARED.get() {
                let msg = wparam.0 as u32;
                let data = &*(lparam.0 as *const MSLLHOOKSTRUCT);
                // Ignore injected synthetic events
                if (data.flags & 0x00000001) == 0 {
                    handle_mouse_fast(shared, msg, data);
                }
            }
        }
        CallNextHookEx(
            HHOOK(MOUSE_HOOK.load(Ordering::Relaxed) as *mut _),
            ncode,
            wparam,
            lparam,
        )
    }

    unsafe fn handle_mouse_fast(shared: &Arc<HookShared>, msg: u32, data: &MSLLHOOKSTRUCT) {
        let pt = data.pt;
        let toolbar_visible = shared.handle.toolbar_visible.load(Ordering::Acquire);

        if toolbar_visible
            && matches!(msg, WM_LBUTTONDOWN | WM_RBUTTONDOWN | WM_MBUTTONDOWN)
        {
            if !is_point_inside_toolbar(shared.handle.toolbar_hwnd.load(Ordering::Relaxed), pt) {
                let _ = shared.tx.try_send(HookSignal::DismissToolbar);
            } else {
                let mut g = shared.gesture.lock();
                g.down_pt = None;
                g.dragged = false;
                return;
            }
        }

        if !shared.handle.enabled.load(Ordering::Acquire)
            || !shared.handle.auto_popup.load(Ordering::Acquire)
        {
            return;
        }

        match msg {
            WM_LBUTTONDOWN => {
                let mut g = shared.gesture.lock();
                g.down_pt = Some(pt);
                g.dragged = false;
            }
            WM_MOUSEMOVE => {
                let mut g = shared.gesture.lock();
                if let Some(down) = g.down_pt {
                    if !g.dragged && is_drag(down, pt) {
                        g.dragged = true;
                    }
                }
            }
            WM_LBUTTONUP => {
                let trigger_kind = {
                    let mut g = shared.gesture.lock();
                    let dragged = g.dragged
                        || g.down_pt.map(|d| is_drag(d, pt)).unwrap_or(false);
                    let double_clicked = g
                        .last_up_pt
                        .map(|prev| {
                            data.time.wrapping_sub(g.last_up_time) <= DOUBLE_CLICK_MS
                                && !is_drag(prev, pt)
                        })
                        .unwrap_or(false);

                    g.down_pt = None;
                    g.dragged = false;
                    g.last_up_pt = Some(pt);
                    g.last_up_time = data.time;

                    if dragged {
                        Some(TriggerKind::MouseDrag)
                    } else if double_clicked {
                        Some(TriggerKind::MouseDoubleClick)
                    } else {
                        None
                    }
                };

                if let Some(kind) = trigger_kind {
                    let _ = shared.tx.try_send(HookSignal::MouseGesture {
                        kind,
                        mouse: ScreenPoint { x: pt.x, y: pt.y },
                    });
                }
            }
            _ => {}
        }
    }

    pub fn resolve_trigger_context(
        kind: TriggerKind,
        mouse_override: Option<ScreenPoint>,
    ) -> Option<RawTriggerEvent> {
        unsafe {
            let self_pid = GetCurrentProcessId();
            let hwnd = GetForegroundWindow();
            if hwnd.0.is_null() {
                return None;
            }
            let mut pid: u32 = 0;
            let tid = GetWindowThreadProcessId(hwnd, Some(&mut pid));
            if pid == 0 || pid == self_pid {
                return None;
            }

            let mouse = match mouse_override {
                Some(m) => m,
                None => {
                    let mut pt = POINT::default();
                    let _ = GetCursorPos(&mut pt);
                    ScreenPoint { x: pt.x, y: pt.y }
                }
            };

            if kind != TriggerKind::HotKey {
                let pt = POINT {
                    x: mouse.x,
                    y: mouse.y,
                };
                if is_non_client_drag(pt) {
                    return None;
                }
            }

            let process_name = query_process_name(pid).unwrap_or_default();
            Some(RawTriggerEvent {
                kind,
                hwnd: hwnd.0 as isize,
                pid,
                tid,
                process_name,
                mouse,
            })
        }
    }

    unsafe fn is_point_inside_toolbar(toolbar_hwnd: isize, pt: POINT) -> bool {
        if toolbar_hwnd == 0 {
            return false;
        }
        let mut rect = RECT::default();
        if GetWindowRect(HWND(toolbar_hwnd as *mut _), &mut rect).is_ok() {
            pt.x >= rect.left && pt.x <= rect.right && pt.y >= rect.top && pt.y <= rect.bottom
        } else {
            false
        }
    }

    unsafe fn is_non_client_drag(pt: POINT) -> bool {
        let target = WindowFromPoint(pt);
        if target.0.is_null() {
            return false;
        }
        let root = GetAncestor(target, GA_ROOT);
        let check_hwnd = if root.0.is_null() { target } else { root };
        let lparam = LPARAM((((pt.y as u16 as usize) << 16) | (pt.x as u16 as usize)) as isize);
        let mut hit: usize = 0;
        let ok = SendMessageTimeoutW(
            check_hwnd,
            WM_NCHITTEST,
            WPARAM(0),
            lparam,
            SMTO_ABORTIFHUNG,
            20,
            Some(&mut hit),
        );
        if ok.0 == 0 {
            return false;
        }
        let code = hit as i32;
        matches!(
            code as u32,
            HTCAPTION
                | HTSYSMENU
                | HTMINBUTTON
                | HTMAXBUTTON
                | HTCLOSE
                | HTLEFT
                | HTRIGHT
                | HTTOP
                | HTBOTTOM
                | HTTOPLEFT
                | HTTOPRIGHT
                | HTBOTTOMLEFT
                | HTBOTTOMRIGHT
                | HTVSCROLL
                | HTHSCROLL
        )
    }

    fn is_drag(start: POINT, end: POINT) -> bool {
        (end.x - start.x).abs() >= DRAG_THRESHOLD_PX
            || (end.y - start.y).abs() >= DRAG_THRESHOLD_PX
    }

    pub fn query_process_name(pid: u32) -> Option<String> {
        unsafe {
            let handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid).ok()?;
            let mut buf = vec![0u16; 512];
            let mut len = buf.len() as u32;
            let res = QueryFullProcessImageNameW(
                handle,
                PROCESS_NAME_FORMAT(0),
                PWSTR(buf.as_mut_ptr()),
                &mut len,
            );
            let _ = CloseHandle(handle);
            res.ok()?;
            let full = String::from_utf16_lossy(&buf[..len as usize]);
            Path::new(&full)
                .file_stem()
                .and_then(|s| s.to_str())
                .map(|s| s.to_string())
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_valid_and_invalid_hotkeys() {
        let hk = parse_hotkey("Ctrl+Alt+Q").unwrap();
        assert_eq!(hk.modifiers, 0x0003);
        assert_eq!(hk.vk, b'Q' as u32);
        assert!(parse_hotkey("Q").is_err());
        assert!(parse_hotkey("Ctrl+Alt+").is_err());
    }
}
