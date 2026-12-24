import React, { useCallback, useEffect, useRef, useState } from "react";
import {
  AlertCircle,
  ArrowDownToLine,
  Brain,
  Check,
  ChevronDown,
  ChevronRight,
  Copy,
  Pin,
  PinOff,
  RefreshCw,
  Replace,
  Send,
  Settings,
  Square,
  X,
} from "lucide-react";
import { api, isTauriEnv, listenEvent } from "../api";
import { MarkdownRenderer } from "../components/MarkdownRenderer";
import { SkillIcon } from "../components/SkillIcon";
import { useThemeSync } from "../components/ThemeSync";
import type {
  ConversationTurn,
  HistorySession,
  ProviderProfileView,
  ResultOpenPayload,
  SelectionSnapshot,
  SettingsPayload,
  SkillDefinition,
  StreamEventPayload,
  ThemeMode,
} from "../types";

interface UiMessage {
  id: string;
  role: "user" | "assistant";
  content: string;
  reasoning?: string;
  elapsedMs?: number;
  streaming?: boolean;
}

const DEMO_SELECTION: SelectionSnapshot = {
  id: "demo-1",
  text: "帮我把这段口语改写成专业提示词：我想让AI帮我审一篇土壤有机质论文，看看统计方法有没有坑，别说废话，按严重程度排一下",
  sourceHwnd: 0,
  sourceProcess: "chrome",
  sourcePid: 0,
  sourceTid: 0,
  mouseX: 500,
  mouseY: 300,
  captureMs: 4,
  captureMethod: "uia",
  capturedAt: new Date().toISOString(),
  isReadOnly: false,
};

const DEMO_MESSAGES: UiMessage[] = [
  {
    id: "m-demo",
    role: "assistant",
    reasoning:
      "用户核心需求是让大模型作为审稿人检查土壤有机质研究论文中的统计方法缺陷，要求去除客套、直接按严重程度分级列出。应补全角色设定、审阅维度、严重级别定义及输出格式约束。",
    content: `### 角色设定\n你是一名土壤学与生物统计学领域的期刊审稿专家（熟悉 *Geoderma*、*Soil Biology and Biochemistry* 审稿标准）。\n\n### 核心任务\n严格审查以下土壤有机质论文的**试验设计与统计分析方法**，识别可能影响结论可靠性的统计陷阱或方法学缺陷。\n\n### 重点核查维度\n1. **样本与独立性**：伪重复（pseudoreplication）、空间自相关、嵌套/裂区设计误用普通方差分析。\n2. **模型前提假设**：正态性、方差齐性、多重共线性及异常值剔除依据。\n3. **多重比较与统计功效**：p 值误用、未做多重校正、样本量不足导致的检验力风险。\n\n### 输出要求\n- 严禁寒暄或泛泛夸奖，直入问题。\n- 按 **致命缺陷 / 重要问题 / 轻微建议** 三级排序，每条给出：**位置/做法 → 统计隐患 → 具体修正方案**。`,
    elapsedMs: 1280,
    streaming: false,
  },
];

export const ResultView: React.FC = () => {
  const [theme, setTheme] = useState<ThemeMode>("system");
  const [providers, setProviders] = useState<ProviderProfileView[]>([]);
  const [selectedProviderId, setSelectedProviderId] = useState<string>("");
  const [selection, setSelection] = useState<SelectionSnapshot | null>(
    isTauriEnv() ? null : DEMO_SELECTION
  );
  const [skill, setSkill] = useState<SkillDefinition>({
    id: "builtin-prompt-enhance",
    name: "提示词优化",
    icon: "Sparkles",
    description: "",
    systemPrompt: "",
    promptTemplate: "{selection}",
    origin: "built_in",
    executionMode: "stream_result",
    isEnabled: true,
    order: 0,
  });

  const [sessionId, setSessionId] = useState<string>(() => crypto.randomUUID());
  const [messages, setMessages] = useState<UiMessage[]>(
    isTauriEnv() ? [] : DEMO_MESSAGES
  );
  const [isStreaming, setIsStreaming] = useState(false);
  const [activeRequestId, setActiveRequestId] = useState<string | null>(null);
  const [errorMsg, setErrorMsg] = useState<string | null>(null);
  const [errorKind, setErrorKind] = useState<string | null>(null);
  const [statusNotice, setStatusNotice] = useState<string | null>(null);
  const [isPinned, setIsPinned] = useState(false);
  const [selectionExpanded, setSelectionExpanded] = useState(false);
  const [openReasoningIds, setOpenReasoningIds] = useState<Record<string, boolean>>({});
  const [followUpInput, setFollowUpInput] = useState("");
  const [copiedId, setCopiedId] = useState<string | null>(null);

  const activeReqRef = useRef<string | null>(null);
  const messagesRef = useRef<UiMessage[]>(messages);
  const providersRef = useRef<ProviderProfileView[]>(providers);
  const defaultProviderRef = useRef<string>("");
  const selectionRef = useRef<SelectionSnapshot | null>(selection);
  const skillRef = useRef<SkillDefinition>(skill);
  const selectedProviderIdRef = useRef<string>(selectedProviderId);
  const sessionIdRef = useRef<string>(sessionId);
  const scrollEndRef = useRef<HTMLDivElement | null>(null);
  const inputRef = useRef<HTMLTextAreaElement | null>(null);

  useThemeSync(theme);

  useEffect(() => {
    messagesRef.current = messages;
  }, [messages]);
  useEffect(() => {
    providersRef.current = providers;
  }, [providers]);
  useEffect(() => {
    selectionRef.current = selection;
  }, [selection]);
  useEffect(() => {
    skillRef.current = skill;
  }, [skill]);
  useEffect(() => {
    selectedProviderIdRef.current = selectedProviderId;
  }, [selectedProviderId]);
  useEffect(() => {
    sessionIdRef.current = sessionId;
  }, [sessionId]);

  const scrollToBottom = useCallback(() => {
    requestAnimationFrame(() => {
      scrollEndRef.current?.scrollIntoView({ behavior: "smooth", block: "end" });
    });
  }, []);

  const persistHistory = useCallback(
    async (
      sid: string,
      sel: SelectionSnapshot | null,
      sk: SkillDefinition,
      provId: string,
      msgs: UiMessage[]
    ) => {
      if (!isTauriEnv() || !sel || msgs.length === 0) return;
      const provList = providersRef.current;
      const prov = provList.find((p) => p.id === provId) ?? provList[0];
      const turns: ConversationTurn[] = msgs.map((m) => ({
        role: m.role,
        content: m.content,
        reasoning: m.reasoning || null,
      }));
      const session: HistorySession = {
        id: sid,
        createdAt: new Date().toISOString(),
        sourceProcess: sel.sourceProcess || "Unknown",
        skillId: sk.id,
        skillName: sk.name,
        providerDisplayName: prov?.displayName ?? "DeepSeek",
        modelName: prov?.model ?? "deepseek-chat",
        selectionText: sel.text,
        turns,
      };
      try {
        await api.saveHistorySession(session);
      } catch {
        // ignore persistence error
      }
    },
    []
  );

  const launchStream = useCallback(
    async (opts: {
      sel: SelectionSnapshot;
      sk: SkillDefinition;
      provId: string;
      priorMessages: UiMessage[];
      followUp?: string;
    }) => {
      if (activeReqRef.current) {
        await api.stopChatStream(activeReqRef.current).catch(() => {});
      }

      const reqId = crypto.randomUUID();
      activeReqRef.current = reqId;
      setActiveRequestId(reqId);
      setIsStreaming(true);
      setErrorMsg(null);
      setErrorKind(null);
      setStatusNotice(null);

      const assistantMsgId = `ai-${reqId}`;
      const nextMsgs: UiMessage[] = [...opts.priorMessages];
      if (opts.followUp && opts.followUp.trim()) {
        nextMsgs.push({
          id: `user-${reqId}`,
          role: "user",
          content: opts.followUp.trim(),
        });
      }
      nextMsgs.push({
        id: assistantMsgId,
        role: "assistant",
        content: "",
        reasoning: "",
        streaming: true,
      });
      setMessages(nextMsgs);
      setOpenReasoningIds((prev) => ({ ...prev, [assistantMsgId]: true }));
      scrollToBottom();

      const priorTurns: ConversationTurn[] = opts.priorMessages.map((m) => ({
        role: m.role,
        content: m.content,
        reasoning: m.reasoning || null,
      }));

      try {
        await api.startChatStream({
          requestId: reqId,
          providerId: opts.provId || null,
          skillId: opts.sk.id,
          selectionText: opts.sel.text,
          priorTurns,
          followUpQuestion: opts.followUp ?? null,
        });
      } catch (err) {
        setIsStreaming(false);
        activeReqRef.current = null;
        setActiveRequestId(null);
        setErrorMsg(String(err));
      }
    },
    [scrollToBottom]
  );

  // Load initial settings & subscribe to Tauri events
  useEffect(() => {
    let unlistenSettings: (() => void) | undefined;
    let unlistenOpen: (() => void) | undefined;
    let unlistenChunk: (() => void) | undefined;

    (async () => {
      if (isTauriEnv()) {
        try {
          const payload = await api.getSettingsPayload();
          setTheme(payload.settings.theme);
          const enabledProviders = payload.providers.filter((p) => p.isEnabled);
          setProviders(enabledProviders);
          const defId =
            payload.settings.defaultProviderId ?? enabledProviders[0]?.id ?? "";
          defaultProviderRef.current = defId;
          setSelectedProviderId(defId);
        } catch {
          // ignore
        }
      }

      unlistenSettings = await listenEvent<SettingsPayload>(
        "settings:updated",
        (payload) => {
          setTheme(payload.settings.theme);
          const enabledProviders = payload.providers.filter((p) => p.isEnabled);
          setProviders(enabledProviders);
          const nextDefault =
            payload.settings.defaultProviderId ?? enabledProviders[0]?.id ?? "";
          defaultProviderRef.current = nextDefault;
          setSelectedProviderId((prev) =>
            prev && enabledProviders.some((p) => p.id === prev)
              ? prev
              : nextDefault
          );
        }
      );

      unlistenOpen = await listenEvent<ResultOpenPayload>("result:open", (payload) => {
        const sid = payload.historySession?.id ?? crypto.randomUUID();
        setSessionId(sid);
        sessionIdRef.current = sid;
        setSelection(payload.selection);
        selectionRef.current = payload.selection;
        setSkill(payload.skill);
        skillRef.current = payload.skill;
        setErrorMsg(null);
        setErrorKind(null);
        setStatusNotice(null);
        setSelectionExpanded(payload.selection.text.length <= 140);

        const resolvedProv = payload.providerId || defaultProviderRef.current;
        if (resolvedProv) {
          setSelectedProviderId(resolvedProv);
          selectedProviderIdRef.current = resolvedProv;
        }

        if (payload.historySession) {
          const restored: UiMessage[] = payload.historySession.turns
            .filter((t) => t.role !== "system")
            .map((t, i) => ({
              id: `hist-${i}`,
              role: t.role === "user" ? "user" : "assistant",
              content: t.content,
              reasoning: t.reasoning ?? undefined,
              streaming: false,
            }));
          setMessages(restored);
          setIsStreaming(false);
          activeReqRef.current = null;
          setActiveRequestId(null);
        } else if (payload.autoRun) {
          launchStream({
            sel: payload.selection,
            sk: payload.skill,
            provId: resolvedProv,
            priorMessages: [],
          });
        } else {
          setMessages([]);
          setIsStreaming(false);
          activeReqRef.current = null;
          setActiveRequestId(null);
          setTimeout(() => inputRef.current?.focus(), 60);
        }
      });

      unlistenChunk = await listenEvent<StreamEventPayload>("stream:chunk", (ev) => {
        if (ev.requestId !== activeReqRef.current) return;
        const targetId = `ai-${ev.requestId}`;

        if (ev.kind === "delta" && ev.text) {
          setMessages((prev) =>
            prev.map((m) =>
              m.id === targetId
                ? { ...m, content: m.content + ev.text, elapsedMs: ev.elapsedMs }
                : m
            )
          );
          scrollToBottom();
        } else if (ev.kind === "reasoning" && ev.text) {
          setMessages((prev) =>
            prev.map((m) =>
              m.id === targetId
                ? {
                    ...m,
                    reasoning: (m.reasoning || "") + ev.text,
                    elapsedMs: ev.elapsedMs,
                  }
                : m
            )
          );
          scrollToBottom();
        } else if (ev.kind === "done" || ev.kind === "cancelled") {
          setIsStreaming(false);
          activeReqRef.current = null;
          setActiveRequestId(null);
          const finalized = messagesRef.current.map((m) =>
            m.id === targetId
              ? { ...m, streaming: false, elapsedMs: ev.elapsedMs }
              : m
          );
          setMessages(finalized);
          persistHistory(
            sessionIdRef.current,
            selectionRef.current,
            skillRef.current,
            selectedProviderIdRef.current,
            finalized
          );
          if (ev.kind === "cancelled") {
            setStatusNotice("已停止生成，保留当前已输出内容");
          }
        } else if (ev.kind === "error") {
          setIsStreaming(false);
          activeReqRef.current = null;
          setActiveRequestId(null);
          setErrorMsg(ev.error || "生成失败，请重试");
          setErrorKind(ev.errorKind || null);
          setMessages((prev) =>
            prev
              .map((m) =>
                m.id === targetId
                  ? { ...m, streaming: false, elapsedMs: ev.elapsedMs }
                  : m
              )
              .filter((m) => m.role === "user" || m.content.trim().length > 0 || (m.reasoning && m.reasoning.trim().length > 0))
          );
        }
      });
    })();

    return () => {
      unlistenSettings?.();
      unlistenOpen?.();
      unlistenChunk?.();
    };
  }, [launchStream, persistHistory, scrollToBottom]);

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === "Escape") {
        if (activeReqRef.current) {
          api.stopChatStream(activeReqRef.current).catch(() => {});
        }
        api.windowHide().catch(() => {});
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, []);

  const latestAssistant = [...messages]
    .reverse()
    .find((m) => m.role === "assistant" && m.content.trim().length > 0);

  const handleTogglePin = async () => {
    const next = !isPinned;
    setIsPinned(next);
    await api.windowSetAlwaysOnTop(next).catch(() => {});
  };

  const handleStop = () => {
    if (activeRequestId) {
      api.stopChatStream(activeRequestId).catch(() => {});
    }
  };

  const handleCopy = async (text: string, id = "latest") => {
    try {
      await api.copyText(text);
    } catch {
      await navigator.clipboard.writeText(text);
    }
    setCopiedId(id);
    setStatusNotice("已复制到剪贴板");
    setTimeout(() => setCopiedId(null), 1600);
  };

  const handleWriteback = async (insertAfter: boolean) => {
    if (!latestAssistant) return;
    try {
      const outcome = insertAfter
        ? await api.writebackInsert(latestAssistant.content)
        : await api.writebackReplace(latestAssistant.content);
      setStatusNotice(outcome.message);
    } catch (err) {
      setStatusNotice(`回写异常：${String(err)}`);
    }
  };

  const handleRegenerate = () => {
    if (!selection) return;
    // Remove last assistant message if retrying a follow-up, or restart initial skill
    const lastUserIdx = [...messages].reverse().findIndex((m) => m.role === "user");
    if (lastUserIdx >= 0) {
      const realIdx = messages.length - 1 - lastUserIdx;
      const followText = messages[realIdx].content;
      const prior = messages.slice(0, realIdx);
      launchStream({
        sel: selection,
        sk: skill,
        provId: selectedProviderId,
        priorMessages: prior,
        followUp: followText,
      });
    } else {
      launchStream({
        sel: selection,
        sk: skill,
        provId: selectedProviderId,
        priorMessages: [],
      });
    }
  };

  const handleSendFollowUp = () => {
    const q = followUpInput.trim();
    if (!q || isStreaming || !selection) return;
    setFollowUpInput("");
    launchStream({
      sel: selection,
      sk: skill,
      provId: selectedProviderId,
      priorMessages: messages,
      followUp: q,
    });
  };

  const canWriteback =
    Boolean(latestAssistant) &&
    !isStreaming &&
    Boolean(selection) &&
    selection!.sourceHwnd !== 0 &&
    !selection!.isReadOnly;

  return (
    <div className="flex h-full w-full p-2 select-none">
      <div className="flex h-full w-full flex-col overflow-hidden rounded-2xl border border-slate-200/90 bg-white text-slate-800 shadow-float dark:border-slate-700/80 dark:bg-slate-900 dark:text-slate-100 dark:shadow-float-dark">
        {/* Frameless Draggable Header */}
        <div
          data-tauri-drag-region
          className="flex items-center justify-between gap-2 border-b border-slate-100 bg-slate-50/80 px-3.5 py-2.5 dark:border-slate-800 dark:bg-slate-900/90"
        >
          <div data-tauri-drag-region className="flex min-w-0 items-center gap-2">
            <div className="flex h-7 w-7 shrink-0 items-center justify-center rounded-xl bg-gradient-to-br from-sky-500 to-brand-500 text-white shadow-sm">
              <SkillIcon name={skill.icon} className="h-3.5 w-3.5" />
            </div>
            <div className="min-w-0">
              <div className="flex items-center gap-1.5">
                <span className="truncate text-[13.5px] font-semibold">
                  {skill.name}
                </span>
                {selection && selection.captureMs > 0 && (
                  <span className="rounded-md bg-brand-500/10 px-1.5 py-0.5 font-mono text-[10px] font-medium text-brand-700 dark:text-brand-300">
                    {selection.captureMethod.toUpperCase()} · {selection.captureMs}ms
                  </span>
                )}
              </div>
              {selection?.sourceProcess && (
                <div className="truncate text-[11px] text-slate-400">
                  来源：{selection.sourceProcess}
                </div>
              )}
            </div>
          </div>

          <div className="flex shrink-0 items-center gap-1">
            {providers.length > 0 && (
              <select
                value={selectedProviderId}
                onChange={(e) => setSelectedProviderId(e.target.value)}
                title="切换当前会话模型"
                className="max-w-[138px] truncate rounded-lg border border-slate-200 bg-white px-2 py-1 text-[11.5px] font-medium text-slate-700 outline-none transition hover:border-brand-400 focus:border-brand-500 dark:border-slate-700 dark:bg-slate-800 dark:text-slate-200"
              >
                {providers.map((p) => (
                  <option key={p.id} value={p.id}>
                    {p.displayName} · {p.model}
                  </option>
                ))}
              </select>
            )}

            <button
              type="button"
              onClick={handleTogglePin}
              title={isPinned ? "取消置顶" : "窗口置顶"}
              className={`rounded-lg p-1.5 transition ${
                isPinned
                  ? "bg-brand-500/15 text-brand-600 dark:text-brand-400"
                  : "text-slate-400 hover:bg-slate-200/70 hover:text-slate-700 dark:hover:bg-slate-800 dark:hover:text-slate-200"
              }`}
            >
              {isPinned ? <Pin className="h-3.5 w-3.5" /> : <PinOff className="h-3.5 w-3.5" />}
            </button>
            <button
              type="button"
              onClick={() => api.openSettingsWindow("providers").catch(() => {})}
              title="模型与技能设置"
              className="rounded-lg p-1.5 text-slate-400 transition hover:bg-slate-200/70 hover:text-slate-700 dark:hover:bg-slate-800 dark:hover:text-slate-200"
            >
              <Settings className="h-3.5 w-3.5" />
            </button>
            <button
              type="button"
              onClick={() => {
                handleStop();
                api.windowHide();
              }}
              title="关闭"
              className="rounded-lg p-1.5 text-slate-400 transition hover:bg-rose-500/15 hover:text-rose-500"
            >
              <X className="h-4 w-4" />
            </button>
          </div>
        </div>

        {/* Collapsible Original Selection Quote */}
        {selection && selection.text.trim().length > 0 && (
          <div className="border-b border-slate-100 bg-slate-50/50 px-3.5 py-2 dark:border-slate-800/80 dark:bg-slate-800/30">
            <button
              type="button"
              onClick={() => setSelectionExpanded((v) => !v)}
              className="flex w-full items-center justify-between text-left text-[11.5px] font-medium text-slate-500 hover:text-slate-700 dark:text-slate-400 dark:hover:text-slate-200"
            >
              <span className="flex items-center gap-1">
                {selectionExpanded ? (
                  <ChevronDown className="h-3.5 w-3.5" />
                ) : (
                  <ChevronRight className="h-3.5 w-3.5" />
                )}
                原始选区（{selection.text.length} 字）
              </span>
              {!selectionExpanded && (
                <span className="ml-3 max-w-[260px] truncate text-[11px] font-normal text-slate-400">
                  {selection.text}
                </span>
              )}
            </button>
            {selectionExpanded && (
              <div className="mt-1.5 max-h-24 overflow-y-auto rounded-xl border border-slate-200/70 bg-white px-2.5 py-2 text-[12px] leading-relaxed text-slate-600 select-text dark:border-slate-700/70 dark:bg-slate-900/70 dark:text-slate-300">
                {selection.text}
              </div>
            )}
          </div>
        )}

        {/* Main Scrollable Output & Multi-turn Conversation */}
        <div className="flex-1 space-y-3 overflow-y-auto px-4 py-3.5 select-text">
          {messages.length === 0 && !errorMsg && (
            <div className="flex h-full flex-col items-center justify-center text-center text-slate-400">
              <div className="mb-2 flex h-10 w-10 items-center justify-center rounded-2xl bg-brand-500/10 text-brand-500">
                <SkillIcon name={skill.icon} className="h-5 w-5" />
              </div>
              <p className="text-[13px] font-medium text-slate-600 dark:text-slate-300">
                {skill.executionMode === "open_free_ask"
                  ? "围绕当前选区直接输入你的问题"
                  : "准备就绪"}
              </p>
              <p className="mt-1 text-[11.5px] text-slate-400">
                在下方输入问题并按 Enter 发送，支持连续多轮追问
              </p>
            </div>
          )}

          {messages.map((msg) =>
            msg.role === "user" ? (
              <div key={msg.id} className="flex justify-end">
                <div className="max-w-[85%] rounded-2xl rounded-tr-sm bg-brand-600 px-3.5 py-2 text-[13px] leading-relaxed text-white shadow-sm">
                  {msg.content}
                </div>
              </div>
            ) : (
              <div key={msg.id} className="space-y-2">
                {msg.reasoning && msg.reasoning.trim().length > 0 && (
                  <div className="overflow-hidden rounded-xl border border-indigo-200/70 bg-indigo-50/50 dark:border-indigo-500/25 dark:bg-indigo-950/25">
                    <button
                      type="button"
                      onClick={() =>
                        setOpenReasoningIds((prev) => ({
                          ...prev,
                          [msg.id]: !prev[msg.id],
                        }))
                      }
                      className="flex w-full items-center justify-between px-3 py-1.5 text-[11.5px] font-medium text-indigo-700 dark:text-indigo-300"
                    >
                      <span className="flex items-center gap-1.5">
                        <Brain
                          className={`h-3.5 w-3.5 ${msg.streaming && !msg.content ? "animate-pulse" : ""}`}
                        />
                        {msg.streaming && !msg.content ? "DeepSeek 正在深度思考…" : "深度思考过程"}
                      </span>
                      {openReasoningIds[msg.id] ? (
                        <ChevronDown className="h-3.5 w-3.5" />
                      ) : (
                        <ChevronRight className="h-3.5 w-3.5" />
                      )}
                    </button>
                    {openReasoningIds[msg.id] && (
                      <div className="border-t border-indigo-200/50 px-3 py-2 text-[12px] leading-relaxed text-slate-600 whitespace-pre-wrap dark:border-indigo-500/20 dark:text-slate-400">
                        {msg.reasoning}
                      </div>
                    )}
                  </div>
                )}

                <div className="rounded-2xl border border-slate-100 bg-slate-50/60 px-3.5 py-3 dark:border-slate-800 dark:bg-slate-800/45">
                  {msg.content ? (
                    <MarkdownRenderer content={msg.content} streaming={msg.streaming} />
                  ) : msg.streaming ? (
                    <div className="flex items-center gap-2 text-[12.5px] text-slate-400">
                      <span className="h-2 w-2 animate-ping rounded-full bg-brand-500" />
                      正在等待模型流式返回…
                    </div>
                  ) : null}

                  {!msg.streaming && msg.elapsedMs !== undefined && msg.elapsedMs > 0 && (
                    <div className="mt-2 flex items-center justify-between border-t border-slate-200/60 pt-1.5 text-[11px] text-slate-400 dark:border-slate-700/60">
                      <span>耗时 {(msg.elapsedMs / 1000).toFixed(2)}s</span>
                      <button
                        type="button"
                        onClick={() => handleCopy(msg.content, msg.id)}
                        className="flex items-center gap-1 rounded px-1.5 py-0.5 text-slate-500 transition hover:bg-slate-200/60 hover:text-slate-800 dark:text-slate-400 dark:hover:bg-slate-700"
                      >
                        {copiedId === msg.id ? (
                          <>
                            <Check className="h-3 w-3 text-emerald-500" />
                            <span className="text-emerald-500">已复制</span>
                          </>
                        ) : (
                          <>
                            <Copy className="h-3 w-3" />
                            <span>复制此条</span>
                          </>
                        )}
                      </button>
                    </div>
                  )}
                </div>
              </div>
            )
          )}

          {errorMsg && (
            <div className="rounded-2xl border border-rose-200 bg-rose-50/80 p-3.5 text-[12.5px] text-rose-700 dark:border-rose-500/30 dark:bg-rose-950/30 dark:text-rose-300">
              <div className="flex items-start gap-2">
                <AlertCircle className="mt-0.5 h-4 w-4 shrink-0" />
                <div className="min-w-0 flex-1">
                  <div className="font-medium">请求未完成</div>
                  <div className="mt-0.5 leading-relaxed opacity-90">{errorMsg}</div>
                  <div className="mt-2.5 flex flex-wrap gap-2">
                    <button
                      type="button"
                      onClick={handleRegenerate}
                      className="rounded-lg bg-rose-600 px-2.5 py-1 text-[11.5px] font-medium text-white transition hover:bg-rose-700"
                    >
                      重试
                    </button>
                    {(errorKind === "auth" || errorKind === "config" || errorKind === "balance") && (
                      <button
                        type="button"
                        onClick={() => api.openSettingsWindow("providers").catch(() => {})}
                        className="rounded-lg border border-rose-300 bg-white px-2.5 py-1 text-[11.5px] font-medium text-rose-700 transition hover:bg-rose-50 dark:border-rose-500/40 dark:bg-slate-900 dark:text-rose-300"
                      >
                        打开模型 API 设置
                      </button>
                    )}
                  </div>
                </div>
              </div>
            </div>
          )}

          <div ref={scrollEndRef} />
        </div>

        {/* Status Toast + Action Strip */}
        <div className="border-t border-slate-100 bg-slate-50/70 px-3.5 py-2 dark:border-slate-800 dark:bg-slate-900/80">
          {statusNotice && (
            <div className="mb-1.5 flex items-center justify-between rounded-lg bg-brand-500/10 px-2.5 py-1 text-[11.5px] text-brand-700 dark:text-brand-300">
              <span>{statusNotice}</span>
              <button
                type="button"
                onClick={() => setStatusNotice(null)}
                className="opacity-60 hover:opacity-100"
              >
                <X className="h-3 w-3" />
              </button>
            </div>
          )}

          <div className="flex flex-wrap items-center justify-between gap-1.5">
            <div className="flex flex-wrap items-center gap-1.5">
              {isStreaming ? (
                <button
                  type="button"
                  onClick={handleStop}
                  className="flex items-center gap-1.5 rounded-xl bg-rose-500 px-3 py-1.5 text-[12px] font-medium text-white shadow-sm transition hover:bg-rose-600"
                >
                  <Square className="h-3 w-3 fill-current" />
                  停止生成
                </button>
              ) : (
                <>
                  <button
                    type="button"
                    disabled={!latestAssistant}
                    onClick={() => latestAssistant && handleCopy(latestAssistant.content)}
                    className="flex items-center gap-1.5 rounded-xl bg-brand-600 px-3 py-1.5 text-[12px] font-medium text-white shadow-sm transition hover:bg-brand-700 disabled:opacity-40"
                  >
                    {copiedId === "latest" ? (
                      <Check className="h-3.5 w-3.5" />
                    ) : (
                      <Copy className="h-3.5 w-3.5" />
                    )}
                    {copiedId === "latest" ? "已复制" : "复制结果"}
                  </button>
                  <button
                    type="button"
                    disabled={!canWriteback}
                    title={
                      canWriteback
                        ? "校验原选区一致后直接替换"
                        : "来源只读或无关联编辑区，请使用复制"
                    }
                    onClick={() => handleWriteback(false)}
                    className="flex items-center gap-1 rounded-xl border border-slate-200 bg-white px-2.5 py-1.5 text-[12px] font-medium text-slate-700 transition hover:border-brand-400 hover:text-brand-700 disabled:cursor-not-allowed disabled:opacity-40 dark:border-slate-700 dark:bg-slate-800 dark:text-slate-200"
                  >
                    <Replace className="h-3.5 w-3.5" />
                    替换
                  </button>
                  <button
                    type="button"
                    disabled={!canWriteback}
                    title={
                      canWriteback
                        ? "校验原选区后插入到选区后方"
                        : "来源只读或无关联编辑区，请使用复制"
                    }
                    onClick={() => handleWriteback(true)}
                    className="flex items-center gap-1 rounded-xl border border-slate-200 bg-white px-2.5 py-1.5 text-[12px] font-medium text-slate-700 transition hover:border-brand-400 hover:text-brand-700 disabled:cursor-not-allowed disabled:opacity-40 dark:border-slate-700 dark:bg-slate-800 dark:text-slate-200"
                  >
                    <ArrowDownToLine className="h-3.5 w-3.5" />
                    插入
                  </button>
                </>
              )}
            </div>

            {!isStreaming && selection && (
              <button
                type="button"
                onClick={handleRegenerate}
                className="flex items-center gap-1 rounded-xl px-2.5 py-1.5 text-[12px] font-medium text-slate-500 transition hover:bg-slate-200/70 hover:text-slate-800 dark:text-slate-400 dark:hover:bg-slate-800 dark:hover:text-slate-200"
              >
                <RefreshCw className="h-3.5 w-3.5" />
                重新生成
              </button>
            )}
          </div>
        </div>

        {/* Bottom Follow-up Composer */}
        <div className="border-t border-slate-100 bg-white px-3.5 py-2.5 dark:border-slate-800 dark:bg-slate-900">
          <div className="flex items-end gap-2 rounded-xl border border-slate-200 bg-slate-50/70 px-3 py-2 focus-within:border-brand-500 focus-within:bg-white focus-within:ring-2 focus-within:ring-brand-500/15 dark:border-slate-700 dark:bg-slate-800/70 dark:focus-within:bg-slate-800">
            <textarea
              ref={inputRef}
              rows={2}
              value={followUpInput}
              onChange={(e) => setFollowUpInput(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === "Enter" && !e.shiftKey) {
                  e.preventDefault();
                  handleSendFollowUp();
                }
              }}
              placeholder="继续追问或要求进一步改写…（Enter 发送，Shift+Enter 换行）"
              className="max-h-24 flex-1 resize-none bg-transparent text-[13px] leading-relaxed text-slate-800 outline-none placeholder:text-slate-400 dark:text-slate-100"
            />
            <button
              type="button"
              disabled={!followUpInput.trim() || isStreaming}
              onClick={handleSendFollowUp}
              className="flex h-8 w-8 shrink-0 items-center justify-center rounded-lg bg-brand-600 text-white transition hover:bg-brand-700 disabled:opacity-40"
              title="发送追问"
            >
              <Send className="h-3.5 w-3.5" />
            </button>
          </div>
        </div>
      </div>
    </div>
  );
};
