use crate::models::{ScreenRect, SelectionSnapshot, MAX_SELECTION_CHARS};
use crate::win32::mouse_hook::{RawTriggerEvent, TriggerKind};
use chrono::Utc;
use std::time::Instant;
use uuid::Uuid;

#[derive(Debug)]
pub enum CaptureOutcome {
    Captured(SelectionSnapshot),
    Empty,
    Oversized(usize),
    Failed(String),
}

pub struct SelectionEngine {
    #[cfg(windows)]
    uia_worker: platform::UiaWorker,
}

impl SelectionEngine {
    pub fn new() -> Self {
        Self {
            #[cfg(windows)]
            uia_worker: platform::UiaWorker::spawn(),
        }
    }

    #[cfg(windows)]
    pub fn capture(&self, trigger: &RawTriggerEvent) -> CaptureOutcome {
        let started = Instant::now();

        // Stage 1: Fast zero-clipboard COM UI Automation (runs on persistent STA thread)
        let uia_res = self.uia_worker.read_selection(trigger.pid, trigger.mouse.x, trigger.mouse.y);
        let is_read_only = uia_res.is_read_only;

        if let Some(text) = uia_res.text {
            if !text.trim().is_empty() {
                return build_outcome(
                    text,
                    trigger,
                    uia_res.anchor_rect,
                    started.elapsed().as_millis() as u64,
                    "uia",
                    is_read_only,
                );
            }
        }

        // Stage 2: Universal high-speed sequence-number clipboard fallback (~10-35ms typical).
        // Many Electron/Chromium/custom-rendered apps expose stub TextPattern returning empty ranges;
        // because we poll GetClipboardSequenceNumber(), if nothing was selected the clipboard is
        // never modified or restored and we exit silently!
        let max_wait_ms = match trigger.kind {
            TriggerKind::HotKey => 420,
            TriggerKind::MouseDrag | TriggerKind::MouseDoubleClick => 220,
        };

        match platform::capture_via_clipboard(max_wait_ms) {
            Ok(Some(text)) => build_outcome(
                text,
                trigger,
                uia_res.anchor_rect,
                started.elapsed().as_millis() as u64,
                "clipboard",
                is_read_only,
            ),
            Ok(None) => CaptureOutcome::Empty,
            Err(e) => CaptureOutcome::Failed(e),
        }
    }

    #[cfg(not(windows))]
    pub fn capture(&self, _trigger: &RawTriggerEvent) -> CaptureOutcome {
        CaptureOutcome::Empty
    }

    #[cfg(windows)]
    pub fn inspect_read_only(&self, hwnd: isize, pid: u32) -> bool {
        self.uia_worker.inspect_read_only(hwnd, pid)
    }

    #[cfg(not(windows))]
    pub fn inspect_read_only(&self, _hwnd: isize, _pid: u32) -> bool {
        false
    }

    #[cfg(windows)]
    pub fn set_clipboard_text(&self, text: &str) -> Result<(), String> {
        platform::set_clipboard_unicode(text)
    }

    #[cfg(not(windows))]
    pub fn set_clipboard_text(&self, _text: &str) -> Result<(), String> {
        Ok(())
    }
}

fn build_outcome(
    text: String,
    trigger: &RawTriggerEvent,
    anchor_rect: Option<ScreenRect>,
    capture_ms: u64,
    method: &str,
    is_read_only: bool,
) -> CaptureOutcome {
    if text.trim().is_empty() {
        return CaptureOutcome::Empty;
    }
    let char_count = text.chars().count();
    if char_count > MAX_SELECTION_CHARS {
        return CaptureOutcome::Oversized(char_count);
    }

    CaptureOutcome::Captured(SelectionSnapshot {
        id: Uuid::new_v4().to_string(),
        text,
        source_hwnd: trigger.hwnd,
        source_process: trigger.process_name.clone(),
        source_pid: trigger.pid,
        source_tid: trigger.tid,
        mouse_x: trigger.mouse.x,
        mouse_y: trigger.mouse.y,
        anchor_rect,
        capture_ms,
        capture_method: method.to_string(),
        captured_at: Utc::now().to_rfc3339(),
        is_read_only,
    })
}

#[cfg(windows)]
pub(crate) mod platform {
    use super::ScreenRect;
    use crate::models::MAX_SELECTION_CHARS;
    use crossbeam_channel::{bounded, Sender};
    use std::ptr::copy_nonoverlapping;
    use std::thread;
    use std::time::{Duration, Instant};
    use windows::Win32::Foundation::{GlobalFree, HANDLE, HGLOBAL, HWND, POINT};
    use windows::Win32::System::Com::{
        CoCreateInstance, CoInitializeEx, CoUninitialize, CLSCTX_INPROC_SERVER,
        COINIT_APARTMENTTHREADED,
    };
    use windows::Win32::System::DataExchange::{
        CloseClipboard, EmptyClipboard, EnumClipboardFormats, GetClipboardData,
        GetClipboardSequenceNumber, OpenClipboard, SetClipboardData,
    };
    use windows::Win32::System::Memory::{
        GlobalAlloc, GlobalLock, GlobalSize, GlobalUnlock, GMEM_MOVEABLE,
    };
    use windows::Win32::System::Ole::{
        SafeArrayAccessData, SafeArrayDestroy, SafeArrayGetLBound, SafeArrayGetUBound,
        SafeArrayUnaccessData,
    };
    use windows::Win32::UI::Accessibility::{
        CUIAutomation, IUIAutomation, IUIAutomationElement, IUIAutomationTextPattern,
        IUIAutomationValuePattern, UIA_TextPatternId, UIA_ValuePatternId,
    };
    use windows::Win32::UI::Input::KeyboardAndMouse::{
        GetAsyncKeyState, SendInput, INPUT, INPUT_0, INPUT_KEYBOARD, KEYBDINPUT, KEYEVENTF_KEYUP,
        VIRTUAL_KEY, VK_CONTROL, VK_LMENU, VK_LSHIFT, VK_LWIN, VK_MENU, VK_RMENU, VK_RSHIFT,
        VK_RWIN, VK_SHIFT,
    };

    const CF_UNICODETEXT: u32 = 13;
    const CF_TEXT: u32 = 1;
    const CF_DIB: u32 = 8;
    const CF_HDROP: u32 = 15;
    const MAX_BACKUP_FORMAT_BYTES: usize = 16 * 1024 * 1024;

    pub struct UiaReadOutput {
        pub text: Option<String>,
        pub anchor_rect: Option<ScreenRect>,
        pub _supported_empty: bool,
        pub is_read_only: bool,
    }

    enum UiaRequest {
        ReadSelection {
            pid: u32,
            x: i32,
            y: i32,
            reply: Sender<UiaReadOutput>,
        },
        InspectReadOnly {
            hwnd: isize,
            pid: u32,
            reply: Sender<bool>,
        },
    }

    pub struct UiaWorker {
        tx: Sender<UiaRequest>,
    }

    impl UiaWorker {
        pub fn spawn() -> Self {
            let (tx, rx) = bounded::<UiaRequest>(16);
            let _ = thread::Builder::new()
                .name("zealtools-uia-sta".to_string())
                .spawn(move || unsafe {
                    let _ = CoInitializeEx(None, COINIT_APARTMENTTHREADED);
                    let uia: Option<IUIAutomation> =
                        CoCreateInstance(&CUIAutomation, None, CLSCTX_INPROC_SERVER).ok();

                    while let Ok(req) = rx.recv() {
                        match req {
                            UiaRequest::ReadSelection { pid, x, y, reply } => {
                                let out = match &uia {
                                    Some(u) => read_uia_selection(u, pid, x, y),
                                    None => UiaReadOutput {
                                        text: None,
                                        anchor_rect: None,
                                        _supported_empty: false,
                                        is_read_only: false,
                                    },
                                };
                                let _ = reply.send(out);
                            }
                            UiaRequest::InspectReadOnly { hwnd, pid, reply } => {
                                let ro = match &uia {
                                    Some(u) => check_read_only(u, hwnd, pid),
                                    None => false,
                                };
                                let _ = reply.send(ro);
                            }
                        }
                    }

                    CoUninitialize();
                });
            Self { tx }
        }

        pub fn read_selection(&self, pid: u32, x: i32, y: i32) -> UiaReadOutput {
            let (reply_tx, reply_rx) = bounded(1);
            if self
                .tx
                .send(UiaRequest::ReadSelection {
                    pid,
                    x,
                    y,
                    reply: reply_tx,
                })
                .is_err()
            {
                return UiaReadOutput {
                    text: None,
                    anchor_rect: None,
                    _supported_empty: false,
                    is_read_only: false,
                };
            }
            // Strict 45ms budget for UIA so a hung accessibility provider NEVER delays selection!
            reply_rx
                .recv_timeout(Duration::from_millis(45))
                .unwrap_or(UiaReadOutput {
                    text: None,
                    anchor_rect: None,
                    _supported_empty: false,
                    is_read_only: false,
                })
        }

        pub fn inspect_read_only(&self, hwnd: isize, pid: u32) -> bool {
            let (reply_tx, reply_rx) = bounded(1);
            if self
                .tx
                .send(UiaRequest::InspectReadOnly {
                    hwnd,
                    pid,
                    reply: reply_tx,
                })
                .is_err()
            {
                return false;
            }
            reply_rx
                .recv_timeout(Duration::from_millis(60))
                .unwrap_or(false)
        }
    }

    unsafe fn read_uia_selection(
        uia: &IUIAutomation,
        expected_pid: u32,
        x: i32,
        y: i32,
    ) -> UiaReadOutput {
        let mut candidates: Vec<IUIAutomationElement> = Vec::with_capacity(2);
        let mut is_read_only = false;

        if let Ok(focused) = uia.GetFocusedElement() {
            is_read_only = element_is_read_only(&focused);
            candidates.push(focused);
        }
        if let Ok(pointed) = uia.ElementFromPoint(POINT { x, y }) {
            candidates.push(pointed);
        }

        let walker = match uia.ControlViewWalker() {
            Ok(w) => w,
            Err(_) => {
                return UiaReadOutput {
                    text: None,
                    anchor_rect: None,
                    _supported_empty: false,
                    is_read_only,
                };
            }
        };

        let mut saw_supported_empty = false;

        for start in candidates {
            let mut current = Some(start);
            for _ in 0..8 {
                let Some(el) = current else { break };
                let Ok(pid) = el.CurrentProcessId() else {
                    break;
                };
                if pid as u32 != expected_pid {
                    break;
                }

                if let Ok(pattern) =
                    el.GetCurrentPatternAs::<IUIAutomationTextPattern>(UIA_TextPatternId)
                {
                    if let Ok(ranges) = pattern.GetSelection() {
                        let count = ranges.Length().unwrap_or(0);
                        if count == 0 {
                            saw_supported_empty = true;
                        } else {
                            let mut combined = String::new();
                            let mut anchor_rect: Option<ScreenRect> = None;
                            let mut remaining = (MAX_SELECTION_CHARS + 1) as i32;

                            for idx in 0..count {
                                if remaining <= 0 {
                                    break;
                                }
                                if let Ok(range) = ranges.GetElement(idx) {
                                    if let Ok(bstr) = range.GetText(remaining) {
                                        let part = bstr.to_string();
                                        if !part.is_empty() {
                                            if !combined.is_empty() {
                                                combined.push('\n');
                                                remaining -= 1;
                                            }
                                            remaining -= part.chars().count() as i32;
                                            combined.push_str(&part);
                                        }
                                    }
                                    if let Ok(sa) = range.GetBoundingRectangles() {
                                        if let Some(r) = last_rect_from_safearray(sa) {
                                            anchor_rect = Some(r);
                                        }
                                        let _ = SafeArrayDestroy(sa);
                                    }
                                }
                            }

                            if !combined.trim().is_empty() {
                                return UiaReadOutput {
                                    text: Some(combined),
                                    anchor_rect,
                                    _supported_empty: false,
                                    is_read_only,
                                };
                            }
                            saw_supported_empty = true;
                        }
                    }
                    break;
                }

                current = walker.GetParentElement(&el).ok();
            }
        }

        UiaReadOutput {
            text: None,
            anchor_rect: None,
            _supported_empty: saw_supported_empty,
            is_read_only,
        }
    }

    unsafe fn element_is_read_only(el: &IUIAutomationElement) -> bool {
        if let Ok(enabled) = el.CurrentIsEnabled() {
            if !enabled.as_bool() {
                return true;
            }
        }
        if let Ok(vp) = el.GetCurrentPatternAs::<IUIAutomationValuePattern>(UIA_ValuePatternId) {
            if let Ok(ro) = vp.CurrentIsReadOnly() {
                return ro.as_bool();
            }
        }
        false
    }

    unsafe fn check_read_only(uia: &IUIAutomation, _hwnd: isize, expected_pid: u32) -> bool {
        if let Ok(focused) = uia.GetFocusedElement() {
            if let Ok(pid) = focused.CurrentProcessId() {
                if pid as u32 == expected_pid {
                    return element_is_read_only(&focused);
                }
            }
        }
        false
    }

    unsafe fn last_rect_from_safearray(
        sa: *mut windows::Win32::System::Com::SAFEARRAY,
    ) -> Option<ScreenRect> {
        if sa.is_null() {
            return None;
        }
        let lb = SafeArrayGetLBound(sa, 1).ok()?;
        let ub = SafeArrayGetUBound(sa, 1).ok()?;
        let len = (ub - lb + 1) as usize;
        if len < 4 || len % 4 != 0 {
            return None;
        }
        let mut ptr: *mut std::ffi::c_void = std::ptr::null_mut();
        SafeArrayAccessData(sa, &mut ptr).ok()?;
        let floats = std::slice::from_raw_parts(ptr as *const f64, len);
        let base = len - 4;
        let rect = ScreenRect {
            x: floats[base].round() as i32,
            y: floats[base + 1].round() as i32,
            width: floats[base + 2].round() as i32,
            height: floats[base + 3].round() as i32,
        };
        let _ = SafeArrayUnaccessData(sa);
        if rect.width > 0 || rect.height > 0 {
            Some(rect)
        } else {
            None
        }
    }

    pub struct ClipboardBackup {
        entries: Vec<(u32, Vec<u8>)>,
    }

    impl ClipboardBackup {
        pub fn capture() -> Result<Self, String> {
            unsafe {
                let _lock = open_clipboard_retry(8)?;
                let mut entries = Vec::new();
                let mut fmt = EnumClipboardFormats(0);
                while fmt != 0 {
                    // Preserve common safe HGLOBAL-backed formats (text, HTML, RTF, DIB, FileDrop, registered formats)
                    let is_hglobal_safe = matches!(fmt, CF_UNICODETEXT | CF_TEXT | CF_DIB | CF_HDROP)
                        || fmt >= 0xC000;
                    if is_hglobal_safe {
                        if let Ok(handle) = GetClipboardData(fmt) {
                            let hglob = HGLOBAL(handle.0);
                            let size = GlobalSize(hglob);
                            if size > 0 && size <= MAX_BACKUP_FORMAT_BYTES {
                                let ptr = GlobalLock(hglob);
                                if !ptr.is_null() {
                                    let slice = std::slice::from_raw_parts(ptr as *const u8, size);
                                    entries.push((fmt, slice.to_vec()));
                                    let _ = GlobalUnlock(hglob);
                                }
                            }
                        }
                    }
                    fmt = EnumClipboardFormats(fmt);
                }
                Ok(Self { entries })
            }
        }

        pub fn restore(&self) -> Result<(), String> {
            unsafe {
                let _lock = open_clipboard_retry(12)?;
                EmptyClipboard().map_err(|e| format!("清空剪贴板失败: {e}"))?;
                for (fmt, bytes) in &self.entries {
                    if let Ok(hglob) = GlobalAlloc(GMEM_MOVEABLE, bytes.len()) {
                        let ptr = GlobalLock(hglob);
                        if !ptr.is_null() {
                            copy_nonoverlapping(bytes.as_ptr(), ptr as *mut u8, bytes.len());
                            let _ = GlobalUnlock(hglob);
                            if SetClipboardData(*fmt, HANDLE(hglob.0)).is_err() {
                                let _ = GlobalFree(hglob);
                            }
                        } else {
                            let _ = GlobalFree(hglob);
                        }
                    }
                }
                Ok(())
            }
        }
    }

    struct ClipboardGuard;

    impl Drop for ClipboardGuard {
        fn drop(&mut self) {
            unsafe {
                let _ = CloseClipboard();
            }
        }
    }

    unsafe fn open_clipboard_retry(attempts: usize) -> Result<ClipboardGuard, String> {
        for i in 0..attempts {
            if OpenClipboard(HWND::default()).is_ok() {
                return Ok(ClipboardGuard);
            }
            thread::sleep(Duration::from_millis(4 + (i as u64 * 2)));
        }
        Err("剪贴板暂时被其他应用占用".to_string())
    }

    pub fn get_clipboard_unicode() -> Result<Option<String>, String> {
        unsafe {
            let _lock = open_clipboard_retry(8)?;
            let Ok(handle) = GetClipboardData(CF_UNICODETEXT) else {
                return Ok(None);
            };
            let hglob = HGLOBAL(handle.0);
            let ptr = GlobalLock(hglob);
            if ptr.is_null() {
                return Ok(None);
            }
            let max_units = GlobalSize(hglob) / 2;
            let raw = std::slice::from_raw_parts(ptr as *const u16, max_units);
            let len = raw.iter().position(|&c| c == 0).unwrap_or(raw.len());
            let text = String::from_utf16_lossy(&raw[..len]);
            let _ = GlobalUnlock(hglob);
            Ok(Some(text))
        }
    }

    pub fn set_clipboard_unicode(text: &str) -> Result<(), String> {
        unsafe {
            let _lock = open_clipboard_retry(10)?;
            EmptyClipboard().map_err(|e| format!("清空剪贴板失败: {e}"))?;
            let units: Vec<u16> = text.encode_utf16().chain(Some(0)).collect();
            let byte_len = units.len() * 2;
            let hglob =
                GlobalAlloc(GMEM_MOVEABLE, byte_len).map_err(|e| format!("分配剪贴板内存失败: {e}"))?;
            let ptr = GlobalLock(hglob);
            if ptr.is_null() {
                let _ = GlobalFree(hglob);
                return Err("锁定剪贴板内存失败".to_string());
            }
            copy_nonoverlapping(units.as_ptr() as *const u8, ptr as *mut u8, byte_len);
            let _ = GlobalUnlock(hglob);
            if let Err(e) = SetClipboardData(CF_UNICODETEXT, HANDLE(hglob.0)) {
                let _ = GlobalFree(hglob);
                return Err(format!("写入剪贴板失败: {e}"));
            }
            Ok(())
        }
    }

    pub fn send_ctrl_key(vk_letter: u16) -> Result<(), String> {
        unsafe {
            let mut inputs: Vec<INPUT> = Vec::with_capacity(10);

            // Release any currently held Alt/Shift/Win modifiers to prevent accidental combos (e.g. Ctrl+Shift+C -> DevTools)
            for mod_vk in [
                VK_SHIFT, VK_LSHIFT, VK_RSHIFT, VK_MENU, VK_LMENU, VK_RMENU, VK_LWIN, VK_RWIN,
            ] {
                if (GetAsyncKeyState(mod_vk.0 as i32) as u16 & 0x8000) != 0 {
                    inputs.push(key_input(mod_vk, true));
                }
            }

            let ctrl_down_already = (GetAsyncKeyState(VK_CONTROL.0 as i32) as u16 & 0x8000) != 0;
            if !ctrl_down_already {
                inputs.push(key_input(VK_CONTROL, false));
            }
            inputs.push(key_input(VIRTUAL_KEY(vk_letter), false));
            inputs.push(key_input(VIRTUAL_KEY(vk_letter), true));
            if !ctrl_down_already {
                inputs.push(key_input(VK_CONTROL, true));
            }

            let sent = SendInput(&inputs, std::mem::size_of::<INPUT>() as i32);
            if sent == 0 {
                return Err("系统阻止了模拟按键（目标窗口可能处于管理员权限）".to_string());
            }
            Ok(())
        }
    }

    pub fn send_single_key(vk: u16) -> Result<(), String> {
        unsafe {
            let inputs = [
                key_input(VIRTUAL_KEY(vk), false),
                key_input(VIRTUAL_KEY(vk), true),
            ];
            let sent = SendInput(&inputs, std::mem::size_of::<INPUT>() as i32);
            if sent == 0 {
                return Err("系统阻止了模拟按键".to_string());
            }
            Ok(())
        }
    }

    fn key_input(vk: VIRTUAL_KEY, key_up: bool) -> INPUT {
        INPUT {
            r#type: INPUT_KEYBOARD,
            Anonymous: INPUT_0 {
                ki: KEYBDINPUT {
                    wVk: vk,
                    wScan: 0,
                    dwFlags: if key_up {
                        KEYEVENTF_KEYUP
                    } else {
                        Default::default()
                    },
                    time: 0,
                    dwExtraInfo: 0,
                },
            },
        }
    }

    pub fn capture_via_clipboard(max_wait_ms: u64) -> Result<Option<String>, String> {
        let backup = ClipboardBackup::capture().ok();
        let seq_before = unsafe { GetClipboardSequenceNumber() };

        send_ctrl_key(b'C' as u16)?;

        let started = Instant::now();
        let deadline = Duration::from_millis(max_wait_ms);
        let mut changed = false;

        // Ultra-responsive polling: 4ms intervals for first 140ms, then 10ms
        while started.elapsed() < deadline {
            let sleep_ms = if started.elapsed() < Duration::from_millis(140) {
                4
            } else {
                10
            };
            thread::sleep(Duration::from_millis(sleep_ms));
            let seq_now = unsafe { GetClipboardSequenceNumber() };
            if seq_now != seq_before {
                changed = true;
                break;
            }
        }

        if !changed {
            // Clipboard untouched -> zero restore needed!
            return Ok(None);
        }

        // Brief settle (2ms) for delayed-render formats to expose CF_UNICODETEXT
        let text = get_clipboard_unicode().ok().flatten();

        if let Some(snap) = backup {
            let _ = snap.restore();
        }

        Ok(text)
    }
}
