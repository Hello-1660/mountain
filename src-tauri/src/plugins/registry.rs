//! 插件注册表：扫描插件目录、解析清单、维护可用条目。
//!
//! 只做"发现"，不激活插件、不执行任何插件代码 —— 启动路径上的开销仅限
//! 读目录 + 读若干 JSON + 少量 `exists()` 判断。

use std::collections::HashSet;
use std::fs;
use std::path::{Path, PathBuf};

use super::manifest::{PluginKind, PluginManifest};

/// 清单可用（通过校验）的插件
#[derive(Debug, Clone)]
pub struct PluginEntry {
    pub manifest: PluginManifest,
    /// 插件所在目录（绝对路径）
    pub dir: PathBuf,
    /// 是否启用（结合 plugins.json 计算）
    pub enabled: bool,
}

impl PluginEntry {
    pub fn id(&self) -> &str {
        &self.manifest.id
    }

    pub fn has_kind(&self, kind: PluginKind) -> bool {
        self.manifest.kinds.contains(&kind)
    }

    /// 声明了需要外部进程能力（L2）：这类插件默认不启用，需用户授权
    pub fn needs_process(&self) -> bool {
        self.manifest
            .permissions
            .iter()
            .any(|p| p == "process:spawn")
            || self.manifest.process.is_some()
    }
}

/// 装坏了 / 校验不通过的插件目录。保留下来供设置面板提示，而不是静默丢弃。
#[derive(Debug, Clone)]
pub struct BrokenEntry {
    pub dir: PathBuf,
    /// 目录名（通常能看出是哪个插件）
    pub name: String,
    pub problems: Vec<String>,
}

#[derive(Debug, Clone, Default)]
pub struct PluginRegistry {
    plugins: Vec<PluginEntry>,
    broken: Vec<BrokenEntry>,
}

impl PluginRegistry {
    /// 扫描 `root` 下的每个子目录，含 `manifest.json` 的视为插件。
    /// 目录按名称排序，保证发现顺序稳定（界面与日志可复现）。
    pub fn discover(root: &Path) -> Self {
        let mut reg = Self::default();
        let Ok(rd) = fs::read_dir(root) else {
            // 目录不存在/无权限：当成"没有插件"，不阻塞启动
            return reg;
        };
        let mut dirs: Vec<PathBuf> = rd
            .filter_map(|e| e.ok())
            .map(|e| e.path())
            .filter(|p| p.is_dir())
            .collect();
        dirs.sort();

        let mut seen_ids: HashSet<String> = HashSet::new();
        for dir in dirs {
            let manifest_path = dir.join("manifest.json");
            if !manifest_path.is_file() {
                // 不是插件目录（可能是用户放的说明文件/备份），静默跳过
                continue;
            }
            let name = dir
                .file_name()
                .and_then(|s| s.to_str())
                .unwrap_or("(未命名)")
                .to_string();

            let parsed = fs::read_to_string(&manifest_path)
                .map_err(|e| format!("读取 manifest.json 失败: {e}"))
                .and_then(|raw| PluginManifest::parse(&raw));

            let manifest = match parsed {
                Ok(m) => m,
                Err(e) => {
                    reg.broken.push(BrokenEntry {
                        dir,
                        name,
                        problems: vec![e],
                    });
                    continue;
                }
            };

            let problems = manifest.validate(&dir);
            if !problems.is_empty() {
                reg.broken.push(BrokenEntry {
                    dir,
                    name,
                    problems,
                });
                continue;
            }

            if !seen_ids.insert(manifest.id.clone()) {
                reg.broken.push(BrokenEntry {
                    dir,
                    name,
                    problems: vec![format!("插件 id 重复：{}（已忽略这一份）", manifest.id)],
                });
                continue;
            }

            reg.plugins.push(PluginEntry {
                manifest,
                dir,
                enabled: true, // 真实启用状态由 mod::discover 结合 plugins.json 覆盖
            });
        }

        reg
    }

    /// 按 `plugins.json` 的显式设置或默认规则设置启用状态
    pub fn apply_enabled(&mut self, decide: impl Fn(&PluginEntry) -> bool) {
        for e in &mut self.plugins {
            e.enabled = decide(e);
        }
    }

    pub fn set_enabled(&mut self, id: &str, enabled: bool) -> bool {
        match self.plugins.iter_mut().find(|e| e.id() == id) {
            Some(e) => {
                e.enabled = enabled;
                true
            }
            None => false,
        }
    }

    pub fn plugins(&self) -> &[PluginEntry] {
        &self.plugins
    }

    pub fn broken(&self) -> &[BrokenEntry] {
        &self.broken
    }

    pub fn get(&self, id: &str) -> Option<&PluginEntry> {
        self.plugins.iter().find(|e| e.id() == id)
    }

    /// 某类能力下所有**已启用**的插件
    pub fn enabled_of(&self, kind: PluginKind) -> Vec<&PluginEntry> {
        self.plugins
            .iter()
            .filter(|e| e.enabled && e.has_kind(kind))
            .collect()
    }

    pub fn len(&self) -> usize {
        self.plugins.len()
    }

    pub fn is_empty(&self) -> bool {
        self.plugins.is_empty()
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;
    use std::time::{SystemTime, UNIX_EPOCH};

    fn temp_root() -> PathBuf {
        let stamp = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .map(|d| d.as_nanos())
            .unwrap_or(0);
        let dir = std::env::temp_dir().join(format!("mt-reg-{}-{stamp}", std::process::id()));
        fs::create_dir_all(&dir).unwrap();
        dir
    }

    fn write_skin_plugin(root: &Path, dir_name: &str, id: &str) -> PathBuf {
        let dir = root.join(dir_name);
        fs::create_dir_all(&dir).unwrap();
        fs::write(dir.join("skin.css"), ":root{--bg-void:#111}").unwrap();
        fs::write(
            dir.join("manifest.json"),
            format!(
                r#"{{
                  "schemaVersion": 1,
                  "id": "{id}",
                  "name": "{dir_name}",
                  "version": "1.0.0",
                  "kinds": ["skin"],
                  "contributes": {{ "skin": {{ "css": "skin.css" }} }}
                }}"#
            ),
        )
        .unwrap();
        dir
    }

    #[test]
    fn missing_dir_yields_empty_registry() {
        // 空插件目录（甚至目录不存在）不应 panic，也不应产生任何条目
        let ghost = std::env::temp_dir().join("mt-reg-does-not-exist-xyz");
        let reg = PluginRegistry::discover(&ghost);
        assert_eq!(reg.len(), 0);
        assert!(reg.broken().is_empty());
    }

    #[test]
    fn skips_dirs_without_manifest_and_collects_broken() {
        let root = temp_root();
        // 没有 manifest 的普通目录：静默跳过
        fs::create_dir_all(root.join("not-a-plugin")).unwrap();
        // manifest 坏掉：进 broken，不崩
        let bad = root.join("broken-plugin");
        fs::create_dir_all(&bad).unwrap();
        fs::write(bad.join("manifest.json"), "{ not json ").unwrap();

        let reg = PluginRegistry::discover(&root);
        assert_eq!(reg.len(), 0, "无可加载插件");
        assert_eq!(reg.broken().len(), 1, "坏清单应被收集");
        assert!(!reg.broken()[0].problems.is_empty());
        fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn discovers_valid_plugin_and_honours_state() {
        let root = temp_root();
        write_skin_plugin(&root, "aurora", "com.example.aurora");

        let mut reg = PluginRegistry::discover(&root);
        assert_eq!(reg.len(), 1);
        assert_eq!(reg.plugins()[0].id(), "com.example.aurora");
        assert_eq!(reg.enabled_of(PluginKind::Skin).len(), 1, "默认启用");

        // 显式停用后不再出现在启用列表里
        assert!(reg.set_enabled("com.example.aurora", false));
        assert!(reg.enabled_of(PluginKind::Skin).is_empty());
        assert_eq!(reg.len(), 1, "停用不等于移除");

        // apply_enabled 可批量按外部状态覆盖
        reg.apply_enabled(|_| true);
        assert_eq!(reg.enabled_of(PluginKind::Skin).len(), 1);
        fs::remove_dir_all(&root).ok();
    }

    #[test]
    fn rejects_duplicate_plugin_id() {
        let root = temp_root();
        write_skin_plugin(&root, "a-first", "com.example.dup");
        write_skin_plugin(&root, "b-second", "com.example.dup");

        let reg = PluginRegistry::discover(&root);
        assert_eq!(reg.len(), 1, "同 id 只保留第一份");
        assert_eq!(reg.broken().len(), 1);
        assert!(reg.broken()[0].problems[0].contains("id 重复"));
        fs::remove_dir_all(&root).ok();
    }
}
