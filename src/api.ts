import { invoke } from "@tauri-apps/api/core";
import { listen, type UnlistenFn } from "@tauri-apps/api/event";
import { getCurrentWindow } from "@tauri-apps/api/window";
import type {
  AppFilterMode,
  ConnectionTestOutcome,
  ConversationTurn,
  HistorySession,
  HistorySessionSummary,
  ProviderKind,
  SelectionSnapshot,
  SettingsPayload,
  SkillDefinition,
  ThemeMode,
  ToolbarStyle,
  WritebackOutcome,
} from "./types";

export function isTauriEnv(): boolean {
  return typeof window !== "undefined" && "__TAURI_INTERNALS__" in window;
}

export async function listenEvent<T>(
  event: string,
  handler: (payload: T) => void
): Promise<UnlistenFn> {
  if (!isTauriEnv()) {
    return () => {};
  }
  return listen<T>(event, (e) => handler(e.payload));
}

export const api = {
  getSettingsPayload: () => invoke<SettingsPayload>("get_settings_payload"),

  saveGeneralSettings: (patch: {
    enabled: boolean;
    hotkey: string;
    startWithWindows: boolean;
    autoPopupEnabled: boolean;
    toolbarStyle: ToolbarStyle;
    appFilterMode: AppFilterMode;
    appFilterProcesses: string[];
    translationTarget: string;
    theme: ThemeMode;
  }) => invoke<SettingsPayload>("save_general_settings", { patch }),

  saveProvider: (input: {
    id?: string | null;
    displayName: string;
    kind: ProviderKind;
    baseUrl: string;
    model: string;
    apiKey?: string | null;
    replaceApiKey: boolean;
    isEnabled: boolean;
    setAsDefault: boolean;
  }) => invoke<SettingsPayload>("save_provider", { input }),

  setDefaultProvider: (providerId: string) =>
    invoke<SettingsPayload>("set_default_provider", { providerId }),

  deleteProvider: (providerId: string) =>
    invoke<SettingsPayload>("delete_provider", { providerId }),

  deleteProviderCredential: (providerId: string) =>
    invoke<SettingsPayload>("delete_provider_credential", { providerId }),

  deleteAllCredentials: () => invoke<SettingsPayload>("delete_all_credentials"),

  testProviderConnection: (providerId: string) =>
    invoke<ConnectionTestOutcome>("test_provider_connection", { providerId }),

  saveSkill: (skill: SkillDefinition) =>
    invoke<SettingsPayload>("save_skill", { skill }),

  deleteSkill: (skillId: string) =>
    invoke<SettingsPayload>("delete_skill", { skillId }),

  reorderSkills: (ids: string[]) =>
    invoke<SettingsPayload>("reorder_skills", { ids }),

  restoreBuiltinSkill: (skillId: string) =>
    invoke<SettingsPayload>("restore_builtin_skill", { skillId }),

  getActiveSelection: () => invoke<SelectionSnapshot | null>("get_active_selection"),

  hideToolbar: () => invoke<void>("hide_toolbar"),

  resizeToolbar: (widthDip: number, heightDip: number) =>
    invoke<void>("resize_toolbar", { widthDip, heightDip }),

  executeSkillFromToolbar: (skillId: string, providerId?: string | null) =>
    invoke<void>("execute_skill_from_toolbar", { skillId, providerId: providerId ?? null }),

  startChatStream: (req: {
    requestId: string;
    providerId?: string | null;
    skillId: string;
    selectionText: string;
    priorTurns: ConversationTurn[];
    followUpQuestion?: string | null;
  }) => invoke<void>("start_chat_stream", { req }),

  stopChatStream: (requestId: string) =>
    invoke<void>("stop_chat_stream", { requestId }),

  saveHistorySession: (session: HistorySession) =>
    invoke<void>("save_history_session", { session }),

  searchHistory: (query: string) =>
    invoke<HistorySessionSummary[]>("search_history", { query }),

  getHistorySession: (id: string) =>
    invoke<HistorySession | null>("get_history_session", { id }),

  deleteHistorySession: (id: string) =>
    invoke<void>("delete_history_session", { id }),

  clearHistory: () => invoke<void>("clear_history"),

  reopenHistorySession: (id: string) =>
    invoke<void>("reopen_history_session", { id }),

  copyText: (text: string) => invoke<void>("copy_text", { text }),

  writebackReplace: (text: string) =>
    invoke<WritebackOutcome>("writeback_replace", { text }),

  writebackInsert: (text: string) =>
    invoke<WritebackOutcome>("writeback_insert", { text }),

  openSettingsWindow: (tab?: string) =>
    invoke<void>("open_settings_window", { tab: tab ?? null }),

  openFreeAskWindow: () => invoke<void>("open_free_ask_window"),

  triggerDemoSelection: (text: string) =>
    invoke<void>("trigger_demo_selection", { text }),

  quitApp: () => invoke<void>("quit_app"),

  windowHide: async () => {
    if (isTauriEnv()) {
      const win = getCurrentWindow();
      await invoke<void>("hide_app_window", { label: win.label }).catch(() => {});
      await win.hide().catch(() => {});
    }
  },

  windowMinimize: async () => {
    if (isTauriEnv()) {
      await getCurrentWindow().minimize();
    }
  },

  windowSetAlwaysOnTop: async (pinned: boolean) => {
    if (isTauriEnv()) {
      await getCurrentWindow().setAlwaysOnTop(pinned);
    }
  },
};
