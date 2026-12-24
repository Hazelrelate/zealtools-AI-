use serde::{Deserialize, Serialize};

pub const MAX_SELECTION_CHARS: usize = 100_000;
pub const HISTORY_MAX_SESSIONS: usize = 50;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum ProviderKind {
    DeepSeek,
    OpenAiCompatible,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ProviderProfile {
    pub id: String,
    pub display_name: String,
    pub kind: ProviderKind,
    pub base_url: String,
    pub model: String,
    pub credential_target: String,
    pub is_enabled: bool,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ProviderProfileView {
    pub id: String,
    pub display_name: String,
    pub kind: ProviderKind,
    pub base_url: String,
    pub model: String,
    pub credential_target: String,
    pub is_enabled: bool,
    pub is_default: bool,
    pub has_api_key: bool,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum SkillOrigin {
    BuiltIn,
    Custom,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum SkillExecutionMode {
    StreamResult,
    OpenFreeAsk,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SkillDefinition {
    pub id: String,
    pub name: String,
    pub icon: String,
    pub description: String,
    pub system_prompt: String,
    pub prompt_template: String,
    pub origin: SkillOrigin,
    pub execution_mode: SkillExecutionMode,
    pub is_enabled: bool,
    pub order: usize,
    #[serde(default)]
    pub provider_id: Option<String>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum ToolbarStyle {
    QuickBar,
    MiniDot,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum AppFilterMode {
    All,
    Allowlist,
    Blocklist,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum ThemeMode {
    System,
    Light,
    Dark,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct AppSettings {
    pub schema_version: u32,
    pub enabled: bool,
    pub hotkey: String,
    pub start_with_windows: bool,
    pub auto_popup_enabled: bool,
    pub toolbar_style: ToolbarStyle,
    pub app_filter_mode: AppFilterMode,
    pub app_filter_processes: Vec<String>,
    pub translation_target: String,
    pub theme: ThemeMode,
    pub skills: Vec<SkillDefinition>,
    pub provider_profiles: Vec<ProviderProfile>,
    pub default_provider_id: Option<String>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ScreenPoint {
    pub x: i32,
    pub y: i32,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ScreenSize {
    pub width: i32,
    pub height: i32,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ScreenRect {
    pub x: i32,
    pub y: i32,
    pub width: i32,
    pub height: i32,
}

impl ScreenRect {
    pub fn right(&self) -> i32 {
        self.x + self.width
    }

    pub fn bottom(&self) -> i32 {
        self.y + self.height
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SelectionSnapshot {
    pub id: String,
    pub text: String,
    pub source_hwnd: isize,
    pub source_process: String,
    pub source_pid: u32,
    pub source_tid: u32,
    pub mouse_x: i32,
    pub mouse_y: i32,
    pub anchor_rect: Option<ScreenRect>,
    pub capture_ms: u64,
    pub capture_method: String,
    pub captured_at: String,
    pub is_read_only: bool,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum ChatRole {
    System,
    User,
    Assistant,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ConversationTurn {
    pub role: ChatRole,
    pub content: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub reasoning: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct HistorySession {
    pub id: String,
    pub created_at: String,
    pub source_process: String,
    pub skill_id: String,
    pub skill_name: String,
    pub provider_display_name: String,
    pub model_name: String,
    pub selection_text: String,
    pub turns: Vec<ConversationTurn>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct HistorySessionSummary {
    pub id: String,
    pub created_at: String,
    pub source_process: String,
    pub skill_name: String,
    pub provider_display_name: String,
    pub model_name: String,
    pub selection_preview: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ConnectionTestOutcome {
    pub success: bool,
    pub latency_ms: Option<u64>,
    pub message: String,
    pub error_kind: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct WritebackOutcome {
    pub succeeded: bool,
    pub copied_as_fallback: bool,
    pub message: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct StreamEventPayload {
    pub request_id: String,
    pub kind: String, // "delta" | "reasoning" | "done" | "error" | "cancelled"
    pub text: Option<String>,
    pub error: Option<String>,
    pub error_kind: Option<String>,
    pub elapsed_ms: u64,
}

pub const ICON_CATALOG: &[&str] = &[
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
];

pub const BUILTIN_PROMPT_ENHANCE_ID: &str = "builtin-prompt-enhance";
pub const BUILTIN_TRANSLATE_ID: &str = "builtin-translate";
pub const BUILTIN_EXPLAIN_ID: &str = "builtin-explain";
pub const BUILTIN_SUMMARIZE_ID: &str = "builtin-summarize";
pub const BUILTIN_POLISH_ID: &str = "builtin-polish";
pub const BUILTIN_EXPAND_ID: &str = "builtin-expand";
pub const BUILTIN_REBUT_ID: &str = "builtin-rebut";
pub const BUILTIN_FREE_ASK_ID: &str = "builtin-free-ask";
pub const DEFAULT_DEEPSEEK_PROVIDER_ID: &str = "provider-deepseek-default";

pub fn default_builtin_skills() -> Vec<SkillDefinition> {
    vec![
        SkillDefinition {
            id: BUILTIN_PROMPT_ENHANCE_ID.to_string(),
            name: "提示词优化".to_string(),
            icon: "Sparkles".to_string(),
            description: "将口语化、零散的指令迅速转化为结构化专业提示词，直接可复制发给 AI".to_string(),
            system_prompt: "你是一名资深 Prompt Engineering 专家。你的唯一任务是将用户的口语化需求迅速重构为清晰、无歧义、可直接复制使用的专业提示词。除非用户需求存在决定性缺失，否则不要寒暄、不要解释改写原理，直接输出可直接投喂给大模型的最终提示词（包含清晰的角色定位、任务目标、核心约束与输出格式要求）。".to_string(),
            prompt_template: "请将以下口语化指令改写为结构清晰、可直接使用的专业 AI 提示词：\n\n{selection}".to_string(),
            origin: SkillOrigin::BuiltIn,
            execution_mode: SkillExecutionMode::StreamResult,
            is_enabled: true,
            order: 0,
            provider_id: None,
        },
        SkillDefinition {
            id: BUILTIN_TRANSLATE_ID.to_string(),
            name: "翻译".to_string(),
            icon: "Languages".to_string(),
            description: "智能识别语种并准确自然地翻译，只输出高质量译文".to_string(),
            system_prompt: "你是一名专业翻译专家，精通技术、学术与日常表达。忠实保留原意、术语与语气，行文自然地道，仅输出最终译文，不附加多余解释。".to_string(),
            prompt_template: "请准确、自然地翻译以下内容，只输出译文：\n\n{selection}".to_string(),
            origin: SkillOrigin::BuiltIn,
            execution_mode: SkillExecutionMode::StreamResult,
            is_enabled: true,
            order: 1,
            provider_id: None,
        },
        SkillDefinition {
            id: BUILTIN_EXPLAIN_ID.to_string(),
            name: "解释".to_string(),
            icon: "BookOpen".to_string(),
            description: "用清晰简洁的中文拆解概念含义、逻辑与必要背景".to_string(),
            system_prompt: "你擅长用精准、通俗且结构化的中文解释复杂概念、代码片段或专业术语。先给一句话核心结论，再补充关键机制或背景。".to_string(),
            prompt_template: "请用简体中文清晰解释以下内容，说明核心含义和必要背景：\n\n{selection}".to_string(),
            origin: SkillOrigin::BuiltIn,
            execution_mode: SkillExecutionMode::StreamResult,
            is_enabled: true,
            order: 2,
            provider_id: None,
        },
        SkillDefinition {
            id: BUILTIN_SUMMARIZE_ID.to_string(),
            name: "总结".to_string(),
            icon: "ListTree".to_string(),
            description: "提炼核心观点、关键事实与结构化结论".to_string(),
            system_prompt: "你擅长高密度信息提炼。提取核心结论与关键事实，避免空话与重复。".to_string(),
            prompt_template: "请用简体中文提炼以下内容的核心观点与关键信息：\n\n{selection}".to_string(),
            origin: SkillOrigin::BuiltIn,
            execution_mode: SkillExecutionMode::StreamResult,
            is_enabled: true,
            order: 3,
            provider_id: None,
        },
        SkillDefinition {
            id: BUILTIN_POLISH_ID.to_string(),
            name: "润色".to_string(),
            icon: "Wand2".to_string(),
            description: "保持原语言、事实与语气，提升流畅度与专业性".to_string(),
            system_prompt: "你是一名专业文字编辑。保持原文语言、核心事实和意图不变，消除语病与冗余，提升表达准确度与可读性，直接输出润色后的文本。".to_string(),
            prompt_template: "请润色以下文本，保持原文语言、事实与语气，仅输出润色结果：\n\n{selection}".to_string(),
            origin: SkillOrigin::BuiltIn,
            execution_mode: SkillExecutionMode::StreamResult,
            is_enabled: true,
            order: 4,
            provider_id: None,
        },
        SkillDefinition {
            id: BUILTIN_EXPAND_ID.to_string(),
            name: "扩写".to_string(),
            icon: "Maximize2".to_string(),
            description: "保持原语言与核心观点，补充细节与逻辑衔接".to_string(),
            system_prompt: "你是一名专业写作助手。围绕原文核心论点补充具体细节、例证与逻辑过渡，保持原文语言风格。".to_string(),
            prompt_template: "请保持原文语言和核心观点，对以下内容进行充实扩写：\n\n{selection}".to_string(),
            origin: SkillOrigin::BuiltIn,
            execution_mode: SkillExecutionMode::StreamResult,
            is_enabled: true,
            order: 5,
            provider_id: None,
        },
        SkillDefinition {
            id: BUILTIN_REBUT_ID.to_string(),
            name: "反驳".to_string(),
            icon: "Scale".to_string(),
            description: "审视隐含前提、逻辑漏洞、证据缺口与反例".to_string(),
            system_prompt: "你是一名严谨的批判性思维评审专家。客观指出论述中的隐含前提、推理漏洞、证据缺口和潜在反例，直击要点。".to_string(),
            prompt_template: "请用简体中文分析以下内容的薄弱前提、证据缺口和可能反例：\n\n{selection}".to_string(),
            origin: SkillOrigin::BuiltIn,
            execution_mode: SkillExecutionMode::StreamResult,
            is_enabled: true,
            order: 6,
            provider_id: None,
        },
        SkillDefinition {
            id: BUILTIN_FREE_ASK_ID.to_string(),
            name: "自由提问".to_string(),
            icon: "MessageSquare".to_string(),
            description: "打开结果窗口并围绕所选文本自由对话，不自动发送请求".to_string(),
            system_prompt: String::new(),
            prompt_template: "{selection}".to_string(),
            origin: SkillOrigin::BuiltIn,
            execution_mode: SkillExecutionMode::OpenFreeAsk,
            is_enabled: true,
            order: 7,
            provider_id: None,
        },
    ]
}

pub fn default_deepseek_profile() -> ProviderProfile {
    ProviderProfile {
        id: DEFAULT_DEEPSEEK_PROVIDER_ID.to_string(),
        display_name: "DeepSeek 官方".to_string(),
        kind: ProviderKind::DeepSeek,
        base_url: "https://api.deepseek.com".to_string(),
        model: "deepseek-chat".to_string(),
        credential_target: format!("ZealToolsAI/{DEFAULT_DEEPSEEK_PROVIDER_ID}"),
        is_enabled: true,
    }
}

impl Default for AppSettings {
    fn default() -> Self {
        let deepseek = default_deepseek_profile();
        let default_id = deepseek.id.clone();
        Self {
            schema_version: 2,
            enabled: true,
            hotkey: "Ctrl+Alt+Q".to_string(),
            start_with_windows: false,
            auto_popup_enabled: true,
            toolbar_style: ToolbarStyle::QuickBar,
            app_filter_mode: AppFilterMode::All,
            app_filter_processes: Vec::new(),
            translation_target: "auto".to_string(),
            theme: ThemeMode::System,
            skills: default_builtin_skills(),
            provider_profiles: vec![deepseek],
            default_provider_id: Some(default_id),
        }
    }
}

pub fn validate_skill(skill: &SkillDefinition) -> Result<(), String> {
    let name = skill.name.trim();
    if name.is_empty() || name.chars().count() > 20 {
        return Err("技能名称必须为 1 至 20 个字符".to_string());
    }
    if !ICON_CATALOG.contains(&skill.icon.as_str()) {
        return Err("技能图标不在内置图标库中".to_string());
    }
    if skill.prompt_template.trim().is_empty() || skill.prompt_template.chars().count() > 10_000 {
        return Err("提示词模板必须为 1 至 10,000 个字符".to_string());
    }
    if !skill.prompt_template.contains("{selection}") {
        return Err("提示词模板必须包含 {selection} 占位符".to_string());
    }
    Ok(())
}
