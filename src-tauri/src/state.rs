use crate::credentials;
use crate::models::{
    AppFilterMode, AppSettings, ProviderProfile, ProviderProfileView, SelectionSnapshot,
};
use crate::provider::ProviderClient;
use crate::storage::{app_data_dir, HistoryRepository, SettingsStore};
use crate::win32::mouse_hook::InputHookHandle;
use crate::win32::selection::SelectionEngine;
use parking_lot::RwLock;
use std::collections::HashMap;
use std::sync::Arc;
use tokio::sync::watch;

pub struct AppState {
    pub settings_store: SettingsStore,
    pub settings: RwLock<AppSettings>,
    pub history: HistoryRepository,
    pub provider_client: ProviderClient,
    pub selection_engine: Arc<SelectionEngine>,
    pub active_selection: RwLock<Option<SelectionSnapshot>>,
    pub active_streams: RwLock<HashMap<String, watch::Sender<bool>>>,
    pub hook_handle: RwLock<Option<Arc<InputHookHandle>>>,
}

impl AppState {
    pub fn initialize() -> Result<Self, String> {
        let dir = app_data_dir();
        let settings_store = SettingsStore::new(dir.join("settings.json"));
        let settings = settings_store.load();
        let history = HistoryRepository::new(dir.join("history.db"))?;
        Ok(Self {
            settings_store,
            settings: RwLock::new(settings),
            history,
            provider_client: ProviderClient::new(),
            selection_engine: Arc::new(SelectionEngine::new()),
            active_selection: RwLock::new(None),
            active_streams: RwLock::new(HashMap::new()),
            hook_handle: RwLock::new(None),
        })
    }

    pub fn should_auto_popup_for(&self, process_name: &str) -> bool {
        let s = self.settings.read();
        if !s.enabled || !s.auto_popup_enabled {
            return false;
        }
        let normalized = normalize_proc(process_name);
        if normalized.is_empty() {
            return matches!(s.app_filter_mode, AppFilterMode::All | AppFilterMode::Blocklist);
        }
        let matches_list = s
            .app_filter_processes
            .iter()
            .any(|item| normalize_proc(item).eq_ignore_ascii_case(&normalized));

        match s.app_filter_mode {
            AppFilterMode::All => true,
            AppFilterMode::Allowlist => s.app_filter_processes.is_empty() || matches_list,
            AppFilterMode::Blocklist => !matches_list,
        }
    }

    pub fn provider_views(&self) -> Vec<ProviderProfileView> {
        let s = self.settings.read();
        s.provider_profiles
            .iter()
            .map(|p| ProviderProfileView {
                id: p.id.clone(),
                display_name: p.display_name.clone(),
                kind: p.kind,
                base_url: p.base_url.clone(),
                model: p.model.clone(),
                credential_target: p.credential_target.clone(),
                is_enabled: p.is_enabled,
                is_default: s.default_provider_id.as_deref() == Some(p.id.as_str()),
                has_api_key: credentials::has_secret(&p.credential_target),
            })
            .collect()
    }

    pub fn resolve_provider(&self, preferred_id: Option<&str>) -> Result<ProviderProfile, String> {
        let s = self.settings.read();
        if let Some(pid) = preferred_id {
            if let Some(p) = s.provider_profiles.iter().find(|p| p.id == pid && p.is_enabled) {
                return Ok(p.clone());
            }
        }
        if let Some(def_id) = s.default_provider_id.as_deref() {
            if let Some(p) = s.provider_profiles.iter().find(|p| p.id == def_id && p.is_enabled) {
                return Ok(p.clone());
            }
        }
        s.provider_profiles
            .iter()
            .find(|p| p.is_enabled)
            .cloned()
            .ok_or_else(|| "尚未配置可用的模型 API，请前往「设置 → 模型 API」添加并启用".to_string())
    }
}

pub fn normalize_proc(name: &str) -> String {
    let trimmed = name.trim();
    trimmed
        .strip_suffix(".exe")
        .or_else(|| trimmed.strip_suffix(".EXE"))
        .unwrap_or(trimmed)
        .to_string()
}
