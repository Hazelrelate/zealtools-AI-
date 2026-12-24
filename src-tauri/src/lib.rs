pub mod commands;
pub mod credentials;
pub mod models;
pub mod prompt;
pub mod provider;
pub mod state;
pub mod storage;
pub mod win32;

use commands::{hide_toolbar_internal, show_toolbar_for_selection};
use crossbeam_channel::bounded;
use state::AppState;
use std::fs::OpenOptions;
use std::io::Write;
use std::time::{Duration, Instant};
use tauri::{
    image::Image,
    menu::{Menu, MenuItem, PredefinedMenuItem},
    tray::{MouseButton, MouseButtonState, TrayIconBuilder, TrayIconEvent},
    Emitter, Manager, WebviewUrl, WebviewWindowBuilder, WindowEvent,
};
use win32::mouse_hook::{
    parse_hotkey, resolve_trigger_context, start_input_hook, HookSignal, TriggerKind,
};
use win32::selection::CaptureOutcome;

fn append_diag_log(line: &str) {
    let log_path = storage::app_data_dir().join("zealtools.log");
    if let Some(parent) = log_path.parent() {
        let _ = std::fs::create_dir_all(parent);
    }
    if let Ok(meta) = std::fs::metadata(&log_path) {
        if meta.len() > 2 * 1024 * 1024 {
            let _ = std::fs::write(&log_path, "");
        }
    }
    if let Ok(mut f) = OpenOptions::new().create(true).append(true).open(&log_path) {
        let ts = chrono::Local::now().format("%Y-%m-%d %H:%M:%S%.3f");
        let _ = writeln!(f, "[{ts}] {line}");
    }
}

pub fn run() {
    tracing_subscriber::fmt()
        .with_env_filter("info")
        .with_target(false)
        .init();

    #[cfg(windows)]
    let instance_guard = match win32::window::acquire_single_instance() {
        Some(g) => g,
        None => {
            tracing::info!("ZealTools AI already running; signaled existing instance to show settings.");
            return;
        }
    };

    let low_integrity = win32::window::is_low_integrity_process();
    let data_dir = storage::app_data_dir();
    append_diag_log(&format!(
        "Startup v2.0.3 | low_integrity={} | data_dir={}",
        low_integrity,
        data_dir.display()
    ));

    let app_state = AppState::initialize().expect("Failed to initialize ZealTools AI state");

    #[cfg(windows)]
    let guard_slot = std::sync::Mutex::new(Some(instance_guard));

    tauri::Builder::default()
        .manage(app_state)
        .invoke_handler(tauri::generate_handler![
            commands::get_settings_payload,
            commands::save_general_settings,
            commands::save_provider,
            commands::set_default_provider,
            commands::delete_provider,
            commands::delete_provider_credential,
            commands::delete_all_credentials,
            commands::test_provider_connection,
            commands::save_skill,
            commands::delete_skill,
            commands::reorder_skills,
            commands::restore_builtin_skill,
            commands::get_active_selection,
            commands::hide_toolbar,
            commands::resize_toolbar,
            commands::execute_skill_from_toolbar,
            commands::start_chat_stream,
            commands::stop_chat_stream,
            commands::save_history_session,
            commands::search_history,
            commands::get_history_session,
            commands::delete_history_session,
            commands::clear_history,
            commands::reopen_history_session,
            commands::copy_text,
            commands::writeback_replace,
            commands::writeback_insert,
            commands::open_settings_window,
            commands::open_free_ask_window,
            commands::trigger_demo_selection,
            commands::hide_app_window,
            commands::quit_app,
        ])
        .setup(move |app| {
            let handle = app.handle().clone();

            #[cfg(windows)]
            if let Some(guard) = guard_slot.lock().unwrap().take() {
                let wake_handle = handle.clone();
                guard.start_activation_listener(move || {
                    append_diag_log("Second instance signaled -> surfacing Settings window");
                    commands::open_settings_window(wake_handle.clone(), None);
                });
                // Keep mutex/event handles alive for entire process lifetime
                std::mem::forget(guard);
            }

            let wv2_dir = storage::app_data_dir().join("webview2");
            let _ = std::fs::create_dir_all(&wv2_dir);
            tracing::info!(
                "Initializing ZealTools AI windows (data_dir={}, low_integrity={})",
                wv2_dir.display(),
                low_integrity
            );

            let toolbar = WebviewWindowBuilder::new(
                app,
                "toolbar",
                WebviewUrl::App("index.html?view=toolbar".into()),
            )
            .title("ZealTools 划词工具栏")
            .data_directory(wv2_dir.clone())
            .inner_size(460.0, 58.0)
            .resizable(false)
            .decorations(false)
            .transparent(true)
            .always_on_top(true)
            .skip_taskbar(true)
            .visible(false)
            .focused(false)
            .shadow(false)
            .build()?;

            #[cfg(windows)]
            if let Ok(hwnd) = toolbar.hwnd() {
                win32::window::apply_toolbar_no_activate(hwnd.0 as isize);
            }

            let _result_win = WebviewWindowBuilder::new(
                app,
                "result",
                WebviewUrl::App("index.html?view=result".into()),
            )
            .title("ZealTools AI 结果")
            .data_directory(wv2_dir.clone())
            .inner_size(480.0, 580.0)
            .min_inner_size(380.0, 340.0)
            .resizable(true)
            .decorations(false)
            .transparent(true)
            .visible(false)
            .center()
            .shadow(false)
            .build()?;

            let _settings_win = WebviewWindowBuilder::new(
                app,
                "settings",
                WebviewUrl::App("index.html?view=settings".into()),
            )
            .title("ZealTools AI 设置")
            .data_directory(wv2_dir)
            .inner_size(960.0, 720.0)
            .min_inner_size(800.0, 600.0)
            .resizable(true)
            .decorations(false)
            .transparent(true)
            .visible(false)
            .center()
            .shadow(false)
            .build()?;

            append_diag_log("All 3 windows created successfully");

            for label in ["settings", "result", "toolbar"] {
                if let Some(win) = app.get_webview_window(label) {
                    let w_clone = win.clone();
                    let app_h = handle.clone();
                    let lbl = label.to_string();
                    win.on_window_event(move |event| {
                        if let WindowEvent::CloseRequested { api, .. } = event {
                            api.prevent_close();
                            let _ = w_clone.hide();
                            #[cfg(windows)]
                            if let Ok(hwnd) = w_clone.hwnd() {
                                win32::window::hide_window_fast(hwnd.0 as isize);
                            }
                            if lbl == "toolbar" {
                                let st = app_h.state::<AppState>();
                                let guard = st.hook_handle.read();
                                if let Some(hook) = guard.as_ref() {
                                    hook.set_toolbar_state(false, 0);
                                }
                                drop(guard);
                            }
                        }
                    });
                }
            }

            match setup_tray(&handle) {
                Ok(()) => append_diag_log("Tray icon initialized"),
                Err(e) => {
                    append_diag_log(&format!("Tray icon setup failed: {e}"));
                    tracing::warn!("Tray icon setup failed: {e}");
                }
            }

            start_trigger_pipeline(handle.clone());

            let args: Vec<String> = std::env::args().collect();
            let has_any_key = {
                let st = app.state::<AppState>();
                st.provider_views().iter().any(|p| p.has_api_key)
            };
            // Always show Settings on first launch, when --show-settings is passed, or when running in low integrity
            if args.iter().any(|a| a == "--show-settings") || !has_any_key || low_integrity {
                commands::open_settings_window(handle.clone(), None);
            }
            if args.iter().any(|a| a == "--show-demo-result") {
                if let Some(win) = app.get_webview_window("result") {
                    let _ = win.show();
                    let _ = win.set_focus();
                }
                let h_res = handle.clone();
                std::thread::spawn(move || {
                    std::thread::sleep(std::time::Duration::from_millis(1200));
                    let skill = models::default_builtin_skills().remove(0);
                    let sel = models::SelectionSnapshot {
                        id: "demo-res".to_string(),
                        text: "帮我把这段口语改写成发给AI的专业提示词：帮我审一篇土壤有机质论文，看看统计方法有没有坑，别说废话，按严重程度排一下".to_string(),
                        source_hwnd: 0,
                        source_process: "chrome".to_string(),
                        source_pid: 0,
                        source_tid: 0,
                        mouse_x: 640,
                        mouse_y: 360,
                        anchor_rect: None,
                        capture_ms: 4,
                        capture_method: "uia".to_string(),
                        captured_at: chrono::Utc::now().to_rfc3339(),
                        is_read_only: false,
                    };
                    let hist = models::HistorySession {
                        id: "demo-hist".to_string(),
                        created_at: chrono::Utc::now().to_rfc3339(),
                        source_process: "chrome".to_string(),
                        skill_id: skill.id.clone(),
                        skill_name: skill.name.clone(),
                        provider_display_name: "DeepSeek 官方".to_string(),
                        model_name: "deepseek-reasoner".to_string(),
                        selection_text: sel.text.clone(),
                        turns: vec![models::ConversationTurn {
                            role: models::ChatRole::Assistant,
                            reasoning: Some("用户希望将口语化审稿请求转化为可直接投喂给大模型的专业 Prompt：需明确审稿专家角色、聚焦土壤有机质统计方法漏洞、剔除客套话、按严重程度分级输出。".to_string()),
                            content: "### 角色设定\n你是一名土壤学与生物统计学期刊审稿专家。\n\n### 核心任务\n严格审查以下土壤有机质论文的**试验设计与统计方法**，定位影响结论稳健性的统计隐患。\n\n### 核查维度\n1. **独立性与抽样**：伪重复、空间自相关、裂区/嵌套设计误用普通 ANOVA。\n2. **模型前提**：正态性、方差齐性、多重共线性与异常值处理。\n3. **显著性与检验力**：多重比较校正及样本量功效风险。\n\n```text\n输出格式：[致命缺陷 / 重要问题 / 轻微建议] -> 原文做法 -> 隐患 -> 修正方案\n```".to_string(),
                        }],
                    };
                    let _ = h_res.emit_to(
                        "result",
                        "result:open",
                        commands::ResultOpenPayload {
                            selection: sel,
                            skill,
                            provider_id: None,
                            auto_run: false,
                            history_session: Some(hist),
                        },
                    );
                });
            }
            if args.iter().any(|a| a == "--show-demo-toolbar") {
                let st = app.state::<AppState>();
                let demo = models::SelectionSnapshot {
                    id: "demo-toolbar".to_string(),
                    text: "帮我把这段口语指令优化成发给AI的专业提示词".to_string(),
                    source_hwnd: 0,
                    source_process: "chrome".to_string(),
                    source_pid: 0,
                    source_tid: 0,
                    mouse_x: 720,
                    mouse_y: 420,
                    anchor_rect: None,
                    capture_ms: 4,
                    capture_method: "uia".to_string(),
                    captured_at: chrono::Utc::now().to_rfc3339(),
                    is_read_only: false,
                };
                show_toolbar_for_selection(&handle, &st, demo.clone());
                let h_tb = handle.clone();
                std::thread::spawn(move || {
                    std::thread::sleep(std::time::Duration::from_millis(1200));
                    let st2 = h_tb.state::<AppState>();
                    show_toolbar_for_selection(&h_tb, &st2, demo);
                });
            }

            Ok(())
        })
        .run(tauri::generate_context!())
        .expect("error while running ZealTools AI");
}

fn setup_tray(app: &tauri::AppHandle) -> tauri::Result<()> {
    let toggle_item = MenuItem::with_id(app, "toggle", "暂停 / 启用划词", true, None::<&str>)?;
    let ask_item = MenuItem::with_id(app, "free_ask", "自由提问窗口", true, None::<&str>)?;
    let settings_item = MenuItem::with_id(app, "settings", "设置与模型 API", true, None::<&str>)?;
    let history_item = MenuItem::with_id(app, "history", "最近记录", true, None::<&str>)?;
    let sep = PredefinedMenuItem::separator(app)?;
    let quit_item = MenuItem::with_id(app, "quit", "退出 ZealTools AI", true, None::<&str>)?;

    let menu = Menu::with_items(
        app,
        &[
            &toggle_item,
            &ask_item,
            &settings_item,
            &history_item,
            &sep,
            &quit_item,
        ],
    )?;

    let icon = Image::from_bytes(include_bytes!("../icons/32x32.png"))
        .unwrap_or_else(|_| app.default_window_icon().unwrap().clone());

    let tray = TrayIconBuilder::with_id("main-tray")
        .icon(icon)
        .tooltip("ZealTools AI · 极速划词助手")
        .menu(&menu)
        .show_menu_on_left_click(false)
        .on_menu_event(|app, event| match event.id.as_ref() {
            "toggle" => {
                let state = app.state::<AppState>();
                let (enabled, auto_popup, hotkey_str) = {
                    let mut s = state.settings.write();
                    s.enabled = !s.enabled;
                    let _ = state.settings_store.save(&s);
                    (s.enabled, s.auto_popup_enabled, s.hotkey.clone())
                };
                if let Some(hook) = state.hook_handle.read().as_ref() {
                    let hk = if enabled {
                        parse_hotkey(&hotkey_str).ok()
                    } else {
                        None
                    };
                    let _ = hook.update_hotkey(hk);
                    hook.set_enabled(enabled, auto_popup);
                }
                if !enabled {
                    hide_toolbar_internal(app, &state);
                }
                let payload = commands::build_settings_payload(&state);
                let _ = app.emit("settings:updated", payload);
            }
            "free_ask" => {
                let state = app.state::<AppState>();
                commands::open_free_ask_window(app.clone(), state);
            }
            "settings" => {
                commands::open_settings_window(app.clone(), Some("providers".to_string()));
            }
            "history" => {
                commands::open_settings_window(app.clone(), Some("history".to_string()));
            }
            "quit" => {
                let state = app.state::<AppState>();
                if let Some(hook) = state.hook_handle.read().as_ref() {
                    hook.shutdown();
                }
                app.exit(0);
            }
            _ => {}
        })
        .on_tray_icon_event(|tray, event| {
            if let TrayIconEvent::Click {
                button: MouseButton::Left,
                button_state: MouseButtonState::Up,
                ..
            } = event
            {
                commands::open_settings_window(tray.app_handle().clone(), None);
            }
        })
        .build(app)?;

    let rect_ok = tray.rect().ok().flatten().is_some();
    append_diag_log(&format!("Tray rect registered with Explorer: {rect_ok}"));
    Ok(())
}

fn start_trigger_pipeline(app: tauri::AppHandle) {
    let state = app.state::<AppState>();
    let (enabled, auto_popup, initial_hk) = {
        let s = state.settings.read();
        let hk = if s.enabled {
            parse_hotkey(&s.hotkey).ok()
        } else {
            None
        };
        (s.enabled, s.auto_popup_enabled, hk)
    };

    let (tx, rx) = bounded::<HookSignal>(32);
    match start_input_hook(tx, enabled, auto_popup, initial_hk) {
        Ok(hook) => {
            *state.hook_handle.write() = Some(hook);
            append_diag_log("Input hook thread started successfully");
        }
        Err(err) => {
            append_diag_log(&format!("Failed to start input hook: {err}"));
            tracing::error!("Failed to start input hook: {err}");
            return;
        }
    }

    std::thread::Builder::new()
        .name("zealtools-capture-worker".to_string())
        .spawn(move || {
            let mut last_trigger_time: Option<Instant> = None;
            let mut last_trigger_hwnd: isize = 0;

            while let Ok(signal) = rx.recv() {
                let state = app.state::<AppState>();
                match signal {
                    HookSignal::DismissToolbar => {
                        hide_toolbar_internal(&app, &state);
                    }
                    HookSignal::MouseGesture { kind, mouse } => {
                        // Brief 30ms settle so the target app receives WM_LBUTTONUP
                        // and finalizes its text selection before we read UIA / send Ctrl+C.
                        std::thread::sleep(Duration::from_millis(30));

                        let Some(ev) = resolve_trigger_context(kind, Some(mouse)) else {
                            continue;
                        };
                        if !state.should_auto_popup_for(&ev.process_name) {
                            continue;
                        }
                        if let Some(prev) = last_trigger_time {
                            if last_trigger_hwnd == ev.hwnd
                                && prev.elapsed() < Duration::from_millis(120)
                            {
                                continue;
                            }
                        }

                        last_trigger_time = Some(Instant::now());
                        last_trigger_hwnd = ev.hwnd;
                        run_capture_and_show(&app, &state, &ev);
                    }
                    HookSignal::HotKeyPressed => {
                        // Give user's fingers ~35ms to settle after hotkey press
                        std::thread::sleep(Duration::from_millis(35));
                        let Some(ev) = resolve_trigger_context(TriggerKind::HotKey, None) else {
                            continue;
                        };
                        last_trigger_time = Some(Instant::now());
                        last_trigger_hwnd = ev.hwnd;
                        run_capture_and_show(&app, &state, &ev);
                    }
                }
            }
        })
        .expect("Failed to spawn capture worker");
}

fn run_capture_and_show(
    app: &tauri::AppHandle,
    state: &AppState,
    ev: &win32::mouse_hook::RawTriggerEvent,
) {
    match state.selection_engine.capture(ev) {
        CaptureOutcome::Captured(snapshot) => {
            append_diag_log(&format!(
                "Captured {} chars via {} in {}ms (proc={})",
                snapshot.text.chars().count(),
                snapshot.capture_method,
                snapshot.capture_ms,
                snapshot.source_process
            ));
            show_toolbar_for_selection(app, state, snapshot);
        }
        CaptureOutcome::Oversized(len) => {
            append_diag_log(&format!("Selection oversized: {len} chars"));
        }
        CaptureOutcome::Empty => {
            append_diag_log(&format!(
                "Selection empty (kind={:?}, proc={})",
                ev.kind, ev.process_name
            ));
        }
        CaptureOutcome::Failed(reason) => {
            append_diag_log(&format!(
                "Selection failed (kind={:?}, proc={}): {}",
                ev.kind, ev.process_name, reason
            ));
        }
    }
}
