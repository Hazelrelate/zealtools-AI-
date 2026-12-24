use crate::credentials;
use crate::models::{
    ChatRole, ConnectionTestOutcome, ConversationTurn, ProviderKind, ProviderProfile,
};
use futures_util::StreamExt;
use reqwest::Client;
use serde::Serialize;
use serde_json::Value;
use std::time::{Duration, Instant};
use tokio::sync::watch;
use url::Url;

#[derive(Debug, Clone)]
pub enum StreamDelta {
    Content(String),
    Reasoning(String),
}

#[derive(Debug, Clone)]
pub struct ProviderError {
    pub kind: String,
    pub message: String,
}

impl ProviderError {
    pub fn new(kind: impl Into<String>, message: impl Into<String>) -> Self {
        Self {
            kind: kind.into(),
            message: message.into(),
        }
    }
}

pub struct ProviderClient {
    http: Client,
}

impl ProviderClient {
    pub fn new() -> Self {
        let http = Client::builder()
            .connect_timeout(Duration::from_secs(15))
            .pool_idle_timeout(Duration::from_secs(90))
            .tcp_keepalive(Duration::from_secs(30))
            .build()
            .expect("failed to build HTTP client");
        Self { http }
    }

    pub fn validate_profile(profile: &ProviderProfile) -> Result<Url, ProviderError> {
        if profile.display_name.trim().is_empty() {
            return Err(ProviderError::new("config", "配置名称不能为空"));
        }
        if profile.model.trim().is_empty() {
            return Err(ProviderError::new("config", "模型名称不能为空"));
        }
        let parsed = Url::parse(profile.base_url.trim())
            .map_err(|_| ProviderError::new("config", "Base URL 不是有效的 HTTP/HTTPS 地址"))?;
        if parsed.scheme() != "http" && parsed.scheme() != "https" {
            return Err(ProviderError::new("config", "Base URL 仅支持 HTTP 或 HTTPS"));
        }
        if parsed.query().is_some() || parsed.fragment().is_some() {
            return Err(ProviderError::new("config", "Base URL 不能包含查询参数或片段"));
        }
        let is_loopback = matches!(
            parsed.host_str(),
            Some("localhost") | Some("127.0.0.1") | Some("::1") | Some("[::1]")
        );
        if !is_loopback && parsed.scheme() != "https" {
            return Err(ProviderError::new("config", "非本机接口地址必须使用 HTTPS"));
        }
        Ok(parsed)
    }

    pub fn chat_completions_url(base_url: &str) -> Result<String, ProviderError> {
        let parsed = Url::parse(base_url.trim())
            .map_err(|_| ProviderError::new("config", "Base URL 无效"))?;
        let trimmed = parsed.as_str().trim_end_matches('/');
        if trimmed.ends_with("/chat/completions") {
            return Ok(trimmed.to_string());
        }
        Ok(format!("{trimmed}/chat/completions"))
    }

    pub async fn stream_chat<F>(
        &self,
        profile: &ProviderProfile,
        messages: &[ConversationTurn],
        max_tokens: Option<u32>,
        mut cancel_rx: watch::Receiver<bool>,
        mut on_delta: F,
    ) -> Result<(), ProviderError>
    where
        F: FnMut(StreamDelta),
    {
        Self::validate_profile(profile)?;
        if !profile.is_enabled {
            return Err(ProviderError::new("config", "该模型配置已被禁用"));
        }

        let api_key = credentials::read_secret(&profile.credential_target)
            .map_err(|e| ProviderError::new("auth", e))?
            .unwrap_or_default();

        let is_loopback = Url::parse(profile.base_url.trim())
            .ok()
            .and_then(|u| {
                u.host_str()
                    .map(|h| matches!(h, "localhost" | "127.0.0.1" | "::1" | "[::1]"))
            })
            .unwrap_or(false);

        if api_key.trim().is_empty() && !is_loopback {
            let hint = match profile.kind {
                ProviderKind::DeepSeek => "未配置 DeepSeek API Key，请先在「设置 → 模型 API」填写并保存",
                ProviderKind::OpenAiCompatible => "未配置该接口的 API Key，请先在「设置 → 模型 API」填写并保存",
            };
            return Err(ProviderError::new("auth", hint));
        }

        let endpoint = Self::chat_completions_url(&profile.base_url)?;
        let api_messages: Vec<ApiMessage<'_>> = messages
            .iter()
            .map(|m| ApiMessage {
                role: match m.role {
                    ChatRole::System => "system",
                    ChatRole::User => "user",
                    ChatRole::Assistant => "assistant",
                },
                content: &m.content,
            })
            .collect();

        let body = ChatCompletionRequest {
            model: profile.model.trim(),
            messages: api_messages,
            stream: true,
            max_tokens,
        };

        let mut req = self.http.post(&endpoint).json(&body);
        if !api_key.trim().is_empty() {
            req = req.bearer_auth(api_key.trim());
        }

        let resp = tokio::select! {
            _ = wait_cancelled(&mut cancel_rx) => {
                return Err(ProviderError::new("cancelled", "已停止生成"));
            }
            res = req.send() => {
                res.map_err(map_reqwest_error)?
            }
        };

        let status = resp.status();
        if !status.is_success() {
            let err_body = resp.text().await.unwrap_or_default();
            return Err(map_http_status(status.as_u16(), &err_body));
        }

        let mut byte_stream = resp.bytes_stream();
        let mut parser = SseLineParser::default();

        loop {
            let next_chunk = tokio::select! {
                _ = wait_cancelled(&mut cancel_rx) => {
                    return Err(ProviderError::new("cancelled", "已停止生成"));
                }
                chunk = byte_stream.next() => chunk
            };

            match next_chunk {
                Some(Ok(bytes)) => {
                    let events = parser.push_bytes(&bytes);
                    for data in events {
                        if data == "[DONE]" {
                            return Ok(());
                        }
                        match parse_chat_chunk(&data)? {
                            Some(deltas) => {
                                for d in deltas {
                                    on_delta(d);
                                }
                            }
                            None => {}
                        }
                    }
                }
                Some(Err(err)) => return Err(map_reqwest_error(err)),
                None => break,
            }
        }

        for data in parser.flush() {
            if data == "[DONE]" {
                break;
            }
            if let Some(deltas) = parse_chat_chunk(&data)? {
                for d in deltas {
                    on_delta(d);
                }
            }
        }

        Ok(())
    }

    pub async fn test_connection(&self, profile: &ProviderProfile) -> ConnectionTestOutcome {
        let start = Instant::now();
        let (tx, rx) = watch::channel(false);
        let test_messages = vec![ConversationTurn {
            role: ChatRole::User,
            content: "Reply with OK.".to_string(),
            reasoning: None,
        }];
        let mut received_any = false;
        let result = self
            .stream_chat(profile, &test_messages, Some(32), rx, |delta| {
                let non_empty = match &delta {
                    StreamDelta::Content(t) => !t.trim().is_empty(),
                    StreamDelta::Reasoning(t) => !t.trim().is_empty(),
                };
                if non_empty && !received_any {
                    received_any = true;
                    let _ = tx.send(true);
                }
            })
            .await;

        let latency = start.elapsed().as_millis() as u64;
        if received_any {
            return ConnectionTestOutcome {
                success: true,
                latency_ms: Some(latency),
                message: format!("连接成功（首字延迟 {latency} ms）"),
                error_kind: None,
            };
        }

        match result {
            Ok(()) => ConnectionTestOutcome {
                success: false,
                latency_ms: Some(latency),
                message: "接口已响应，但未返回有效内容".to_string(),
                error_kind: Some("invalid_response".to_string()),
            },
            Err(err) => ConnectionTestOutcome {
                success: false,
                latency_ms: Some(latency),
                message: err.message,
                error_kind: Some(err.kind),
            },
        }
    }
}

async fn wait_cancelled(rx: &mut watch::Receiver<bool>) {
    if *rx.borrow() {
        return;
    }
    while rx.changed().await.is_ok() {
        if *rx.borrow() {
            return;
        }
    }
}

#[derive(Serialize)]
struct ChatCompletionRequest<'a> {
    model: &'a str,
    messages: Vec<ApiMessage<'a>>,
    stream: bool,
    #[serde(skip_serializing_if = "Option::is_none")]
    max_tokens: Option<u32>,
}

#[derive(Serialize)]
struct ApiMessage<'a> {
    role: &'a str,
    content: &'a str,
}

#[derive(Default)]
pub struct SseLineParser {
    buffer: Vec<u8>,
    event_data: Vec<String>,
}

impl SseLineParser {
    pub fn push_bytes(&mut self, bytes: &[u8]) -> Vec<String> {
        self.buffer.extend_from_slice(bytes);
        let mut out = Vec::new();
        while let Some(pos) = self.buffer.iter().position(|&b| b == b'\n') {
            let mut line_bytes = self.buffer.drain(..=pos).collect::<Vec<u8>>();
            while matches!(line_bytes.last(), Some(b'\n' | b'\r')) {
                line_bytes.pop();
            }
            let line = String::from_utf8_lossy(&line_bytes);
            self.process_line(&line, &mut out);
        }
        out
    }

    pub fn flush(&mut self) -> Vec<String> {
        let mut out = Vec::new();
        if !self.buffer.is_empty() {
            let tail = String::from_utf8_lossy(&self.buffer).trim_end_matches('\r').to_string();
            self.buffer.clear();
            self.process_line(&tail, &mut out);
        }
        if !self.event_data.is_empty() {
            out.push(self.event_data.join("\n"));
            self.event_data.clear();
        }
        out
    }

    fn process_line(&mut self, line: &str, out: &mut Vec<String>) {
        if line.is_empty() {
            if !self.event_data.is_empty() {
                out.push(self.event_data.join("\n"));
                self.event_data.clear();
            }
            return;
        }
        if line.starts_with(':') {
            return;
        }
        if let Some(rest) = line.strip_prefix("data:") {
            self.event_data.push(rest.trim_start().to_string());
        }
    }
}

pub fn parse_chat_chunk(raw_json: &str) -> Result<Option<Vec<StreamDelta>>, ProviderError> {
    let value: Value = serde_json::from_str(raw_json)
        .map_err(|_| ProviderError::new("invalid_response", "模型流式响应 JSON 解析失败"))?;

    if let Some(err_obj) = value.get("error") {
        let msg = err_obj
            .get("message")
            .and_then(|v| v.as_str())
            .unwrap_or("上游模型返回错误");
        return Err(ProviderError::new("upstream_error", msg));
    }

    let Some(choices) = value.get("choices").and_then(|v| v.as_array()) else {
        return Ok(None);
    };
    if choices.is_empty() {
        return Ok(None);
    }

    let delta = &choices[0]["delta"];
    let mut results = Vec::new();

    if let Some(reasoning) = delta.get("reasoning_content").and_then(|v| v.as_str()) {
        if !reasoning.is_empty() {
            results.push(StreamDelta::Reasoning(reasoning.to_string()));
        }
    }
    if let Some(content) = delta.get("content").and_then(|v| v.as_str()) {
        if !content.is_empty() {
            results.push(StreamDelta::Content(content.to_string()));
        }
    }

    if results.is_empty() {
        Ok(None)
    } else {
        Ok(Some(results))
    }
}

fn map_reqwest_error(err: reqwest::Error) -> ProviderError {
    if err.is_timeout() {
        ProviderError::new("timeout", "请求超时，请检查网络连接或稍后重试")
    } else if err.is_connect() {
        ProviderError::new("unreachable", "无法连接到模型服务地址，请检查网络或代理设置")
    } else {
        ProviderError::new("network", format!("网络请求失败: {err}"))
    }
}

fn map_http_status(status: u16, body: &str) -> ProviderError {
    let extracted_msg = serde_json::from_str::<Value>(body)
        .ok()
        .and_then(|v| {
            v.get("error")
                .and_then(|e| e.get("message"))
                .and_then(|m| m.as_str())
                .map(|s| s.to_string())
        });

    match status {
        401 | 403 => ProviderError::new(
            "auth",
            extracted_msg.unwrap_or_else(|| "鉴权失败：请检查 API Key 是否正确或已过期".to_string()),
        ),
        402 => ProviderError::new(
            "balance",
            extracted_msg.unwrap_or_else(|| "账户余额不足，请检查 DeepSeek / 模型服务商账单余额".to_string()),
        ),
        404 => ProviderError::new(
            "model_not_found",
            extracted_msg.unwrap_or_else(|| "模型或接口路径不存在（404），请检查 Base URL 与模型名".to_string()),
        ),
        429 => ProviderError::new(
            "rate_limited",
            extracted_msg.unwrap_or_else(|| "请求过于频繁（429 限流），请稍后重试".to_string()),
        ),
        500..=599 => ProviderError::new(
            "server_error",
            extracted_msg.unwrap_or_else(|| format!("模型服务端暂时异常（HTTP {status}），请稍后重试")),
        ),
        _ => ProviderError::new(
            "http_error",
            extracted_msg.unwrap_or_else(|| format!("接口请求失败（HTTP {status}）")),
        ),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn normalizes_deepseek_and_full_endpoints() {
        assert_eq!(
            ProviderClient::chat_completions_url("https://api.deepseek.com").unwrap(),
            "https://api.deepseek.com/chat/completions"
        );
        assert_eq!(
            ProviderClient::chat_completions_url("https://api.deepseek.com/v1/").unwrap(),
            "https://api.deepseek.com/v1/chat/completions"
        );
        assert_eq!(
            ProviderClient::chat_completions_url("https://api.deepseek.com/chat/completions")
                .unwrap(),
            "https://api.deepseek.com/chat/completions"
        );
    }

    #[test]
    fn parses_split_sse_with_deepseek_reasoning() {
        let mut parser = SseLineParser::default();
        let part1 = b"data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"\xe6\x80\x9d";
        let part2 = b"\xe8\x80\x83\",\"content\":null}}]}\n\ndata: {\"choices\":[{\"delta\":{\"content\":\"OK\"}}]}\n\ndata: [DONE]\n\n";
        assert!(parser.push_bytes(part1).is_empty());
        let events = parser.push_bytes(part2);
        assert_eq!(events.len(), 3);
        let d1 = parse_chat_chunk(&events[0]).unwrap().unwrap();
        assert!(matches!(&d1[0], StreamDelta::Reasoning(s) if s == "思考"));
        let d2 = parse_chat_chunk(&events[1]).unwrap().unwrap();
        assert!(matches!(&d2[0], StreamDelta::Content(s) if s == "OK"));
        assert_eq!(events[2], "[DONE]");
    }
}
