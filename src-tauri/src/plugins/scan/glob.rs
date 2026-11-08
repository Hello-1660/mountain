//! L0 声明式扫描源：按 manifest 的 `roots` + `match` / `exclude` 找文件。
//!
//! 单独成文件是因为它与 `StartMenuSource` 的取数方式完全不同（本地 FS 遍历
//! vs 调用系统脚本），且 W2-3 的外部进程源也会以同样的方式并列。

#![allow(dead_code)] // W2-4 的 Orchestrator 接入前，本模块整体尚未被调用

use std::collections::HashSet;
use std::fs;
use std::path::{Path, PathBuf};

use crate::models::ScannedApp;
use crate::plugins::manifest::{ScanMode, ScanSourceSpec};
use crate::util::sort_by_name;

use super::{ScanContext, ScanSource};

/// 单源结果上限：防止把整块磁盘扫进内存（与安全红线一致）
const GLOB_MAX_RESULTS: usize = 5000;
/// 目录递归深度上限
const GLOB_MAX_DEPTH: usize = 3;

/// 去重依据。glob 源产出的是普通文件，`target` 通常为空，
/// 因此 `Target` 在无 target 时退化为按 path 去重。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum DedupeBy {
    Path,
    Target,
}

impl DedupeBy {
    pub fn parse(raw: Option<&str>) -> Self {
        match raw.map(|s| s.trim().to_ascii_lowercase()).as_deref() {
            Some("target") => Self::Target,
            _ => Self::Path,
        }
    }
}

/// L0 声明式扫描源：按 manifest 的 `roots` + `match` / `exclude` 找文件。
///
/// 语义（写死在这里，避免"看起来能配但行为不确定"）：
/// - `roots` 支持 `%ENV%` 环境变量展开
/// - root 以 `/*` 结尾 → 展开其下**一级**子目录；以 `/**` 结尾 → 展开其下**所有**后代目录
/// - 在每个解析出的目录内递归（深度上限 [`GLOB_MAX_DEPTH`]）
/// - `match` / `exclude` 对**文件名**匹配，大小写不敏感（Windows 语义）
/// - 结果按小写路径去重，并按名称排序
// 由 W2-4 的 Orchestrator 依据 manifest 构造并调用
#[allow(dead_code)]
pub struct GlobSource {
    /// `{plugin_id}::{source_id}`，全局唯一
    id: String,
    title: String,
    roots: Vec<String>,
    match_globs: Vec<String>,
    exclude: Vec<String>,
    dedupe_by: DedupeBy,
}

#[allow(dead_code)]
impl GlobSource {
    pub fn from_spec(plugin_id: &str, spec: &ScanSourceSpec) -> Result<Self, String> {
        if spec.mode != ScanMode::Glob {
            return Err(format!(
                "扫描源 {} 不是 glob 模式（{:?}）",
                spec.id, spec.mode
            ));
        }
        if spec.roots.is_empty() {
            return Err(format!("扫描源 {} 未配置 roots", spec.id));
        }
        if spec.match_globs.is_empty() {
            return Err(format!("扫描源 {} 未配置 match", spec.id));
        }
        Ok(Self {
            id: format!("{plugin_id}::{}", spec.id),
            title: if spec.title.trim().is_empty() {
                spec.id.clone()
            } else {
                spec.title.clone()
            },
            roots: spec.roots.clone(),
            match_globs: spec.match_globs.clone(),
            exclude: spec.exclude.clone(),
            dedupe_by: DedupeBy::parse(spec.dedupe_by.as_deref()),
        })
    }

    /// 解析 roots → 目录列表（不含通配符的最终落点）
    fn resolve_roots(&self) -> Vec<PathBuf> {
        let mut out = Vec::new();
        for raw in &self.roots {
            let expanded = expand_env(raw);
            let normalized = expanded.replace('\\', "/");
            if let Some(base) = normalized.strip_suffix("/**") {
                let base = PathBuf::from(base);
                let mut dirs = Vec::new();
                collect_dirs(&base, 0, &mut dirs);
                out.extend(dirs);
            } else if let Some(base) = normalized.strip_suffix("/*") {
                let base = PathBuf::from(base);
                out.push(base.clone());
                if let Ok(rd) = fs::read_dir(&base) {
                    let mut subs: Vec<PathBuf> = rd
                        .flatten()
                        .map(|e| e.path())
                        .filter(|p| p.is_dir())
                        .collect();
                    subs.sort();
                    out.extend(subs);
                }
            } else {
                let p = PathBuf::from(expanded);
                if p.is_dir() {
                    out.push(p);
                }
            }
        }
        out
    }
}

impl ScanSource for GlobSource {
    fn id(&self) -> &str {
        &self.id
    }

    fn title(&self) -> &str {
        &self.title
    }

    fn scan(&self, _ctx: &ScanContext) -> Result<Vec<ScannedApp>, String> {
        let mut out: Vec<ScannedApp> = Vec::new();
        let mut seen: HashSet<String> = HashSet::new();

        'roots: for dir in self.resolve_roots() {
            collect_files(&dir, 0, self, &mut out, &mut seen);
            if out.len() >= GLOB_MAX_RESULTS {
                eprintln!(
                    "[scan] {} 命中上限 {GLOB_MAX_RESULTS} 条，后续目录已跳过",
                    self.id
                );
                break 'roots;
            }
        }

        sort_by_name(&mut out);
        Ok(out)
    }
}

/// 递归收集目录，深度上限 [`GLOB_MAX_DEPTH`]
fn collect_dirs(dir: &Path, depth: usize, out: &mut Vec<PathBuf>) {
    if depth > GLOB_MAX_DEPTH || !dir.is_dir() {
        return;
    }
    let Ok(rd) = fs::read_dir(dir) else {
        return;
    };
    let mut subs: Vec<PathBuf> = rd
        .flatten()
        .map(|e| e.path())
        .filter(|p| p.is_dir())
        .collect();
    subs.sort();
    for d in subs {
        out.push(d.clone());
        collect_dirs(&d, depth + 1, out);
    }
}

fn collect_files(
    dir: &Path,
    depth: usize,
    src: &GlobSource,
    out: &mut Vec<ScannedApp>,
    seen: &mut HashSet<String>,
) {
    if depth > GLOB_MAX_DEPTH || out.len() >= GLOB_MAX_RESULTS {
        return;
    }
    let Ok(rd) = fs::read_dir(dir) else {
        return;
    };
    let mut entries: Vec<PathBuf> = rd.flatten().map(|e| e.path()).collect();
    entries.sort();

    let mut subdirs: Vec<PathBuf> = Vec::new();
    for path in entries {
        if out.len() >= GLOB_MAX_RESULTS {
            return;
        }
        if path.is_dir() {
            subdirs.push(path);
            continue;
        }
        let name = path
            .file_name()
            .and_then(|s| s.to_str())
            .unwrap_or_default();
        if !src.match_globs.iter().any(|g| glob_match(g, name)) {
            continue;
        }
        if src.exclude.iter().any(|g| glob_match(g, name)) {
            continue;
        }
        let full = path.to_string_lossy().to_string();
        let key = match src.dedupe_by {
            // glob 源没有 .lnk 的 target，两者等价；保留分支以便未来扩展
            DedupeBy::Target | DedupeBy::Path => full.to_lowercase(),
        };
        if !seen.insert(key) {
            continue;
        }
        out.push(ScannedApp {
            name: path
                .file_stem()
                .and_then(|s| s.to_str())
                .unwrap_or("应用")
                .to_string(),
            path: full,
            shortcut: None,
            target: None,
            working_dir: path
                .parent()
                .and_then(|p| p.to_str())
                .map(String::from),
            icon_path: None,
            manual: false,
        });
    }

    for d in subdirs {
        collect_files(&d, depth + 1, src, out, seen);
    }
}

/// 展开 `%NAME%`；找不到的环境变量原样保留（随后因目录不存在被跳过）
fn expand_env(input: &str) -> String {
    let mut out = String::with_capacity(input.len());
    let mut rest = input;
    while let Some(start) = rest.find('%') {
        out.push_str(&rest[..start]);
        let tail = &rest[start + 1..];
        match tail.find('%') {
            Some(end) => {
                let name = &tail[..end];
                match std::env::var(name) {
                    Ok(v) if !v.is_empty() => out.push_str(&v),
                    _ => {
                        out.push('%');
                        out.push_str(name);
                        out.push('%');
                    }
                }
                rest = &tail[end + 1..];
            }
            None => {
                out.push_str(&rest[start..]);
                rest = "";
            }
        }
    }
    out.push_str(rest);
    out
}

/// 通配符匹配：`*` 任意长度、`?` 单个字符；大小写不敏感
fn glob_match(pattern: &str, text: &str) -> bool {
    let p: Vec<char> = pattern.to_lowercase().chars().collect();
    let t: Vec<char> = text.to_lowercase().chars().collect();
    glob_match_at(&p, 0, &t, 0)
}

fn glob_match_at(p: &[char], pi: usize, t: &[char], ti: usize) -> bool {
    if pi == p.len() {
        return ti == t.len();
    }
    match p[pi] {
        '*' => {
            let mut k = ti;
            loop {
                if glob_match_at(p, pi + 1, t, k) {
                    return true;
                }
                if k >= t.len() {
                    return false;
                }
                k += 1;
            }
        }
        '?' => ti < t.len() && glob_match_at(p, pi + 1, t, ti + 1),
        c => ti < t.len() && t[ti] == c && glob_match_at(p, pi + 1, t, ti + 1),
    }
}


mod tests {
    use super::*;

    fn temp_dir(tag: &str) -> PathBuf {
        let stamp = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .map(|d| d.as_nanos())
            .unwrap_or(0);
        let dir = std::env::temp_dir().join(format!(
            "mt-glob-{tag}-{}-{stamp}",
            std::process::id()
        ));
        fs::create_dir_all(&dir).unwrap();
        dir
    }

    fn touch(path: &Path) {
        if let Some(p) = path.parent() {
            fs::create_dir_all(p).ok();
        }
        fs::write(path, b"x").unwrap();
    }

    fn spec(roots: Vec<String>, match_globs: Vec<&str>, exclude: Vec<&str>) -> ScanSourceSpec {
        ScanSourceSpec {
            id: "steam".into(),
            title: "Steam 游戏".into(),
            mode: ScanMode::Glob,
            roots,
            match_globs: match_globs.into_iter().map(String::from).collect(),
            exclude: exclude.into_iter().map(String::from).collect(),
            dedupe_by: None,
            timeout_ms: None,
        }
    }

    #[test]
    fn glob_pattern_basics() {
        assert!(glob_match("*.exe", "game.exe"));
        assert!(glob_match("*.EXE", "Game.Exe"), "大小写不敏感");
        assert!(!glob_match("*.exe", "game.txt"));
        assert!(glob_match("game?.exe", "game1.exe"));
        assert!(!glob_match("game?.exe", "game12.exe"));
        assert!(glob_match("*unins*", "unins000.exe"));
        assert!(glob_match("*", "任意名字"));
    }

    #[test]
    fn rejects_non_glob_mode() {
        let mut s = spec(vec!["/tmp".into()], vec!["*.exe"], vec![]);
        s.mode = ScanMode::Process;
        assert!(GlobSource::from_spec("p", &s).is_err());
    }

    #[test]
    fn requires_roots_and_match() {
        let mut s = spec(vec![], vec!["*.exe"], vec![]);
        assert!(GlobSource::from_spec("p", &s).is_err());
        s = spec(vec!["/tmp".into()], vec![], vec![]);
        assert!(GlobSource::from_spec("p", &s).is_err());
    }

    #[test]
    fn scans_and_applies_exclude() {
        let root = temp_dir("basic");
        touch(&root.join("GameA.exe"));
        touch(&root.join("GameB.exe"));
        touch(&root.join("readme.txt"));
        touch(&root.join("unins000.exe"));

        let src = GlobSource::from_spec(
            "com.example",
            &spec(
                vec![root.to_string_lossy().to_string()],
                vec!["*.exe"],
                vec!["*unins*"],
            ),
        )
        .unwrap();
        let apps = src.scan(&ScanContext::default()).unwrap();
        let names: Vec<&str> = apps.iter().map(|a| a.name.as_str()).collect();
        assert_eq!(names, vec!["GameA", "GameB"], "应排除 unins 与非 exe");
        assert_eq!(apps[0].name, "GameA", "应按名称排序");
        assert!(apps[0].icon_path.is_none(), "扫描阶段不提取图标");
        assert!(!apps[0].manual);
        fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn expands_one_level_subdirs() {
        let root = temp_dir("star");
        touch(&root.join("sub1/One.exe"));
        touch(&root.join("sub2/Two.exe"));
        touch(&root.join("sub2/deep/Three.exe"));

        let pattern = format!("{}/*", root.to_string_lossy().replace('\\', "/"));
        let src = GlobSource::from_spec(
            "com.example",
            &spec(vec![pattern], vec!["*.exe"], vec![]),
        )
        .unwrap();
        let apps = src.scan(&ScanContext::default()).unwrap();
        let names: Vec<&str> = apps.iter().map(|a| a.name.as_str()).collect();
        // sub2/deep 在 sub2 的递归深度内 → 也会被收进来
        assert_eq!(names, vec!["One", "Three", "Two"]);
        fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn expands_env_vars() {
        let root = temp_dir("env");
        touch(&root.join("EnvApp.exe"));
        let var = "MT_GLOB_TEST_ROOT";
        std::env::set_var(var, root.to_string_lossy().to_string());

        let src = GlobSource::from_spec(
            "com.example",
            &spec(vec!["%MT_GLOB_TEST_ROOT%".into()], vec!["*.exe"], vec![]),
        )
        .unwrap();
        let apps = src.scan(&ScanContext::default()).unwrap();
        assert_eq!(apps.len(), 1);
        assert_eq!(apps[0].name, "EnvApp");
        std::env::remove_var(var);
        fs::remove_dir_all(&root).ok();
    }

    /// 用示例插件 `examples/plugins/games/manifest.json` 里**真实的** match/exclude
    /// 去扫一个模拟的 Steam 库结构，验证这些通配符不是摆设。
    ///
    /// 本机没装 Steam，所以 roots 在这里替换成临时目录；match/exclude 保持原样，
    /// 这样验的正是插件声明的那几条规则。
    #[test]
    fn games_manifest_patterns_filter_correctly() {
        use crate::plugins::manifest::PluginManifest;

        let dir = temp_dir("games");
        // 一个正常游戏 + 三个应当被排除的伴随程序
        touch(&dir.join("GameA/GameA.exe"));
        touch(&dir.join("GameA/UnityCrashHandler64.exe"));
        touch(&dir.join("GameA/unins000.exe"));
        touch(&dir.join("GameB/GameB.exe"));
        touch(&dir.join("GameB/readme.txt"));

        let raw = std::fs::read_to_string(
            Path::new(env!("CARGO_MANIFEST_DIR"))
                .join("../examples/plugins/games/manifest.json"),
        )
        .expect("读取示例游戏插件失败");
        let manifest = PluginManifest::parse(&raw).expect("解析示例游戏插件失败");
        let mut spec = manifest
            .contributes
            .scan
            .expect("示例应有 scan 贡献")
            .sources
            .into_iter()
            .find(|s| s.id == "steam")
            .expect("应有 steam 源");

        // 只替换 roots，保留插件声明的 match/exclude/dedupeBy
        spec.roots = vec![format!(
            "{}/*",
            dir.to_string_lossy().replace('\\', "/")
        )];

        let src = GlobSource::from_spec("games", &spec).expect("构造 glob 源失败");
        let apps = src.scan(&ScanContext::default()).expect("扫描失败");
        let names: Vec<&str> = apps.iter().map(|a| a.name.as_str()).collect();

        assert_eq!(
            names,
            vec!["GameA", "GameB"],
            "应只保留两个游戏主程序（排除 unins、UnityCrashHandler、非 exe）"
        );
        fs::remove_dir_all(&dir).ok();
    }

    #[test]
    fn missing_root_is_not_an_error() {
        let src = GlobSource::from_spec(
            "com.example",
            &spec(vec!["/definitely/not/here".into()], vec!["*.exe"], vec![]),
        )
        .unwrap();
        let apps = src.scan(&ScanContext::default()).unwrap();
        assert!(apps.is_empty(), "目录不存在应返回空而不是报错");
    }
}

