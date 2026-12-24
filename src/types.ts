export type ProviderKind = "deep_seek" | "open_ai_compatible";

export interface ProviderProfile {
  id: string;
  displayName: string;
  kind: ProviderKind;
  baseUrl: string;
  model: string;
  credentialTarget: string;
  isEnabled: boolean;
}

export interface ProviderProfileView extends ProviderProfile {
  isDefault: boolean;
  hasApiKey: boolean;
}

export type SkillOrigin = "built_in" | "custom";
export type SkillExecutionMode = "stream_result" | "open_free_ask";
export type ToolbarStyle = "quick_bar" | "mini_dot";
export type AppFilterMode = "all" | "allowlist" | "blocklist";
export type ThemeMode = "system" | "light" | "dark";

export interface SkillDefinition {
  id: string;
  name: string;
  icon: string;
  description: string;
  systemPrompt: string;
  promptTemplate: string;
  origin: SkillOrigin;
  executionMode: SkillExecutionMode;
  isEnabled: boolean;
  order: number;
  providerId?: string | null;
}

export interface AppSettings {
  schemaVersion: number;
  enabled: boolean;
  hotkey: string;
  startWithWindows: boolean;
  autoPopupEnabled: boolean;
  toolbarStyle: ToolbarStyle;
  appFilterMode: AppFilterMode;
  appFilterProcesses: string[];
  translationTarget: string;
  theme: ThemeMode;
  skills: SkillDefinition[];
  providerProfiles: ProviderProfile[];
  defaultProviderId?: string | null;
}

export interface SettingsPayload {
  settings: AppSettings;
  providers: ProviderProfileView[];
  iconCatalog: string[];
  lowIntegrity?: boolean;
  dataDir?: string;
}

export interface ScreenRect {
  x: number;
  y: number;
  width: number;
  height: number;
}

export interface SelectionSnapshot {
  id: string;
  text: string;
  sourceHwnd: number;
  sourceProcess: string;
  sourcePid: number;
  sourceTid: number;
  mouseX: number;
  mouseY: number;
  anchorRect?: ScreenRect | null;
  captureMs: number;
  captureMethod: string;
  capturedAt: string;
  isReadOnly: boolean;
}

export type ChatRole = "system" | "user" | "assistant";

export interface ConversationTurn {
  role: ChatRole;
  content: string;
  reasoning?: string | null;
}

export interface HistorySession {
  id: string;
  createdAt: string;
  sourceProcess: string;
  skillId: string;
  skillName: string;
  providerDisplayName: string;
  modelName: string;
  selectionText: string;
  turns: ConversationTurn[];
}

export interface HistorySessionSummary {
  id: string;
  createdAt: string;
  sourceProcess: string;
  skillName: string;
  providerDisplayName: string;
  modelName: string;
  selectionPreview: string;
}

export interface ConnectionTestOutcome {
  success: boolean;
  latencyMs?: number | null;
  message: string;
  errorKind?: string | null;
}

export interface WritebackOutcome {
  succeeded: boolean;
  copiedAsFallback: boolean;
  message: string;
}

export interface ToolbarShowPayload {
  selection: SelectionSnapshot;
  style: ToolbarStyle;
  skills: SkillDefinition[];
  theme: ThemeMode;
  providers: ProviderProfileView[];
  defaultProviderId?: string | null;
}

export interface ResultOpenPayload {
  selection: SelectionSnapshot;
  skill: SkillDefinition;
  providerId?: string | null;
  autoRun: boolean;
  historySession?: HistorySession | null;
}

export interface StreamEventPayload {
  requestId: string;
  kind: "delta" | "reasoning" | "done" | "error" | "cancelled";
  text?: string | null;
  error?: string | null;
  errorKind?: string | null;
  elapsedMs: number;
}
