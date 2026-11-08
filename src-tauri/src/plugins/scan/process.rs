//! L2：外部进程扫描源。
//!
//! 契约（`jsonrpc-stdio` 的极简版）：
//! 1. 启动 `process.command` + `args`，工作目录 = 插件目录
//! 2. 向 stdin 写入一行 `{"method":"scan"}`，随后关闭 stdin（EOF）
//! 3. 从 stdout 读取 JSON：`{"apps":[...]}` 或直接 `[...]`（元素同 `ScannedApp`）
//!
//! 三道硬约束（对应验收口径）：
//! - **超时**：默认 8s，超时即 `kill` 并返回错误
//! - **输出上限**：stdout 累计超过 5MB 立即中止，防止插件吐爆内存
//! - **条目上限**：最多 5000 条，超出部分截断并打日志
//!
//! 安全：`Command` 直接以参数数组启动，**不经过 shell**，插件无法注入命令管道。

#![allow(dead_code)] // W2-4 的 Orchestrator 接入前，本模块整体尚未被调用

use std::io::{Read, Write};
use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};
use std::thread::JoinHandle;
use std::time::{Duration, Instant};

use crate::models::ScannedApp;
use crate::plugins::manifest::{ProcessSpec, PROTOCOL_JSONRPC_STDIO};

use super::{ScanContext, ScanSource};

/// stdout 上限：5MB
pub const MAX_OUTPUT_BYTES: usize = 5 * 1024 * 1024;
/// 条目上限
pub const MAX_ITEMS: usize = 5000;
/// 未声明 timeoutMs 时的默认超时
const DEFAULT_TIMEOUT_MS: u64 = 8000;
/// 轮询子进程状态的间隔
const POLL_INTERVAL_MS: u64 = 20;

pub struct ProcessSource {
    /// `{plugin_id}::{source_id}`
    id: String,
    title: String,
    spec: ProcessSpec,
    /// 插件目录：子进程 cwd，也用于解析插件返回的相对路径
    plugin_dir: PathBuf,
}

impl ProcessSource {
    pub fn new(
        plugin_id: &str,
        source_id: &str,
        title: &str,
        spec: &ProcessSpec,
        plugin_dir: &Path,
    ) -> Result<Self, String> {
        if spec.protocol != PROTOCOL_JSONRPC_STDIO {
            return Err(format!(
                "不支持的进程协议：{}（仅支持 {PROTOCOL_JSONRPC_STDIO}）",
                spec.protocol
            ));
        }
        if spec.command.trim().is_empty() {
            return Err("process.command 不能为空".into());
        }
        Ok(Self {
            id: format!("{plugin_id}::{source_id}"),
            title: if title.trim().is_empty() {
                source_id.to_string()
            } else {
                title.to_string()
            },
            spec: spec.clone(),
            plugin_dir: plugin_dir.to_path_buf(),
        })
    }

    fn timeout(&self) -> Duration {
        let ms = self
            .spec
            .timeout_ms
            .filter(|v| *v > 0)
            .unwrap_or(DEFAULT_TIMEOUT_MS);
        Duration::from_millis(ms)
    }

    /// 跑一次子进程，返回 stdout 文本。超时 / 超限 / 非零退出都变成 Err
    fn run(&self, timeout: Duration) -> Result<String, String> {
        let mut cmd = Command::new(&self.spec.command);
        cmd.args(&self.spec.args)
            .current_dir(&self.plugin_dir)
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::piped());

        #[cfg(target_os = "windows")]
        crate::platform::hide_console_for_child(&mut cmd);

        let mut child = cmd
            .spawn()
            .map_err(|e| format!("启动插件进程失败（{}）: {e}", self.spec.command))?;

        // 写入请求后立刻关闭 stdin，让插件知道输入结束
        if let Some(mut stdin) = child.stdin.take() {
            let _ = stdin.write_all(b"{\"method\":\"scan\"}\n");
            let _ = stdin.flush();
        }

        let stdout = child
            .stdout
            .take()
            .ok_or_else(|| "无法读取插件 stdout".to_string())?;
        let reader: JoinHandle<Result<Vec<u8>, String>> = std::thread::spawn(move || {
            let mut out = stdout;
            let mut buf: Vec<u8> = Vec::new();
            let mut chunk = [0u8; 8192];
            loop {
                match out.read(&mut chunk) {
                    Ok(0) => break,
                    Ok(n) => {
                        if buf.len() + n > MAX_OUTPUT_BYTES {
                            return Err(format!(
                                "插件输出超过上限（>{MAX_OUTPUT_BYTES} 字节），已中止"
                            ));
                        }
                        buf.extend_from_slice(&chunk[..n]);
                    }
                    Err(_) => break,
                }
            }
            Ok(buf)
        });

        let deadline = Instant::now() + timeout;
        loop {
            // 输出已读完（正常结束或触发超限）就没必要再等子进程
            if reader.is_finished() {
                break;
            }
            match child.try_wait() {
                Ok(Some(_)) => break,
                Ok(None) => {}
                Err(e) => {
                    let _ = child.kill();
                    let _ = child.wait();
                    // 不 join：子进程可能有孙进程仍持有管道，join 会被拖住
                    drop(reader);
                    return Err(format!("等待插件进程失败: {e}"));
                }
            }
            if Instant::now() >= deadline {
                let _ = child.kill();
                let _ = child.wait();
                // 同样不 join：杀掉 cmd 后其孙进程（如 ping）仍可能握着管道，
                // join 会一直阻塞到孙进程自己退出，超时就形同虚设
                drop(reader);
                return Err(format!(
                    "插件扫描超时（>{}ms），已终止",
                    timeout.as_millis()
                ));
            }
            std::thread::sleep(Duration::from_millis(POLL_INTERVAL_MS));
        }

        let joined = reader.join();
        // 走到这里可能是「读完了但进程还活着」（如输出超限提前返回），统一收尾避免孤儿进程
        let _ = child.kill();
        let _ = child.wait();

        let bytes = joined
            .map_err(|_| "读取插件输出时线程异常".to_string())??;
        if bytes.is_empty() {
            return Ok(String::new());
        }
        Ok(String::from_utf8_lossy(&bytes).trim().to_string())
    }

    /// 把插件返回的相对路径按插件目录解析为绝对路径，并统一分隔符
    /// （统一后 W2-4 做跨源去重时不会把 `a/b` 与 `a\b` 当成两个应用）
    fn absolutize(&self, p: &str) -> String {
        let path = Path::new(p);
        if path.is_absolute() {
            normalize_seps(p.to_string())
        } else {
            normalize_seps(
                self.plugin_dir
                    .join(path)
                    .to_string_lossy()
                    .to_string(),
            )
        }
    }
}

#[cfg(target_os = "windows")]
fn normalize_seps(s: String) -> String {
    s.replace('/', "\\")
}

#[cfg(not(target_os = "windows"))]
fn normalize_seps(s: String) -> String {
    s
}

impl ScanSource for ProcessSource {
    fn id(&self) -> &str {
        &self.id
    }

    fn title(&self) -> &str {
        &self.title
    }

    fn scan(&self, _ctx: &ScanContext) -> Result<Vec<ScannedApp>, String> {
        let raw = self.run(self.timeout())?;
        if raw.is_empty() || raw == "null" {
            return Ok(Vec::new());
        }

        let mut apps = parse_apps(&raw)?;
        let truncated = apps.len() > MAX_ITEMS;
        if truncated {
            apps.truncate(MAX_ITEMS);
        }

        let mut out: Vec<ScannedApp> = Vec::with_capacity(apps.len());
        for mut a in apps {
            if a.path.trim().is_empty() {
                continue;
            }
            a.path = self.absolutize(&a.path);
            if let Some(wd) = &a.working_dir {
                a.working_dir = Some(self.absolutize(wd));
            }
            a.icon_path = None;
            a.manual = false;
            out.push(a);
        }

        if truncated {
            eprintln!("[scan] {} 返回条目超过 {MAX_ITEMS} 条，已截断", self.id);
        }
        Ok(out)
    }
}

/// 兼容两种返回形状：`{"apps":[...]}` 与裸数组
fn parse_apps(text: &str) -> Result<Vec<ScannedApp>, String> {
    #[derive(serde::Deserialize)]
    struct Envelope {
        apps: Vec<ScannedApp>,
    }

    if let Ok(env) = serde_json::from_str::<Envelope>(text) {
        return Ok(env.apps);
    }
    if let Ok(list) = serde_json::from_str::<Vec<ScannedApp>>(text) {
        return Ok(list);
    }
    Err(format!(
        "解析插件输出失败，前 200 字符：{}",
        text.chars().take(200).collect::<String>()
    ))
}

/* ---------------- 测试 ---------------- */

#[cfg(all(test, target_os = "windows"))]
mod tests {
    use super::*;

    fn dir(tag: &str) -> PathBuf {
        let stamp = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .map(|d| d.as_nanos())
            .unwrap_or(0);
        let d = std::env::temp_dir().join(format!("mt-proc-{tag}-{}-{stamp}", std::process::id()));
        std::fs::create_dir_all(&d).unwrap();
        d
    }

    /// 用 `cmd /c type <文件>` 输出 JSON —— 避免在测试里做命令行转义
    fn spec_cat(file: &Path, timeout_ms: u64) -> ProcessSpec {
        ProcessSpec {
            command: "cmd".into(),
            args: vec![
                "/C".into(),
                "type".into(),
                file.to_string_lossy().to_string(),
            ],
            protocol: PROTOCOL_JSONRPC_STDIO.into(),
            timeout_ms: Some(timeout_ms),
        }
    }

    #[test]
    fn parses_envelope_and_array() {
        let a = parse_apps(r#"{"apps":[{"name":"A","path":"C:\\a.exe"}]}"#).unwrap();
        assert_eq!(a.len(), 1);
        assert_eq!(a[0].name, "A");
        let b = parse_apps(r#"[{"name":"B","path":"C:\\b.exe"}]"#).unwrap();
        assert_eq!(b[0].name, "B");
        assert!(parse_apps("not json").is_err());
    }

    #[test]
    fn rejects_bad_protocol() {
        let mut spec = spec_cat(Path::new("x"), 1000);
        spec.protocol = "http".into();
        assert!(ProcessSource::new("p", "s", "t", &spec, Path::new(".")).is_err());
    }

    #[test]
    fn runs_and_reads_apps() {
        let d = dir("ok");
        let f = d.join("out.json");
        std::fs::write(
            &f,
            r#"{"apps":[{"name":"Game","path":"C:\\Games\\a.exe"},{"name":"Rel","path":"rel/b.exe"}]}"#,
        )
        .unwrap();

        let src = ProcessSource::new("p", "s", "t", &spec_cat(&f, 8000), &d).unwrap();
        let apps = src.scan(&ScanContext::default()).unwrap();
        assert_eq!(apps.len(), 2);
        assert_eq!(apps[0].path, "C:\\Games\\a.exe", "绝对路径保持原样");
        assert!(
            apps[1].path.ends_with("rel\\b.exe") && Path::new(&apps[1].path).is_absolute(),
            "相对路径应解析到插件目录：{}",
            apps[1].path
        );
        assert!(apps[0].icon_path.is_none());
        std::fs::remove_dir_all(&d).ok();
    }

    #[test]
    fn kills_process_on_timeout() {
        let d = dir("timeout");
        let spec = ProcessSpec {
            command: "cmd".into(),
            // ping 6 次约 5 秒，远超 300ms 超时
            args: vec![
                "/C".into(),
                "ping".into(),
                "-n".into(),
                "6".into(),
                "127.0.0.1".into(),
            ],
            protocol: PROTOCOL_JSONRPC_STDIO.into(),
            timeout_ms: Some(300),
        };
        let src = ProcessSource::new("p", "s", "t", &spec, &d).unwrap();
        let started = Instant::now();
        let err = src.scan(&ScanContext::default()).unwrap_err();
        let spent = started.elapsed();
        assert!(err.contains("超时"), "应报超时：{err}");
        assert!(
            spent < Duration::from_secs(3),
            "超时后应立即终止，实际用了 {spent:?}"
        );
        std::fs::remove_dir_all(&d).ok();
    }

    #[test]
    fn rejects_oversize_output() {
        let d = dir("big");
        let f = d.join("big.json");
        // 略超 5MB
        let payload = "x".repeat(MAX_OUTPUT_BYTES + 1024);
        std::fs::write(&f, payload).unwrap();

        let src = ProcessSource::new("p", "s", "t", &spec_cat(&f, 8000), &d).unwrap();
        let err = src.scan(&ScanContext::default()).unwrap_err();
        assert!(err.contains("超过上限"), "应报输出超限：{err}");
        std::fs::remove_dir_all(&d).ok();
    }

    #[test]
    fn truncates_to_item_cap() {
        let d = dir("many");
        let f = d.join("many.json");
        let items: Vec<String> = (0..MAX_ITEMS + 20)
            .map(|i| format!(r#"{{"name":"A{i}","path":"C:\\a{i}.exe"}}"#))
            .collect();
        std::fs::write(&f, format!("[{}]", items.join(","))).unwrap();

        let src = ProcessSource::new("p", "s", "t", &spec_cat(&f, 8000), &d).unwrap();
        let apps = src.scan(&ScanContext::default()).unwrap();
        assert_eq!(apps.len(), MAX_ITEMS, "应截断到条目上限");
        std::fs::remove_dir_all(&d).ok();
    }
}
