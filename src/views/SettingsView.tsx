import React, { useCallback, useEffect, useRef, useState } from "react";
import {
  AlertTriangle,
  ArrowDown,
  ArrowUp,
  Check,
  CheckCircle2,
  Cpu,
  History,
  KeyRound,
  Minus,
  Play,
  Plus,
  Power,
  RotateCcw,
  Save,
  Search,
  ShieldCheck,
  SlidersHorizontal,
  Sparkles,
  Star,
  Trash2,
  Wand2,
  X,
  XCircle,
  Zap,
} from "lucide-react";
import { api, isTauriEnv, listenEvent } from "../api";
import { SkillIcon } from "../components/SkillIcon";
import { useThemeSync } from "../components/ThemeSync";
import type {
  AppFilterMode,
  AppSettings,
  ConnectionTestOutcome,
  HistorySessionSummary,
  ProviderKind,
  ProviderProfileView,
  SettingsPayload,
  SkillDefinition,
  SkillExecutionMode,
  ThemeMode,
  ToolbarStyle,
} from "../types";

type NavTab = "providers" | "skills" | "general" | "history";

const DEEPSEEK_MODELS = [
  { id: "deepseek-chat", label: "deepseek-chat（快速对话 / 极速翻译 / 提示词改写）" },
  { id: "deepseek-reasoner", label: "deepseek-reasoner（R1 深度思考推理）" },
];

const QUICK_APPS = ["chrome", "msedge", "WINWORD", "Obsidian", "WeChat", "Code", "Acrobat"];

function createFallbackPayload(): SettingsPayload {
  return {
    settings: {
      schemaVersion: 2,
      enabled: true,
      hotkey: "Ctrl+Alt+Q",
      startWithWindows: false,
      autoPopupEnabled: true,
      toolbarStyle: "quick_bar",
      appFilterMode: "all",
      appFilterProcesses: [],
      translationTarget: "auto",
      theme: "system",
      skills: [
        {
          id: "builtin-prompt-enhance",
          name: "提示词优化",
          icon: "Sparkles",
          description: "将口语化、零散的指令迅速转化为结构化专业提示词，直接可复制发给 AI",
          systemPrompt:
            "你是一名资深 Prompt Engineering 专家。将用户的口语化需求迅速重构为清晰、无歧义、可直接复制使用的专业提示词。",
          promptTemplate:
            "请将以下口语化指令改写为结构清晰、可直接使用的专业 AI 提示词：\n\n{selection}",
          origin: "built_in",
          executionMode: "stream_result",
          isEnabled: true,
          order: 0,
        },
        {
          id: "builtin-translate",
          name: "翻译",
          icon: "Languages",
          description: "智能识别语种并准确自然地翻译，只输出高质量译文",
          systemPrompt: "你是一名专业翻译专家，仅输出高质量译文。",
          promptTemplate: "请准确、自然地翻译以下内容，只输出译文：\n\n{selection}",
          origin: "built_in",
          executionMode: "stream_result",
          isEnabled: true,
          order: 1,
        },
        {
          id: "builtin-explain",
          name: "解释",
          icon: "BookOpen",
          description: "用清晰简洁的中文拆解概念含义、逻辑与必要背景",
          systemPrompt: "用精准、通俗且结构化的中文解释复杂概念或代码片段。",
          promptTemplate: "请用简体中文清晰解释以下内容：\n\n{selection}",
          origin: "built_in",
          executionMode: "stream_result",
          isEnabled: true,
          order: 2,
        },
        {
          id: "builtin-summarize",
          name: "总结",
          icon: "ListTree",
          description: "提炼核心观点、关键事实与结构化结论",
          systemPrompt: "提取核心结论与关键事实，避免空话与重复。",
          promptTemplate: "请用简体中文提炼以下内容的核心观点：\n\n{selection}",
          origin: "built_in",
          executionMode: "stream_result",
          isEnabled: true,
          order: 3,
        },
      ],
      providerProfiles: [
        {
          id: "provider-deepseek-default",
          displayName: "DeepSeek 官方",
          kind: "deep_seek",
          baseUrl: "https://api.deepseek.com",
          model: "deepseek-chat",
          credentialTarget: "ZealToolsAI/provider-deepseek-default",
          isEnabled: true,
        },
      ],
      defaultProviderId: "provider-deepseek-default",
    },
    providers: [
      {
        id: "provider-deepseek-default",
        displayName: "DeepSeek 官方",
        kind: "deep_seek",
        baseUrl: "https://api.deepseek.com",
        model: "deepseek-chat",
        credentialTarget: "ZealToolsAI/provider-deepseek-default",
        isEnabled: true,
        isDefault: true,
        hasApiKey: false,
      },
    ],
    iconCatalog: [
      "Sparkles",
      "Languages",
      "BookOpen",
      "ListTree",
      "Wand2",
      "Maximize2",
      "Scale",
      "MessageSquare",
      "Code2",
      "GraduationCap",
      "FileText",
      "Lightbulb",
      "Search",
      "Terminal",
      "Edit3",
    ],
  };
}

export const SettingsView: React.FC = () => {
  const [activeTab, setActiveTab] = useState<NavTab>("providers");
  const [payload, setPayload] = useState<SettingsPayload>(createFallbackPayload);
  const [toast, setToast] = useState<{ type: "ok" | "err"; text: string } | null>(null);

  // Provider editor state
  const [editingProviderId, setEditingProviderId] = useState<string | null>(
    "provider-deepseek-default"
  );
  const [provName, setProvName] = useState("DeepSeek 官方");
  const [provKind, setProvKind] = useState<ProviderKind>("deep_seek");
  const [provBaseUrl, setProvBaseUrl] = useState("https://api.deepseek.com");
  const [provModel, setProvModel] = useState("deepseek-chat");
  const [provApiKey, setProvApiKey] = useState("");
  const [provReplaceKey, setProvReplaceKey] = useState(false);
  const [provEnabled, setProvEnabled] = useState(true);
  const [provSetDefault, setProvSetDefault] = useState(true);
  const [testingId, setTestingId] = useState<string | null>(null);
  const [testResults, setTestResults] = useState<Record<string, ConnectionTestOutcome>>({});
  const [confirmClearCreds, setConfirmClearCreds] = useState(false);

  // Skill editor state
  const [selectedSkillId, setSelectedSkillId] = useState<string>("builtin-prompt-enhance");
  const [skillDraft, setSkillDraft] = useState<SkillDefinition>(
    createFallbackPayload().settings.skills[0]
  );

  // General form state
  const [genDraft, setGenDraft] = useState({
    enabled: true,
    hotkey: "Ctrl+Alt+Q",
    startWithWindows: false,
    autoPopupEnabled: true,
    toolbarStyle: "quick_bar" as ToolbarStyle,
    appFilterMode: "all" as AppFilterMode,
    appFilterProcesses: [] as string[],
    translationTarget: "auto",
    theme: "system" as ThemeMode,
  });
  const [recordingHotkey, setRecordingHotkey] = useState(false);
  const [newProcessName, setNewProcessName] = useState("");

  // History state
  const [historyQuery, setHistoryQuery] = useState("");
  const historyQueryRef = useRef("");
  const [historyItems, setHistoryItems] = useState<HistorySessionSummary[]>([]);
  const [confirmClearHistory, setConfirmClearHistory] = useState(false);

  useEffect(() => {
    historyQueryRef.current = historyQuery;
  }, [historyQuery]);

  useThemeSync(genDraft.theme);

  const showToast = useCallback((type: "ok" | "err", text: string) => {
    setToast({ type, text });
    window.setTimeout(() => {
      setToast((curr) => (curr?.text === text ? null : curr));
    }, 3200);
  }, []);

  const syncFromPayload = useCallback((next: SettingsPayload, keepDrafts = false) => {
    setPayload(next);
    const s = next.settings;
    setGenDraft({
      enabled: s.enabled,
      hotkey: s.hotkey,
      startWithWindows: s.startWithWindows,
      autoPopupEnabled: s.autoPopupEnabled,
      toolbarStyle: s.toolbarStyle,
      appFilterMode: s.appFilterMode,
      appFilterProcesses: [...s.appFilterProcesses],
      translationTarget: s.translationTarget,
      theme: s.theme,
    });

    if (!keepDrafts) {
      const defProv =
        next.providers.find((p) => p.isDefault) ?? next.providers[0] ?? null;
      if (defProv) {
        setEditingProviderId(defProv.id);
        setProvName(defProv.displayName);
        setProvKind(defProv.kind);
        setProvBaseUrl(defProv.baseUrl);
        setProvModel(defProv.model);
        setProvEnabled(defProv.isEnabled);
        setProvSetDefault(defProv.isDefault);
        setProvApiKey("");
        setProvReplaceKey(false);
      }
      if (s.skills.length > 0) {
        setSelectedSkillId(s.skills[0].id);
        setSkillDraft({ ...s.skills[0] });
      }
    }
  }, []);

  const loadHistory = useCallback(async (q: string) => {
    if (!isTauriEnv()) return;
    try {
      const list = await api.searchHistory(q);
      setHistoryItems(list);
    } catch {
      // ignore
    }
  }, []);

  useEffect(() => {
    let unlistenNav: (() => void) | undefined;
    let unlistenUpdate: (() => void) | undefined;

    (async () => {
      if (isTauriEnv()) {
        try {
          const initial = await api.getSettingsPayload();
          syncFromPayload(initial, false);
          await loadHistory("");
        } catch {
          // ignore
        }
      }

      unlistenNav = await listenEvent<string>("settings:navigate", (tab) => {
        if (tab === "providers" || tab === "skills" || tab === "general" || tab === "history") {
          setActiveTab(tab);
          if (tab === "history") loadHistory(historyQueryRef.current);
        }
      });

      unlistenUpdate = await listenEvent<SettingsPayload>("settings:updated", (next) => {
        syncFromPayload(next, true);
      });
    })();

    return () => {
      unlistenNav?.();
      unlistenUpdate?.();
    };
  }, [loadHistory, syncFromPayload]);

  // Provider Actions
  const selectProvider = (p: ProviderProfileView) => {
    setEditingProviderId(p.id);
    setProvName(p.displayName);
    setProvKind(p.kind);
    setProvBaseUrl(p.baseUrl);
    setProvModel(p.model);
    setProvEnabled(p.isEnabled);
    setProvSetDefault(p.isDefault);
    setProvApiKey("");
    setProvReplaceKey(false);
  };

  const startNewProvider = (kind: ProviderKind) => {
    setEditingProviderId(null);
    setProvKind(kind);
    if (kind === "deep_seek") {
      setProvName("DeepSeek Reasoner");
      setProvBaseUrl("https://api.deepseek.com");
      setProvModel("deepseek-reasoner");
    } else {
      setProvName("自定义兼容接口");
      setProvBaseUrl("https://api.openai.com/v1");
      setProvModel("gpt-4o-mini");
    }
    setProvApiKey("");
    setProvReplaceKey(true);
    setProvEnabled(true);
    setProvSetDefault(false);
  };

  const handleSaveProvider = async () => {
    try {
      const current = payload.providers.find((p) => p.id === editingProviderId);
      const shouldReplace = !current?.hasApiKey || provReplaceKey;
      const updated = await api.saveProvider({
        id: editingProviderId,
        displayName: provName,
        kind: provKind,
        baseUrl: provBaseUrl,
        model: provModel,
        apiKey: provApiKey.trim() ? provApiKey.trim() : null,
        replaceApiKey: shouldReplace,
        isEnabled: provEnabled,
        setAsDefault: provSetDefault,
      });
      syncFromPayload(updated, true);
      const saved =
        updated.providers.find((p) => p.id === editingProviderId) ??
        updated.providers[updated.providers.length - 1];
      if (saved) selectProvider(saved);
      showToast("ok", "模型配置已保存（密钥已加密存入 Windows 凭据库）");
    } catch (err) {
      showToast("err", String(err));
    }
  };

  const handleTestProvider = async (id: string) => {
    setTestingId(id);
    try {
      const res = await api.testProviderConnection(id);
      setTestResults((prev) => ({ ...prev, [id]: res }));
      showToast(res.success ? "ok" : "err", res.message);
    } catch (err) {
      showToast("err", String(err));
    } finally {
      setTestingId(null);
    }
  };

  const handleSetDefaultProvider = async (id: string) => {
    try {
      const updated = await api.setDefaultProvider(id);
      syncFromPayload(updated, true);
      if (editingProviderId === id) setProvSetDefault(true);
      showToast("ok", "已设为全局默认模型");
    } catch (err) {
      showToast("err", String(err));
    }
  };

  const handleDeleteProvider = async (id: string) => {
    try {
      const updated = await api.deleteProvider(id);
      syncFromPayload(updated, false);
      showToast("ok", "已删除模型配置及对应凭据");
    } catch (err) {
      showToast("err", String(err));
    }
  };

  const handleDeleteProviderCred = async (id: string) => {
    try {
      const updated = await api.deleteProviderCredential(id);
      syncFromPayload(updated, true);
      showToast("ok", "已清除该配置的 API Key");
    } catch (err) {
      showToast("err", String(err));
    }
  };

  const handleDeleteAllCreds = async () => {
    if (!confirmClearCreds) {
      setConfirmClearCreds(true);
      return;
    }
    try {
      const updated = await api.deleteAllCredentials();
      syncFromPayload(updated, true);
      setConfirmClearCreds(false);
      showToast("ok", "已清除本应用在 Windows 凭据库中的全部 API Key");
    } catch (err) {
      showToast("err", String(err));
    }
  };

  // Skill Actions
  const handleSelectSkill = (sk: SkillDefinition) => {
    setSelectedSkillId(sk.id);
    setSkillDraft({ ...sk });
  };

  const handleNewSkill = () => {
    const fresh: SkillDefinition = {
      id: "",
      name: "新自定义技能",
      icon: "Wand2",
      description: "自定义提示词转换技能",
      systemPrompt: "请严格遵循以下专业指令，直接输出高质量结果。",
      promptTemplate: "请按要求处理以下选中内容：\n\n{selection}",
      origin: "custom",
      executionMode: "stream_result",
      isEnabled: true,
      order: payload.settings.skills.length,
      providerId: null,
    };
    setSelectedSkillId("__new__");
    setSkillDraft(fresh);
  };

  const handleSaveSkill = async () => {
    try {
      const updated = await api.saveSkill(skillDraft);
      syncFromPayload(updated, true);
      const saved =
        updated.settings.skills.find((s) => s.id === skillDraft.id) ??
        updated.settings.skills[updated.settings.skills.length - 1];
      if (saved) handleSelectSkill(saved);
      showToast("ok", `技能「${skillDraft.name}」已保存`);
    } catch (err) {
      showToast("err", String(err));
    }
  };

  const handleDeleteSkill = async (id: string) => {
    try {
      const updated = await api.deleteSkill(id);
      syncFromPayload(updated, false);
      showToast("ok", "已删除自定义技能");
    } catch (err) {
      showToast("err", String(err));
    }
  };

  const handleRestoreSkill = async (id: string) => {
    try {
      const updated = await api.restoreBuiltinSkill(id);
      syncFromPayload(updated, true);
      const restored = updated.settings.skills.find((s) => s.id === id);
      if (restored) handleSelectSkill(restored);
      showToast("ok", "已恢复该内置技能的默认提示词");
    } catch (err) {
      showToast("err", String(err));
    }
  };

  const handleMoveSkill = async (idx: number, dir: -1 | 1) => {
    const list = [...payload.settings.skills];
    const target = idx + dir;
    if (target < 0 || target >= list.length) return;
    [list[idx], list[target]] = [list[target], list[idx]];
    try {
      const updated = await api.reorderSkills(list.map((s) => s.id));
      syncFromPayload(updated, true);
    } catch (err) {
      showToast("err", String(err));
    }
  };

  const handleToggleSkillEnabled = async (sk: SkillDefinition) => {
    try {
      const updated = await api.saveSkill({ ...sk, isEnabled: !sk.isEnabled });
      syncFromPayload(updated, true);
      if (selectedSkillId === sk.id) {
        setSkillDraft((prev) => ({ ...prev, isEnabled: !sk.isEnabled }));
      }
    } catch (err) {
      showToast("err", String(err));
    }
  };

  // General Actions
  const handleSaveGeneral = async () => {
    try {
      const updated = await api.saveGeneralSettings(genDraft);
      syncFromPayload(updated, true);
      showToast("ok", "常规与划词设置已生效");
    } catch (err) {
      showToast("err", String(err));
    }
  };

  const handleHotkeyCapture = (e: React.KeyboardEvent<HTMLInputElement>) => {
    if (!recordingHotkey) return;
    e.preventDefault();
    e.stopPropagation();

    const parts: string[] = [];
    if (e.ctrlKey) parts.push("Ctrl");
    if (e.altKey) parts.push("Alt");
    if (e.shiftKey) parts.push("Shift");
    if (e.metaKey) parts.push("Win");

    const k = e.key;
    if (["Control", "Alt", "Shift", "Meta"].includes(k)) return;
    const normalizedKey =
      k === " " ? "Space" : k.length === 1 ? k.toUpperCase() : k;
    if (parts.length === 0) {
      showToast("err", "快捷键至少需包含 Ctrl / Alt / Shift 之一");
      return;
    }
    parts.push(normalizedKey);
    setGenDraft((prev) => ({ ...prev, hotkey: parts.join("+") }));
    setRecordingHotkey(false);
  };

  const addProcessChip = (proc: string) => {
    const clean = proc.trim().replace(/\.exe$/i, "");
    if (!clean) return;
    setGenDraft((prev) => {
      if (prev.appFilterProcesses.some((p) => p.toLowerCase() === clean.toLowerCase())) {
        return prev;
      }
      return { ...prev, appFilterProcesses: [...prev.appFilterProcesses, clean] };
    });
    setNewProcessName("");
  };

  const editingProviderView = payload.providers.find((p) => p.id === editingProviderId);
  const hasAnyKey = payload.providers.some((p) => p.hasApiKey);

  return (
    <div className="flex h-full w-full p-2 select-none">
      <div className="flex h-full w-full flex-col overflow-hidden rounded-2xl border border-slate-200/90 bg-white text-slate-800 shadow-float dark:border-slate-700/80 dark:bg-slate-900 dark:text-slate-100 dark:shadow-float-dark">
        {/* Top Window Bar */}
        <div
          data-tauri-drag-region
          className="flex h-11 shrink-0 items-center justify-between border-b border-slate-100 bg-slate-50/90 px-4 dark:border-slate-800 dark:bg-slate-950/60"
        >
          <div data-tauri-drag-region className="flex items-center gap-2.5">
            <div className="flex h-6 w-6 items-center justify-center rounded-lg bg-gradient-to-br from-sky-500 to-brand-500 text-white shadow-sm">
              <Zap className="h-3.5 w-3.5 fill-current" />
            </div>
            <span className="text-[13.5px] font-semibold tracking-tight">
              ZealTools AI
            </span>
            <span className="rounded-md bg-brand-500/12 px-1.5 py-0.5 text-[10.5px] font-semibold text-brand-700 dark:text-brand-300">
              Rust v2.0
            </span>
          </div>

          <div className="flex items-center gap-1">
            {toast && (
              <div
                className={`mr-2 flex items-center gap-1.5 rounded-lg px-2.5 py-1 text-[11.5px] font-medium ${
                  toast.type === "ok"
                    ? "bg-emerald-500/12 text-emerald-700 dark:text-emerald-300"
                    : "bg-rose-500/12 text-rose-700 dark:text-rose-300"
                }`}
              >
                {toast.type === "ok" ? (
                  <CheckCircle2 className="h-3.5 w-3.5" />
                ) : (
                  <XCircle className="h-3.5 w-3.5" />
                )}
                <span>{toast.text}</span>
              </div>
            )}
            <button
              type="button"
              onClick={() => api.windowMinimize()}
              className="rounded-lg p-1.5 text-slate-400 transition hover:bg-slate-200/70 hover:text-slate-700 dark:hover:bg-slate-800"
              title="最小化"
            >
              <Minus className="h-4 w-4" />
            </button>
            <button
              type="button"
              onClick={() => api.windowHide()}
              className="rounded-lg p-1.5 text-slate-400 transition hover:bg-rose-500/15 hover:text-rose-500"
              title="隐藏到托盘"
            >
              <X className="h-4 w-4" />
            </button>
          </div>
        </div>

        {/* Main Body: Left Sidebar + Right Workspace */}
        <div className="flex min-h-0 flex-1">
          {/* Left Rail */}
          <aside className="flex w-[208px] shrink-0 flex-col justify-between border-r border-slate-100 bg-slate-50/50 p-3 dark:border-slate-800 dark:bg-slate-950/35">
            <div className="space-y-1">
              <div className="mb-3 rounded-xl border border-slate-200/80 bg-white px-3 py-2.5 dark:border-slate-800 dark:bg-slate-900">
                <div className="flex items-center gap-2 text-[12px] font-medium">
                  <span
                    className={`h-2 w-2 rounded-full ${
                      payload.settings.enabled
                        ? "bg-emerald-500 shadow-[0_0_8px_rgba(16,185,129,0.7)]"
                        : "bg-slate-400"
                    }`}
                  />
                  <span>{payload.settings.enabled ? "极速划词运行中" : "划词已暂停"}</span>
                </div>
                <div className="mt-1 text-[11px] text-slate-400">
                  快捷键：{payload.settings.hotkey}
                </div>
              </div>

              {(
                [
                  { id: "providers", label: "模型与 API", icon: Cpu, badge: hasAnyKey ? undefined : "待配置" },
                  { id: "skills", label: "技能与提示词", icon: Sparkles, badge: `${payload.settings.skills.filter((s) => s.isEnabled).length}` },
                  { id: "general", label: "常规与划词", icon: SlidersHorizontal },
                  { id: "history", label: "最近记录", icon: History },
                ] as const
              ).map((item) => {
                const Icon = item.icon;
                const active = activeTab === item.id;
                return (
                  <button
                    key={item.id}
                    type="button"
                    onClick={() => {
                      setActiveTab(item.id);
                      if (item.id === "history") loadHistory(historyQuery);
                    }}
                    className={`flex w-full items-center justify-between rounded-xl px-3 py-2.5 text-[13px] font-medium transition ${
                      active
                        ? "bg-brand-600 text-white shadow-sm"
                        : "text-slate-600 hover:bg-slate-200/60 hover:text-slate-900 dark:text-slate-300 dark:hover:bg-slate-800 dark:hover:text-white"
                    }`}
                  >
                    <span className="flex items-center gap-2.5">
                      <Icon className="h-4 w-4" />
                      {item.label}
                    </span>
                    {"badge" in item && item.badge && (
                      <span
                        className={`rounded-md px-1.5 py-0.5 text-[10px] font-semibold ${
                          active
                            ? "bg-white/20 text-white"
                            : item.badge === "待配置"
                              ? "bg-amber-500/15 text-amber-600 dark:text-amber-400"
                              : "bg-slate-200/80 text-slate-500 dark:bg-slate-800 dark:text-slate-400"
                        }`}
                      >
                        {item.badge}
                      </span>
                    )}
                  </button>
                );
              })}
            </div>

            <div className="space-y-1.5 border-t border-slate-200/70 pt-3 dark:border-slate-800">
              <button
                type="button"
                onClick={() =>
                  api
                    .triggerDemoSelection(
                      "帮我把这段口语改写成发给AI的专业提示词：总结这篇论文的创新点和方法局限，尽量简洁分点输出"
                    )
                    .catch(() => {})
                }
                className="flex w-full items-center justify-center gap-1.5 rounded-xl border border-brand-500/35 bg-brand-500/10 px-3 py-2 text-[12px] font-medium text-brand-700 transition hover:bg-brand-500/20 dark:text-brand-300"
              >
                <Play className="h-3.5 w-3.5" />
                预览划词浮条
              </button>
              <button
                type="button"
                onClick={() => api.quitApp().catch(() => {})}
                className="flex w-full items-center justify-center gap-1.5 rounded-xl border border-slate-200/80 px-3 py-1.5 text-[11.5px] font-medium text-slate-500 transition hover:border-rose-300 hover:bg-rose-500/10 hover:text-rose-600 dark:border-slate-800 dark:text-slate-400 dark:hover:border-rose-500/30 dark:hover:text-rose-400"
              >
                <Power className="h-3.5 w-3.5" />
                退出后台程序
              </button>
              <div className="flex items-center justify-center gap-1 pt-0.5 text-[10.5px] text-slate-400">
                <ShieldCheck className="h-3 w-3 text-emerald-500" />
                密钥仅存本机 Windows 凭据库
              </div>
            </div>
          </aside>

          {/* Right Content Area */}
          <main className="min-w-0 flex-1 overflow-y-auto p-5">
            {payload.lowIntegrity && (
              <div className="mb-4 flex items-start gap-2.5 rounded-2xl border border-amber-400/50 bg-amber-50/90 px-4 py-3 text-[12px] leading-relaxed text-amber-950 dark:border-amber-500/40 dark:bg-amber-950/35 dark:text-amber-200">
                <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0 text-amber-600 dark:text-amber-400" />
                <div>
                  <span className="font-semibold">
                    检测到当前程序运行在 Windows 低完整性（Low Integrity）环境：
                  </span>
                  系统会拦截桌面托盘图标与跨软件划词（UIPI 隔离）。请将整个程序目录复制到常规文件夹（例如{" "}
                  <code className="rounded bg-amber-200/60 px-1 font-mono dark:bg-amber-900/60">
                    D:\Apps\ZealToolsAI\
                  </code>
                  ）后再双击启动。
                </div>
              </div>
            )}
            {/* TAB 1: PROVIDERS */}
            {activeTab === "providers" && (
              <div className="space-y-4">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div>
                    <h2 className="text-[16px] font-semibold">模型与 API 配置</h2>
                    <p className="mt-0.5 text-[12px] text-slate-500 dark:text-slate-400">
                      内置 DeepSeek 极速直连（支持 deepseek-chat 与 R1 深度思考），同时支持添加任意 OpenAI 兼容接口
                    </p>
                  </div>
                  <div className="flex items-center gap-2">
                    <button
                      type="button"
                      onClick={() => startNewProvider("deep_seek")}
                      className="flex items-center gap-1 rounded-xl bg-brand-600 px-3 py-1.5 text-[12px] font-medium text-white shadow-sm transition hover:bg-brand-700"
                    >
                      <Plus className="h-3.5 w-3.5" />
                      新增 DeepSeek
                    </button>
                    <button
                      type="button"
                      onClick={() => startNewProvider("open_ai_compatible")}
                      className="flex items-center gap-1 rounded-xl border border-slate-200 bg-white px-3 py-1.5 text-[12px] font-medium text-slate-700 transition hover:border-brand-400 dark:border-slate-700 dark:bg-slate-800 dark:text-slate-200"
                    >
                      <Plus className="h-3.5 w-3.5" />
                      自定义兼容厂商
                    </button>
                  </div>
                </div>

                {!hasAnyKey && (
                  <div className="flex items-center gap-3 rounded-2xl border border-brand-500/30 bg-brand-50/70 px-4 py-3 text-[12.5px] text-brand-900 dark:bg-brand-500/10 dark:text-brand-200">
                    <KeyRound className="h-5 w-5 shrink-0 text-brand-600 dark:text-brand-400" />
                    <div>
                      <span className="font-semibold">首次使用只需一步：</span>
                      在下方填入你的 DeepSeek API Key，点击「保存配置」并「测试连接」即可在任意应用中划词使用。
                    </div>
                  </div>
                )}

                <div className="grid grid-cols-12 gap-4">
                  {/* Left: Profile List */}
                  <div className="col-span-5 space-y-2">
                    {payload.providers.map((p) => {
                      const selected = editingProviderId === p.id;
                      const testOut = testResults[p.id];
                      return (
                        <div
                          key={p.id}
                          onClick={() => selectProvider(p)}
                          className={`cursor-pointer rounded-2xl border p-3 transition ${
                            selected
                              ? "border-brand-500 bg-brand-50/40 ring-2 ring-brand-500/15 dark:bg-brand-500/10"
                              : "border-slate-200/80 bg-white hover:border-slate-300 dark:border-slate-800 dark:bg-slate-800/40"
                          }`}
                        >
                          <div className="flex items-start justify-between gap-2">
                            <div className="min-w-0">
                              <div className="flex items-center gap-1.5">
                                <span className="truncate text-[13px] font-semibold">
                                  {p.displayName}
                                </span>
                                {p.isDefault && (
                                  <span className="rounded bg-brand-600 px-1.5 py-0.5 text-[10px] font-semibold text-white">
                                    默认
                                  </span>
                                )}
                              </div>
                              <div className="mt-0.5 truncate font-mono text-[11px] text-slate-500 dark:text-slate-400">
                                {p.model}
                              </div>
                            </div>
                            <span
                              className={`shrink-0 rounded-full px-2 py-0.5 text-[10.5px] font-medium ${
                                p.hasApiKey
                                  ? "bg-emerald-500/12 text-emerald-700 dark:text-emerald-300"
                                  : "bg-amber-500/15 text-amber-700 dark:text-amber-300"
                              }`}
                            >
                              {p.hasApiKey ? "密钥就绪" : "未填密钥"}
                            </span>
                          </div>

                          <div className="mt-2.5 flex items-center justify-between gap-1 border-t border-slate-100 pt-2 dark:border-slate-800">
                            <div className="flex items-center gap-1">
                              {!p.isDefault && (
                                <button
                                  type="button"
                                  onClick={(e) => {
                                    e.stopPropagation();
                                    handleSetDefaultProvider(p.id);
                                  }}
                                  className="flex items-center gap-0.5 rounded-lg px-2 py-1 text-[11px] text-slate-500 hover:bg-slate-100 hover:text-brand-600 dark:hover:bg-slate-800"
                                >
                                  <Star className="h-3 w-3" />
                                  设为默认
                                </button>
                              )}
                              <button
                                type="button"
                                disabled={testingId === p.id}
                                onClick={(e) => {
                                  e.stopPropagation();
                                  handleTestProvider(p.id);
                                }}
                                className="rounded-lg bg-slate-100 px-2 py-1 text-[11px] font-medium text-slate-700 transition hover:bg-brand-500 hover:text-white disabled:opacity-50 dark:bg-slate-800 dark:text-slate-200"
                              >
                                {testingId === p.id ? "测试中…" : "测试连接"}
                              </button>
                            </div>
                            <button
                              type="button"
                              onClick={(e) => {
                                e.stopPropagation();
                                handleDeleteProvider(p.id);
                              }}
                              title="删除此配置"
                              className="rounded-lg p-1 text-slate-400 hover:bg-rose-500/15 hover:text-rose-500"
                            >
                              <Trash2 className="h-3.5 w-3.5" />
                            </button>
                          </div>

                          {testOut && (
                            <div
                              className={`mt-2 rounded-lg px-2 py-1 text-[11px] ${
                                testOut.success
                                  ? "bg-emerald-500/10 text-emerald-700 dark:text-emerald-300"
                                  : "bg-rose-500/10 text-rose-600 dark:text-rose-300"
                              }`}
                            >
                              {testOut.message}
                            </div>
                          )}
                        </div>
                      );
                    })}

                    <div className="pt-2">
                      <button
                        type="button"
                        onClick={handleDeleteAllCreds}
                        className="text-[11.5px] text-slate-400 underline-offset-2 hover:text-rose-500 hover:underline"
                      >
                        {confirmClearCreds
                          ? "再次点击确认清空全部本地保存的 API Key"
                          : "清空全部 Windows 凭据库中的密钥"}
                      </button>
                    </div>
                  </div>

                  {/* Right: Provider Editor Form */}
                  <div className="col-span-7 rounded-2xl border border-slate-200/80 bg-slate-50/50 p-3.5 dark:border-slate-800 dark:bg-slate-800/30">
                    <div className="mb-2.5 flex items-center justify-between">
                      <h3 className="text-[13.5px] font-semibold">
                        {editingProviderId ? "编辑模型配置" : "新建模型配置"}
                      </h3>
                      <span className="rounded-md bg-slate-200/70 px-2 py-0.5 text-[11px] font-medium text-slate-600 dark:bg-slate-700 dark:text-slate-300">
                        {provKind === "deep_seek" ? "DeepSeek 官方协议" : "OpenAI 兼容协议"}
                      </span>
                    </div>

                    <div className="space-y-2.5">
                      <div className="grid grid-cols-2 gap-2.5">
                        <div>
                          <label className="mb-1 block text-[11.5px] font-medium text-slate-500">
                            显示名称
                          </label>
                          <input
                            value={provName}
                            onChange={(e) => setProvName(e.target.value)}
                            placeholder="例如 DeepSeek 官方"
                            className="w-full rounded-xl border border-slate-200 bg-white px-3 py-1.5 text-[12.5px] outline-none focus:border-brand-500 dark:border-slate-700 dark:bg-slate-900"
                          />
                        </div>
                        <div>
                          <label className="mb-1 block text-[11.5px] font-medium text-slate-500">
                            接口类型
                          </label>
                          <select
                            value={provKind}
                            onChange={(e) => {
                              const k = e.target.value as ProviderKind;
                              setProvKind(k);
                              if (k === "deep_seek") {
                                setProvBaseUrl("https://api.deepseek.com");
                                if (!provModel.startsWith("deepseek")) {
                                  setProvModel("deepseek-chat");
                                }
                              }
                            }}
                            className="w-full rounded-xl border border-slate-200 bg-white px-3 py-1.5 text-[12.5px] outline-none focus:border-brand-500 dark:border-slate-700 dark:bg-slate-900"
                          >
                            <option value="deep_seek">DeepSeek（推荐）</option>
                            <option value="open_ai_compatible">OpenAI 兼容（其他厂商）</option>
                          </select>
                        </div>
                      </div>

                      <div>
                        <label className="mb-1 block text-[11.5px] font-medium text-slate-500">
                          Base URL
                        </label>
                        <input
                          value={provBaseUrl}
                          onChange={(e) => setProvBaseUrl(e.target.value)}
                          placeholder="https://api.deepseek.com"
                          className="w-full rounded-xl border border-slate-200 bg-white px-3 py-1.5 font-mono text-[12px] outline-none focus:border-brand-500 dark:border-slate-700 dark:bg-slate-900"
                        />
                        <p className="mt-0.5 text-[10.5px] text-slate-400">
                          DeepSeek 填写 https://api.deepseek.com 即可，也兼容完整 /chat/completions 地址
                        </p>
                      </div>

                      <div>
                        <label className="mb-1 block text-[11.5px] font-medium text-slate-500">
                          模型名称
                        </label>
                        <input
                          value={provModel}
                          onChange={(e) => setProvModel(e.target.value)}
                          placeholder="deepseek-chat"
                          className="w-full rounded-xl border border-slate-200 bg-white px-3 py-1.5 font-mono text-[12px] outline-none focus:border-brand-500 dark:border-slate-700 dark:bg-slate-900"
                        />
                        {provKind === "deep_seek" && (
                          <div className="mt-1.5 flex flex-wrap gap-1.5">
                            {DEEPSEEK_MODELS.map((m) => (
                              <button
                                key={m.id}
                                type="button"
                                onClick={() => setProvModel(m.id)}
                                className={`rounded-lg px-2 py-0.5 text-[11px] transition ${
                                  provModel === m.id
                                    ? "bg-brand-600 text-white"
                                    : "bg-slate-200/70 text-slate-600 hover:bg-slate-300/70 dark:bg-slate-800 dark:text-slate-300"
                                }`}
                              >
                                {m.label}
                              </button>
                            ))}
                          </div>
                        )}
                      </div>

                      <div>
                        <div className="mb-1 flex items-center justify-between">
                          <label className="text-[11.5px] font-medium text-slate-500">
                            API Key（仅写入 Windows 凭据库，绝不回显明文）
                          </label>
                          {editingProviderView?.hasApiKey && (
                            <button
                              type="button"
                              onClick={() => handleDeleteProviderCred(editingProviderView.id)}
                              className="text-[11px] text-rose-500 hover:underline"
                            >
                              清除当前密钥
                            </button>
                          )}
                        </div>
                        <input
                          type="password"
                          value={provApiKey}
                          onChange={(e) => {
                            setProvApiKey(e.target.value);
                            if (e.target.value.trim()) setProvReplaceKey(true);
                          }}
                          placeholder={
                            editingProviderView?.hasApiKey
                              ? "已安全保存（留空保持不变，输入新密钥则更新）"
                              : "输入 sk-... API Key"
                          }
                          className="w-full rounded-xl border border-slate-200 bg-white px-3 py-1.5 font-mono text-[12px] outline-none focus:border-brand-500 dark:border-slate-700 dark:bg-slate-900"
                        />
                      </div>

                      <div className="flex flex-wrap items-center justify-between gap-2 pt-1">
                        <div className="flex items-center gap-4 text-[12px]">
                          <label className="flex cursor-pointer items-center gap-1.5">
                            <input
                              type="checkbox"
                              checked={provEnabled}
                              onChange={(e) => setProvEnabled(e.target.checked)}
                              className="h-3.5 w-3.5 rounded border-slate-300 accent-brand-600"
                            />
                            启用此配置
                          </label>
                          <label className="flex cursor-pointer items-center gap-1.5">
                            <input
                              type="checkbox"
                              checked={provSetDefault}
                              onChange={(e) => setProvSetDefault(e.target.checked)}
                              className="h-3.5 w-3.5 rounded border-slate-300 accent-brand-600"
                            />
                            设为默认模型
                          </label>
                        </div>

                        <div className="flex items-center gap-2">
                          {editingProviderId && (
                            <button
                              type="button"
                              disabled={testingId === editingProviderId}
                              onClick={() => handleTestProvider(editingProviderId)}
                              className="rounded-xl border border-slate-200 bg-white px-3 py-1.5 text-[12px] font-medium text-slate-700 transition hover:border-brand-400 disabled:opacity-50 dark:border-slate-700 dark:bg-slate-800 dark:text-slate-200"
                            >
                              {testingId === editingProviderId ? "测试中…" : "测试连接"}
                            </button>
                          )}
                          <button
                            type="button"
                            onClick={handleSaveProvider}
                            className="flex items-center gap-1.5 rounded-xl bg-brand-600 px-3.5 py-1.5 text-[12px] font-medium text-white shadow-sm transition hover:bg-brand-700"
                          >
                            <Save className="h-3.5 w-3.5" />
                            保存模型配置
                          </button>
                        </div>
                      </div>
                    </div>
                  </div>
                </div>
              </div>
            )}

            {/* TAB 2: SKILLS & PROMPTS */}
            {activeTab === "skills" && (
              <div className="space-y-4">
                <div className="flex items-center justify-between">
                  <div>
                    <h2 className="text-[16px] font-semibold">技能与提示词工作台</h2>
                    <p className="mt-0.5 text-[12px] text-slate-500 dark:text-slate-400">
                      前 5 个已启用技能直接出现在划词极速浮条，可任意定制「口语转专业提示词」、翻译、审稿等专属技能
                    </p>
                  </div>
                  <button
                    type="button"
                    onClick={handleNewSkill}
                    className="flex items-center gap-1 rounded-xl bg-brand-600 px-3 py-1.5 text-[12px] font-medium text-white shadow-sm transition hover:bg-brand-700"
                  >
                    <Plus className="h-3.5 w-3.5" />
                    新建自定义技能
                  </button>
                </div>

                <div className="grid grid-cols-12 gap-4">
                  {/* Left: Skill List */}
                  <div className="col-span-5 space-y-1.5">
                    {payload.settings.skills.map((sk, idx) => {
                      const active = selectedSkillId === sk.id;
                      return (
                        <div
                          key={sk.id}
                          onClick={() => handleSelectSkill(sk)}
                          className={`flex cursor-pointer items-center justify-between gap-2 rounded-xl border px-3 py-2 transition ${
                            active
                              ? "border-brand-500 bg-brand-50/45 ring-2 ring-brand-500/15 dark:bg-brand-500/10"
                              : "border-slate-200/80 bg-white hover:border-slate-300 dark:border-slate-800 dark:bg-slate-800/40"
                          }`}
                        >
                          <div className="flex min-w-0 items-center gap-2.5">
                            <div
                              className={`flex h-7 w-7 shrink-0 items-center justify-center rounded-lg ${
                                sk.isEnabled
                                  ? "bg-brand-500/12 text-brand-600 dark:text-brand-400"
                                  : "bg-slate-100 text-slate-400 dark:bg-slate-800"
                              }`}
                            >
                              <SkillIcon name={sk.icon} className="h-3.5 w-3.5" />
                            </div>
                            <div className="min-w-0">
                              <div className="flex items-center gap-1.5">
                                <span
                                  className={`truncate text-[12.5px] font-semibold ${
                                    !sk.isEnabled ? "text-slate-400 line-through" : ""
                                  }`}
                                >
                                  {sk.name}
                                </span>
                                {sk.isEnabled && idx < 5 && (
                                  <span className="rounded bg-sky-500/12 px-1 py-0.5 text-[9.5px] font-medium text-sky-600 dark:text-sky-400">
                                    浮条
                                  </span>
                                )}
                              </div>
                              <div className="truncate text-[11px] text-slate-400">
                                {sk.origin === "built_in" ? "内置" : "自定义"}
                                {sk.providerId ? " · 专属模型" : ""}
                              </div>
                            </div>
                          </div>

                          <div
                            className="flex shrink-0 items-center gap-0.5"
                            onClick={(e) => e.stopPropagation()}
                          >
                            <button
                              type="button"
                              disabled={idx === 0}
                              onClick={() => handleMoveSkill(idx, -1)}
                              className="rounded p-1 text-slate-400 hover:bg-slate-100 hover:text-slate-700 disabled:opacity-25 dark:hover:bg-slate-700"
                              title="上移"
                            >
                              <ArrowUp className="h-3.5 w-3.5" />
                            </button>
                            <button
                              type="button"
                              disabled={idx === payload.settings.skills.length - 1}
                              onClick={() => handleMoveSkill(idx, 1)}
                              className="rounded p-1 text-slate-400 hover:bg-slate-100 hover:text-slate-700 disabled:opacity-25 dark:hover:bg-slate-700"
                              title="下移"
                            >
                              <ArrowDown className="h-3.5 w-3.5" />
                            </button>
                            <button
                              type="button"
                              onClick={() => handleToggleSkillEnabled(sk)}
                              title={sk.isEnabled ? "停用" : "启用"}
                              className={`ml-1 h-5 w-9 rounded-full p-0.5 transition ${
                                sk.isEnabled ? "bg-brand-500" : "bg-slate-300 dark:bg-slate-700"
                              }`}
                            >
                              <div
                                className={`h-4 w-4 rounded-full bg-white shadow transition-transform ${
                                  sk.isEnabled ? "translate-x-4" : "translate-x-0"
                                }`}
                              />
                            </button>
                          </div>
                        </div>
                      );
                    })}
                  </div>

                  {/* Right: Prompt Workbench Editor */}
                  <div className="col-span-7 space-y-3 rounded-2xl border border-slate-200/80 bg-slate-50/50 p-4 dark:border-slate-800 dark:bg-slate-800/30">
                    <div className="grid grid-cols-2 gap-3">
                      <div>
                        <label className="mb-1 block text-[11.5px] font-medium text-slate-500">
                          技能名称（1–20 字）
                        </label>
                        <input
                          value={skillDraft.name}
                          onChange={(e) =>
                            setSkillDraft((prev) => ({ ...prev, name: e.target.value }))
                          }
                          className="w-full rounded-xl border border-slate-200 bg-white px-3 py-1.5 text-[12.5px] outline-none focus:border-brand-500 dark:border-slate-700 dark:bg-slate-900"
                        />
                      </div>
                      <div>
                        <label className="mb-1 block text-[11.5px] font-medium text-slate-500">
                          执行方式
                        </label>
                        <select
                          value={skillDraft.executionMode}
                          onChange={(e) =>
                            setSkillDraft((prev) => ({
                              ...prev,
                              executionMode: e.target.value as SkillExecutionMode,
                            }))
                          }
                          className="w-full rounded-xl border border-slate-200 bg-white px-3 py-1.5 text-[12.5px] outline-none focus:border-brand-500 dark:border-slate-700 dark:bg-slate-900"
                        >
                          <option value="stream_result">点击即流式生成结果</option>
                          <option value="open_free_ask">打开自由提问框（不自动发请求）</option>
                        </select>
                      </div>
                    </div>

                    <div className="grid grid-cols-2 gap-3">
                      <div>
                        <label className="mb-1 block text-[11.5px] font-medium text-slate-500">
                          简要说明（悬停提示）
                        </label>
                        <input
                          value={skillDraft.description}
                          onChange={(e) =>
                            setSkillDraft((prev) => ({ ...prev, description: e.target.value }))
                          }
                          className="w-full rounded-xl border border-slate-200 bg-white px-3 py-1.5 text-[12px] outline-none focus:border-brand-500 dark:border-slate-700 dark:bg-slate-900"
                        />
                      </div>
                      <div>
                        <label className="mb-1 block text-[11.5px] font-medium text-slate-500">
                          指定模型（可选）
                        </label>
                        <select
                          value={skillDraft.providerId ?? ""}
                          onChange={(e) =>
                            setSkillDraft((prev) => ({
                              ...prev,
                              providerId: e.target.value || null,
                            }))
                          }
                          className="w-full rounded-xl border border-slate-200 bg-white px-3 py-1.5 text-[12px] outline-none focus:border-brand-500 dark:border-slate-700 dark:bg-slate-900"
                        >
                          <option value="">跟随全局默认模型</option>
                          {payload.providers.map((p) => (
                            <option key={p.id} value={p.id}>
                              {p.displayName} ({p.model})
                            </option>
                          ))}
                        </select>
                      </div>
                    </div>

                    <div>
                      <label className="mb-1 block text-[11.5px] font-medium text-slate-500">
                        图标
                      </label>
                      <div className="flex flex-wrap gap-1.5">
                        {payload.iconCatalog.map((iconKey) => (
                          <button
                            key={iconKey}
                            type="button"
                            onClick={() =>
                              setSkillDraft((prev) => ({ ...prev, icon: iconKey }))
                            }
                            className={`flex h-8 w-8 items-center justify-center rounded-lg border transition ${
                              skillDraft.icon === iconKey
                                ? "border-brand-500 bg-brand-500 text-white"
                                : "border-slate-200 bg-white text-slate-600 hover:border-brand-400 dark:border-slate-700 dark:bg-slate-900 dark:text-slate-300"
                            }`}
                          >
                            <SkillIcon name={iconKey} className="h-4 w-4" />
                          </button>
                        ))}
                      </div>
                    </div>

                    <div>
                      <label className="mb-1 block text-[11.5px] font-medium text-slate-500">
                        System Prompt（角色设定、专业约束与输出规范，可选）
                      </label>
                      <textarea
                        rows={3}
                        value={skillDraft.systemPrompt}
                        onChange={(e) =>
                          setSkillDraft((prev) => ({ ...prev, systemPrompt: e.target.value }))
                        }
                        placeholder="定义专家角色、思考框架、输出风格要求…"
                        className="w-full rounded-xl border border-slate-200 bg-white px-3 py-2 text-[12px] leading-relaxed outline-none focus:border-brand-500 dark:border-slate-700 dark:bg-slate-900"
                      />
                    </div>

                    <div>
                      <div className="mb-1 flex items-center justify-between">
                        <label className="text-[11.5px] font-medium text-slate-500">
                          User Prompt 模板（必须包含 {"{selection}"}）
                        </label>
                        <button
                          type="button"
                          onClick={() =>
                            setSkillDraft((prev) => ({
                              ...prev,
                              promptTemplate: `${prev.promptTemplate}\n{selection}`,
                            }))
                          }
                          className="rounded-md bg-brand-500/10 px-2 py-0.5 font-mono text-[11px] font-medium text-brand-700 hover:bg-brand-500/20 dark:text-brand-300"
                        >
                          + 插入 {"{selection}"}
                        </button>
                      </div>
                      <textarea
                        rows={4}
                        value={skillDraft.promptTemplate}
                        onChange={(e) =>
                          setSkillDraft((prev) => ({
                            ...prev,
                            promptTemplate: e.target.value,
                          }))
                        }
                        className="w-full rounded-xl border border-slate-200 bg-white px-3 py-2 font-mono text-[12px] leading-relaxed outline-none focus:border-brand-500 dark:border-slate-700 dark:bg-slate-900"
                      />
                    </div>

                    <div className="flex flex-wrap items-center justify-between gap-2 pt-1">
                      <div className="flex items-center gap-2">
                        <button
                          type="button"
                          onClick={handleSaveSkill}
                          className="flex items-center gap-1.5 rounded-xl bg-brand-600 px-4 py-2 text-[12.5px] font-medium text-white shadow-sm transition hover:bg-brand-700"
                        >
                          <Save className="h-3.5 w-3.5" />
                          保存技能
                        </button>
                        {skillDraft.origin === "built_in" && skillDraft.id && (
                          <button
                            type="button"
                            onClick={() => handleRestoreSkill(skillDraft.id)}
                            className="flex items-center gap-1 rounded-xl border border-slate-200 bg-white px-3 py-2 text-[12px] text-slate-600 hover:border-slate-300 dark:border-slate-700 dark:bg-slate-800 dark:text-slate-300"
                          >
                            <RotateCcw className="h-3.5 w-3.5" />
                            恢复默认
                          </button>
                        )}
                      </div>
                      {skillDraft.origin === "custom" && skillDraft.id && (
                        <button
                          type="button"
                          onClick={() => handleDeleteSkill(skillDraft.id)}
                          className="flex items-center gap-1 rounded-xl px-3 py-2 text-[12px] text-rose-500 hover:bg-rose-500/10"
                        >
                          <Trash2 className="h-3.5 w-3.5" />
                          删除技能
                        </button>
                      )}
                    </div>
                  </div>
                </div>
              </div>
            )}

            {/* TAB 3: GENERAL & FAST SELECTION */}
            {activeTab === "general" && (
              <div className="max-w-2xl space-y-5">
                <div>
                  <h2 className="text-[16px] font-semibold">常规与极速划词设置</h2>
                  <p className="mt-0.5 text-[12px] text-slate-500 dark:text-slate-400">
                    Rust 原生低级钩子 + COM UIA 直读 + 4ms 序列号剪贴板回退，毫秒级响应且不破坏原剪贴板
                  </p>
                </div>

                {/* Core Toggles */}
                <div className="divide-y divide-slate-100 rounded-2xl border border-slate-200/80 bg-white dark:divide-slate-800 dark:border-slate-800 dark:bg-slate-800/35">
                  {[
                    {
                      key: "enabled" as const,
                      title: "启用 ZealTools AI 助手",
                      desc: "总开关，停用后将暂停全局快捷键与鼠标划词监听",
                    },
                    {
                      key: "autoPopupEnabled" as const,
                      title: "鼠标划词后自动弹出浮层",
                      desc: "支持拖选、双击选词；自动过滤窗口标题栏、滚动条和普通单击",
                    },
                    {
                      key: "startWithWindows" as const,
                      title: "开机自动启动",
                      desc: "登录 Windows 后自动常驻系统托盘，随时响应划词",
                    },
                  ].map((row) => (
                    <div
                      key={row.key}
                      className="flex items-center justify-between px-4 py-3"
                    >
                      <div>
                        <div className="text-[13px] font-medium">{row.title}</div>
                        <div className="text-[11.5px] text-slate-400">{row.desc}</div>
                      </div>
                      <button
                        type="button"
                        onClick={() =>
                          setGenDraft((prev) => ({ ...prev, [row.key]: !prev[row.key] }))
                        }
                        className={`h-6 w-11 rounded-full p-0.5 transition ${
                          genDraft[row.key]
                            ? "bg-brand-500"
                            : "bg-slate-300 dark:bg-slate-700"
                        }`}
                      >
                        <div
                          className={`h-5 w-5 rounded-full bg-white shadow transition-transform ${
                            genDraft[row.key] ? "translate-x-5" : "translate-x-0"
                          }`}
                        />
                      </button>
                    </div>
                  ))}
                </div>

                {/* Toolbar Style Selector */}
                <div>
                  <label className="mb-2 block text-[12.5px] font-semibold">
                    划词浮层形态
                  </label>
                  <div className="grid grid-cols-2 gap-3">
                    {(
                      [
                        {
                          id: "quick_bar",
                          title: "极速快捷浮条（推荐）",
                          desc: "松手直出前 5 个核心技能，单击即出结果，比二级菜单少一步",
                        },
                        {
                          id: "mini_dot",
                          title: "极简小圆点（类似 YOLO）",
                          desc: "仅在选区末端显示精致小图标，悬停或点击展开纵向菜单",
                        },
                      ] as const
                    ).map((card) => (
                      <button
                        key={card.id}
                        type="button"
                        onClick={() =>
                          setGenDraft((prev) => ({ ...prev, toolbarStyle: card.id }))
                        }
                        className={`rounded-2xl border p-3.5 text-left transition ${
                          genDraft.toolbarStyle === card.id
                            ? "border-brand-500 bg-brand-50/45 ring-2 ring-brand-500/15 dark:bg-brand-500/10"
                            : "border-slate-200/80 bg-white hover:border-slate-300 dark:border-slate-800 dark:bg-slate-800/35"
                        }`}
                      >
                        <div className="flex items-center justify-between text-[13px] font-semibold">
                          <span>{card.title}</span>
                          {genDraft.toolbarStyle === card.id && (
                            <Check className="h-4 w-4 text-brand-600" />
                          )}
                        </div>
                        <p className="mt-1 text-[11.5px] leading-relaxed text-slate-500 dark:text-slate-400">
                          {card.desc}
                        </p>
                      </button>
                    ))}
                  </div>
                </div>

                {/* Hotkey, Translation & Theme */}
                <div className="grid grid-cols-3 gap-3">
                  <div>
                    <label className="mb-1 block text-[12px] font-medium text-slate-500">
                      手动触发全局快捷键
                    </label>
                    <input
                      readOnly
                      value={recordingHotkey ? "请按下组合键…" : genDraft.hotkey}
                      onFocus={() => setRecordingHotkey(true)}
                      onBlur={() => setRecordingHotkey(false)}
                      onKeyDown={handleHotkeyCapture}
                      className={`w-full cursor-pointer rounded-xl border px-3 py-2 font-mono text-[12.5px] outline-none ${
                        recordingHotkey
                          ? "border-brand-500 bg-brand-50/50 ring-2 ring-brand-500/20 dark:bg-brand-500/15"
                          : "border-slate-200 bg-white dark:border-slate-700 dark:bg-slate-900"
                      }`}
                    />
                  </div>
                  <div>
                    <label className="mb-1 block text-[12px] font-medium text-slate-500">
                      翻译默认目标语言
                    </label>
                    <select
                      value={genDraft.translationTarget}
                      onChange={(e) =>
                        setGenDraft((prev) => ({
                          ...prev,
                          translationTarget: e.target.value,
                        }))
                      }
                      className="w-full rounded-xl border border-slate-200 bg-white px-3 py-2 text-[12.5px] outline-none focus:border-brand-500 dark:border-slate-700 dark:bg-slate-900"
                    >
                      <option value="auto">自动（中↔英互译）</option>
                      <option value="简体中文">简体中文</option>
                      <option value="英文">英文</option>
                      <option value="地道学术英文">地道学术英文</option>
                      <option value="日语">日语</option>
                    </select>
                  </div>
                  <div>
                    <label className="mb-1 block text-[12px] font-medium text-slate-500">
                      外观主题
                    </label>
                    <select
                      value={genDraft.theme}
                      onChange={(e) =>
                        setGenDraft((prev) => ({
                          ...prev,
                          theme: e.target.value as ThemeMode,
                        }))
                      }
                      className="w-full rounded-xl border border-slate-200 bg-white px-3 py-2 text-[12.5px] outline-none focus:border-brand-500 dark:border-slate-700 dark:bg-slate-900"
                    >
                      <option value="system">跟随 Windows 系统</option>
                      <option value="light">浅色模式</option>
                      <option value="dark">深色模式</option>
                    </select>
                  </div>
                </div>

                {/* App Filtering */}
                <div className="space-y-2.5 rounded-2xl border border-slate-200/80 bg-slate-50/50 p-4 dark:border-slate-800 dark:bg-slate-800/30">
                  <div className="flex items-center justify-between">
                    <span className="text-[12.5px] font-semibold">自动弹出应用范围</span>
                    <select
                      value={genDraft.appFilterMode}
                      onChange={(e) =>
                        setGenDraft((prev) => ({
                          ...prev,
                          appFilterMode: e.target.value as AppFilterMode,
                        }))
                      }
                      className="rounded-lg border border-slate-200 bg-white px-2.5 py-1 text-[12px] outline-none dark:border-slate-700 dark:bg-slate-900"
                    >
                      <option value="all">全部应用生效</option>
                      <option value="blocklist">排除列表中的软件（黑名单）</option>
                      <option value="allowlist">仅列表中的软件生效（白名单）</option>
                    </select>
                  </div>

                  {genDraft.appFilterMode !== "all" && (
                    <>
                      <div className="flex gap-2">
                        <input
                          value={newProcessName}
                          onChange={(e) => setNewProcessName(e.target.value)}
                          onKeyDown={(e) => {
                            if (e.key === "Enter") addProcessChip(newProcessName);
                          }}
                          placeholder="输入进程名（不含 .exe），如 chrome、WINWORD"
                          className="flex-1 rounded-xl border border-slate-200 bg-white px-3 py-1.5 text-[12px] outline-none focus:border-brand-500 dark:border-slate-700 dark:bg-slate-900"
                        />
                        <button
                          type="button"
                          onClick={() => addProcessChip(newProcessName)}
                          className="rounded-xl bg-slate-800 px-3 py-1.5 text-[12px] font-medium text-white hover:bg-slate-700 dark:bg-slate-700"
                        >
                          添加
                        </button>
                      </div>
                      <div className="flex flex-wrap gap-1.5">
                        {QUICK_APPS.map((a) => (
                          <button
                            key={a}
                            type="button"
                            onClick={() => addProcessChip(a)}
                            className="rounded-lg border border-slate-200 bg-white px-2 py-0.5 text-[11px] text-slate-500 hover:border-brand-400 hover:text-brand-600 dark:border-slate-700 dark:bg-slate-900"
                          >
                            + {a}
                          </button>
                        ))}
                      </div>
                      <div className="flex flex-wrap gap-1.5 pt-1">
                        {genDraft.appFilterProcesses.map((proc) => (
                          <span
                            key={proc}
                            className="flex items-center gap-1 rounded-lg bg-brand-500/12 px-2.5 py-1 text-[11.5px] font-medium text-brand-700 dark:text-brand-300"
                          >
                            {proc}
                            <button
                              type="button"
                              onClick={() =>
                                setGenDraft((prev) => ({
                                  ...prev,
                                  appFilterProcesses: prev.appFilterProcesses.filter(
                                    (x) => x !== proc
                                  ),
                                }))
                              }
                            >
                              <X className="h-3 w-3" />
                            </button>
                          </span>
                        ))}
                      </div>
                    </>
                  )}
                </div>

                <button
                  type="button"
                  onClick={handleSaveGeneral}
                  className="flex items-center gap-1.5 rounded-xl bg-brand-600 px-5 py-2.5 text-[13px] font-medium text-white shadow-sm transition hover:bg-brand-700"
                >
                  <Save className="h-4 w-4" />
                  保存并立即生效
                </button>
              </div>
            )}

            {/* TAB 4: HISTORY */}
            {activeTab === "history" && (
              <div className="space-y-4">
                <div className="flex items-center justify-between">
                  <div>
                    <h2 className="text-[16px] font-semibold">最近划词记录</h2>
                    <p className="mt-0.5 text-[12px] text-slate-500 dark:text-slate-400">
                      本地 SQLite 最多保留最近 50 次会话（当前 {historyItems.length} 条），可随时重新打开并继续追问
                    </p>
                  </div>
                  {historyItems.length > 0 && (
                    <button
                      type="button"
                      onClick={async () => {
                        if (!confirmClearHistory) {
                          setConfirmClearHistory(true);
                          return;
                        }
                        await api.clearHistory();
                        setHistoryItems([]);
                        setConfirmClearHistory(false);
                        showToast("ok", "已清空全部本地历史记录");
                      }}
                      className="rounded-xl border border-rose-200 px-3 py-1.5 text-[12px] font-medium text-rose-600 transition hover:bg-rose-50 dark:border-rose-500/30 dark:text-rose-400 dark:hover:bg-rose-500/10"
                    >
                      {confirmClearHistory ? "再次点击确认清空" : "清空全部记录"}
                    </button>
                  )}
                </div>

                <div className="flex items-center gap-2 rounded-xl border border-slate-200 bg-white px-3 py-2 dark:border-slate-700 dark:bg-slate-800/60">
                  <Search className="h-4 w-4 text-slate-400" />
                  <input
                    value={historyQuery}
                    onChange={(e) => {
                      setHistoryQuery(e.target.value);
                      loadHistory(e.target.value);
                    }}
                    placeholder="按选中正文、技能名、来源软件或模型搜索…"
                    className="flex-1 bg-transparent text-[12.5px] outline-none"
                  />
                </div>

                {historyItems.length === 0 ? (
                  <div className="rounded-2xl border border-dashed border-slate-200 py-14 text-center text-[13px] text-slate-400 dark:border-slate-800">
                    暂无匹配的划词记录
                  </div>
                ) : (
                  <div className="space-y-2">
                    {historyItems.map((item) => (
                      <div
                        key={item.id}
                        className="flex items-center justify-between gap-3 rounded-2xl border border-slate-200/80 bg-white px-4 py-3 transition hover:border-brand-400/60 dark:border-slate-800 dark:bg-slate-800/40"
                      >
                        <div className="min-w-0 flex-1">
                          <div className="flex flex-wrap items-center gap-2">
                            <span className="rounded-md bg-brand-500/12 px-2 py-0.5 text-[11px] font-semibold text-brand-700 dark:text-brand-300">
                              {item.skillName}
                            </span>
                            <span className="text-[11.5px] text-slate-500">
                              {item.sourceProcess}
                            </span>
                            <span className="font-mono text-[11px] text-slate-400">
                              {item.modelName}
                            </span>
                            <span className="text-[11px] text-slate-400">
                              {new Date(item.createdAt).toLocaleString()}
                            </span>
                          </div>
                          <p className="mt-1 truncate text-[12.5px] text-slate-700 dark:text-slate-300">
                            {item.selectionPreview}
                          </p>
                        </div>

                        <div className="flex shrink-0 items-center gap-1.5">
                          <button
                            type="button"
                            onClick={() => api.reopenHistorySession(item.id).catch(() => {})}
                            className="rounded-lg bg-slate-100 px-2.5 py-1.5 text-[11.5px] font-medium text-slate-700 transition hover:bg-brand-600 hover:text-white dark:bg-slate-700 dark:text-slate-200"
                          >
                            重新打开
                          </button>
                          <button
                            type="button"
                            onClick={async () => {
                              await api.deleteHistorySession(item.id);
                              loadHistory(historyQuery);
                            }}
                            className="rounded-lg p-1.5 text-slate-400 hover:bg-rose-500/15 hover:text-rose-500"
                            title="删除"
                          >
                            <Trash2 className="h-3.5 w-3.5" />
                          </button>
                        </div>
                      </div>
                    ))}
                  </div>
                )}
              </div>
            )}
          </main>
        </div>
      </div>
    </div>
  );
};
