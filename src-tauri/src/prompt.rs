use crate::models::{
    ChatRole, ConversationTurn, SkillDefinition, SkillExecutionMode, BUILTIN_TRANSLATE_ID,
};

pub fn compose_initial_messages(
    skill: &SkillDefinition,
    selection: &str,
    translation_target: &str,
) -> Option<Vec<ConversationTurn>> {
    if skill.execution_mode == SkillExecutionMode::OpenFreeAsk {
        return None;
    }

    let mut messages = Vec::new();
    let sys = skill.system_prompt.trim();
    if !sys.is_empty() {
        messages.push(ConversationTurn {
            role: ChatRole::System,
            content: sys.to_string(),
            reasoning: None,
        });
    }

    let mut user_content = skill.prompt_template.replace("{selection}", selection);
    if skill.id == BUILTIN_TRANSLATE_ID {
        let rule = resolve_translation_rule(selection, translation_target);
        user_content = format!("{rule}\n\n{user_content}");
    }

    messages.push(ConversationTurn {
        role: ChatRole::User,
        content: user_content,
        reasoning: None,
    });

    Some(messages)
}

pub fn compose_follow_up_messages(
    selection: &str,
    prior_turns: &[ConversationTurn],
    question: &str,
) -> Vec<ConversationTurn> {
    let mut messages = Vec::with_capacity(prior_turns.len() + 2);
    messages.push(ConversationTurn {
        role: ChatRole::System,
        content: format!(
            "以下对话围绕用户当前选中的文本展开，请直接、准确地回答追问：\n\n---\n{selection}\n---"
        ),
        reasoning: None,
    });

    for turn in prior_turns {
        if turn.role != ChatRole::System {
            messages.push(ConversationTurn {
                role: turn.role,
                content: turn.content.clone(),
                reasoning: None,
            });
        }
    }

    messages.push(ConversationTurn {
        role: ChatRole::User,
        content: question.trim().to_string(),
        reasoning: None,
    });

    messages
}

pub fn resolve_translation_rule(selection: &str, translation_target: &str) -> String {
    let target = translation_target.trim();
    if target.is_empty() || target.eq_ignore_ascii_case("auto") {
        if contains_cjk(selection) {
            "请将以下内容翻译为自然地道的英文。".to_string()
        } else {
            "请将以下内容翻译为准确流畅的简体中文。".to_string()
        }
    } else {
        format!("请将以下内容翻译为{target}。")
    }
}

fn contains_cjk(text: &str) -> bool {
    text.chars().any(|c| {
        matches!(
            c as u32,
            0x4E00..=0x9FFF | 0x3400..=0x4DBF | 0x20000..=0x2A6DF | 0xF900..=0xFAFF
        )
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::models::{default_builtin_skills, BUILTIN_FREE_ASK_ID, BUILTIN_PROMPT_ENHANCE_ID};

    #[test]
    fn free_ask_does_not_auto_send() {
        let skills = default_builtin_skills();
        let free_ask = skills.iter().find(|s| s.id == BUILTIN_FREE_ASK_ID).unwrap();
        assert!(compose_initial_messages(free_ask, "hello", "auto").is_none());
    }

    #[test]
    fn prompt_enhance_includes_system_and_selection() {
        let skills = default_builtin_skills();
        let enhance = skills
            .iter()
            .find(|s| s.id == BUILTIN_PROMPT_ENHANCE_ID)
            .unwrap();
        let msgs = compose_initial_messages(enhance, "帮我写个周报简洁点", "auto").unwrap();
        assert_eq!(msgs.len(), 2);
        assert_eq!(msgs[0].role, ChatRole::System);
        assert!(msgs[1].content.contains("帮我写个周报简洁点"));
    }

    #[test]
    fn translate_auto_detects_chinese_and_english() {
        assert!(resolve_translation_rule("这是一段中文", "auto").contains("英文"));
        assert!(resolve_translation_rule("Hello world", "auto").contains("简体中文"));
        assert!(resolve_translation_rule("Hello", "日语").contains("日语"));
    }

    #[test]
    fn follow_up_scopes_to_selection() {
        let prior = vec![
            ConversationTurn {
                role: ChatRole::User,
                content: "解释一下".to_string(),
                reasoning: None,
            },
            ConversationTurn {
                role: ChatRole::Assistant,
                content: "这是解释".to_string(),
                reasoning: Some("内部思考".to_string()),
            },
        ];
        let msgs = compose_follow_up_messages("Rust ownership", &prior, "举个例子");
        assert_eq!(msgs.len(), 4);
        assert_eq!(msgs[0].role, ChatRole::System);
        assert!(msgs[0].content.contains("Rust ownership"));
        assert_eq!(msgs[3].content, "举个例子");
    }
}
