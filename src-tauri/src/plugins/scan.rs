//! 扫描源（`ScanSource`）与内置的「开始菜单 / 桌面快捷方式」源。
//!
//! W2-1 只做**无行为变更的迁移**：把原先硬编码在 `catalog.rs` 里的扫描逻辑
//! 搬成一个 `ScanSource` 实现，输出逐条保持一致（有黄金快照测试守护）。
//! W2-2（声明式 glob 源）与 W2-3（外部进程源）会新增实现，
//! W2-4 才引入并发编排。

use std::collections::HashSet;
use std::path::Path;

use crate::models::ScannedApp;
use crate::util::sort_by_name;

pub mod glob;
pub mod orchestrator;
pub mod process;
#[cfg(target_os = "windows")]
use crate::platform::hide_console_for_child;

/// 扫描上下文。当前只需知道触发来源，W2-2/3 会扩展出 roots、超时等字段。
#[derive(Debug, Clone, Default)]
pub struct ScanContext {
    /// 触发来源：`startup` / `manual` / `plugin:<id>`
    /// （W2-4 编排器据它决定是否跳过 L2 源，届时才被读取）
    #[allow(dead_code)]
    pub trigger: String,
}

/// 一个扫描源 = 一种「发现应用」的方式。
/// 实现必须是线程安全的：W2-4 的编排器会并发调用。
pub trait ScanSource: Send + Sync {
    /// W2-4 编排器用于日志与去重定位
    #[allow(dead_code)]
    fn id(&self) -> &str;
    /// 设置面板展示用
    #[allow(dead_code)]
    fn title(&self) -> &str;
    fn scan(&self, ctx: &ScanContext) -> Result<Vec<ScannedApp>, String>;
}

/// 内置源：桌面 + 开始菜单（含公共账户）的 `.lnk`，解析目标 exe。
pub struct StartMenuSource;

impl ScanSource for StartMenuSource {
    fn id(&self) -> &str {
        "builtin-start-menu"
    }

    fn title(&self) -> &str {
        "开始菜单与桌面快捷方式"
    }

    fn scan(&self, _ctx: &ScanContext) -> Result<Vec<ScannedApp>, String> {
        collect()
    }
}

/// 便捷入口：仅黄金快照测试使用（生产路径统一走 orchestrator）
#[cfg(test)]
pub fn start_menu_scan() -> Result<Vec<ScannedApp>, String> {
    StartMenuSource.scan(&ScanContext::default())
}

/// 非 Windows：没有开始菜单可扫，返回空列表而不是报错
#[cfg(not(target_os = "windows"))]
fn collect() -> Result<Vec<ScannedApp>, String> {
    Ok(Vec::new())
}

#[cfg(target_os = "windows")]
fn collect() -> Result<Vec<ScannedApp>, String> {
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
    let mut seen_key: HashSet<String> = HashSet::new();
    let mut seen_path: HashSet<String> = HashSet::new();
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
    sort_by_name(&mut out);
    Ok(out)
}

/// 开始菜单扫描结果的黄金快照测试。
///
/// 用途：迁移前后在**同一台机器**上逐条比对扫描结果，作为等价性证据。
/// 快照由迁移前的实现生成（`tests/fixtures/start-menu-golden.json`，117 条）。
/// 只读操作：枚举快捷方式并解析目标，不改系统状态。
#[cfg(test)]
mod golden {
    use super::*;

    #[derive(Debug, PartialEq, serde::Serialize, serde::Deserialize)]
    struct Entry {
        name: String,
        path: String,
        target: Option<String>,
        working_dir: Option<String>,
    }

    /// 规范化：小写化路径、按路径排序，消除枚举顺序带来的假差异
    fn snapshot(apps: &[ScannedApp]) -> Vec<Entry> {
        let mut v: Vec<Entry> = apps
            .iter()
            .map(|a| Entry {
                name: a.name.clone(),
                path: a.path.to_lowercase(),
                target: a.target.as_ref().map(|t| t.to_lowercase()),
                working_dir: a.working_dir.clone(),
            })
            .collect();
        v.sort_by(|a, b| a.path.cmp(&b.path));
        v
    }

    fn golden_path() -> std::path::PathBuf {
        std::path::Path::new(env!("CARGO_MANIFEST_DIR"))
            .join("tests")
            .join("fixtures")
            .join("start-menu-golden.json")
    }

    /// 生成：`MT_WRITE_GOLDEN=1 cargo test --lib golden -- --ignored`
    /// 校验：`cargo test --lib golden -- --ignored`
    #[test]
    #[ignore = "会真实扫描本机开始菜单，需显式 --ignored 运行"]
    fn start_menu_matches_golden() {
        let apps = start_menu_scan().expect("扫描失败");
        let got = snapshot(&apps);
        let p = golden_path();

        if std::env::var("MT_WRITE_GOLDEN").as_deref() == Ok("1") {
            if let Some(dir) = p.parent() {
                std::fs::create_dir_all(dir).expect("创建 fixtures 目录失败");
            }
            std::fs::write(&p, serde_json::to_string_pretty(&got).expect("序列化失败"))
                .expect("写入快照失败");
            eprintln!("[golden] 已写入 {} 条 → {}", got.len(), p.display());
            return;
        }

        let raw = std::fs::read_to_string(&p)
            .expect("缺少黄金快照：先运行 MT_WRITE_GOLDEN=1 cargo test --lib golden -- --ignored");
        let want: Vec<Entry> = serde_json::from_str(&raw).expect("快照格式损坏");
        assert_eq!(
            want.len(),
            got.len(),
            "条目数变化：快照 {} 条，本次 {} 条",
            want.len(),
            got.len()
        );
        for (i, (w, g)) in want.iter().zip(got.iter()).enumerate() {
            assert_eq!(w, g, "第 {i} 条不一致");
        }
        eprintln!("[golden] 与快照一致，共 {} 条", got.len());
    }

    /// 接入编排器后结果必须与同一份快照一致。
    ///
    /// 证明的是：当只有内置源时，`orchestrator::run` 的合并 / 跨源去重 /
    /// 黑名单过滤对 `StartMenuSource` 的输出是**恒等变换** —— 即 W2-4 的改造
    /// 没有改变用户看到的应用列表。
    #[test]
    #[ignore = "会真实扫描本机开始菜单，需显式 --ignored 运行"]
    fn orchestrator_matches_golden() {
        use crate::plugins::scan::orchestrator;
        use crate::plugins::scan::{ScanSource, StartMenuSource};
        use std::collections::HashSet;

        // 快照缺失时必须失败，不能静默跳过 —— 否则这条测试会变成"假绿"
        let p = golden_path();
        let golden: Vec<Entry> = serde_json::from_str(
            &std::fs::read_to_string(&p)
                .expect("缺少黄金快照：先运行 MT_WRITE_GOLDEN=1 cargo test --lib golden -- --ignored"),
        )
        .expect("快照格式损坏");

        let sources: Vec<Box<dyn ScanSource>> = vec![Box::new(StartMenuSource)];
        let report = orchestrator::run(&sources, &HashSet::new(), "test");
        let got = snapshot(&report.apps);

        assert_eq!(got.len(), golden.len(), "条目数不一致");
        for (i, (g, w)) in golden.iter().zip(got.iter()).enumerate() {
            assert_eq!(g, w, "第 {i} 条不一致");
        }
        eprintln!("[golden] 编排器输出与快照一致，共 {} 条", got.len());
    }
}
