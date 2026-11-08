//! 系统级动作：锁屏 / 睡眠 / 关机 / 重启 / 清空回收站。
//!
//! 设计约束：
//! - **白名单**：只接受固定几个 kind，绝不拼接任意命令（插件传什么都不行）
//! - **不经 shell**：`Command::new(exe).args([...])`，参数数组直传
//! - 破坏性动作（关机 / 重启）由**前端做二次确认**，后端不做额外拦截
//!   —— 否则一次性脚本没法用，而确认属于交互层职责

use std::process::Command;

use crate::platform::hide_console_for_child;

/// 允许的动作名（与前端 `systemCommands` 插件一一对应）
pub const KNOWN_ACTIONS: &[&str] = &["lock", "sleep", "empty-trash", "shutdown", "restart"];

pub fn is_known(kind: &str) -> bool {
    KNOWN_ACTIONS.contains(&kind)
}

#[tauri::command]
pub fn system_action(kind: String) -> Result<(), String> {
    let kind = kind.trim();
    if !is_known(kind) {
        return Err(format!("未知的系统动作：{kind}"));
    }
    run(kind)
}

#[cfg(target_os = "windows")]
fn run(kind: &str) -> Result<(), String> {
    // (可执行文件, 参数数组)
    let (exe, args): (&str, &[&str]) = match kind {
        "lock" => ("rundll32.exe", &["user32.dll,LockWorkStation"]),
        // 0,1,0 = 睡眠（非休眠）
        "sleep" => (
            "rundll32.exe",
            &["powrprof.dll,SetSuspendState", "0,1,0"],
        ),
        "shutdown" => ("shutdown.exe", &["/s", "/t", "0"]),
        "restart" => ("shutdown.exe", &["/r", "/t", "0"]),
        "empty-trash" => (
            "powershell.exe",
            &[
                "-NoProfile",
                "-NonInteractive",
                "-Command",
                "Clear-RecycleBin -Force -Confirm:$false -ErrorAction SilentlyContinue",
            ],
        ),
        _ => return Err(format!("未实现的系统动作：{kind}")),
    };

    let mut cmd = Command::new(exe);
    cmd.args(args);
    hide_console_for_child(&mut cmd);

    let status = cmd.status().map_err(|e| format!("执行 {exe} 失败：{e}"))?;
    if status.success() {
        Ok(())
    } else {
        Err(format!("{exe} 返回非零退出码：{:?}", status.code()))
    }
}

#[cfg(not(target_os = "windows"))]
fn run(kind: &str) -> Result<(), String> {
    Err(format!("系统动作 {kind} 目前仅支持 Windows"))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn whitelist_only() {
        assert!(is_known("lock"));
        assert!(is_known("empty-trash"));
        // 任何注入尝试都必须被拒（这里在调用 run 之前就挡住了）
        assert!(!is_known("rm -rf /"));
        assert!(!is_known("lock; shutdown /s"));
        assert!(!is_known(""));
    }

    #[test]
    fn rejects_unknown_kind_without_spawning() {
        let err = system_action("definitely-not-a-real-action".into()).unwrap_err();
        assert!(err.contains("未知的系统动作"), "{err}");
    }
}
