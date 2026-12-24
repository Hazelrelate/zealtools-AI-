use crate::credentials;
use crate::models::{
    default_builtin_skills, validate_skill, AppFilterMode, AppSettings, ConnectionTestOutcome,
    ConversationTurn, HistorySession, HistorySessionSummary, ProviderKind, ProviderProfile,
    ProviderProfileView, ScreenPoint, ScreenSize, SelectionSnapshot, SkillDefinition,
    SkillExecutionMode, SkillOrigin, StreamEventPayload, ThemeMode, ToolbarStyle,
    WritebackOutcome, ICON_CATALOG,
};
use crate::prompt::{compose_follow_up_messages, compose_initial_messages};
use crate::provider::{ProviderClient, StreamDelta};
use crate::state::AppState;
use crate::win32::mouse_hook::parse_hotkey;
use crate::win32::{
    center_in_work_area, dip_to_physical, place_result_window, place_toolbar, window as win_util,
    writeback,
};
use chrono::Utc;
use serde::{Deserialize, Serialize};
use std::time::Instant;
use tauri::{AppHandle, Emitter, Manager, State};
use tokio::sync::watch;
use uuid::Uuid;

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct SettingsPayload {
    pub settings: AppSettings,
    pub providers: Vec<ProviderProfileView>,
    pub icon_catalog: Vec<String>,
    pub low_integrity: bool,
    pub data_dir: String,
}

#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct GeneralSettingsPatch {
    pub enabled: bool,
    pub hotkey: String,
    pub start_with_windows: bool,
    pub auto_popup_enabled: bool,
    pub toolbar_style: ToolbarStyle,
    pub app_filter_mode: AppFilterMode,
    pub app_filter_processes: Vec<String>,
    pub translation_target: String,
    pub theme: ThemeMode,
}

#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SaveProviderInput {
    pub id: Option<String>,
    pub display_name: String,
    pub kind: ProviderKind,
    pub base_url: String,
    pub model: String,
    pub api_key: Option<String>,
    pub replace_api_key: bool,
    pub is_enabled: bool,
    pub set_as_default: bool,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ResultOpenPayload {
    pub selection: SelectionSnapshot,
    pub skill: SkillDefinition,
    pub provider_id: Option<String>,
    pub auto_run: bool,
    pub history_session: Option<HistorySession>,
}

#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct StartStreamRequest {
    pub request_id: String,
    pub provider_id: Option<String>,
    pub skill_id: String,
    pub selection_text: String,
    pub prior_turns: Vec<ConversationTurn>,
    pub follow_up_question: Option<String>,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ToolbarShowPayload {
    pub selection: SelectionSnapshot,
    pub style: ToolbarStyle,
    pub skills: Vec<SkillDefinition>,
    pub theme: ThemeMode,
    pub providers: Vec<ProviderProfileView>,
    pub default_provider_id: Option<String>,
}

pub fn build_settings_payload(state: &AppState) -> SettingsPayload {
    let settings = state.settings.read().clone();
    let providers = state.provider_views();
    SettingsPayload {
        settings,
        providers,
        icon_catalog: ICON_CATALOG.iter().map(|s| s.to_string()).collect(),
        low_integrity: win_util::is_low_integrity_process(),
        data_dir: crate::storage::app_data_dir().display().to_string(),
    }
}

fn broadcast_settings(app: &AppHandle, state: &AppState) {
    let payload = build_settings_payload(state);
    let _ = app.emit("settings:updated", payload);
}

#[tauri::command]
pub fn get_settings_payload(state: State<'_, AppState>) -> SettingsPayload {
    build_settings_payload(&state)
}

#[tauri::command]
pub fn save_general_settings(
    app: AppHandle,
    state: State<'_, AppState>,
    patch: GeneralSettingsPatch,
) -> Result<SettingsPayload, String> {
    let parsed_hk = if patch.enabled {
        Some(parse_hotkey(&patch.hotkey)?)
    } else {
        None
    };

    if let Some(hook) = state.hook_handle.read().as_ref() {
        hook.update_hotkey(parsed_hk)?;
        hook.set_enabled(patch.enabled, patch.auto_popup_enabled);
    }

    let prev_startup = state.settings.read().start_with_windows;
    if prev_startup != patch.start_with_windows {
        win_util::set_startup_enabled(patch.start_with_windows)?;
    }

    {
        let mut s = state.settings.write();
        s.enabled = patch.enabled;
        s.hotkey = patch.hotkey.trim().to_string();
        s.start_with_windows = patch.start_with_windows;
        s.auto_popup_enabled = patch.auto_popup_enabled;
        s.toolbar_style = patch.toolbar_style;
        s.app_filter_mode = patch.app_filter_mode;
        s.app_filter_processes = patch
            .app_filter_processes
            .into_iter()
            .map(|p| p.trim().to_string())
            .filter(|p| !p.is_empty())
            .collect();
        s.translation_target = patch.translation_target.trim().to_string();
        s.theme = patch.theme;
        state.settings_store.save(&s)?;
    }

    broadcast_settings(&app, &state);
    Ok(build_settings_payload(&state))
}

#[tauri::command]
pub fn save_provider(
    app: AppHandle,
    state: State<'_, AppState>,
    input: SaveProviderInput,
) -> Result<SettingsPayload, String> {
    let id = input
        .id
        .filter(|v| !v.trim().is_empty())
        .unwrap_or_else(|| format!("provider-{}", Uuid::new_v4()));
    let target = format!("ZealToolsAI/{id}");

    let profile = ProviderProfile {
        id: id.clone(),
        display_name: input.display_name.trim().to_string(),
        kind: input.kind,
        base_url: input.base_url.trim().to_string(),
        model: input.model.trim().to_string(),
        credential_target: target.clone(),
        is_enabled: input.is_enabled,
    };

    ProviderClient::validate_profile(&profile).map_err(|e| e.message)?;

    let existing_has_key = credentials::has_secret(&target);
    if let Some(raw_key) = input.api_key.as_deref() {
        let trimmed = raw_key.trim();
        if !trimmed.is_empty() && (!existing_has_key || input.replace_api_key) {
            credentials::write_secret(&target, trimmed)?;
        }
    }

    {
        let mut s = state.settings.write();
        if let Some(slot) = s.provider_profiles.iter_mut().find(|p| p.id == id) {
            *slot = profile;
        } else {
            s.provider_profiles.push(profile);
        }
        if input.set_as_default || s.default_provider_id.is_none() {
            s.default_provider_id = Some(id);
        }
        state.settings_store.save(&s)?;
    }

    broadcast_settings(&app, &state);
    Ok(build_settings_payload(&state))
}

#[tauri::command]
pub fn set_default_provider(
    app: AppHandle,
    state: State<'_, AppState>,
    provider_id: String,
) -> Result<SettingsPayload, String> {
    {
        let mut s = state.settings.write();
        if !s.provider_profiles.iter().any(|p| p.id == provider_id) {
            return Err("未找到指定模型配置".to_string());
        }
        s.default_provider_id = Some(provider_id);
        state.settings_store.save(&s)?;
    }
    broadcast_settings(&app, &state);
    Ok(build_settings_payload(&state))
}

#[tauri::command]
pub fn delete_provider(
    app: AppHandle,
    state: State<'_, AppState>,
    provider_id: String,
) -> Result<SettingsPayload, String> {
    let target_to_delete = {
        let mut s = state.settings.write();
        let target = s
            .provider_profiles
            .iter()
            .find(|p| p.id == provider_id)
            .map(|p| p.credential_target.clone());
        s.provider_profiles.retain(|p| p.id != provider_id);
        if s.default_provider_id.as_deref() == Some(provider_id.as_str()) {
            s.default_provider_id = s
                .provider_profiles
                .iter()
                .find(|p| p.is_enabled)
                .or_else(|| s.provider_profiles.first())
                .map(|p| p.id.clone());
        }
        state.settings_store.save(&s)?;
        target
    };

    if let Some(target) = target_to_delete {
        let _ = credentials::delete_secret(&target);
    }

    broadcast_settings(&app, &state);
    Ok(build_settings_payload(&state))
}

#[tauri::command]
pub fn delete_provider_credential(
    app: AppHandle,
    state: State<'_, AppState>,
    provider_id: String,
) -> Result<SettingsPayload, String> {
    let target = state
        .settings
        .read()
        .provider_profiles
        .iter()
        .find(|p| p.id == provider_id)
        .map(|p| p.credential_target.clone())
        .ok_or_else(|| "未找到指定模型配置".to_string())?;
    credentials::delete_secret(&target)?;
    broadcast_settings(&app, &state);
    Ok(build_settings_payload(&state))
}

#[tauri::command]
pub fn delete_all_credentials(
    app: AppHandle,
    state: State<'_, AppState>,
) -> Result<SettingsPayload, String> {
    credentials::delete_all_secrets()?;
    broadcast_settings(&app, &state);
    Ok(build_settings_payload(&state))
}

#[tauri::command]
pub async fn test_provider_connection(
    state: State<'_, AppState>,
    provider_id: String,
) -> Result<ConnectionTestOutcome, String> {
    let profile = state
        .settings
        .read()
        .provider_profiles
        .iter()
        .find(|p| p.id == provider_id)
        .cloned()
        .ok_or_else(|| "未找到指定模型配置".to_string())?;
    Ok(state.provider_client.test_connection(&profile).await)
}

#[tauri::command]
pub fn save_skill(
    app: AppHandle,
    state: State<'_, AppState>,
    mut skill: SkillDefinition,
) -> Result<SettingsPayload, String> {
    if skill.id.trim().is_empty() {
        skill.id = format!("custom-{}", Uuid::new_v4());
        skill.origin = SkillOrigin::Custom;
    }
    validate_skill(&skill)?;

    {
        let mut s = state.settings.write();
        if let Some(slot) = s.skills.iter_mut().find(|x| x.id == skill.id) {
            skill.origin = slot.origin;
            skill.order = slot.order;
            *slot = skill;
        } else {
            skill.order = s.skills.len();
            s.skills.push(skill);
        }
        state.settings_store.save(&s)?;
    }

    broadcast_settings(&app, &state);
    Ok(build_settings_payload(&state))
}

#[tauri::command]
pub fn delete_skill(
    app: AppHandle,
    state: State<'_, AppState>,
    skill_id: String,
) -> Result<SettingsPayload, String> {
    {
        let mut s = state.settings.write();
        if let Some(found) = s.skills.iter().find(|x| x.id == skill_id) {
            if found.origin == SkillOrigin::BuiltIn {
                return Err("内置技能不可删除，可选择停用隐藏".to_string());
            }
        }
        s.skills.retain(|x| x.id != skill_id);
        for (i, item) in s.skills.iter_mut().enumerate() {
            item.order = i;
        }
        state.settings_store.save(&s)?;
    }
    broadcast_settings(&app, &state);
    Ok(build_settings_payload(&state))
}

#[tauri::command]
pub fn reorder_skills(
    app: AppHandle,
    state: State<'_, AppState>,
    ids: Vec<String>,
) -> Result<SettingsPayload, String> {
    {
        let mut s = state.settings.write();
        let mut reordered = Vec::with_capacity(s.skills.len());
        for id in &ids {
            if let Some(pos) = s.skills.iter().position(|x| &x.id == id) {
                reordered.push(s.skills.remove(pos));
            }
        }
        reordered.append(&mut s.skills);
        for (idx, item) in reordered.iter_mut().enumerate() {
            item.order = idx;
        }
        s.skills = reordered;
        state.settings_store.save(&s)?;
    }
    broadcast_settings(&app, &state);
    Ok(build_settings_payload(&state))
}

#[tauri::command]
pub fn restore_builtin_skill(
    app: AppHandle,
    state: State<'_, AppState>,
    skill_id: String,
) -> Result<SettingsPayload, String> {
    let defaults = default_builtin_skills();
    let default_skill = defaults
        .into_iter()
        .find(|x| x.id == skill_id)
        .ok_or_else(|| "该技能不是内置技能".to_string())?;
    {
        let mut s = state.settings.write();
        if let Some(slot) = s.skills.iter_mut().find(|x| x.id == skill_id) {
            let order = slot.order;
            *slot = SkillDefinition {
                order,
                ..default_skill
            };
        } else {
            let mut inserted = default_skill;
            inserted.order = s.skills.len();
            s.skills.push(inserted);
        }
        state.settings_store.save(&s)?;
    }
    broadcast_settings(&app, &state);
    Ok(build_settings_payload(&state))
}

#[tauri::command]
pub fn get_active_selection(state: State<'_, AppState>) -> Option<SelectionSnapshot> {
    state.active_selection.read().clone()
}

pub fn hide_toolbar_internal(app: &AppHandle, state: &AppState) {
    let app_clone = app.clone();
    let _ = app.run_on_main_thread(move || {
        if let Some(win) = app_clone.get_webview_window("toolbar") {
            #[cfg(windows)]
            if let Ok(hwnd) = win.hwnd() {
                win_util::hide_window_fast(hwnd.0 as isize);
            }
            #[cfg(not(windows))]
            let _ = win.hide();
        }
    });
    if let Some(hook) = state.hook_handle.read().as_ref() {
        hook.set_toolbar_state(false, 0);
    }
    let _ = app.emit("toolbar:hide", ());
}

#[tauri::command]
pub fn hide_toolbar(app: AppHandle, state: State<'_, AppState>) {
    hide_toolbar_internal(&app, &state);
}

#[tauri::command]
pub fn resize_toolbar(
    app: AppHandle,
    state: State<'_, AppState>,
    width_dip: f64,
    height_dip: f64,
) {
    let Some(win) = app.get_webview_window("toolbar") else {
        return;
    };
    let anchor = state
        .active_selection
        .read()
        .as_ref()
        .map(|s| ScreenPoint {
            x: s.mouse_x,
            y: s.mouse_y,
        })
        .unwrap_or(ScreenPoint { x: 400, y: 300 });
    let metrics = win_util::monitor_metrics_at(anchor.x, anchor.y);
    let pw = dip_to_physical(width_dip, metrics.dpi);
    let ph = dip_to_physical(height_dip, metrics.dpi);
    let pos = place_toolbar(
        anchor,
        ScreenSize {
            width: pw,
            height: ph,
        },
        metrics.work_area,
        10,
    );
    #[cfg(windows)]
    if let Ok(hwnd) = win.hwnd() {
        win_util::show_toolbar_no_activate(hwnd.0 as isize, pos.x, pos.y, pw, ph);
        if let Some(hook) = state.hook_handle.read().as_ref() {
            hook.set_toolbar_state(true, hwnd.0 as isize);
        }
    }
}

pub fn show_toolbar_for_selection(app: &AppHandle, state: &AppState, selection: SelectionSnapshot) {
    *state.active_selection.write() = Some(selection.clone());

    let settings = state.settings.read().clone();
    let enabled_skills: Vec<SkillDefinition> = settings
        .skills
        .iter()
        .filter(|s| s.is_enabled)
        .cloned()
        .collect();

    let (width_dip, height_dip) = match settings.toolbar_style {
        ToolbarStyle::MiniDot => (52.0, 52.0),
        ToolbarStyle::QuickBar => {
            let visible_count = enabled_skills.len().min(5);
            let w = (visible_count as f64 * 82.0 + 96.0).clamp(240.0, 560.0);
            (w, 58.0)
        }
    };

    let anchor = selection
        .anchor_rect
        .map(|r| ScreenPoint {
            x: r.right(),
            y: r.bottom(),
        })
        .unwrap_or(ScreenPoint {
            x: selection.mouse_x,
            y: selection.mouse_y,
        });

    let metrics = win_util::monitor_metrics_at(anchor.x, anchor.y);
    let pw = dip_to_physical(width_dip, metrics.dpi);
    let ph = dip_to_physical(height_dip, metrics.dpi);
    let pos = place_toolbar(
        anchor,
        ScreenSize {
            width: pw,
            height: ph,
        },
        metrics.work_area,
        10,
    );

    let payload = ToolbarShowPayload {
        selection,
        style: settings.toolbar_style,
        skills: enabled_skills,
        theme: settings.theme,
        providers: state.provider_views(),
        default_provider_id: settings.default_provider_id,
    };

    let _ = app.emit_to("toolbar", "toolbar:show", payload);

    let app_clone = app.clone();
    let _ = app.run_on_main_thread(move || {
        if let Some(win) = app_clone.get_webview_window("toolbar") {
            #[cfg(windows)]
            if let Ok(hwnd) = win.hwnd() {
                let h = hwnd.0 as isize;
                win_util::apply_toolbar_no_activate(h);
                win_util::show_toolbar_no_activate(h, pos.x, pos.y, pw, ph);
                let st = app_clone.state::<AppState>();
                let guard = st.hook_handle.read();
                if let Some(hook) = guard.as_ref() {
                    hook.set_toolbar_state(true, h);
                }
            }
            #[cfg(not(windows))]
            let _ = win.show();
        }
    });
}

#[tauri::command]
pub fn execute_skill_from_toolbar(
    app: AppHandle,
    state: State<'_, AppState>,
    skill_id: String,
    provider_id: Option<String>,
) -> Result<(), String> {
    hide_toolbar_internal(&app, &state);

    let selection = state
        .active_selection
        .read()
        .clone()
        .ok_or_else(|| "当前没有可用选区".to_string())?;
    let skill = state
        .settings
        .read()
        .skills
        .iter()
        .find(|s| s.id == skill_id)
        .cloned()
        .ok_or_else(|| "未找到该技能".to_string())?;

    let effective_provider = provider_id.or_else(|| skill.provider_id.clone());
    let auto_run = skill.execution_mode == SkillExecutionMode::StreamResult;

    open_result_window_with_payload(
        &app,
        ResultOpenPayload {
            selection,
            skill,
            provider_id: effective_provider,
            auto_run,
            history_session: None,
        },
    );
    Ok(())
}

fn open_result_window_with_payload(app: &AppHandle, payload: ResultOpenPayload) {
    // Follow the exact monitor & position of the selected text (or current mouse cursor)
    let anchor = if let Some(rect) = payload.selection.anchor_rect {
        ScreenPoint {
            x: rect.right(),
            y: rect.y,
        }
    } else if payload.selection.mouse_x != 0 || payload.selection.mouse_y != 0 {
        ScreenPoint {
            x: payload.selection.mouse_x,
            y: payload.selection.mouse_y,
        }
    } else {
        win_util::current_cursor_point()
    };

    let metrics = win_util::monitor_metrics_at(anchor.x, anchor.y);
    let pw = dip_to_physical(480.0, metrics.dpi);
    let ph = dip_to_physical(580.0, metrics.dpi);
    let pos = place_result_window(
        anchor,
        ScreenSize {
            width: pw,
            height: ph,
        },
        metrics.work_area,
        18,
    );

    let app_clone = app.clone();
    let _ = app.run_on_main_thread(move || {
        if let Some(win) = app_clone.get_webview_window("result") {
            let _ = win.unminimize();
            let _ = win.show();
            #[cfg(windows)]
            if let Ok(hwnd) = win.hwnd() {
                let h = hwnd.0 as isize;
                win_util::move_and_show_window(h, pos.x, pos.y, pw, ph);
                win_util::bring_window_to_front(h);
            }
            let _ = win.set_focus();
        }
    });
    let _ = app.emit_to("result", "result:open", payload);
}

#[tauri::command]
pub async fn start_chat_stream(
    app: AppHandle,
    state: State<'_, AppState>,
    req: StartStreamRequest,
) -> Result<(), String> {
    let (skill, translation_target) = {
        let s = state.settings.read();
        let sk = s
            .skills
            .iter()
            .find(|x| x.id == req.skill_id)
            .cloned()
            .unwrap_or_else(|| default_builtin_skills().remove(0));
        (sk, s.translation_target.clone())
    };

    let preferred = req.provider_id.as_deref().or(skill.provider_id.as_deref());
    let profile = match state.resolve_provider(preferred) {
        Ok(p) => p,
        Err(msg) => {
            let _ = app.emit_to(
                "result",
                "stream:chunk",
                StreamEventPayload {
                    request_id: req.request_id,
                    kind: "error".to_string(),
                    text: None,
                    error: Some(msg),
                    error_kind: Some("config".to_string()),
                    elapsed_ms: 0,
                },
            );
            return Ok(());
        }
    };

    let messages = if let Some(q) = req.follow_up_question.as_deref().filter(|q| !q.trim().is_empty()) {
        compose_follow_up_messages(&req.selection_text, &req.prior_turns, q)
    } else {
        match compose_initial_messages(&skill, &req.selection_text, &translation_target) {
            Some(msgs) => msgs,
            None => return Ok(()),
        }
    };

    let (cancel_tx, cancel_rx) = watch::channel(false);
    state
        .active_streams
        .write()
        .insert(req.request_id.clone(), cancel_tx);

    let request_id = req.request_id.clone();
    let started = Instant::now();
    let app_clone = app.clone();

    let stream_res = state
        .provider_client
        .stream_chat(&profile, &messages, None, cancel_rx, |delta| {
            let (kind, text) = match delta {
                StreamDelta::Content(t) => ("delta", t),
                StreamDelta::Reasoning(t) => ("reasoning", t),
            };
            let _ = app_clone.emit_to(
                "result",
                "stream:chunk",
                StreamEventPayload {
                    request_id: request_id.clone(),
                    kind: kind.to_string(),
                    text: Some(text),
                    error: None,
                    error_kind: None,
                    elapsed_ms: started.elapsed().as_millis() as u64,
                },
            );
        })
        .await;

    state.active_streams.write().remove(&req.request_id);

    let final_payload = match stream_res {
        Ok(()) => StreamEventPayload {
            request_id: req.request_id,
            kind: "done".to_string(),
            text: None,
            error: None,
            error_kind: None,
            elapsed_ms: started.elapsed().as_millis() as u64,
        },
        Err(err) if err.kind == "cancelled" => StreamEventPayload {
            request_id: req.request_id,
            kind: "cancelled".to_string(),
            text: None,
            error: None,
            error_kind: Some("cancelled".to_string()),
            elapsed_ms: started.elapsed().as_millis() as u64,
        },
        Err(err) => StreamEventPayload {
            request_id: req.request_id,
            kind: "error".to_string(),
            text: None,
            error: Some(err.message),
            error_kind: Some(err.kind),
            elapsed_ms: started.elapsed().as_millis() as u64,
        },
    };

    let _ = app.emit_to("result", "stream:chunk", final_payload);
    Ok(())
}

#[tauri::command]
pub fn stop_chat_stream(state: State<'_, AppState>, request_id: String) {
    if let Some(tx) = state.active_streams.read().get(&request_id) {
        let _ = tx.send(true);
    }
}

#[tauri::command]
pub fn save_history_session(
    state: State<'_, AppState>,
    session: HistorySession,
) -> Result<(), String> {
    state.history.upsert(&session)
}

#[tauri::command]
pub fn search_history(
    state: State<'_, AppState>,
    query: String,
) -> Result<Vec<HistorySessionSummary>, String> {
    state.history.search(&query)
}

#[tauri::command]
pub fn get_history_session(
    state: State<'_, AppState>,
    id: String,
) -> Result<Option<HistorySession>, String> {
    state.history.get(&id)
}

#[tauri::command]
pub fn delete_history_session(state: State<'_, AppState>, id: String) -> Result<(), String> {
    state.history.delete(&id)
}

#[tauri::command]
pub fn clear_history(state: State<'_, AppState>) -> Result<(), String> {
    state.history.clear()
}

#[tauri::command]
pub fn reopen_history_session(
    app: AppHandle,
    state: State<'_, AppState>,
    id: String,
) -> Result<(), String> {
    let session = state
        .history
        .get(&id)?
        .ok_or_else(|| "历史记录不存在".to_string())?;

    let skill = state
        .settings
        .read()
        .skills
        .iter()
        .find(|s| s.id == session.skill_id || s.name == session.skill_name)
        .cloned()
        .unwrap_or_else(|| default_builtin_skills().remove(0));

    let snapshot = SelectionSnapshot {
        id: session.id.clone(),
        text: session.selection_text.clone(),
        source_hwnd: 0,
        source_process: session.source_process.clone(),
        source_pid: 0,
        source_tid: 0,
        mouse_x: 0,
        mouse_y: 0,
        anchor_rect: None,
        capture_ms: 0,
        capture_method: "history".to_string(),
        captured_at: session.created_at.clone(),
        is_read_only: true,
    };

    *state.active_selection.write() = Some(snapshot.clone());

    open_result_window_with_payload(
        &app,
        ResultOpenPayload {
            selection: snapshot,
            skill,
            provider_id: None,
            auto_run: false,
            history_session: Some(session),
        },
    );
    Ok(())
}

#[tauri::command]
pub fn copy_text(state: State<'_, AppState>, text: String) -> Result<(), String> {
    state.selection_engine.set_clipboard_text(&text)
}

#[tauri::command]
pub fn writeback_replace(state: State<'_, AppState>, text: String) -> WritebackOutcome {
    let Some(original) = state.active_selection.read().clone() else {
        let _ = state.selection_engine.set_clipboard_text(&text);
        return WritebackOutcome {
            succeeded: false,
            copied_as_fallback: true,
            message: "无关联选区，已将结果复制到剪贴板".to_string(),
        };
    };
    writeback::apply_writeback(&state.selection_engine, &original, &text, false)
}

#[tauri::command]
pub fn writeback_insert(state: State<'_, AppState>, text: String) -> WritebackOutcome {
    let Some(original) = state.active_selection.read().clone() else {
        let _ = state.selection_engine.set_clipboard_text(&text);
        return WritebackOutcome {
            succeeded: false,
            copied_as_fallback: true,
            message: "无关联选区，已将结果复制到剪贴板".to_string(),
        };
    };
    writeback::apply_writeback(&state.selection_engine, &original, &text, true)
}

#[tauri::command]
pub fn open_settings_window(app: AppHandle, tab: Option<String>) {
    let cursor = win_util::current_cursor_point();
    let metrics = win_util::monitor_metrics_at(cursor.x, cursor.y);
    let pw = dip_to_physical(960.0, metrics.dpi);
    let ph = dip_to_physical(720.0, metrics.dpi);
    let pos = center_in_work_area(
        ScreenSize {
            width: pw,
            height: ph,
        },
        metrics.work_area,
    );

    let app_clone = app.clone();
    let _ = app.run_on_main_thread(move || {
        if let Some(win) = app_clone.get_webview_window("settings") {
            let already_visible = win.is_visible().unwrap_or(false);
            let _ = win.unminimize();
            let _ = win.show();
            #[cfg(windows)]
            if let Ok(hwnd) = win.hwnd() {
                let h = hwnd.0 as isize;
                if !already_visible {
                    win_util::move_and_show_window(h, pos.x, pos.y, pw, ph);
                }
                win_util::bring_window_to_front(h);
            }
            let _ = win.set_focus();
        }
    });
    if let Some(t) = tab {
        let _ = app.emit_to("settings", "settings:navigate", t);
    }
}

#[tauri::command]
pub fn hide_app_window(app: AppHandle, label: String) {
    let app_clone = app.clone();
    let _ = app.run_on_main_thread(move || {
        if let Some(win) = app_clone.get_webview_window(&label) {
            let _ = win.hide();
            #[cfg(windows)]
            if let Ok(hwnd) = win.hwnd() {
                win_util::hide_window_fast(hwnd.0 as isize);
            }
        }
    });
}

#[tauri::command]
pub fn quit_app(app: AppHandle, state: State<'_, AppState>) {
    if let Some(hook) = state.hook_handle.read().as_ref() {
        hook.shutdown();
    }
    app.exit(0);
}

#[tauri::command]
pub fn open_free_ask_window(app: AppHandle, state: State<'_, AppState>) {
    let free_skill = state
        .settings
        .read()
        .skills
        .iter()
        .find(|s| s.execution_mode == SkillExecutionMode::OpenFreeAsk)
        .cloned()
        .unwrap_or_else(|| default_builtin_skills().pop().unwrap());

    let snapshot = state
        .active_selection
        .read()
        .clone()
        .unwrap_or_else(|| SelectionSnapshot {
            id: Uuid::new_v4().to_string(),
            text: String::new(),
            source_hwnd: 0,
            source_process: "ZealTools".to_string(),
            source_pid: 0,
            source_tid: 0,
            mouse_x: 0,
            mouse_y: 0,
            anchor_rect: None,
            capture_ms: 0,
            capture_method: "manual".to_string(),
            captured_at: Utc::now().to_rfc3339(),
            is_read_only: true,
        });

    open_result_window_with_payload(
        &app,
        ResultOpenPayload {
            selection: snapshot,
            skill: free_skill,
            provider_id: None,
            auto_run: false,
            history_session: None,
        },
    );
}

#[tauri::command]
pub fn trigger_demo_selection(app: AppHandle, state: State<'_, AppState>, text: String) {
    let snapshot = SelectionSnapshot {
        id: Uuid::new_v4().to_string(),
        text,
        source_hwnd: 0,
        source_process: "Demo".to_string(),
        source_pid: 0,
        source_tid: 0,
        mouse_x: 640,
        mouse_y: 360,
        anchor_rect: None,
        capture_ms: 3,
        capture_method: "uia".to_string(),
        captured_at: Utc::now().to_rfc3339(),
        is_read_only: true,
    };
    show_toolbar_for_selection(&app, &state, snapshot);
}
