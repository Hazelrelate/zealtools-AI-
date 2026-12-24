# zealtools-AI- (ZealTools AI · Rust 重构版 v2.0)

> 7月15号起，不能再自定义创建智能体，连带着豆包划词工具也被禁了，没找到平替，所以自己做了一个——核心痛点是：**将对 AI 的口语化命令迅速转变成专业的可定义的提示词**，并在任意软件中毫秒级划词完成翻译、解释、总结、润色等自定义操作。

现已从原 C# / WPF（保留于 [`v1.1.0`](https://github.com/Hazelrelate/zealtools-AI-/releases/tag/v1.1.0) 标签）全面重构为 **Rust + Tauri v2 + WebView2**，体积缩减至约 10 MB、常驻内存约 30 MB，划词响应提速至毫秒级。

## 核心特点

- **毫秒级极速划词引擎（Rust + Win32 原生）**
  - 独立低级钩子线程（`WH_MOUSE_LL` / `WH_KEYBOARD_LL`），自动识别拖选与双击选词，自动过滤标题栏/边框/滚动条拖动误触发，保留全局快捷键后备（默认 `Ctrl+Alt+Q`）。
  - 两级取词：优先经常驻 COM STA 线程直读 UI Automation `TextPattern`（零剪贴板触碰）；对浏览器/Electron/微信等自动回退至 4 ms `GetClipboardSequenceNumber` 轮询取词，取完即无损恢复原剪贴板。
  - 常驻预热无焦点浮窗（`WS_EX_NOACTIVATE`），支持 **极速快捷浮条（一键直达前 5 技能）** 与 **极简小圆点** 两种样式切换。
- **口语转专业提示词 & 技能工作台**
  - 内置 8 项技能：**提示词优化（口语 → 专业提示词）**、翻译（智能中英互译或指定目标语言）、解释、总结、润色、扩写、反驳、自由提问。
  - 支持自由增删改自定义技能、15 款图标、排序、分别配置 System Prompt 与 `{selection}` 模板，以及为单个技能单独绑定模型。
- **DeepSeek 原生流式 + 自定义 OpenAI 兼容 API**
  - 开箱内置 DeepSeek 官方配置（支持 `deepseek-chat` 与 `deepseek-reasoner` 深度思考过程实时折叠展示），同时支持在设置中添加任意 OpenAI 兼容厂商接口。
  - API Key 仅通过 Windows Credential Manager 加密保存，不落盘明文，支持一键测试连接与首字延迟显示。
- **多显示器智能跟随 & 安全回写**
  - 回答面板自动识别选区/鼠标所在的显示器工作区与 DPI（含负坐标副屏与不同缩放屏），紧贴选区右侧或左侧弹出，支持 Markdown 渲染、代码高亮一键复制、多轮追问、`Esc` 快捷收起与窗口置顶。
  - 替换/插入回写前二次校验来源窗口、只读状态与选区一致性，任何不确定情况自动安全降级为复制。
- **隐私与本地历史**
  - 本地 SQLite（WAL 模式）自动保留最近 50 条划词记录，支持搜索、重新打开继续追问与清空。
  - 支持系统托盘常驻、开机自启动开关、单实例重复启动自动唤醒主界面。

## 快速使用

1. 前往 **Releases** 页面下载最新的 `ZealTools-AI-v2.0.3-win64-portable.zip`。
2. 解压到常规目录（例如 `D:\Apps\ZealToolsAI\`），确保 `zealtools-ai.exe` 与 `WebView2Loader.dll` 在同一目录。
3. 双击运行 `zealtools-ai.exe`，首次启动会自动打开设置页。
4. 在 **「模型与 API」** 中填入 DeepSeek（或自定义兼容接口）的 API Key，点击 **保存模型配置** → **测试连接**。
5. 在任意应用中拖选文字即可触发极速划词浮条；可在 **「常规与划词」** 中开启开机自动启动。

> 环境要求：Windows 10 / 11 x64（系统已自带 Microsoft Edge WebView2 Runtime）。

## 从源码构建

前置依赖：Node.js 20+、Rust 工具链（`stable-x86_64-pc-windows-msvc` 或 `stable-x86_64-pc-windows-gnu` + MinGW-w64）。

```powershell
# 1. 安装前端依赖并构建前端
npm install
npm run build

# 2. 运行 Rust 单元测试
cd src-tauri
cargo test --lib

# 3. 编译内嵌前端资源的 Release 可执行程序
cargo build --release --features custom-protocol
```

产物位于 `src-tauri/target/release/zealtools-ai.exe`。若使用 `x86_64-pc-windows-gnu` 工具链，运行时需将 `WebView2Loader.dll` 放置在 `exe` 同目录。

## 项目结构

```text
src/               # React + TypeScript + Tailwind 前端（浮条、结果窗、设置中心）
src-tauri/
  src/
    models.rs      # 核心领域模型与内置技能定义
    prompt.rs      # 提示词编排与翻译方向自动识别
    provider.rs    # DeepSeek / OpenAI 兼容流式 SSE 客户端（含 reasoning_content）
    credentials.rs # Windows Credential Manager 密钥读写
    storage.rs     # JSON 设置持久化与 SQLite 最近 50 条历史仓库
    win32/         # 低级鼠标键盘钩子、COM UIA + 4ms 剪贴板取词、多屏定位、安全回写
```

## 许可证

本项目采用 MIT License，详见 [LICENSE](LICENSE)。
