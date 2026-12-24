import React, { useEffect, useMemo, useRef, useState } from "react";
import { ChevronDown, Settings, Sparkles, Zap } from "lucide-react";
import { api, isTauriEnv, listenEvent } from "../api";
import { SkillIcon } from "../components/SkillIcon";
import { useThemeSync } from "../components/ThemeSync";
import type {
  ProviderProfileView,
  SelectionSnapshot,
  SkillDefinition,
  ThemeMode,
  ToolbarShowPayload,
  ToolbarStyle,
} from "../types";

const DEMO_SKILLS: SkillDefinition[] = [
  {
    id: "builtin-prompt-enhance",
    name: "提示词优化",
    icon: "Sparkles",
    description: "口语转专业提示词",
    systemPrompt: "",
    promptTemplate: "{selection}",
    origin: "built_in",
    executionMode: "stream_result",
    isEnabled: true,
    order: 0,
  },
  {
    id: "builtin-translate",
    name: "翻译",
    icon: "Languages",
    description: "智能互译",
    systemPrompt: "",
    promptTemplate: "{selection}",
    origin: "built_in",
    executionMode: "stream_result",
    isEnabled: true,
    order: 1,
  },
  {
    id: "builtin-explain",
    name: "解释",
    icon: "BookOpen",
    description: "清晰解释",
    systemPrompt: "",
    promptTemplate: "{selection}",
    origin: "built_in",
    executionMode: "stream_result",
    isEnabled: true,
    order: 2,
  },
  {
    id: "builtin-summarize",
    name: "总结",
    icon: "ListTree",
    description: "提炼要点",
    systemPrompt: "",
    promptTemplate: "{selection}",
    origin: "built_in",
    executionMode: "stream_result",
    isEnabled: true,
    order: 3,
  },
  {
    id: "builtin-polish",
    name: "润色",
    icon: "Wand2",
    description: "优化表达",
    systemPrompt: "",
    promptTemplate: "{selection}",
    origin: "built_in",
    executionMode: "stream_result",
    isEnabled: true,
    order: 4,
  },
];

export const ToolbarView: React.FC = () => {
  const [style, setStyle] = useState<ToolbarStyle>("quick_bar");
  const [skills, setSkills] = useState<SkillDefinition[]>(isTauriEnv() ? [] : DEMO_SKILLS);
  const [selection, setSelection] = useState<SelectionSnapshot | null>(null);
  const [theme, setTheme] = useState<ThemeMode>("system");
  const [providers, setProviders] = useState<ProviderProfileView[]>([]);
  const [selectedProviderId, setSelectedProviderId] = useState<string | null>(null);
  const selectedProviderIdRef = useRef<string | null>(null);
  const [expanded, setExpanded] = useState(false);
  const hoverTimerRef = useRef<number | null>(null);

  useEffect(() => {
    selectedProviderIdRef.current = selectedProviderId;
  }, [selectedProviderId]);

  useThemeSync(theme);

  useEffect(() => {
    let unlistenShow: (() => void) | undefined;
    let unlistenHide: (() => void) | undefined;

    (async () => {
      if (isTauriEnv()) {
        try {
          const [payload, activeSel] = await Promise.all([
            api.getSettingsPayload(),
            api.getActiveSelection(),
          ]);
          setTheme(payload.settings.theme);
          setStyle(payload.settings.toolbarStyle);
          setSkills(payload.settings.skills.filter((s) => s.isEnabled));
          setProviders(payload.providers.filter((p) => p.isEnabled));
          setSelectedProviderId(payload.settings.defaultProviderId ?? null);
          if (activeSel) {
            setSelection(activeSel);
          }
        } catch {
          // ignore
        }
      }

      unlistenShow = await listenEvent<ToolbarShowPayload>("toolbar:show", (payload) => {
        setSelection(payload.selection);
        setStyle(payload.style);
        setSkills(payload.skills);
        setTheme(payload.theme);
        setProviders(payload.providers.filter((p) => p.isEnabled));
        setSelectedProviderId(payload.defaultProviderId ?? null);
        setExpanded(false);
      });

      unlistenHide = await listenEvent<void>("toolbar:hide", () => {
        setExpanded(false);
      });
    })();

    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === "Escape") {
        api.hideToolbar().catch(() => {});
      } else if (e.key >= "1" && e.key <= "5") {
        const idx = Number(e.key) - 1;
        setSkills((curr) => {
          const target = curr[idx];
          if (target) {
            api.executeSkillFromToolbar(target.id, selectedProviderIdRef.current).catch(() => {});
          }
          return curr;
        });
      }
    };
    window.addEventListener("keydown", onKeyDown);

    return () => {
      unlistenShow?.();
      unlistenHide?.();
      window.removeEventListener("keydown", onKeyDown);
      if (hoverTimerRef.current) window.clearTimeout(hoverTimerRef.current);
    };
  }, []);

  const primarySkills = useMemo(() => skills.slice(0, 5), [skills]);
  const extraSkills = useMemo(() => skills.slice(5), [skills]);

  const toggleQuickBarMore = () => {
    const next = !expanded;
    setExpanded(next);
    const baseW = Math.min(560, Math.max(260, primarySkills.length * 82 + 96));
    if (next) {
      const extraH = Math.min(280, extraSkills.length * 36 + 96);
      api.resizeToolbar(baseW, 56 + extraH).catch(() => {});
    } else {
      api.resizeToolbar(baseW, 58).catch(() => {});
    }
  };

  const expandMiniDot = () => {
    if (expanded) return;
    setExpanded(true);
    const menuH = Math.min(390, skills.length * 36 + 88);
    api.resizeToolbar(224, menuH).catch(() => {});
  };

  const handleRunSkill = (skillId: string) => {
    api.executeSkillFromToolbar(skillId, selectedProviderId).catch(() => {});
  };

  const handleOpenSettings = () => {
    api.hideToolbar().catch(() => {});
    api.openSettingsWindow("skills").catch(() => {});
  };

  if (style === "mini_dot") {
    return (
      <div className="flex h-full w-full items-start justify-start bg-transparent p-1.5 select-none">
        {!expanded ? (
          <button
            type="button"
            onMouseEnter={() => {
              hoverTimerRef.current = window.setTimeout(expandMiniDot, 75);
            }}
            onMouseLeave={() => {
              if (hoverTimerRef.current) {
                window.clearTimeout(hoverTimerRef.current);
                hoverTimerRef.current = null;
              }
            }}
            onClick={expandMiniDot}
            title="ZealTools AI 划词助手"
            className="animate-pop-in flex h-9 w-9 items-center justify-center rounded-full border border-brand-400/50 bg-white/95 text-brand-600 shadow-float backdrop-blur-xl transition hover:scale-105 hover:bg-brand-50 dark:border-brand-400/40 dark:bg-slate-900/95 dark:text-brand-400 dark:shadow-float-dark"
          >
            <Sparkles className="h-4 w-4" />
          </button>
        ) : (
          <div className="animate-pop-in w-[208px] overflow-hidden rounded-2xl border border-slate-200/90 bg-white/95 p-1.5 shadow-float backdrop-blur-xl dark:border-slate-700/80 dark:bg-slate-900/95 dark:shadow-float-dark">
            <div className="mb-1 flex items-center justify-between px-2 py-1 text-[11px] text-slate-400">
              <span className="flex items-center gap-1 font-medium text-brand-600 dark:text-brand-400">
                <Sparkles className="h-3 w-3" />
                ZealTools AI
              </span>
              {selection && (
                <span className="font-mono text-[10px]">
                  {selection.captureMs}ms
                </span>
              )}
            </div>
            <div className="max-h-[260px] space-y-0.5 overflow-y-auto">
              {skills.map((skill) => (
                <button
                  key={skill.id}
                  type="button"
                  onClick={() => handleRunSkill(skill.id)}
                  className="flex w-full items-center gap-2.5 rounded-xl px-2.5 py-2 text-left text-[12.5px] font-medium text-slate-700 transition hover:bg-brand-50 hover:text-brand-700 dark:text-slate-200 dark:hover:bg-brand-500/15 dark:hover:text-brand-300"
                >
                  <SkillIcon name={skill.icon} className="h-3.5 w-3.5 shrink-0 text-brand-500" />
                  <span className="truncate">{skill.name}</span>
                </button>
              ))}
            </div>
            <div className="mt-1 flex items-center justify-between border-t border-slate-100 pt-1 dark:border-slate-800">
              <span className="truncate px-2 text-[11px] text-slate-400">
                {providers.find((p) => p.id === selectedProviderId)?.model ?? "DeepSeek"}
              </span>
              <button
                type="button"
                onClick={handleOpenSettings}
                className="flex items-center gap-1 rounded-lg px-2 py-1 text-[11px] text-slate-500 transition hover:bg-slate-100 hover:text-slate-800 dark:text-slate-400 dark:hover:bg-slate-800 dark:hover:text-slate-200"
              >
                <Settings className="h-3 w-3" />
                设置
              </button>
            </div>
          </div>
        )}
      </div>
    );
  }

  return (
    <div className="flex h-full w-full flex-col items-start bg-transparent p-1.5 select-none">
      {/* Main Horizontal Ultra-Fast Pill */}
      <div className="animate-pop-in flex items-center gap-0.5 rounded-2xl border border-slate-200/90 bg-white/95 px-1.5 py-1 shadow-float backdrop-blur-xl dark:border-slate-700/80 dark:bg-slate-900/95 dark:shadow-float-dark">
        {/* Brand Speed Indicator */}
        <div
          title={
            selection
              ? `来源: ${selection.sourceProcess || "应用"} · ${selection.captureMethod.toUpperCase()} ${selection.captureMs}ms`
              : "ZealTools AI"
          }
          className="mr-0.5 flex h-7 w-7 shrink-0 items-center justify-center rounded-xl bg-gradient-to-br from-sky-500 to-brand-500 text-white shadow-sm"
        >
          <Zap className="h-3.5 w-3.5 fill-current" />
        </div>

        {/* Top 5 Instant 1-Click Skills */}
        {primarySkills.map((skill, idx) => (
          <button
            key={skill.id}
            type="button"
            title={`${skill.description || skill.name} (按键 ${idx + 1})`}
            onClick={() => handleRunSkill(skill.id)}
            className="group flex items-center gap-1.5 rounded-xl px-2.5 py-1.5 text-[12.5px] font-medium text-slate-700 transition hover:bg-brand-50 hover:text-brand-700 active:scale-[0.97] dark:text-slate-200 dark:hover:bg-brand-500/15 dark:hover:text-brand-300"
          >
            <SkillIcon
              name={skill.icon}
              className="h-3.5 w-3.5 shrink-0 text-brand-600 transition group-hover:scale-110 dark:text-brand-400"
            />
            <span className="whitespace-nowrap">{skill.name}</span>
          </button>
        ))}

        {/* Divider + More / Settings */}
        <div className="mx-0.5 h-4 w-px bg-slate-200 dark:bg-slate-700" />
        <button
          type="button"
          onClick={toggleQuickBarMore}
          title="更多技能与模型"
          className={`flex h-7 items-center gap-0.5 rounded-xl px-2 text-[12px] font-medium transition ${
            expanded
              ? "bg-brand-500/15 text-brand-600 dark:text-brand-300"
              : "text-slate-500 hover:bg-slate-100 hover:text-slate-800 dark:text-slate-400 dark:hover:bg-slate-800 dark:hover:text-slate-200"
          }`}
        >
          <span>更多</span>
          <ChevronDown
            className={`h-3.5 w-3.5 transition-transform ${expanded ? "rotate-180" : ""}`}
          />
        </button>
      </div>

      {/* Expandable Drawer for Extra Skills & Quick Settings */}
      {expanded && (
        <div className="animate-pop-in mt-1.5 w-full max-w-[300px] self-end overflow-hidden rounded-2xl border border-slate-200/90 bg-white/95 p-1.5 shadow-float backdrop-blur-xl dark:border-slate-700/80 dark:bg-slate-900/95 dark:shadow-float-dark">
          {extraSkills.length > 0 && (
            <div className="mb-1.5 space-y-0.5">
              {extraSkills.map((skill) => (
                <button
                  key={skill.id}
                  type="button"
                  onClick={() => handleRunSkill(skill.id)}
                  className="flex w-full items-center gap-2.5 rounded-xl px-2.5 py-2 text-left text-[12.5px] font-medium text-slate-700 transition hover:bg-brand-50 hover:text-brand-700 dark:text-slate-200 dark:hover:bg-brand-500/15 dark:hover:text-brand-300"
                >
                  <SkillIcon name={skill.icon} className="h-3.5 w-3.5 shrink-0 text-brand-500" />
                  <span className="truncate">{skill.name}</span>
                </button>
              ))}
            </div>
          )}

          {providers.length > 1 && (
            <div className="mb-1.5 border-t border-slate-100 pt-1.5 dark:border-slate-800">
              <div className="px-2 pb-1 text-[10.5px] font-medium text-slate-400">
                本次临时模型
              </div>
              <div className="flex flex-wrap gap-1 px-1">
                {providers.map((p) => (
                  <button
                    key={p.id}
                    type="button"
                    onClick={() => setSelectedProviderId(p.id)}
                    className={`rounded-lg px-2 py-1 text-[11px] transition ${
                      selectedProviderId === p.id
                        ? "bg-brand-500 text-white"
                        : "bg-slate-100 text-slate-600 hover:bg-slate-200 dark:bg-slate-800 dark:text-slate-300"
                    }`}
                  >
                    {p.displayName}
                  </button>
                ))}
              </div>
            </div>
          )}

          <div className="flex items-center justify-between border-t border-slate-100 px-1 pt-1.5 dark:border-slate-800">
            <span className="truncate px-1 text-[11px] text-slate-400">
              {selection
                ? `${selection.sourceProcess || "文本"} · ${selection.captureMs}ms`
                : "就绪"}
            </span>
            <button
              type="button"
              onClick={handleOpenSettings}
              className="flex items-center gap-1 rounded-lg px-2 py-1 text-[11.5px] font-medium text-slate-600 transition hover:bg-slate-100 hover:text-slate-900 dark:text-slate-300 dark:hover:bg-slate-800 dark:hover:text-white"
            >
              <Settings className="h-3.5 w-3.5" />
              自定义技能 / 设置
            </button>
          </div>
        </div>
      )}
    </div>
  );
};
