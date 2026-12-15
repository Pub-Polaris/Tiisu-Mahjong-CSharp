# 261108 → 261210 审计对照

只回答一个问题：**和 261108 那份审计相比，代码质量是不是更稳了。**
当前仍存在的问题**不在本文**，见 `CODE_ISSUES_261210.md`。

行号以当前工作区为准（含未提交改动）。

---

## 结论

**是，明显更稳。** 261108 列的 31 条里 28 条已闭环，2 条部分修复，1 条未修。

| 状态 | 数量 | 条目 |
| --- | --- | --- |
| 已消除（问题载体不存在了） | 9 | P0-1、P1-2、P1-6、P2-3、P2-7、P2-8、P3-7、P3-11、P3-13 |
| 已修复 | 19 | P0-2、P1-1、P1-3、P1-4、P1-5、P1-7、P2-1、P2-4、P2-5、P2-6、P2-9、P3-1、P3-3、P3-4、P3-5、P3-6、P3-8、P3-9、P3-12 |
| 部分修复 | 2 | P3-2、P3-10 |
| 未修 | 1 | P2-2 |

比数字更重要的是**修法**：

- 9 条里 5 条是**根因消除**而不是补丁：`Tiisu.Api` 删除（路径穿越、CORS 一起消失）、`Tiisu.Shell` 删除（`setHand` 后门、双前端、反射改字段一起消失）、`winmm` → NAudio（BGM 被杀、缓冲未 pin 一起消失）。
- 修复都带审计号与回归测试：`.corrupt` 改名、更新器回滚、settings 原子写、`CreateChecker()` 都有对应 `Fact`。
- 前端从零测试变成 `tests/Tiisu.App.Tests`（34 个文件、104 个 `Fact`；全仓 359）。
- 新增量化手段：`PerfProbe` 打在 `snapshot.build` / `ai.turn` / `ui.frame` / `table.static.rebuild` 上，另有 `tools/Tiisu.PerfBench`。

一句话：稳定性明显变好；剩下的性能债是随功能长大产生的新债，不是旧账没还。

---

## 逐条对照

| 编号 | 261108 的问题 | 现状 | 证据 |
| --- | --- | --- | --- |
| P0-1 | `Sanitize` 黑名单可穿 `".."` 删库 | 消除 | `src/Tiisu.Api` 已整体移除 |
| P0-2 | `Dispose` 竞态崩后台线程 | 已修 | `GameSession.cs:192-230`：`Join(5000)` 成功才 `Dispose`；`_disposed` 为 `volatile`；`WorkerLoop` 两层 catch |
| P1-1 | BGM 被任意音效杀死 | 已修 | `SoundEffects.cs:51` 注释；NAudio `AudioMixer.PlayOneShot` 多路混音 |
| P1-2 | `SND_MEMORY` 缓冲未 pin | 消除 | 全仓 `DllImport` 只剩 `kernel32`（`Program.cs:54/57`）与 `shell32`（`ExternalLinks.cs:15`） |
| P1-3 | `settings.json` 两套命名 | 已修 | `Settings.cs:30` `JsonNamingPolicy.CamelCase` |
| P1-4 | 非原子写 + 静默回默认 | 已修 | `Settings.cs:167-172`、`StatsStore.cs:194-200`、`PlayerProfileStore.cs:700-706`；读失败 `.corrupt`（`Settings.cs:150`、`StatsStore.cs:178`）；3 个回归测试 |
| P1-5 | 34 个 CLI 入口终端无输出 | 已修 | `Program.cs:54-73` `AttachConsole(-1)` / `AllocConsole()` |
| P1-6 | 本地 API 无 Origin 校验 | 消除 | Api 项目删除 |
| P1-7 | 前端零测试 | 已修 | `tests/Tiisu.App.Tests` 引用 `Tiisu.App`，104 个 `Fact` |
| P2-1 | `Deal()` 缓冲长度与素材不符 | 已修 | `SoundEffects.cs:175-190` 先算 `total` 再开数组；仅 `tools/Tiisu.AudioGen/SfxSynth.cs:72` 留着旧写法（不出货） |
| **P2-2** | **`WinChecker` 共享可变状态 + `static Lazy`** | **未修** | `WinChecker.cs:355-362` 仍写实例字段；单例从 1 个变 2 个（`TieredAi.cs:110`、`AiCallPolicy.cs:40`）。详见 `CODE_ISSUES_261210.md` C-P0-1 |
| P2-3 | `stats.json` 两进程两 schema | 消除 | Api 删除；`StatsStore` 的读-改-写全在 `_gate` 内（`:59-123`） |
| P2-4 | `Conditions` 热路径成片 LINQ | 大幅收敛 | `WinChecker.Conditions.cs` 1804 行内 `Where/Select/OrderBy/ToList/ToArray` 共 9 处 |
| P2-5 | `SKMatrix44` 每帧 new 不释放 | 已修 | `SkiaCanvas.cs:121-131` 相机不变不重建；`SKFont` 按 `(bold, family, size)` 缓存（`:502-512`） |
| P2-6 | `TableLayoutSpec` 每帧分配 | 已修 | `MeldPlacements` 静态槽（`:280`）、`_handRectCache` 带上限（`:743/787`） |
| P2-7 | `setHand` 调试后门随包发布 | 消除 | `EngineHost` 随 Shell 一起删除 |
| P2-8 | 两套桌面实现同一编排写两遍 | 消除 | `Tiisu.Shell` 删除，只剩 Skia 一套 |
| P2-9 | 更新器建备份但从不还原 | 已修 | `Updater/Program.cs:126-146` catch 里 `CopyTree(backup, installDir)`；`UpdateCore.Backup(keep: 3)` |
| P3-1 | `ScaledCache` 键靠长度区分 | 已修 | `SoundEffects.cs:332` 键为 `(string Key, int Volume)` |
| P3-2 | `ToSettlement` 挂在自走驱动器上 | 部分 | 结算归位到 `EngineSettlement`；但 `ReplayDriver.cs:361/385` 仍有自己一套 `BuildSettlement` |
| P3-3 | `RoundResult` / `RoundOutcome` 双结构 | 已修 | `MatchRuntime.cs:208` 注释记录合并；`RoundOutcome` 只留胜负摘要 |
| P3-4 | `new WinChecker(...)` 写两遍 | 已修 | `CreateChecker()`（`MatchRuntime.cs:251/522` 调用同一处） |
| P3-5 | `Program.cs` 3668 行混开发入口 | 已修 | 现 102 行；开发入口搬到 `tools/Tiisu.DevTools` |
| P3-6 | 无 `Directory.Build.props`，TFM 漂移 | 已修 | 根目录有 props；现 TFM 差异是分层刻意（Core/Engine `net10.0`，App `net10.0-windows10.0.19041`） |
| P3-7 | 两个项目 `AssemblyName` 都叫 `Tiisu.Mahjong` | 消除 | Shell 删除 |
| P3-8 | `version.json` 数值被写成字符串 | 已修 | `UpdateCore.cs:134` `p.Value.Clone()` 保留 JSON 类型 |
| P3-9 | `SoundEffects` 静态可变全局 | 已修 | 已改实例类，`ScaledCache` 为实例字段 |
| P3-10 | 两处 `catch` 吞掉一切 | 部分 | `WinChecker.cs:272`、`TieredAi.cs:317` 已加 `when (ex is not OutOfMemoryException)`；`WinChecker.cs:1058` `TryEvaluate` 仍是裸 `catch`（见 C-P3-1） |
| P3-11 | `SplitKey` 用字符串去重 | 消除 | 符号已不存在 |
| P3-12 | `Thread.Sleep` 把节奏塞进引擎线程 | 已修 | `MatchRuntime` / `Screens` 无 `Thread.Sleep`；只剩更新器等进程退出（`Updater/UpdateCore.cs:113/117`）与 DevTools 节奏 |
| P3-13 | 反射改引擎私有字段 | 消除 | `EngineHost` 删除 |

---

## 两份文档的分工

| 文档 | 用途 |
| --- | --- |
| 本文 | 回答「比 261108 好没好」，给证据，不改 |
| `CODE_ISSUES_261210.md` | 当前问题清单（P0 5 / P1 10 / P2 7 / P3 6），每条带改法与成本，可直接当待办；开头有 7 张待定夺卡（D1-D7），自带背景，可整节复制给 DSH |
