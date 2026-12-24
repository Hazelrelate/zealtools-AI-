use crate::models::{SelectionSnapshot, WritebackOutcome};
use crate::win32::selection::{CaptureOutcome, SelectionEngine};

pub fn apply_writeback(
    engine: &SelectionEngine,
    original: &SelectionSnapshot,
    replacement: &str,
    insert_after: bool,
) -> WritebackOutcome {
    #[cfg(not(windows))]
    {
        let _ = (engine, original, replacement, insert_after);
        WritebackOutcome {
            succeeded: false,
            copied_as_fallback: true,
            message: "非 Windows 环境已降级为复制结果".to_string(),
        }
    }

    #[cfg(windows)]
    {
        platform::apply_writeback_win(engine, original, replacement, insert_after)
    }
}

#[cfg(windows)]
mod platform {
    use super::*;
    use crate::models::ScreenPoint;
    use crate::win32::mouse_hook::{RawTriggerEvent, TriggerKind};
    use crate::win32::selection::platform::{
        send_ctrl_key, send_single_key, set_clipboard_unicode, ClipboardBackup,
    };
    use std::thread;
    use std::time::Duration;
    use windows::Win32::Foundation::HWND;
    use windows::Win32::System::Threading::{AttachThreadInput, GetCurrentThreadId};
    use windows::Win32::UI::WindowsAndMessaging::{
        GetForegroundWindow, GetWindowThreadProcessId, IsIconic, IsWindow, SetForegroundWindow,
        ShowWindow, SW_RESTORE,
    };

    const VK_RIGHT: u16 = 0x27;

    pub fn apply_writeback_win(
        engine: &SelectionEngine,
        original: &SelectionSnapshot,
        replacement: &str,
        insert_after: bool,
    ) -> WritebackOutcome {
        if original.source_hwnd == 0 {
            return fallback_copy(replacement, "无有效来源窗口，已将结果复制到剪贴板");
        }

        let hwnd = HWND(original.source_hwnd as *mut _);
        unsafe {
            if !IsWindow(hwnd).as_bool() {
                return fallback_copy(replacement, "来源窗口已关闭，已将结果复制到剪贴板");
            }
            let mut pid = 0u32;
            let _ = GetWindowThreadProcessId(hwnd, Some(&mut pid));
            if pid != original.source_pid {
                return fallback_copy(replacement, "来源进程已变更，已安全降级为复制结果");
            }
        }

        if !activate_window(hwnd) {
            return fallback_copy(replacement, "无法重新激活来源窗口，已将结果复制到剪贴板");
        }

        if original.is_read_only || engine.inspect_read_only(original.source_hwnd, original.source_pid)
        {
            return fallback_copy(replacement, "来源控件为只读，已将结果复制到剪贴板");
        }

        // Re-verify selection matches original text before pasting
        let verify_trigger = RawTriggerEvent {
            kind: TriggerKind::HotKey,
            hwnd: original.source_hwnd,
            pid: original.source_pid,
            tid: original.source_tid,
            process_name: original.source_process.clone(),
            mouse: ScreenPoint {
                x: original.mouse_x,
                y: original.mouse_y,
            },
        };

        match engine.capture(&verify_trigger) {
            CaptureOutcome::Captured(current) if current.text == original.text => {}
            _ => {
                return fallback_copy(
                    replacement,
                    "原选区已变化或丢失，为防止误粘贴已安全降级为复制结果",
                );
            }
        }

        let backup = ClipboardBackup::capture().ok();
        if set_clipboard_unicode(replacement).is_err() {
            if let Some(b) = backup {
                let _ = b.restore();
            }
            return fallback_copy(replacement, "写入剪贴板失败，请手动复制");
        }

        if insert_after {
            let _ = send_single_key(VK_RIGHT);
            thread::sleep(Duration::from_millis(20));
        }

        if let Err(err) = send_ctrl_key(b'V' as u16) {
            if let Some(b) = backup {
                let _ = b.restore();
            }
            return fallback_copy(replacement, &format!("{err}，已降级复制到剪贴板"));
        }

        // Wait for target app to consume paste before restoring previous clipboard
        thread::sleep(Duration::from_millis(110));
        if let Some(b) = backup {
            let _ = b.restore();
        }

        WritebackOutcome {
            succeeded: true,
            copied_as_fallback: false,
            message: if insert_after {
                "已安全插入到原选区后方".to_string()
            } else {
                "已安全替换原选区".to_string()
            },
        }
    }

    fn activate_window(hwnd: HWND) -> bool {
        unsafe {
            if IsIconic(hwnd).as_bool() {
                let _ = ShowWindow(hwnd, SW_RESTORE);
            }
            let fg = GetForegroundWindow();
            if fg == hwnd {
                return true;
            }
            let fg_tid = GetWindowThreadProcessId(fg, None);
            let cur_tid = GetCurrentThreadId();
            let attached = if fg_tid != 0 && fg_tid != cur_tid {
                AttachThreadInput(cur_tid, fg_tid, true).as_bool()
            } else {
                false
            };
            let _ = SetForegroundWindow(hwnd);
            if attached {
                let _ = AttachThreadInput(cur_tid, fg_tid, false);
            }
            for _ in 0..10 {
                if GetForegroundWindow() == hwnd {
                    return true;
                }
                thread::sleep(Duration::from_millis(12));
            }
            GetForegroundWindow() == hwnd
        }
    }

    fn fallback_copy(text: &str, message: &str) -> WritebackOutcome {
        let _ = set_clipboard_unicode(text);
        WritebackOutcome {
            succeeded: false,
            copied_as_fallback: true,
            message: message.to_string(),
        }
    }
}
