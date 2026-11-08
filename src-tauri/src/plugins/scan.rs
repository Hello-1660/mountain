//! 扫描源（`ScanSource`）。
//!
//! 一个扫描源负责"从某个来源产出一批应用条目"，**不负责去重、不过滤黑名单、
//! 不提取图标** —— 这些统一由 Orchestrator（W2-4）处理，保证多个源组合时
//! 行为一致。
//!
//! W2-1 只落地内置的 [`StartMenuSource`]（原 `catalog::scan_start_menu_collect`
//! 的逐行迁移），声明式 [`GlobSource`] 与外部进程 [`ProcessSource`] 在
//! W2-2 / W2-3 加入。

use std::path::Path;

use crate::models::ScannedApp;
#[cfg(target_os = "windows")]
use crate::platform::hide_console_for_child;
use crate::util::sort_apps_by_name;

/// 单次扫描的上下文
// 字段由 W2-4 的 Orchestrator 读取（超时分发、启动时是否自动执行）
#[allow(dead_code)]
#[derive(Debug, Clone)]
pub struct ScanContext {
    /// 单源超时（毫秒）。声明式源通常忽略它，进程类源必须遵守
    pub timeout_ms: u64,
    /// 是否允许在启动时自动执行。L2 进程类源默认 false（性能红线 2）
    pub auto: bool,
}

impl Default for ScanContext {
    fn default() -> Self {
        Self {
            timeout_ms: 8000,
            auto: false,
        }
    }
}

/// 扫描源契约。
// 元信息（id / title / auto_on_startup）由 W2-4 的 Orchestrator 与设置面板消费
#[allow(dead_code)]
pub trait ScanSource: Send + Sync {
    /// 稳定标识，用于启用状态与日志（如 `builtin.start-menu`）
    fn id(&self) -> &str;
    /// 展示名，进设置面板
    fn title(&self) -> &str;
    /// 是否允许启动时自动执行
    fn auto_on_startup(&self) -> bool {
        true
    }
    /// 执行扫描。允许返回重复条目（Orth orchestrator 会统一去重）
    fn scan(&self, ctx: &ScanContext) -> Result<Vec<ScannedApp>, String>;
}

/* ---------------- 内置：开始菜单 + 桌面快捷方式 ---------------- */

pub struct StartMenuSource;

impl StartMenuSource {
    pub fn new() -> Self {
        Self
    }
}

impl Default for StartMenuSource {
    fn default() -> Self {
        Self::new()
    }
}

impl ScanSource for StartMenuSource {
    fn id(&self) -> &str {
        "builtin.start-menu"
    }

    fn title(&self) -> &str {
        "开始菜单与桌面快捷方式"
    }

    fn scan(&self, _ctx: &ScanContext) -> Result<Vec<ScannedApp>, String> {
        scan_start_menu()
    }
}

#[cfg(not(target_os = "windows"))]
fn scan_start_menu() -> Result<Vec<ScannedApp>, String> {
    Ok(Vec::new())
}

#[cfg(target_os = "windows")]
fn scan_start_menu() -> Result<Vec<ScannedApp>, String> {
    let script = r#"
$ErrorActionPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$seen = @{}
$results = New-Object System.Collections.ArrayList
$roots = @(
  # 桌面快捷方式优先（用户自建入口，与已有应用重复时保留快捷方式）
  [Environment]::GetFolderPath('Desktop'),
  (Join-Path $env:PUBLIC 'Desktop'),
  (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'),
  (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs')
)
foreach ($root in $roots) {
  if (-not (Test-Path -LiteralPath $root)) { continue }
  Get-ChildItem -LiteralPath $root -Recurse -Filter *.lnk -ErrorAction SilentlyContinue | ForEach-Object {
    try {
      $w = New-Object -ComObject WScript.Shell
      $s = $w.CreateShortcut($_.FullName)
        $t = $s.TargetPath
      if (-not $t) { }
      elseif ($t -notmatch '\.(exe|EXE)$') { }
      elseif (-not (Test-Path -LiteralPath $t -PathType Leaf)) { }
      else {
        $key = $t.ToLowerInvariant()
        if (-not $seen.ContainsKey($key)) {
          $seen[$key] = $true
          $item = [ordered]@{
            name = [System.IO.Path]::GetFileNameWithoutExtension($_.Name)
            path = $_.FullName
            shortcut = $_.FullName
            target = $t
          }
          $wd = $s.WorkingDirectory
          if ($wd -and ((Test-Path -LiteralPath $wd -PathType Container))) {
            $item['workingDirectory'] = $wd
          }
          [void]$results.Add($item)
        }
      }
    } catch {}
  }
}
if ($results.Count -eq 0) { '[]' } else { ($results | ConvertTo-Json -Depth 4 -Compress) }
"#;
    let mut ps = std::process::Command::new("powershell");
    hide_console_for_child(&mut ps);
    let output = ps
        .args([
            "-NoProfile",
            "-NonInteractive",
            "-ExecutionPolicy",
            "Bypass",
            "-Command",
            script,
        ])
        .output()
        .map_err(|e| format!("扫描失败: {e}"))?;
    if !output.status.success() {
        return Err(String::from_utf8_lossy(&output.stderr).to_string());
    }
    let text = String::from_utf8_lossy(&output.stdout).trim().to_string();
    if text.is_empty() || text == "null" {
        return Ok(Vec::new());
    }
    let apps: Vec<ScannedApp> = serde_json::from_str(&text)
        .or_else(|_| serde_json::from_str::<ScannedApp>(&text).map(|one| vec![one]))
        .map_err(|e| {
            format!(
                "解析扫描结果失败: {e}; 输出: {}",
                text.chars().take(200).collect::<String>()
            )
        })?;

    // 双重去重：path 唯一（同一快捷方式只留一条）+ 目标 exe 唯一
    // （同一应用的多个快捷方式只留一条，桌面优先先到先得）。
    // 仅按目标去重会让「manual exe 条目 + 快捷方式条目」因 key 不同
    // 同时保留（同一路径出现两条），故 path 也必须唯一。
    let mut seen_key: std::collections::HashSet<String> = std::collections::HashSet::new();
    let mut seen_path: std::collections::HashSet<String> = std::collections::HashSet::new();
    let mut out = Vec::new();
    for mut a in apps {
        let key = a
            .target
            .as_deref()
            .unwrap_or(a.path.as_str())
            .to_lowercase();
        let path_key = a.path.to_lowercase();
        if !seen_path.insert(path_key) || !seen_key.insert(key) {
            continue;
        }
        if a.name.trim().is_empty() {
            a.name = Path::new(&a.path)
                .file_stem()
                .and_then(|s| s.to_str())
                .unwrap_or("应用")
                .to_string();
        }
        a.icon_path = None;
        out.push(a);
    }
    sort_apps_by_name(&mut out);
    Ok(out)
}

/* ---------------- 等价性验证 ---------------- */

#[cfg(test)]
mod tests {
    use super::*;
    use std::path::PathBuf;

    /// 归一化后的一行，用于生成可比对的摘要
    fn normalize(apps: &[ScannedApp]) -> Vec<String> {
        let mut rows: Vec<String> = apps
            .iter()
            .map(|a| {
                format!(
                    "{}\u{1}{}\u{1}{}\u{1}{}\u{1}{}",
                    a.name.to_lowercase(),
                    a.path.to_lowercase(),
                    a.shortcut.as_deref().unwrap_or("").to_lowercase(),
                    a.target.as_deref().unwrap_or("").to_lowercase(),
                    a.working_dir.as_deref().unwrap_or("").to_lowercase(),
                )
            })
            .collect();
        rows.sort();
        rows
    }

    fn fixture_path() -> PathBuf {
        Path::new(env!("CARGO_MANIFEST_DIR")).join("tests/fixtures/start-menu-digest.json")
    }

    /// 扫描结果摘要：条目数 + 归一化后的 sha256。
    ///
    /// 之所以存摘要而不是全部条目：条目里含本机安装的软件路径，写进仓库会泄露
    /// 使用者的软件清单。摘要在本机是稳定的，换个机器会自然不匹配，所以本测试
    /// 只在"同一台机器迁移前后"有意义 —— 这正是它要证明的东西。
    #[derive(serde::Serialize, serde::Deserialize, Debug, PartialEq)]
    struct Digest {
        count: usize,
        sha256: String,
    }

    fn digest_of(apps: &[ScannedApp]) -> Digest {
        use sha2::{Digest as _, Sha256};
        let rows = normalize(apps);
        let mut h = Sha256::new();
        for r in &rows {
            h.update(r.as_bytes());
            h.update([b'\n']);
        }
        Digest {
            count: rows.len(),
            sha256: format!("{:x}", h.finalize()),
        }
    }

    /// 会真实扫描开始菜单（只读，1~2 秒），默认 #[ignore]。
    ///
    /// 用法：
    ///   cargo test --lib -- --ignored start_menu_digest   # 比对
    ///   MT_UPDATE_GOLDEN=1 cargo test --lib -- --ignored start_menu_digest  # 重新采集
    ///
    /// 首次运行（无快照文件）自动写入快照并跳过断言，不会让别人的机器红。
    #[test]
    #[ignore = "会真实扫描本机开始菜单，手动执行"]
    fn start_menu_digest_matches_snapshot() {
        let apps = StartMenuSource::new()
            .scan(&ScanContext::default())
            .expect("扫描开始菜单失败");
        let current = digest_of(&apps);

        let path = fixture_path();
        let update = std::env::var("MT_UPDATE_GOLDEN").is_ok();
        if update || !path.exists() {
            if let Some(dir) = path.parent() {
                std::fs::create_dir_all(dir).ok();
            }
            let raw = serde_json::to_string_pretty(&current).unwrap();
            std::fs::write(&path, raw).expect("写入快照失败");
            eprintln!(
                "[scan] 已写入快照 {}（count={}, sha256={}…）",
                path.display(),
                current.count,
                &current.sha256[..12]
            );
            return;
        }

        let golden: Digest =
            serde_json::from_str(&std::fs::read_to_string(&path).unwrap()).expect("快照格式错误");
        assert_eq!(
            golden, current,
            "扫描结果与快照不一致：迁移改变了行为（条目数 {} → {}）",
            golden.count, current.count
        );
    }
}
