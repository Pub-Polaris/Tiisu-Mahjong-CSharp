# SNAPSHOT-LTS-PLAN

快照系统长期监视与健壮性计划。

日期：2026-12-16
状态：长期监视（立即修复与统一清理入口已落地，其余系统性问题待做）

---

## 1. 触发事件

2026-12-16，第 15 局九种九牌（九种九牌推牌流局 / `nine_orphans`）结算页显示：

- 「霜 未听返杠 −700」
- 西家向其他三家各付 700 的转账明细
- 但四家分数变化全部为 0

实际对局记录：

- 第 15 局是 `nine_orphans` 推牌流局
- 四家 `melds` 都为空，没有任何杠
- 推牌流局本就不执行荒牌罚项，所以分数不变是正确的

### 直接根因

`MahjongEngine.DeclarePushFlow` 没有清空上一局残留的荒牌罚项字段：

- `LastFlowPenalties`
- `LastFlowTransfers`
- `LastFlowPenaltyAudit`

结算页读取了这些上一局的缓存，于是出现「不存在的未听返杠罚项 + 分数未变」的假象。

### 立即修复

- `DeclarePushFlow` 开头清空上述三个字段
- 提交：`f0e0af7`
- 改动只涉及主线 `src/Tiisu.Engine/MahjongEngine.cs`
- 尚未重新安装到本机安装版

---

## 2. 为什么这不是单点 bug

这是快照/结算投影系统暴露的第一个**人类可见**问题，但根因不是 UI 文案错误，而是：

> 快照和结算投影依赖可变的引擎/运行时字段；这些字段的生命周期没有被统一约束在「当前局 / 当前快照」内。

同类风险包括但不限于：

- 上一局的罚项、转账、审计结果残留到下一局或特殊流局
- 上一局的结算明细、阶段、缓存、提示状态串到新的一局
- 快照产生后，底层引擎状态继续变化，旧快照与新结果不一致
- UI 读取未重置的缓存字段，表现出「账实不符」
- 快照 build 失败或字段缺失时静默复用旧值

所以需要作为**长期监视问题**，而不是修完 `f0e0af7` 就关闭。

---

## 3. 长期监视目标

### SNAP-LTS-1：统一局生命周期与快照纪元

目标：每个快照都带不可混淆的纪元标识。

- 引擎/运行时增加单调 `RoundEpoch`（或等效的 `Session + HandNumber + Phase` 复合键）
- 快照带同一 epoch
- UI 结算页/提示/缓存只接受当前 epoch 的快照
- 任何跨局状态转移必须显式带 epoch
- 验收：跨局旧快照数据不可能通过 epoch 校验进入当前 UI

### SNAP-LTS-2：结算/罚项缓存登记表

目标：把所有「上一局结果」类字段列出并统一清理。

- 列出 `LastFlowPenalties` / `LastFlowTransfers` / `LastFlowPenaltyAudit`、`_roundTransfers`、`LastSettlementDetails`、`_lastOutcome`、`_lastDetails` 等字段
- 明确每个字段的归属：本局临时 / 整场累计 / 存档持久
- 在新局、普通流局、推牌流局、和牌、重开、续局六条路径做统一清理
- 新字段必须登记，禁止散落无主缓存
- 验收：任何流局类型都不会读到上一局罚项

### SNAP-LTS-3：账实一致性防线

目标：让「明细有转账但分数没变」自动暴露。

- 在 Debug/审计模式检查：`LastFlowTransfers` 非空且分数 delta 为 0 时报警（正常为推牌流局且转账应为空）
- `PenaltyAudit` 非空时写 `tiisu-error.log` 或可见诊断
- 错误说明带回合号、流局类型、分数前后值
- 验收：构造「上一局未听返杠 + 本局九种九牌」回归用例，必须不出现幽灵罚项

### SNAP-LTS-4：流局类型矩阵回归

覆盖以下流局的结算显示与分数变化：

- 荒牌流局（有/无杠、有/无无役听牌）
- 九种九牌
- 十三不靠
- 四风连打
- 三家和 / 特殊流局
- 连庄/过庄、本场变化

每一格验证：

1. 分数变化与账本一致
2. 没有上一局字段泄漏
3. 下一局状态已清空临时项

### SNAP-LTS-5：快照只读性与不可变性

目标：`TableViewModel` 产生后不再依赖可变底层对象。

- 快照中所有集合/数组真正不可变或不再被引擎后续修改
- 任何缓存不得引用会被下一局复用的可变实例
- 快照携带 `BuildEpoch` / `SourceRevision`
- 验收：在快照创建后修改引擎，旧快照内容不变

### SNAP-LTS-6：快照/结算字段所有权与失效策略

目标：每个缓存有明确的 invalidate 条件。

- 按 `RoundEpoch` / `Revision` / `Language` / settings 分类缓存
- 禁止单凭对象引用相等作为唯一缓存有效性判断
- 清理或统一 `Last*` 字段命名
- 验收：任意字段在跨局切换后不会被错误复用

### SNAP-LTS-7：诊断与监控

目标：用户可见问题出现时能快速回溯。

- `tiisu-error.log` / 审计日志中记录：局号、阶段、流局类型、转账摘要、分数前后
- 自走/回放批量运行并统计：账实不一致、幽灵罚项、跨局缓存复用、快照纪元不匹配
- 任何新增「系统级快照问题」都归档到本文件并登记
- 验收：至少保留一次批量自走扫描报告

---

## 4. 优先级与待做状态

| 编号 | 内容 | 优先级 | 状态 |
|---|---|---|---|
| SNAP-LTS-0 | 清空推牌流局残留 `LastFlow*` | P0 | 实现与测试完成 `f0e0af7`；安装版真实对局验收归 `verify` |
| SNAP-LTS-1 | RoundEpoch / 快照纪元 | P0 | 完成：引擎/快照/TableViewModel/RoundResult/听牌缓存/TableScreen 纪元门槛与缓存登记（第 7/8 节） |
| SNAP-LTS-2 | 结算/罚项缓存登记与统一清理 | P0 | 完成：统一清理 helper 接入 ResetAll/StartNewRound/ResetCounters/FinishRound；App 回归测试 2 条，登记表已收口 |
| SNAP-LTS-3 | 账实一致性自动检查 | P1 | 完成：`AuditFlowTransfers`、零分账/罚项日志（含前后分数与转账）、`--audit-games` 生命周期计数均落地 |
| SNAP-LTS-4 | 流局类型矩阵回归 | P1 | 完成（2026-12-19）：新增 7 条矩阵测试，覆盖荒牌有/无罚、连庄/过庄/本场、九种九牌、十三不靠、四风连打、三家和 |
| SNAP-LTS-5 | 快照只读性 | P1 | 完成（2026-12-19）：Builder 为集合建新数组；`SnapshotImmutabilityTests` 2 条验证旧快照不随引擎/运行时后续修改变化 |
| SNAP-LTS-6 | 缓存 invalidate 条件与字段所有权 | P1 | 完成（2026-12-19）：缓存登记与失效条件见第 8 节；TenpaiHintCache 补语言与可选役真实 ID 键 |
| SNAP-LTS-7 | 日志与批量自走监控 | P2 | 完成（2026-12-19）：100 场半庄/409 小局；结算/UI/账本/幽灵罚项/纪元/缓存复用自检均 0；罚项日志含局号/阶段/类型/前后分数/转账 |

---

## 5. 进入/退出条件

本计划不因一次修复关闭。

- 进入：任何跨局/跨阶段快照或结算投影出现旧数据、错数据、缺数据、账实不一致，或新的快照生命周期问题
- 退出：上述长期目标完成并且批量自走 + 安装版真实对局不再复现
- 在任何时候，修复单点 bug 后仍保留本计划条目，直到系统机制落地

---

## 6. 约束

- 本计划只针对主线引擎/快照/结算/UI 投影，不修改 `honor-limited` 或类似实验性 feature
- 不恢复 MCTS / AiPursuit / 四档 / 追役入口
- 不把运行时手工 AI 策略作为修复手段
- 不推正式版前，任何验证状态按实际结果记录

By DSH

---

## 7. SNAP-LTS-2 缓存登记表（第一版）

> 逐项登记“本局临时 / 整场累计 / 存档持久”和清理入口；后续新增字段必须先登记再使用。

| 字段 | 归属 | 生命周期 / 清理入口 | 状态 |
|---|---|---|---|
| `MahjongEngine.LastFlowPenalties` | 本局荒牌结果 | `Flow()` 覆盖；`DeclarePushFlow` / `DeclareSpecialFlow` / `StartNewRound` 清空 | 已验证 + 回归测试 |
| `MahjongEngine.LastFlowTransfers` | 本局荒牌结果 | 同上 | 已验证 + 回归测试 |
| `MahjongEngine.LastFlowPenaltyAudit` | 本局荒牌审计 | 同上 | 已验证 + 回归测试 |
| `MahjongEngine._roundTransfers` | 本局行牌调整（拔厄/报听错和等） | `StartNewRound` 清空；`RoundTransfers` 只读投影 | 已核对（2026-12-19） |
| `MatchRuntime._scoresAtRoundStart` | 本局结算基线 | `StartNewRoundInternal` / StartMatch / Resume / ResetAll 设置 | 已核对续局与特殊流局（2026-12-19） |
| MatchRuntime._scoresBeforeWin | 和牌前分数快照 | FinishRound 清空；StartNewRoundInternal / ResetAll / ResetCounters 也清空 | 已补三处清理（1f2daba、ba05d71、77bd89d） |
| `MatchRuntime._lastDetails` / `_lastOutcome` / `_scoresBeforeWin` | 本局结算结果投影 | 统一入口 `ClearRoundResults()`；`StartNewRoundInternal` / `ResetCounters`（含 ResetAll、StartMatch、Resume）调用；`FinishRound` 保留到展示结束 | 已收口（2026-12-19） |
| `MatchRuntime._pendingRon` / `_pendingMeld` / `_pendingChiList` | 本局待决窗口 | 统一入口 `ClearPendingInteractions()`；`NextRound` / `StartNewRoundInternal` / `FinishRound` / `ResetCounters` 调用 | 已收口（2026-12-19） |
| `MatchRuntime._tablePressure` / `_lastReactionMs` / `_humanTurnStartedAt` | 本局压力与公开反应 | 统一入口 `ClearPerceptionState()`；`StartNewRoundInternal` / `ResetCounters` 调用 | 已收口（2026-12-19） |
| `TableScreen._settlement` | 当前显示结算 | `RoundEndEvent` 设置、`StateChangedEvent` 清理；`RoundEpoch` 门槛 + Draw 纪元匹配 | 已验证（TableScreenEpochTests 2 条） |
| `TenpaiHintCache._slots[]` | 本局提示缓存 | 每座位槽；同一引擎 + `RoundEpoch` + 手牌/副露/报听/风/规则/可选役/**语言**完全一致才复用 | 已完成（2026-12-19 补语言与真实 ID 键） |
| `MahjongEngine.RoundEpoch` / `TableViewModel.RoundEpoch` / `RoundResult.RoundEpoch` | 局纪元 | 新局递增；快照/结算携带；旧 0 兼容 | 已登记 |

### 待补

- `TableScreen._settlement` 已由 `RoundEpoch` 门槛拒绝旧结算（`f401cd3`）；2026-12-19 补 `TableScreenEpochTests` 2 条覆盖旧纪元事件、新局清空与绘制前纪元匹配
- 新增字段时更新本表；没有登记的新缓存不得进入主线

### 2026-12-19 更新

- `MatchRuntime` 新增三个清理入口：`ClearPendingInteractions()`、`ClearRoundResults()`、`ClearPerceptionState()`，取代 `ResetAll` / `StartNewRoundInternal` / `ResetCounters` / `FinishRound` 里重复的散落清理。
- 新增 `tests/Tiisu.App.Tests/RoundStateResetTests.cs`：
  - 打完一局后 `ResetAll` 清空 `LastWinKind` / `LastSettlementDetails` / `RoundStats` / 压力 / 反应耗时；
  - 上一场结束后 `StartMatch(4)` 在进入新手轮前不留上一场结算投影。
- 新增 `tests/Tiisu.Engine.Tests/SnapshotFlowMatrixTests.cs`，7 条用例覆盖 SNAP-LTS-4：
  - 荒牌流局无杠无罚 → 账本为空、过庄清零本场；
  - 荒牌流局庄家有役听牌 → 连庄、本场 +1；
  - 未听返杠 + 鸣牌后无役听牌同时发生 → 两套转账均入账并配平；
  - 九种九牌 / 十三不靠推牌 → 不新增罚项并清空上一局罚项；
  - 四风连打 → 清空上一局罚项，不改分数/庄家/本场；
  - 三家和（不含庄家）→ 特殊流局清空上一局罚项，不改分数/庄家/本场。
- 未改运行时逻辑；只补回归测试。全量测试：**454 passed**（Core 73 / Engine 214 / App 142 / DevTools 18 / Updater 7）。
- 新增 `tests/Tiisu.App.Tests/SnapshotImmutabilityTests.cs` 2 条（SNAP-LTS-5）：
  - 继续出牌后旧 `TableViewModel` 的座位手牌/牌河/山牌计数/Revision 保持原值，新快照使用新集合；
  - 直接修改引擎手牌与牌河后，已产出的快照内容不变。
  - 快照已携带 `RoundEpoch` 与 `Revision`；集合对外为 `IReadOnlyList`，底层为 Builder 新建的副本（不是强制不可变类型）。
- 全量测试：**456 passed**（Core 73 / Engine 214 / App 144 / DevTools 18 / Updater 7）。
- 新增 `tests/Tiisu.App.Tests/TableScreenEpochTests.cs` 2 条（TableScreen 结算跨屏自动化）：
  - 迟到的旧纪元 `RoundEndEvent` / `StateChangedEvent` 被拒绝；同一纪元进入非结算阶段清空 `_settlement`；新纪元重新接受本局结算；
  - `Draw` 只绘制与当前快照 `RoundEpoch` 匹配的结算（不匹配时结算覆盖层不出现）。
- 全量测试：**458 passed**（Core 73 / Engine 214 / App 146 / DevTools 18 / Updater 7）。
- SNAP-LTS-6 缓存失效：
  - `TenpaiHintCache.Key` 增加归一化后的 `Language`，切换中/英/日时不再复用旧语言摘要；
  - 可选役键从 `string.GetHashCode()` 改为真实 ID 数组，避免哈希碰撞误复用；
  - `GetHashCode` 补齐首巡/暗杠/明杠/可选役字段。
  - `TenpaiHintCacheTests` 由 1 条扩充到 4 条：同状态复用、切语言失效、换局同牌形按 `RoundEpoch` 失效、四座位槽互不驱逐。
- 罚项诊断日志 `FormatFlowDiagnostic` 补齐 `hand / phase / kind / reason / scoresBefore / scores / transfers`；新增 `FlowDiagnosticTests` 1 条锁定字段完整性。
- `UiInvariantAuditor` 新增 `cacheReuseMismatch`：每个快照的听牌提示与绕过缓存当场重算逐项比较；`--audit-games` 将其纳入退出码与 `snapshot-lifetime` 输出。回扫 100 场/409 小局：`ledgerMismatch=0 ghostPenalty=0 epochMismatch=0 cacheReuseMismatch=0`，UI/提示自检 0。
- 全量测试：**462 passed**（Core 73 / Engine 214 / App 150 / DevTools 18 / Updater 7）。
- SNAP-LTS-7 首轮批量自走：`--audit-games 100 4 1 --jobs 4 --ui` → 100/100 场完成、0 异常、409 小局（和牌 257 / 流局 154）、结算自检 0、UI/提示自检 0。报告见 `docs/DSH/SNAPSHOT-LTS7-BATCH-AUDIT-261219.md`；幽灵罚项/纪元不匹配/缓存复用的独立计数器仍待补。
- `--audit-games` 增补 `snapshot-lifetime: ledgerMismatch / ghostPenalty / epochMismatch` 独立计数器并纳入退出码；重跑同参数仍为 100/100、409 小局，三项均为 0（`ghostPenalty` 覆盖特殊流局带罚项、转账非空但分数零变化）。跨局缓存误复用计数仍待补。

---

## 8. SNAP-LTS-6 缓存所有权与失效登记（2026-12-19）

### 8.1 快照 / 结算范围

| 对象 | 归属 | 失效 / 清理条件 | 验证 |
|---|---|---|---|
| `MahjongEngine.LastFlow*` | 本局荒牌结果 | `Flow()` 重建；推牌/特殊流局与 `StartNewRound` 清空 | `FlowPenaltyTests`、`SnapshotFlowMatrixTests` |
| `MahjongEngine.RoundTransfers` | 本局行牌调整 | `StartNewRound` 清空；`RoundResult.Adjustments` 拷贝 | `StartNewRound` 清理 + 流局矩阵 |
| `MatchRuntime._pendingRon/_pendingMeld/_pendingChiList` | 本局待决窗口 | `ClearPendingInteractions()`；`FinishRound` / `NextRound` / 新局 / Reset | `RoundStateResetTests` |
| `MatchRuntime._lastOutcome/_lastDetails/_scoresBeforeWin` | 本局结算投影 | `ClearRoundResults()`；展示期保留，新局/重置/续局清空 | `RoundStateResetTests`、`MatchResumeTests` |
| `MatchRuntime._scoresAtRoundStart` | 本局结算基线 | 新局、开局、续局与 ResetAll 重设；FinishRound 只读拷贝 | `MatchResumeTests`、`SnapshotFlowMatrixTests` |
| `MatchRuntime._tablePressure/_lastReactionMs/_humanTurnStartedAt` | 本局压力与反应 | `ClearPerceptionState()`；新局/ResetCounters 清空 | `RoundStateResetTests` |
| `MatchRuntime._roundStats` | 整场累计 | 只随 `ResetCounters` 清空；不在单局结束清空 | `AbAiRuntimeTests` |
| `MatchRuntime._roundGate` | 本局确认闸门 | `NextRound` 确认后清；`FinishRound` / `StartNewRoundInternal` 重置 | 现有确认测试 |
| `MatchRuntime._tenpaiCache` | 本局听牌提示 | 每座位槽；engine 引用 + `RoundEpoch` + Key（手牌、副露、报听、首巡、风、暗明杠、规则、语言、可选役 ID） | `TenpaiHintCacheTests` 4 条 |
| `TableScreen._settlement` / `_lastRoundEpoch` | 当前显示结算 | 旧纪元事件拒绝；同纪元非结算状态清空；Draw 要求结算纪元匹配 | `TableScreenEpochTests` 2 条 |
| `TableViewModel` 集合 | 单次快照 | Builder 每次新建数组/列表；旧快照不受引擎后续修改影响 | `SnapshotImmutabilityTests` 2 条 |

### 8.2 渲染 / 语音缓存（不属于快照纪元）

- `TableSceneSkia._centerInfo*`：按 `TableViewModel.Revision` + 当前 `L.Language` 失效；不跨快照复用旧分数/标题。
- `TableLayoutSpec._handRectCache`：键含几何参数、座位、张数、摸牌位与手牌区矩形；LRU 上限 128；`TableLayoutCacheTests` 3 条。
- `TableLayoutSpec._meldPlacements`：按座位槽缓存，命中要求 `ReferenceEquals` 到当前 `SeatView`；新快照换新 `SeatView`，旧牌面不会串到新局。
- `StaticLayerCache<TKey>`：键为渲染指纹 + 几何；皮肤/布局切换时由调用方清理；不持有引擎状态。
- `LocalVoiceCache`：按语音名缓存不可变 WAV 字节；与对局快照无关。
- `PerfProbe`：纯测量统计，不参与任何业务快照。

### 8.3 约定与结论

- `Last*` 只表示「最近一次已完成结算的结果」，`_pending*` 只表示当前待决窗口；保持现名，不做无收益的大范围字段改名。
- 快照/结算缓存都必须有显式生命周期或内容键；不得只凭对象引用判断有效（`TenpaiHintCache` 同时校验 engine 引用、Epoch 与完整 Key）。
- 结论：SNAP-LTS-6 完成；后续新增缓存仍须登记到第 7/8 节。

By DSH
