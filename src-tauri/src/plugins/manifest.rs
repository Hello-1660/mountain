//! 插件清单（`manifest.json`）的数据结构与校验。
//!
//! 校验分三层：
//! 1. **结构**：serde 反序列化（字段类型、枚举取值）
//! 2. **语义**：schemaVersion / id / kinds 与 contributes 一致性 / permissions 白名单 / engines 版本
//! 3. **安全**：所有声明的文件路径必须是相对路径且不得越出插件目录
//!
//! 校验只读取文件是否存在，不执行插件代码、不解析 CSS 内容（后者在 W4 处理）。

use serde::{Deserialize, Serialize};
use std::path::{Component, Path};

/// 当前支持的清单版本；不匹配直接拒绝，避免静默误读新字段
pub const SCHEMA_VERSION: u32 = 1;

/// 允许声明的权限。未在此列表中的权限视为非法（防止插件自称获得不存在的能力）
pub const KNOWN_PERMISSIONS: &[&str] = &["fs:read", "process:spawn"];

/// 外部进程协议：v1 只支持同步的 stdin/stdout JSON-RPC
pub const PROTOCOL_JSONRPC_STDIO: &str = "jsonrpc-stdio";

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum PluginKind {
    /// 皮肤：L0，纯 CSS 变量覆盖
    Skin,
    /// 搜索：L1，前端模块提供的搜索提供器
    Search,
    /// 扫描：L0 glob 或 L2 外部进程
    Scan,
}

impl PluginKind {
    /// 供 DTO 输出的稳定字符串（与 manifest 中的写法一致）
    pub fn as_str(self) -> &'static str {
        match self {
            PluginKind::Skin => "skin",
            PluginKind::Search => "search",
            PluginKind::Scan => "scan",
        }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PluginManifest {
    pub schema_version: u32,
    pub id: String,
    pub name: String,
    pub version: String,
    #[serde(default)]
    pub author: Option<String>,
    #[serde(default)]
    pub description: Option<String>,
    #[serde(default)]
    pub kinds: Vec<PluginKind>,
    #[serde(default)]
    pub contributes: Contributes,
    #[serde(default)]
    pub entry: Option<Entry>,
    #[serde(default)]
    pub process: Option<ProcessSpec>,
    #[serde(default)]
    pub permissions: Vec<String>,
    #[serde(default)]
    pub engines: Option<Engines>,
    /// 插件声明的、用户可在设置面板编辑的自定义设置项（L0/L1/L2 通用）
    #[serde(default)]
    pub settings: Vec<PluginSettingSpec>,
}

/// 一个可编辑设置项。kind: string | boolean | number | select
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PluginSettingSpec {
    pub key: String,
    pub label: String,
    #[serde(default)]
    pub description: Option<String>,
    #[serde(default = "default_setting_kind")]
    pub kind: String,
    /// 缺省值（未设置时使用）
    #[serde(default)]
    pub default: serde_json::Value,
    /// kind=select 时的候选项
    #[serde(default)]
    pub options: Vec<PluginSettingOption>,
}

fn default_setting_kind() -> String {
    "string".to_string()
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PluginSettingOption {
    pub value: String,
    pub label: String,
}

impl PluginSettingSpec {
    pub const KINDS: &'static [&'static str] = &["string", "boolean", "number", "select"];

    /// 校验单个值是否符合本设置项的类型；返回规范化后的值
    pub fn coerce(&self, v: &serde_json::Value) -> Result<serde_json::Value, String> {
        match self.kind.as_str() {
            "boolean" => match v {
                serde_json::Value::Bool(b) => Ok(serde_json::Value::Bool(*b)),
                _ => Err(format!("{} 需要布尔值", self.key)),
            },
            "number" => match v {
                serde_json::Value::Number(n) => Ok(serde_json::Value::Number(n.clone())),
                _ => Err(format!("{} 需要数字", self.key)),
            },
            "string" => match v {
                serde_json::Value::String(t) => Ok(serde_json::Value::String(t.clone())),
                _ => Err(format!("{} 需要字符串", self.key)),
            },
            "select" => match v {
                serde_json::Value::String(t)
                    if self.options.iter().any(|o| &o.value == t) =>
                {
                    Ok(serde_json::Value::String(t.clone()))
                }
                _ => Err(format!("{} 的取值不在候选项内", self.key)),
            },
            other => Err(format!("{} 使用了未知类型 {other}", self.key)),
        }
    }
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Contributes {
    #[serde(default)]
    pub skin: Option<SkinContribution>,
    #[serde(default)]
    pub search: Option<SearchContribution>,
    #[serde(default)]
    pub scan: Option<ScanContribution>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SkinContribution {
    /// 相对插件目录的 CSS 文件
    pub css: String,
    #[serde(default)]
    pub preview: Option<String>,
    /// 生效窗口；为空表示全部（`library` / `dock`）
    #[serde(default)]
    pub scopes: Vec<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SearchContribution {
    pub id: String,
    pub title: String,
    /// 触发所需最少字符数，默认 1
    #[serde(default)]
    pub min_length: Option<u32>,
    /// 输入防抖，默认 120ms
    #[serde(default)]
    pub debounce_ms: Option<u32>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ScanContribution {
    pub sources: Vec<ScanSourceSpec>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum ScanMode {
    /// L0：声明式目录 + 通配符匹配
    Glob,
    /// L2：外部进程返回结果
    Process,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ScanSourceSpec {
    pub id: String,
    pub title: String,
    pub mode: ScanMode,
    /// 扫描根目录，支持 `%ENV%` 形式的环境变量
    #[serde(default)]
    pub roots: Vec<String>,
    /// 匹配的通配符，如 `*.exe`
    #[serde(default, rename = "match")]
    pub match_globs: Vec<String>,
    #[serde(default)]
    pub exclude: Vec<String>,
    /// 去重字段：`path`（默认）或 `target`
    #[serde(default)]
    pub dedupe_by: Option<String>,
    /// 单源超时，覆盖 manifest 级默认值
    #[serde(default)]
    pub timeout_ms: Option<u64>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Entry {
    /// L1 前端模块（相对插件目录的 .mjs/.js）
    #[serde(default)]
    pub frontend: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ProcessSpec {
    pub command: String,
    #[serde(default)]
    pub args: Vec<String>,
    pub protocol: String,
    #[serde(default)]
    pub timeout_ms: Option<u64>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Engines {
    #[serde(default)]
    pub mountain: Option<String>,
}

impl PluginManifest {
    pub fn parse(raw: &str) -> Result<Self, String> {
        serde_json::from_str(raw).map_err(|e| format!("manifest 解析失败: {e}"))
    }

    /// 返回全部问题（空 vec = 通过）。一次性收集而不是遇错即返，便于用户一次修完。
    pub fn validate(&self, dir: &Path) -> Vec<String> {
        let mut p: Vec<String> = Vec::new();

        if self.schema_version != SCHEMA_VERSION {
            p.push(format!(
                "schemaVersion 不支持：{}（当前支持 {SCHEMA_VERSION}）",
                self.schema_version
            ));
        }
        if !valid_id(&self.id) {
            p.push(format!("id 非法：{:?}（只允许字母数字与 - _ .，且以字母数字开头）", self.id));
        }
        if self.name.trim().is_empty() {
            p.push("name 不能为空".into());
        }
        if self.version.trim().is_empty() {
            p.push("version 不能为空".into());
        }
        if self.kinds.is_empty() {
            p.push("kinds 不能为空（至少声明 skin / search / scan 之一）".into());
        }
        // kinds 去重
        for (i, k) in self.kinds.iter().enumerate() {
            if self.kinds[..i].contains(k) {
                p.push(format!("kinds 中 {k:?} 重复声明"));
            }
        }

        // 声明了某类能力，就必须有对应的 contributes
        if self.kinds.contains(&PluginKind::Skin) && self.contributes.skin.is_none() {
            p.push("声明 skin 但缺少 contributes.skin".into());
        }
        if self.kinds.contains(&PluginKind::Search) {
            match &self.contributes.search {
                None => p.push("声明 search 但缺少 contributes.search".into()),
                Some(s) => {
                    if s.id.trim().is_empty() {
                        p.push("contributes.search.id 不能为空".into());
                    }
                    if s.title.trim().is_empty() {
                        p.push("contributes.search.title 不能为空".into());
                    }
                    if let Some(d) = s.debounce_ms {
                        if d > 2000 {
                            p.push(format!("contributes.search.debounceMs 过大：{d}（上限 2000）"));
                        }
                    }
                }
            }
        }
        if self.kinds.contains(&PluginKind::Scan) {
            match &self.contributes.scan {
                None => p.push("声明 scan 但缺少 contributes.scan".into()),
                Some(s) => {
                    if s.sources.is_empty() {
                        p.push("contributes.scan.sources 不能为空".into());
                    }
                    for (i, src) in s.sources.iter().enumerate() {
                        if src.id.trim().is_empty() {
                            p.push(format!("scan.sources[{i}].id 不能为空"));
                        }
                        if s.sources[..i].iter().any(|x| x.id == src.id) {
                            p.push(format!("scan.sources[{i}].id 重复：{}", src.id));
                        }
                        if src.mode == ScanMode::Glob && src.roots.is_empty() {
                            p.push(format!("scan.sources[{i}] 为 glob 模式但 roots 为空"));
                        }
                        if src.mode == ScanMode::Process && self.process.is_none() {
                            p.push(format!(
                                "scan.sources[{i}] 为 process 模式，但 manifest 缺少顶层 process 定义"
                            ));
                        }
                        if let Some(t) = src.timeout_ms {
                            if !(500..=60_000).contains(&t) {
                                p.push(format!("scan.sources[{i}].timeoutMs 越界：{t}（500~60000）"));
                            }
                        }
                    }
                }
            }
        }

        // 文件引用：必须是相对路径、不得越出插件目录、且真实存在
        if let Some(skin) = &self.contributes.skin {
            check_rel_file(&skin.css, dir, "contributes.skin.css", &mut p);
            if let Some(preview) = &skin.preview {
                check_rel_file(preview, dir, "contributes.skin.preview", &mut p);
            }
            for scope in &skin.scopes {
                if scope != "library" && scope != "dock" {
                    p.push(format!("contributes.skin.scopes 含未知窗口：{scope}"));
                }
            }
        }
        if let Some(entry) = &self.entry {
            if let Some(fe) = &entry.frontend {
                check_rel_file(fe, dir, "entry.frontend", &mut p);
            }
        }

        // 外部进程契约
        if let Some(proc_spec) = &self.process {
            if proc_spec.command.trim().is_empty() {
                p.push("process.command 不能为空".into());
            }
            if proc_spec.protocol != PROTOCOL_JSONRPC_STDIO {
                p.push(format!(
                    "process.protocol 不支持：{}（仅支持 {PROTOCOL_JSONRPC_STDIO}）",
                    proc_spec.protocol
                ));
            }
            if let Some(t) = proc_spec.timeout_ms {
                if !(500..=60_000).contains(&t) {
                    p.push(format!("process.timeoutMs 越界：{t}（500~60000）"));
                }
            }
        }

        // 权限白名单
        for perm in &self.permissions {
            if !KNOWN_PERMISSIONS.contains(&perm.as_str()) {
                p.push(format!("未知权限：{perm}（可用：{}）", KNOWN_PERMISSIONS.join(", ")));
            }
        }
        if self.permissions.iter().any(|x| x == "process:spawn") && self.process.is_none() {
            p.push("声明 process:spawn 权限但未定义 process".into());
        }

        // 版本兼容
        if let Some(req_str) = self.engines.as_ref().and_then(|e| e.mountain.as_deref()) {
            match (
                semver::VersionReq::parse(req_str),
                semver::Version::parse(env!("CARGO_PKG_VERSION")),
            ) {
                (Ok(req), Ok(cur)) if !req.matches(&cur) => {
                    p.push(format!("要求 Mountain {req_str}，当前 {cur}"));
                }
                (Err(e), _) => p.push(format!("engines.mountain 版本需求非法：{e}")),
                _ => {}
            }
        }

        // 自定义设置项：key 唯一、类型合法、select 必须有候选项
        let mut seen_keys: Vec<&str> = Vec::new();
        for (i, spec) in self.settings.iter().enumerate() {
            if spec.key.trim().is_empty() {
                p.push(format!("settings[{i}].key 不能为空"));
                continue;
            }
            if seen_keys.contains(&spec.key.as_str()) {
                p.push(format!("settings[{i}].key 重复：{}", spec.key));
            }
            seen_keys.push(&spec.key);
            if !PluginSettingSpec::KINDS.contains(&spec.kind.as_str()) {
                p.push(format!(
                    "settings[{i}].kind 非法：{}（只允许 {}）",
                    spec.kind,
                    PluginSettingSpec::KINDS.join(" / ")
                ));
            }
            if spec.kind == "select" && spec.options.is_empty() {
                p.push(format!("settings[{i}] 是 select 但 options 为空"));
            }
            if !spec.default.is_null() && spec.coerce(&spec.default).is_err() {
                p.push(format!("settings[{}].default 与类型 {} 不符", i, spec.kind));
            }
        }

        p
    }
}

/// 插件 id：字母数字开头，只含字母数字与 `-` `_` `.`
fn valid_id(id: &str) -> bool {
    !id.is_empty()
        && id.len() <= 96
        && id.chars().next().is_some_and(|c| c.is_ascii_alphanumeric())
        && id
            .chars()
            .all(|c| c.is_ascii_alphanumeric() || matches!(c, '-' | '_' | '.'))
}

/// 校验声明的文件：相对路径、不越界、存在
fn check_rel_file(rel: &str, dir: &Path, label: &str, problems: &mut Vec<String>) {
    let rel = rel.trim();
    if rel.is_empty() {
        problems.push(format!("{label} 不能为空"));
        return;
    }
    let path = Path::new(rel);
    if path.is_absolute() {
        problems.push(format!("{label} 必须是相对路径：{rel}"));
        return;
    }
    if path.components().any(|c| {
        matches!(
            c,
            Component::ParentDir | Component::RootDir | Component::Prefix(_)
        )
    }) {
        problems.push(format!("{label} 不允许越出插件目录：{rel}"));
        return;
    }
    if !dir.join(path).exists() {
        problems.push(format!("{label} 指向的文件不存在：{rel}"));
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;
    use std::time::{SystemTime, UNIX_EPOCH};

    fn temp_plugin_dir() -> std::path::PathBuf {
        let stamp = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .map(|d| d.as_nanos())
            .unwrap_or(0);
        let dir = std::env::temp_dir().join(format!("mt-plugin-{}-{stamp}", std::process::id()));
        fs::create_dir_all(&dir).unwrap();
        dir
    }

    fn skin_manifest(css: &str) -> String {
        format!(
            r#"{{
              "schemaVersion": 1,
              "id": "com.example.aurora",
              "name": "Aurora 皮肤",
              "version": "1.0.0",
              "kinds": ["skin"],
              "contributes": {{ "skin": {{ "css": "{css}", "scopes": ["library", "dock"] }} }}
            }}"#
        )
    }

    #[test]
    fn accepts_valid_skin_manifest() {
        let dir = temp_plugin_dir();
        fs::write(dir.join("skin.css"), ":root{--bg-void:#000}").unwrap();
        let m = PluginManifest::parse(&skin_manifest("skin.css")).expect("应能解析");
        let problems = m.validate(&dir);
        assert!(problems.is_empty(), "不应有问题：{problems:?}");
        fs::remove_dir_all(&dir).ok();
    }

    #[test]
    fn rejects_missing_css_file() {
        let dir = temp_plugin_dir();
        let m = PluginManifest::parse(&skin_manifest("skin.css")).unwrap();
        let problems = m.validate(&dir);
        assert!(
            problems.iter().any(|x| x.contains("不存在")),
            "应报文件不存在：{problems:?}"
        );
        fs::remove_dir_all(&dir).ok();
    }

    #[test]
    fn rejects_path_traversal_and_absolute() {
        let dir = temp_plugin_dir();
        let m = PluginManifest::parse(&skin_manifest("../evil.css")).unwrap();
        assert!(m
            .validate(&dir)
            .iter()
            .any(|x| x.contains("不允许越出插件目录")));

        let m2 = PluginManifest::parse(&skin_manifest("C:/Windows/evil.css")).unwrap();
        assert!(m2.validate(&dir).iter().any(|x| x.contains("相对路径")));
        fs::remove_dir_all(&dir).ok();
    }

    #[test]
    fn rejects_bad_schema_and_unknown_permission() {
        let dir = temp_plugin_dir();
        fs::write(dir.join("skin.css"), "").unwrap();
        let raw = r#"{
          "schemaVersion": 2,
          "id": "com.example.x",
          "name": "x",
          "version": "1.0.0",
          "kinds": ["skin"],
          "contributes": { "skin": { "css": "skin.css" } },
          "permissions": ["fs:write"]
        }"#;
        let problems = PluginManifest::parse(raw).unwrap().validate(&dir);
        assert!(problems.iter().any(|x| x.contains("schemaVersion")));
        assert!(problems.iter().any(|x| x.contains("未知权限")));
        fs::remove_dir_all(&dir).ok();
    }

    #[test]
    fn rejects_kind_without_contribution() {
        let dir = temp_plugin_dir();
        let raw = r#"{
          "schemaVersion": 1,
          "id": "com.example.x",
          "name": "x",
          "version": "1.0.0",
          "kinds": ["search"]
        }"#;
        let problems = PluginManifest::parse(raw).unwrap().validate(&dir);
        assert!(problems.iter().any(|x| x.contains("缺少 contributes.search")));
        fs::remove_dir_all(&dir).ok();
    }

    #[test]
    fn parses_scan_glob_source() {
        let dir = temp_plugin_dir();
        let raw = r#"{
          "schemaVersion": 1,
          "id": "com.example.steam",
          "name": "Steam 游戏",
          "version": "1.0.0",
          "kinds": ["scan"],
          "contributes": { "scan": { "sources": [
            { "id": "steam", "title": "Steam", "mode": "glob",
              "roots": ["%ProgramFiles(x86)%/Steam/steamapps/common/*"],
              "match": ["*.exe"], "exclude": ["*unins*"], "dedupeBy": "target" }
          ] } }
        }"#;
        let m = PluginManifest::parse(raw).expect("应能解析 scan 源");
        assert!(m.validate(&dir).is_empty(), "应通过校验");
        let src = &m.contributes.scan.unwrap().sources[0];
        assert_eq!(src.mode, ScanMode::Glob);
        assert_eq!(src.match_globs, vec!["*.exe".to_string()]);
        assert_eq!(src.dedupe_by.as_deref(), Some("target"));
        fs::remove_dir_all(&dir).ok();
    }
}
