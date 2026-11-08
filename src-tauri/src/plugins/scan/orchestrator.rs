//! 扫描编排：并发跑多个扫描源，按优先级合并去重，并应用移除黑名单。
//!
//! 职责边界：
//! - 扫描源只负责"产出条目"（可能重复、可能带不许的黑名单条目）
//! - **本模块**负责并发调度、合并优先级、去重、黑名单过滤
//! - 图标提取留在 `catalog`（与扫描解耦，方便 W2-5 单独改成批处理）
//!
//! 合并优先级 = 传入顺序，因此内置源必须排在插件源之前：
//! 开始菜单里的 `.lnk` 带 target 与工作目录，信息比插件源给的裸 exe 更完整。

#![allow(dead_code)] // 报告结构里的字段供 W2-6 设置面板与日志消费

use std::collections::HashSet;
use std::time::Instant;

use crate::models::ScannedApp;
use crate::plugins::manifest::ScanMode;
use crate::util::sort_by_name;

use super::glob::GlobSource;
use super::process::ProcessSource;
use super::{ScanContext, ScanSource, StartMenuSource};

/// 单个源的执行结果，用于日志与（后续）设置面板展示
#[derive(Debug, Clone)]
pub struct SourceOutcome {
    pub id: String,
    pub title: String,
    pub ok: bool,
    /// 该源产出的原始条目数（去重前）
    pub count: usize,
    pub error: Option<String>,
    pub elapsed_ms: u64,
}

#[derive(Debug, Clone, Default)]
pub struct ScanReport {
    pub apps: Vec<ScannedApp>,
    pub sources: Vec<SourceOutcome>,
}

/// 同一应用的去重标识：快捷方式用目标 exe，否则用自身路径
pub fn app_key(a: &ScannedApp) -> String {
    a.target
        .as_deref()
        .unwrap_or(a.path.as_str())
        .to_lowercase()
}

/// 并发执行所有源并合并结果。
///
/// 用 `thread::scope` 而不是线程池：源数量是个位数，
/// 每个源的等待时间远大于调度开销，作用域线程足够且能借用外部数据。
pub fn run(sources: &[Box<dyn ScanSource>], removed: &HashSet<String>, trigger: &str) -> ScanReport {
    let ctx = ScanContext {
        trigger: trigger.to_string(),
    };

    // (源序号, 结果)
    let mut collected: Vec<(usize, SourceOutcome, Vec<ScannedApp>)> = Vec::new();

    std::thread::scope(|scope| {
        let handles: Vec<_> = sources
            .iter()
            .enumerate()
            .map(|(i, src)| {
                let ctx = ctx.clone();
                scope.spawn(move || {
                    let started = Instant::now();
                    let id = src.id().to_string();
                    let title = src.title().to_string();
                    let result = src.scan(&ctx);
                    (i, id, title, result, started.elapsed())
                })
            })
            .collect();

        for h in handles {
            match h.join() {
                Ok((i, id, title, result, elapsed)) => {
                    let elapsed_ms = elapsed.as_millis() as u64;
                    match result {
                        Ok(apps) => {
                            let count = apps.len();
                            if !apps.is_empty() {
                                eprintln!("[scan] {id} 产出 {count} 条（{elapsed_ms}ms）");
                            }
                            collected.push((
                                i,
                                SourceOutcome {
                                    id,
                                    title,
                                    ok: true,
                                    count,
                                    error: None,
                                    elapsed_ms,
                                },
                                apps,
                            ));
                        }
                        Err(e) => {
                            // 单源失败不影响其余源：记下来继续
                            eprintln!("[scan] {id} 失败（{elapsed_ms}ms）：{e}");
                            collected.push((
                                i,
                                SourceOutcome {
                                    id,
                                    title,
                                    ok: false,
                                    count: 0,
                                    error: Some(e),
                                    elapsed_ms,
                                },
                                Vec::new(),
                            ));
                        }
                    }
                }
                Err(_) => {
                    // 某源 panic：线程 join 失败，丢掉这一源的输出但不影响整体
                    eprintln!("[scan] 某个扫描源线程异常退出，已跳过");
                }
            }
        }
    });

    // 按源顺序合并，保证"优先级 = 传入顺序"可复现
    collected.sort_by_key(|(i, _, _)| *i);

    let mut apps: Vec<ScannedApp> = Vec::new();
    let mut seen_keys: HashSet<String> = HashSet::new();
    let mut seen_paths: HashSet<String> = HashSet::new();
    let mut outcomes: Vec<SourceOutcome> = Vec::new();

    for (_, outcome, items) in collected {
        for a in items {
            let key = app_key(&a);
            // 黑名单：用户手动移除过的应用，任何源都不得拉回
            if removed.contains(&key) {
                continue;
            }
            let path_key = a.path.to_lowercase();
            if !seen_keys.insert(key) || !seen_paths.insert(path_key) {
                continue;
            }
            apps.push(a);
        }
        outcomes.push(outcome);
    }

    sort_by_name(&mut apps);
    ScanReport {
        apps,
        sources: outcomes,
    }
}

/// 全部可用的扫描源（**不考虑**用户在设置面板里的启停）。
/// 顺序即优先级：内置开始菜单源永远第一，插件源按注册表顺序（目录名排序）追加。
pub fn all_sources() -> Vec<Box<dyn ScanSource>> {
    let mut out: Vec<Box<dyn ScanSource>> = vec![Box::new(StartMenuSource)];

    crate::plugins::with_registry(|reg| {
        for entry in reg.enabled_of(crate::plugins::manifest::PluginKind::Scan) {
            let Some(scan) = &entry.manifest.contributes.scan else {
                continue;
            };
            for spec in &scan.sources {
                match spec.mode {
                    ScanMode::Glob => match GlobSource::from_spec(entry.id(), spec) {
                        Ok(s) => out.push(Box::new(s)),
                        Err(e) => eprintln!("[scan] 插件 {} 的源 {} 无法启用：{e}", entry.id(), spec.id),
                    },
                    ScanMode::Process => {
                        let Some(ps) = &entry.manifest.process else {
                            eprintln!(
                                "[scan] 插件 {} 的源 {} 是 process 模式但缺少 process 定义",
                                entry.id(),
                                spec.id
                            );
                            continue;
                        };
                        match ProcessSource::new(entry.id(), &spec.id, &spec.title, ps, &entry.dir) {
                            Ok(s) => out.push(Box::new(s)),
                            Err(e) => eprintln!(
                                "[scan] 插件 {} 的源 {} 无法启用：{e}",
                                entry.id(),
                                spec.id
                            ),
                        }
                    }
                }
            }
        }
    });

    out
}

/// 本次扫描真正要跑的源：在 [`all_sources`] 基础上剔除被用户停用的。
pub fn sources(app: &tauri::AppHandle) -> Vec<Box<dyn ScanSource>> {
    let state = crate::plugins::load_state(app);
    let mut all = all_sources();
    if !state.disabled_sources.is_empty() {
        let disabled: HashSet<&str> = state.disabled_sources.iter().map(|s| s.as_str()).collect();
        all.retain(|s| !disabled.contains(s.id()));
    }
    all
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::path::Path;
    use std::time::Duration;

    struct Fake {
        id: &'static str,
        items: Vec<ScannedApp>,
        fail: bool,
        delay_ms: u64,
    }

    impl ScanSource for Fake {
        fn id(&self) -> &str {
            self.id
        }
        fn title(&self) -> &str {
            self.id
        }
        fn scan(&self, _ctx: &ScanContext) -> Result<Vec<ScannedApp>, String> {
            if self.delay_ms > 0 {
                std::thread::sleep(Duration::from_millis(self.delay_ms));
            }
            if self.fail {
                return Err("故意失败".into());
            }
            Ok(self.items.clone())
        }
    }

    fn app(name: &str, path: &str, target: Option<&str>) -> ScannedApp {
        ScannedApp {
            name: name.into(),
            path: path.into(),
            shortcut: None,
            target: target.map(String::from),
            working_dir: None,
            icon_path: None,
            manual: false,
        }
    }

    fn boxed(s: Fake) -> Box<dyn ScanSource> {
        Box::new(s)
    }

    #[test]
    fn first_source_wins_on_conflict() {
        let sources = vec![
            boxed(Fake {
                id: "a",
                items: vec![app("Steam 版", "C:/s/a.lnk", Some("C:/s/a.exe"))],
                fail: false,
                delay_ms: 0,
            }),
            boxed(Fake {
                id: "b",
                // 同 target，不同 path → 应被第一条挡住
                items: vec![
                    app("裸 exe", "C:/s/a.exe", None),
                    app("另一个", "C:/s/b.exe", None),
                ],
                fail: false,
                delay_ms: 0,
            }),
        ];
        let report = run(&sources, &HashSet::new(), "test");
        let names: Vec<&str> = report.apps.iter().map(|a| a.name.as_str()).collect();
        assert_eq!(names, vec!["Steam 版", "另一个"], "同 target 保留先到的一条");
        assert_eq!(report.sources.len(), 2);
        assert!(report.sources.iter().all(|s| s.ok));
    }

    #[test]
    fn applies_removed_blacklist() {
        let sources = vec![boxed(Fake {
            id: "a",
            items: vec![app("留着", "C:/x/keep.exe", None), app("干掉", "C:/x/gone.exe", None)],
            fail: false,
            delay_ms: 0,
        })];
        let removed: HashSet<String> = ["c:/x/gone.exe".to_string()].into_iter().collect();
        let report = run(&sources, &removed, "test");
        assert_eq!(report.apps.len(), 1);
        assert_eq!(report.apps[0].name, "留着");
    }

    #[test]
    fn one_failing_source_does_not_break_others() {
        let sources = vec![
            boxed(Fake {
                id: "bad",
                items: vec![],
                fail: true,
                delay_ms: 0,
            }),
            boxed(Fake {
                id: "good",
                items: vec![app("好的", "C:/g.exe", None)],
                fail: false,
                delay_ms: 0,
            }),
        ];
        let report = run(&sources, &HashSet::new(), "test");
        assert_eq!(report.apps.len(), 1);
        let bad = report.sources.iter().find(|s| s.id == "bad").unwrap();
        assert!(!bad.ok);
        assert!(bad.error.is_some());
    }

    #[test]
    fn runs_sources_concurrently() {
        let mk = |id: &'static str, path: &'static str| {
            boxed(Fake {
                id,
                items: vec![app(id, path, None)],
                fail: false,
                delay_ms: 200,
            })
        };
        let sources = vec![mk("a", "C:/a.exe"), mk("b", "C:/b.exe"), mk("c", "C:/c.exe")];
        let started = Instant::now();
        let report = run(&sources, &HashSet::new(), "test");
        let spent = started.elapsed();
        assert_eq!(report.apps.len(), 3);
        assert!(
            spent < Duration::from_millis(450),
            "三个 200ms 的源应并发（总耗时 < 450ms），实际 {spent:?}"
        );
    }

    #[test]
    fn empty_sources_is_harmless() {
        let report = run(&[], &HashSet::new(), "test");
        assert!(report.apps.is_empty());
        assert!(report.sources.is_empty());
        // 保证签名可被 catalog 直接使用
        let _ = app_key(&app("x", "C:/x.exe", None));
        let _ = Path::new(".");
    }
}
