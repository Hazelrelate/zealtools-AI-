use crate::models::ScreenRect;

pub struct MonitorMetrics {
    pub work_area: ScreenRect,
    pub dpi: u32,
}

#[cfg(windows)]
pub fn is_low_integrity_process() -> bool {
    use windows::Win32::Foundation::{CloseHandle, HANDLE};
    use windows::Win32::Security::{
        GetSidSubAuthority, GetSidSubAuthorityCount, GetTokenInformation, TokenIntegrityLevel,
        TOKEN_MANDATORY_LABEL, TOKEN_QUERY,
    };
    use windows::Win32::System::Threading::{GetCurrentProcess, OpenProcessToken};

    unsafe {
        let mut token = HANDLE::default();
        if OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token).is_err() {
            return false;
        }
        let mut buf = [0u8; 256];
        let mut needed: u32 = 0;
        let ok = GetTokenInformation(
            token,
            TokenIntegrityLevel,
            Some(buf.as_mut_ptr() as *mut _),
            buf.len() as u32,
            &mut needed,
        );
        let _ = CloseHandle(token);
        if ok.is_err() {
            return false;
        }
        let label = &*(buf.as_ptr() as *const TOKEN_MANDATORY_LABEL);
        let sid = label.Label.Sid;
        if sid.0.is_null() {
            return false;
        }
        let count_ptr = GetSidSubAuthorityCount(sid);
        if count_ptr.is_null() || *count_ptr == 0 {
            return false;
        }
        let rid_ptr = GetSidSubAuthority(sid, (*count_ptr - 1) as u32);
        if rid_ptr.is_null() {
            return false;
        }
        // SECURITY_MANDATORY_MEDIUM_RID = 0x2000; Low = 0x1000
        *rid_ptr < 0x2000
    }
}

#[cfg(not(windows))]
pub fn is_low_integrity_process() -> bool {
    false
}

#[cfg(windows)]
pub fn apply_toolbar_no_activate(hwnd: isize) {
    use windows::Win32::Foundation::HWND;
    use windows::Win32::UI::WindowsAndMessaging::{
        GetWindowLongPtrW, SetWindowLongPtrW, GWL_EXSTYLE, WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW,
        WS_EX_TOPMOST,
    };
    unsafe {
        let h = HWND(hwnd as *mut _);
        let ex = GetWindowLongPtrW(h, GWL_EXSTYLE);
        let new_ex = ex
            | WS_EX_NOACTIVATE.0 as isize
            | WS_EX_TOOLWINDOW.0 as isize
            | WS_EX_TOPMOST.0 as isize;
        SetWindowLongPtrW(h, GWL_EXSTYLE, new_ex);
    }
}

#[cfg(not(windows))]
pub fn apply_toolbar_no_activate(_hwnd: isize) {}

#[cfg(windows)]
pub fn show_toolbar_no_activate(hwnd: isize, x: i32, y: i32, width: i32, height: i32) {
    use windows::Win32::Foundation::HWND;
    use windows::Win32::UI::WindowsAndMessaging::{
        SetWindowPos, ShowWindow, HWND_TOPMOST, SWP_NOACTIVATE, SWP_SHOWWINDOW, SW_SHOWNOACTIVATE,
    };
    unsafe {
        let h = HWND(hwnd as *mut _);
        let _ = ShowWindow(h, SW_SHOWNOACTIVATE);
        let _ = SetWindowPos(
            h,
            HWND_TOPMOST,
            x,
            y,
            width,
            height,
            SWP_NOACTIVATE | SWP_SHOWWINDOW,
        );
    }
}

#[cfg(not(windows))]
pub fn show_toolbar_no_activate(_hwnd: isize, _x: i32, _y: i32, _width: i32, _height: i32) {}

#[cfg(windows)]
pub fn current_cursor_point() -> crate::models::ScreenPoint {
    use windows::Win32::Foundation::POINT;
    use windows::Win32::UI::WindowsAndMessaging::GetCursorPos;
    let mut pt = POINT::default();
    unsafe {
        let _ = GetCursorPos(&mut pt);
    }
    crate::models::ScreenPoint { x: pt.x, y: pt.y }
}

#[cfg(not(windows))]
pub fn current_cursor_point() -> crate::models::ScreenPoint {
    crate::models::ScreenPoint { x: 640, y: 360 }
}

#[cfg(windows)]
pub fn move_and_show_window(hwnd: isize, x: i32, y: i32, width: i32, height: i32) {
    use windows::Win32::Foundation::HWND;
    use windows::Win32::UI::WindowsAndMessaging::{
        IsIconic, SetWindowPos, ShowWindow, HWND_TOP, SWP_SHOWWINDOW, SW_RESTORE,
    };
    unsafe {
        let h = HWND(hwnd as *mut _);
        if IsIconic(h).as_bool() {
            let _ = ShowWindow(h, SW_RESTORE);
        }
        // Apply twice so cross-monitor Per-Monitor-V2 WM_DPICHANGED settles at exact target rect
        let _ = SetWindowPos(h, HWND_TOP, x, y, width, height, SWP_SHOWWINDOW);
        let _ = SetWindowPos(h, HWND_TOP, x, y, width, height, SWP_SHOWWINDOW);
    }
}

#[cfg(not(windows))]
pub fn move_and_show_window(_hwnd: isize, _x: i32, _y: i32, _width: i32, _height: i32) {}

#[cfg(windows)]
pub fn bring_window_to_front(hwnd: isize) {
    use windows::Win32::Foundation::HWND;
    use windows::Win32::System::Threading::{AttachThreadInput, GetCurrentThreadId};
    use windows::Win32::UI::WindowsAndMessaging::{
        GetForegroundWindow, GetWindowThreadProcessId, IsIconic, SetForegroundWindow, ShowWindow,
        SW_RESTORE, SW_SHOW,
    };
    unsafe {
        let h = HWND(hwnd as *mut _);
        if IsIconic(h).as_bool() {
            let _ = ShowWindow(h, SW_RESTORE);
        } else {
            let _ = ShowWindow(h, SW_SHOW);
        }
        let fg = GetForegroundWindow();
        let fg_tid = GetWindowThreadProcessId(fg, None);
        let cur_tid = GetCurrentThreadId();
        let attached = if fg_tid != 0 && fg_tid != cur_tid {
            AttachThreadInput(cur_tid, fg_tid, true).as_bool()
        } else {
            false
        };
        let _ = SetForegroundWindow(h);
        if attached {
            let _ = AttachThreadInput(cur_tid, fg_tid, false);
        }
    }
}

#[cfg(not(windows))]
pub fn bring_window_to_front(_hwnd: isize) {}

#[cfg(windows)]
pub fn hide_window_fast(hwnd: isize) {
    use windows::Win32::Foundation::HWND;
    use windows::Win32::UI::WindowsAndMessaging::{ShowWindow, SW_HIDE};
    unsafe {
        let _ = ShowWindow(HWND(hwnd as *mut _), SW_HIDE);
    }
}

#[cfg(not(windows))]
pub fn hide_window_fast(_hwnd: isize) {}

#[cfg(windows)]
pub fn monitor_metrics_at(x: i32, y: i32) -> MonitorMetrics {
    use windows::Win32::Foundation::POINT;
    use windows::Win32::Graphics::Gdi::{
        GetMonitorInfoW, MonitorFromPoint, MONITORINFO, MONITOR_DEFAULTTONEAREST,
    };
    use windows::Win32::UI::HiDpi::{GetDpiForMonitor, MDT_EFFECTIVE_DPI};

    unsafe {
        let hmon = MonitorFromPoint(POINT { x, y }, MONITOR_DEFAULTTONEAREST);
        let mut info = MONITORINFO {
            cbSize: std::mem::size_of::<MONITORINFO>() as u32,
            ..Default::default()
        };
        let work_area = if GetMonitorInfoW(hmon, &mut info).as_bool() {
            let r = info.rcWork;
            ScreenRect {
                x: r.left,
                y: r.top,
                width: r.right - r.left,
                height: r.bottom - r.top,
            }
        } else {
            ScreenRect {
                x: 0,
                y: 0,
                width: 1920,
                height: 1040,
            }
        };

        let mut dpi_x = 96u32;
        let mut dpi_y = 96u32;
        let _ = GetDpiForMonitor(hmon, MDT_EFFECTIVE_DPI, &mut dpi_x, &mut dpi_y);

        MonitorMetrics {
            work_area,
            dpi: dpi_x.max(96),
        }
    }
}

#[cfg(not(windows))]
pub fn monitor_metrics_at(_x: i32, _y: i32) -> MonitorMetrics {
    MonitorMetrics {
        work_area: ScreenRect {
            x: 0,
            y: 0,
            width: 1920,
            height: 1040,
        },
        dpi: 96,
    }
}

#[cfg(windows)]
pub fn set_startup_enabled(enabled: bool) -> Result<(), String> {
    use std::ffi::OsStr;
    use std::os::windows::ffi::OsStrExt;
    use windows::core::PCWSTR;
    use windows::Win32::Foundation::{ERROR_FILE_NOT_FOUND, ERROR_SUCCESS};
    use windows::Win32::System::Registry::{
        RegCloseKey, RegDeleteValueW, RegOpenKeyExW, RegSetValueExW, HKEY, HKEY_CURRENT_USER,
        KEY_SET_VALUE, REG_SZ,
    };

    fn to_wide(s: &str) -> Vec<u16> {
        OsStr::new(s).encode_wide().chain(Some(0)).collect()
    }

    let subkey = to_wide("Software\\Microsoft\\Windows\\CurrentVersion\\Run");
    let value_name = to_wide("ZealToolsAI");

    unsafe {
        let mut hkey = HKEY::default();
        RegOpenKeyExW(
            HKEY_CURRENT_USER,
            PCWSTR(subkey.as_ptr()),
            0,
            KEY_SET_VALUE,
            &mut hkey,
        )
        .ok()
        .map_err(|e| format!("打开开机启动注册表失败: {e}"))?;

        let result = if enabled {
            let exe = std::env::current_exe()
                .map_err(|e| format!("获取程序路径失败: {e}"))?;
            let quoted = format!("\"{}\"", exe.display());
            let data_w = to_wide(&quoted);
            let bytes =
                std::slice::from_raw_parts(data_w.as_ptr() as *const u8, data_w.len() * 2);
            RegSetValueExW(hkey, PCWSTR(value_name.as_ptr()), 0, REG_SZ, Some(bytes))
                .ok()
                .map_err(|e| format!("写入开机启动失败: {e}"))
        } else {
            let err = RegDeleteValueW(hkey, PCWSTR(value_name.as_ptr()));
            if err == ERROR_SUCCESS || err == ERROR_FILE_NOT_FOUND {
                Ok(())
            } else {
                Err(format!("移除开机启动失败: {:?}", err))
            }
        };

        let _ = RegCloseKey(hkey);
        result
    }
}

#[cfg(not(windows))]
pub fn set_startup_enabled(_enabled: bool) -> Result<(), String> {
    Ok(())
}

#[cfg(windows)]
const SINGLE_INSTANCE_MUTEX: &str = "Local\\ZealToolsAI.SingleInstance.v2";
#[cfg(windows)]
const SHOW_SETTINGS_EVENT: &str = "Local\\ZealToolsAI.ShowSettings.v2";

#[cfg(windows)]
pub struct SingleInstanceGuard {
    mutex: windows::Win32::Foundation::HANDLE,
    event: windows::Win32::Foundation::HANDLE,
}

#[cfg(windows)]
unsafe impl Send for SingleInstanceGuard {}
#[cfg(windows)]
unsafe impl Sync for SingleInstanceGuard {}

#[cfg(windows)]
impl SingleInstanceGuard {
    pub fn start_activation_listener<F>(&self, on_activate: F)
    where
        F: Fn() + Send + 'static,
    {
        use windows::Win32::Foundation::{HANDLE, WAIT_OBJECT_0};
        use windows::Win32::System::Threading::{WaitForSingleObject, INFINITE};

        let raw_ev = self.event.0 as usize;
        let _ = std::thread::Builder::new()
            .name("zealtools-activation-waiter".to_string())
            .spawn(move || unsafe {
                let handle = HANDLE(raw_ev as *mut _);
                loop {
                    let wait = WaitForSingleObject(handle, INFINITE);
                    if wait == WAIT_OBJECT_0 {
                        on_activate();
                    } else {
                        break;
                    }
                }
            });
    }
}

#[cfg(windows)]
impl Drop for SingleInstanceGuard {
    fn drop(&mut self) {
        unsafe {
            let _ = windows::Win32::Foundation::CloseHandle(self.event);
            let _ = windows::Win32::Foundation::CloseHandle(self.mutex);
        }
    }
}

#[cfg(windows)]
pub fn acquire_single_instance() -> Option<SingleInstanceGuard> {
    use std::ffi::OsStr;
    use std::os::windows::ffi::OsStrExt;
    use windows::core::PCWSTR;
    use windows::Win32::Foundation::{CloseHandle, GetLastError, ERROR_ALREADY_EXISTS};
    use windows::Win32::System::Threading::{
        CreateEventW, CreateMutexW, OpenEventW, SetEvent, EVENT_MODIFY_STATE,
    };

    fn to_wide(s: &str) -> Vec<u16> {
        OsStr::new(s).encode_wide().chain(Some(0)).collect()
    }

    let mutex_name = to_wide(SINGLE_INSTANCE_MUTEX);
    let event_name = to_wide(SHOW_SETTINGS_EVENT);

    unsafe {
        let mutex = CreateMutexW(None, false, PCWSTR(mutex_name.as_ptr())).ok()?;
        if GetLastError() == ERROR_ALREADY_EXISTS {
            let _ = CloseHandle(mutex);
            // Signal the already-running primary instance to open Settings immediately!
            if let Ok(existing_ev) = OpenEventW(EVENT_MODIFY_STATE, false, PCWSTR(event_name.as_ptr())) {
                let _ = SetEvent(existing_ev);
                let _ = CloseHandle(existing_ev);
            }
            return None;
        }
        let event = CreateEventW(None, false, false, PCWSTR(event_name.as_ptr())).ok()?;
        Some(SingleInstanceGuard { mutex, event })
    }
}
