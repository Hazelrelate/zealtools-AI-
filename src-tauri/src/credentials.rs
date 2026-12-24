const TARGET_PREFIX: &str = "ZealToolsAI/";

fn validate_target(target: &str) -> Result<(), String> {
    if !target.starts_with(TARGET_PREFIX) || target.len() <= TARGET_PREFIX.len() {
        return Err("凭据标识超出 ZealToolsAI/ 安全命名空间".to_string());
    }
    Ok(())
}

#[cfg(windows)]
mod platform {
    use super::{validate_target, TARGET_PREFIX};
    use std::ffi::OsStr;
    use std::os::windows::ffi::OsStrExt;
    use windows::core::{PCWSTR, PWSTR};
    use windows::Win32::Foundation::ERROR_NOT_FOUND;
    use windows::Win32::Security::Credentials::{
        CredDeleteW, CredEnumerateW, CredFree, CredReadW, CredWriteW, CREDENTIALW,
        CRED_PERSIST_LOCAL_MACHINE, CRED_TYPE_GENERIC,
    };

    fn to_wide(s: &str) -> Vec<u16> {
        OsStr::new(s).encode_wide().chain(Some(0)).collect()
    }

    pub fn write_secret(target: &str, secret: &str) -> Result<(), String> {
        validate_target(target)?;
        let mut target_w = to_wide(target);
        let user_name = std::env::var("USERNAME").unwrap_or_else(|_| "CurrentUser".to_string());
        let mut user_w = to_wide(&user_name);
        let mut secret_u16: Vec<u16> = secret.encode_utf16().collect();
        let mut secret_bytes: Vec<u8> = secret_u16
            .iter()
            .flat_map(|unit| unit.to_le_bytes())
            .collect();

        let cred = CREDENTIALW {
            Flags: Default::default(),
            Type: CRED_TYPE_GENERIC,
            TargetName: PWSTR(target_w.as_mut_ptr()),
            Comment: PWSTR::null(),
            LastWritten: Default::default(),
            CredentialBlobSize: secret_bytes.len() as u32,
            CredentialBlob: if secret_bytes.is_empty() {
                std::ptr::null_mut()
            } else {
                secret_bytes.as_mut_ptr()
            },
            Persist: CRED_PERSIST_LOCAL_MACHINE,
            AttributeCount: 0,
            Attributes: std::ptr::null_mut(),
            TargetAlias: PWSTR::null(),
            UserName: PWSTR(user_w.as_mut_ptr()),
        };

        let res = unsafe { CredWriteW(&cred, 0) };
        for b in &mut secret_bytes {
            *b = 0;
        }
        for u in &mut secret_u16 {
            *u = 0;
        }

        res.map_err(|e| format!("写入 Windows 凭据库失败: {e}"))
    }

    pub fn read_secret(target: &str) -> Result<Option<String>, String> {
        validate_target(target)?;
        let target_w = to_wide(target);
        let mut cred_ptr: *mut CREDENTIALW = std::ptr::null_mut();
        let res = unsafe { CredReadW(PCWSTR(target_w.as_ptr()), CRED_TYPE_GENERIC, 0, &mut cred_ptr) };

        if let Err(err) = res {
            if err.code() == ERROR_NOT_FOUND.to_hresult() {
                return Ok(None);
            }
            return Err(format!("读取 Windows 凭据库失败: {err}"));
        }

        let result = unsafe {
            let cred = &*cred_ptr;
            let len = cred.CredentialBlobSize as usize;
            if len == 0 || cred.CredentialBlob.is_null() {
                Ok(Some(String::new()))
            } else {
                let bytes = std::slice::from_raw_parts(cred.CredentialBlob, len);
                let mut units = Vec::with_capacity(len / 2);
                for chunk in bytes.chunks_exact(2) {
                    units.push(u16::from_le_bytes([chunk[0], chunk[1]]));
                }
                let decoded = String::from_utf16_lossy(&units);
                for u in &mut units {
                    *u = 0;
                }
                Ok(Some(decoded))
            }
        };

        unsafe {
            CredFree(cred_ptr as *const _);
        }

        result
    }

    pub fn delete_secret(target: &str) -> Result<(), String> {
        validate_target(target)?;
        let target_w = to_wide(target);
        let res = unsafe { CredDeleteW(PCWSTR(target_w.as_ptr()), CRED_TYPE_GENERIC, 0) };
        if let Err(err) = res {
            if err.code() == ERROR_NOT_FOUND.to_hresult() {
                return Ok(());
            }
            return Err(format!("删除 Windows 凭据失败: {err}"));
        }
        Ok(())
    }

    pub fn delete_all_secrets() -> Result<(), String> {
        let filter = to_wide(&format!("{TARGET_PREFIX}*"));
        let mut count: u32 = 0;
        let mut creds_ptr: *mut *mut CREDENTIALW = std::ptr::null_mut();
        let res = unsafe {
            CredEnumerateW(PCWSTR(filter.as_ptr()), Default::default(), &mut count, &mut creds_ptr)
        };
        if let Err(err) = res {
            if err.code() == ERROR_NOT_FOUND.to_hresult() {
                return Ok(());
            }
            return Err(format!("枚举 Windows 凭据失败: {err}"));
        }

        let targets: Vec<String> = unsafe {
            let slice = std::slice::from_raw_parts(creds_ptr, count as usize);
            slice
                .iter()
                .filter_map(|&ptr| {
                    if ptr.is_null() {
                        return None;
                    }
                    let target_pwstr = (*ptr).TargetName;
                    if target_pwstr.is_null() {
                        return None;
                    }
                    target_pwstr.to_string().ok()
                })
                .filter(|t| t.starts_with(TARGET_PREFIX))
                .collect()
        };

        unsafe {
            CredFree(creds_ptr as *const _);
        }

        for target in targets {
            delete_secret(&target)?;
        }
        Ok(())
    }
}

#[cfg(not(windows))]
mod platform {
    use super::validate_target;
    use parking_lot::Mutex;
    use std::collections::HashMap;
    use std::sync::OnceLock;

    fn store() -> &'static Mutex<HashMap<String, String>> {
        static STORE: OnceLock<Mutex<HashMap<String, String>>> = OnceLock::new();
        STORE.get_or_init(|| Mutex::new(HashMap::new()))
    }

    pub fn write_secret(target: &str, secret: &str) -> Result<(), String> {
        validate_target(target)?;
        store().lock().insert(target.to_string(), secret.to_string());
        Ok(())
    }

    pub fn read_secret(target: &str) -> Result<Option<String>, String> {
        validate_target(target)?;
        Ok(store().lock().get(target).cloned())
    }

    pub fn delete_secret(target: &str) -> Result<(), String> {
        validate_target(target)?;
        store().lock().remove(target);
        Ok(())
    }

    pub fn delete_all_secrets() -> Result<(), String> {
        store().lock().clear();
        Ok(())
    }
}

pub fn write_secret(target: &str, secret: &str) -> Result<(), String> {
    platform::write_secret(target, secret)
}

pub fn read_secret(target: &str) -> Result<Option<String>, String> {
    platform::read_secret(target)
}

pub fn has_secret(target: &str) -> bool {
    matches!(platform::read_secret(target), Ok(Some(s)) if !s.trim().is_empty())
}

pub fn delete_secret(target: &str) -> Result<(), String> {
    platform::delete_secret(target)
}

pub fn delete_all_secrets() -> Result<(), String> {
    platform::delete_all_secrets()
}
