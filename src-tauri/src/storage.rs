use crate::models::{
    default_builtin_skills, AppSettings, ChatRole, ConversationTurn, HistorySession,
    HistorySessionSummary, HISTORY_MAX_SESSIONS,
};
use parking_lot::Mutex;
use rusqlite::{params, Connection};
use std::fs;
use std::path::{Path, PathBuf};

pub fn app_data_dir() -> PathBuf {
    if let Some(custom) = std::env::var_os("ZEALTOOLS_DATA_DIR") {
        let p = PathBuf::from(custom);
        if !p.as_os_str().is_empty() {
            return p;
        }
    }
    // Preserve portable sibling `data/` directory if user already configured it there
    if let Some(portable_dir) = std::env::current_exe()
        .ok()
        .and_then(|e| e.parent().map(|p| p.join("data")))
    {
        if portable_dir.join("settings.json").exists() {
            return portable_dir;
        }
    }
    if let Some(base) = dirs::data_local_dir() {
        let candidate = base.join("ZealToolsAI");
        if fs::create_dir_all(&candidate).is_ok() {
            return candidate;
        }
    }
    std::env::current_exe()
        .ok()
        .and_then(|e| e.parent().map(|p| p.join("data")))
        .unwrap_or_else(|| PathBuf::from("./data"))
}

pub struct SettingsStore {
    path: PathBuf,
    lock: Mutex<()>,
}

impl SettingsStore {
    pub fn new(path: PathBuf) -> Self {
        Self {
            path,
            lock: Mutex::new(()),
        }
    }

    pub fn load(&self) -> AppSettings {
        let _guard = self.lock.lock();
        if !self.path.exists() {
            let defaults = AppSettings::default();
            let _ = self.write_unlocked(&defaults);
            return defaults;
        }
        match fs::read_to_string(&self.path)
            .ok()
            .and_then(|raw| serde_json::from_str::<AppSettings>(&raw).ok())
        {
            Some(mut settings) => {
                ensure_builtin_skills(&mut settings);
                settings
            }
            None => AppSettings::default(),
        }
    }

    pub fn save(&self, settings: &AppSettings) -> Result<(), String> {
        let _guard = self.lock.lock();
        self.write_unlocked(settings)
    }

    fn write_unlocked(&self, settings: &AppSettings) -> Result<(), String> {
        if let Some(parent) = self.path.parent() {
            fs::create_dir_all(parent).map_err(|e| format!("无法创建配置目录: {e}"))?;
        }
        let json = serde_json::to_string_pretty(settings)
            .map_err(|e| format!("序列化设置失败: {e}"))?;
        let tmp_path = self.path.with_extension("json.tmp");
        fs::write(&tmp_path, json).map_err(|e| format!("写入临时配置失败: {e}"))?;
        fs::rename(&tmp_path, &self.path).map_err(|e| format!("更新配置文件失败: {e}"))?;
        Ok(())
    }
}

fn ensure_builtin_skills(settings: &mut AppSettings) {
    let builtins = default_builtin_skills();
    for b in builtins {
        if !settings.skills.iter().any(|s| s.id == b.id) {
            let mut missing = b;
            missing.order = settings.skills.len();
            settings.skills.push(missing);
        }
    }
    settings.skills.sort_by_key(|s| s.order);
    for (idx, skill) in settings.skills.iter_mut().enumerate() {
        skill.order = idx;
    }
}

pub struct HistoryRepository {
    db_path: PathBuf,
    write_lock: Mutex<()>,
}

impl HistoryRepository {
    pub fn new(db_path: PathBuf) -> Result<Self, String> {
        if let Some(parent) = db_path.parent() {
            fs::create_dir_all(parent).map_err(|e| format!("无法创建数据库目录: {e}"))?;
        }
        let repo = Self {
            db_path,
            write_lock: Mutex::new(()),
        };
        repo.init_schema()?;
        Ok(repo)
    }

    fn open(&self) -> Result<Connection, String> {
        let conn = Connection::open(&self.db_path)
            .map_err(|e| format!("打开历史数据库失败: {e}"))?;
        conn.execute_batch(
            "PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;",
        )
        .map_err(|e| format!("初始化 SQLite PRAGMA 失败: {e}"))?;
        Ok(conn)
    }

    fn init_schema(&self) -> Result<(), String> {
        let _guard = self.write_lock.lock();
        let conn = self.open()?;
        conn.execute_batch(
            r#"
            CREATE TABLE IF NOT EXISTS sessions (
                id TEXT PRIMARY KEY,
                created_at TEXT NOT NULL,
                source_process TEXT NOT NULL,
                skill_id TEXT NOT NULL,
                skill_name TEXT NOT NULL,
                provider_display_name TEXT NOT NULL,
                model_name TEXT NOT NULL,
                selection_text TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS turns (
                session_id TEXT NOT NULL,
                ordinal INTEGER NOT NULL,
                role INTEGER NOT NULL,
                content TEXT NOT NULL,
                reasoning TEXT,
                PRIMARY KEY (session_id, ordinal),
                FOREIGN KEY (session_id) REFERENCES sessions(id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS idx_sessions_created_at ON sessions(created_at DESC);
            "#,
        )
        .map_err(|e| format!("创建历史表结构失败: {e}"))?;
        Ok(())
    }

    pub fn upsert(&self, session: &HistorySession) -> Result<(), String> {
        let _guard = self.write_lock.lock();
        let mut conn = self.open()?;
        let tx = conn
            .transaction()
            .map_err(|e| format!("开启事务失败: {e}"))?;

        tx.execute(
            r#"
            INSERT INTO sessions (
                id, created_at, source_process, skill_id, skill_name,
                provider_display_name, model_name, selection_text
            ) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8)
            ON CONFLICT(id) DO UPDATE SET
                created_at = excluded.created_at,
                skill_id = excluded.skill_id,
                skill_name = excluded.skill_name,
                provider_display_name = excluded.provider_display_name,
                model_name = excluded.model_name
            "#,
            params![
                session.id,
                session.created_at,
                session.source_process,
                session.skill_id,
                session.skill_name,
                session.provider_display_name,
                session.model_name,
                session.selection_text
            ],
        )
        .map_err(|e| format!("保存会话失败: {e}"))?;

        tx.execute("DELETE FROM turns WHERE session_id = ?1", params![session.id])
            .map_err(|e| format!("清理旧轮次失败: {e}"))?;

        for (ordinal, turn) in session.turns.iter().enumerate() {
            tx.execute(
                "INSERT INTO turns (session_id, ordinal, role, content, reasoning) VALUES (?1, ?2, ?3, ?4, ?5)",
                params![
                    session.id,
                    ordinal as i64,
                    role_to_int(turn.role),
                    turn.content,
                    turn.reasoning
                ],
            )
            .map_err(|e| format!("保存对话轮次失败: {e}"))?;
        }

        tx.execute(
            r#"
            DELETE FROM sessions
            WHERE id IN (
                SELECT id FROM sessions ORDER BY created_at DESC, id DESC LIMIT -1 OFFSET ?1
            )
            "#,
            params![HISTORY_MAX_SESSIONS as i64],
        )
        .map_err(|e| format!("淘汰超限历史失败: {e}"))?;

        tx.commit().map_err(|e| format!("提交历史事务失败: {e}"))?;
        Ok(())
    }

    pub fn search(&self, query: &str) -> Result<Vec<HistorySessionSummary>, String> {
        let conn = self.open()?;
        let escaped = escape_like(query.trim());
        let pattern = format!("%{escaped}%");
        let mut stmt = conn
            .prepare(
                r#"
                SELECT id, created_at, source_process, skill_name, provider_display_name,
                       model_name, substr(selection_text, 1, 100)
                FROM sessions
                WHERE selection_text LIKE ?1 ESCAPE '\'
                   OR skill_name LIKE ?1 ESCAPE '\'
                   OR source_process LIKE ?1 ESCAPE '\'
                   OR model_name LIKE ?1 ESCAPE '\'
                ORDER BY created_at DESC
                LIMIT ?2
                "#,
            )
            .map_err(|e| format!("查询历史失败: {e}"))?;

        let rows = stmt
            .query_map(params![pattern, HISTORY_MAX_SESSIONS as i64], |row| {
                Ok(HistorySessionSummary {
                    id: row.get(0)?,
                    created_at: row.get(1)?,
                    source_process: row.get(2)?,
                    skill_name: row.get(3)?,
                    provider_display_name: row.get(4)?,
                    model_name: row.get(5)?,
                    selection_preview: row.get(6)?,
                })
            })
            .map_err(|e| format!("读取历史列表失败: {e}"))?;

        let mut list = Vec::new();
        for item in rows {
            list.push(item.map_err(|e| format!("解析历史记录失败: {e}"))?);
        }
        Ok(list)
    }

    pub fn get(&self, id: &str) -> Result<Option<HistorySession>, String> {
        let conn = self.open()?;
        let mut stmt = conn
            .prepare(
                r#"
                SELECT id, created_at, source_process, skill_id, skill_name,
                       provider_display_name, model_name, selection_text
                FROM sessions
                WHERE id = ?1
                "#,
            )
            .map_err(|e| format!("读取会话详情失败: {e}"))?;

        let mut rows = stmt
            .query(params![id])
            .map_err(|e| format!("查询会话详情失败: {e}"))?;
        let Some(row) = rows.next().map_err(|e| format!("读取会话行失败: {e}"))? else {
            return Ok(None);
        };

        let mut session = HistorySession {
            id: row.get(0).map_err(|e| e.to_string())?,
            created_at: row.get(1).map_err(|e| e.to_string())?,
            source_process: row.get(2).map_err(|e| e.to_string())?,
            skill_id: row.get(3).map_err(|e| e.to_string())?,
            skill_name: row.get(4).map_err(|e| e.to_string())?,
            provider_display_name: row.get(5).map_err(|e| e.to_string())?,
            model_name: row.get(6).map_err(|e| e.to_string())?,
            selection_text: row.get(7).map_err(|e| e.to_string())?,
            turns: Vec::new(),
        };

        let mut turn_stmt = conn
            .prepare(
                "SELECT role, content, reasoning FROM turns WHERE session_id = ?1 ORDER BY ordinal ASC",
            )
            .map_err(|e| format!("读取对话轮次失败: {e}"))?;
        let turn_rows = turn_stmt
            .query_map(params![id], |r| {
                let role_int: i64 = r.get(0)?;
                Ok(ConversationTurn {
                    role: int_to_role(role_int),
                    content: r.get(1)?,
                    reasoning: r.get(2)?,
                })
            })
            .map_err(|e| format!("查询对话轮次失败: {e}"))?;

        for t in turn_rows {
            session.turns.push(t.map_err(|e| e.to_string())?);
        }
        Ok(Some(session))
    }

    pub fn delete(&self, id: &str) -> Result<(), String> {
        let _guard = self.write_lock.lock();
        let conn = self.open()?;
        conn.execute("DELETE FROM sessions WHERE id = ?1", params![id])
            .map_err(|e| format!("删除历史记录失败: {e}"))?;
        Ok(())
    }

    pub fn clear(&self) -> Result<(), String> {
        let _guard = self.write_lock.lock();
        let conn = self.open()?;
        conn.execute("DELETE FROM sessions", [])
            .map_err(|e| format!("清空历史记录失败: {e}"))?;
        let _ = conn.execute_batch("PRAGMA wal_checkpoint(TRUNCATE);");
        Ok(())
    }

    pub fn path(&self) -> &Path {
        &self.db_path
    }
}

fn role_to_int(role: ChatRole) -> i64 {
    match role {
        ChatRole::System => 0,
        ChatRole::User => 1,
        ChatRole::Assistant => 2,
    }
}

fn int_to_role(v: i64) -> ChatRole {
    match v {
        0 => ChatRole::System,
        1 => ChatRole::User,
        _ => ChatRole::Assistant,
    }
}

fn escape_like(value: &str) -> String {
    value
        .replace('\\', "\\\\")
        .replace('%', "\\%")
        .replace('_', "\\_")
}

#[cfg(test)]
mod tests {
    use super::*;
    use tempfile::tempdir;

    #[test]
    fn settings_roundtrip() {
        let dir = tempdir().unwrap();
        let store = SettingsStore::new(dir.path().join("settings.json"));
        let mut s = store.load();
        assert_eq!(s.hotkey, "Ctrl+Alt+Q");
        s.translation_target = "英文".to_string();
        store.save(&s).unwrap();
        let loaded = store.load();
        assert_eq!(loaded.translation_target, "英文");
        assert!(loaded.skills.len() >= 8);
    }

    #[test]
    fn history_evicts_beyond_50_sessions() {
        let dir = tempdir().unwrap();
        let repo = HistoryRepository::new(dir.path().join("history.db")).unwrap();
        for i in 0..55 {
            repo.upsert(&HistorySession {
                id: format!("sess-{i:03}"),
                created_at: format!("2026-12-24T10:{i:02}:00Z"),
                source_process: "chrome".to_string(),
                skill_id: "builtin-translate".to_string(),
                skill_name: "翻译".to_string(),
                provider_display_name: "DeepSeek 官方".to_string(),
                model_name: "deepseek-chat".to_string(),
                selection_text: format!("selection text #{i}"),
                turns: vec![ConversationTurn {
                    role: ChatRole::Assistant,
                    content: format!("answer #{i}"),
                    reasoning: None,
                }],
            })
            .unwrap();
        }
        let all = repo.search("").unwrap();
        assert_eq!(all.len(), HISTORY_MAX_SESSIONS);
        assert_eq!(all[0].id, "sess-054");
        assert!(repo.get("sess-000").unwrap().is_none());
        let detail = repo.get("sess-054").unwrap().unwrap();
        assert_eq!(detail.turns.len(), 1);
        repo.clear().unwrap();
        assert!(repo.search("").unwrap().is_empty());
    }
}
