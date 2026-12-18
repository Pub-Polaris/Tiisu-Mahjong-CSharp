# Tiisu Mahjong 审计、减法路线图与验收报告

日期：2026-12-19（更新版）
分支：`feature/honor-limited`
最近全量测试：462 passed（Core 73 / Engine 214 / App 150 / DevTools 18 / Updater 7）

> 本报告解释“每部分是什么、为什么、现在做到哪”，不把未完成项写成完成。
> `honor-limited` 是独立的规则边界/引擎性测试 feature，已冻结：本次审计与减法路线图没有继续修改它的实现。
> goal 与时间线 `tree-3abc188fee737118` 处于 active；训练方案只停在笔记，未授权实现。

---

## 1. 整体结构

当前有两份输入：

1. **261210 代码审计报告**（`docs/DSH/CODE_ISSUES_261210.md`）
   - 关注正确性、线程安全、性能、可维护性、健壮性
   - 编号：C-P0 / C-P1 / C-P2 / C-P3，以及需要用户裁定的 D1–D7
2. **减法路线图**（`docs/MINUS-ROADMAP.md`）
   - 关注“不做什么、删什么、保留什么”
   - 目标是收口成一个离线单机、CPU 7Neuu、角色表现层、可解释的项目

另有两份长期文档：

- `docs/AI-FUTURE.md`：更大模型/GPU/长期代理的可能方向，不是当前任务
- `docs/SNAPSHOT-LTS-PLAN.md`：快照/结算字段生命周期长期监视计划

---

## 2. P0：正确性与线程（必须先做）

| 编号 | 是什么 | 为什么重要 | 状态 |
|---|---|---|---|
| C-P0-1 | `WinChecker` 判和入参曾写进共享可变字段；多线程自走会互相覆盖 | 判和结果不可复现；旧并发测试同手牌测不出竞态 | 已完成不可变 `Evaluation` 上下文 + 每线程引用；并发测试改为不同手牌（`e9865cf`） |
| C-P0-2 | `GameSession.Phase` 跨线程读 `_phase` 没有内存屏障 | UI 可能读到旧阶段 | 已完成：`volatile _phase` |
| C-P0-3 | `MatchRuntime.Emit` 裸 catch 吞 UI 异常 | 页面不刷新/音效异常无线索 | 已完成：过滤 OOM，写 `%TEMP%\tiisu-error.log` |
| C-P0-4 | `GameSession.Dispatch` 只捕 `InvalidOperationException` | 某步 UI 没反应且无线索 | 已完成：非关闭异常记日志，关闭中静默丢弃 |
| C-P0-5 | `LocalVoiceCache` 后台 Task 异常无出口 | 语音缺文件无记录 | 已完成：保存 Task，fault 时记日志 |

P0 的核心：并发判和、UI 异常、后台任务失败不再无声。

---

## 3. P1：性能（按“为什么要改”分）

| 编号 | 是什么 | 通俗解释 | 状态 |
|---|---|---|---|
| C-P1-1 | 报听后对 14 张手牌逐张跑 34 张牌形扫描判 `LegalHand` | 每次快照做很重的锁手检查 | 报告“AI 也算”已过时：当前只给人类报听者算；逐张裁剪/缓存仍未做 |
| C-P1-2 | `EmitState` 每步全量重建 `TableViewModel` | AI 连走时中间态没人看，却仍造大量对象 | 待做；方向是 AI 回合只发轻量事件，进入人类阶段/局末/拉取再构建 |
| C-P1-3 | `AvailableActions` 与 `SnapshotBuilder` 各判一次和 | 同一手牌判和两次 | 已完成主线去重：`AvailableActions` 缓存判和结果，`SnapshotBuilder` 复用 hint（`5829fac`） |
| C-P1-4 | 暗杠/加杠在快照和动作可用性中各算一遍 | 同状态重复找杠 | 已完成主线去重；另有 `CanKakan(hand, melds)` 无复制重载（`5829fac`、`0b481f0`） |
| C-P1-5 | 判和热路径每次拆分 `hand.ToList()`、`melds.ToList()`、`fullHand` 等 List 分配 | 拆法多时 GC 压力大 | 部分完成：去掉手牌/副露防御复制（`3ee39d3`）；`fullHand`/`meldTiles` 复用未做 |
| C-P1-6 | 听牌提示缓存单槽且每次重建 key、加锁 | 四座位互相驱逐；每帧花在建 key/lock | 部分完成：四座位槽 + 去锁（`fb32aad`、`f614e0f`）；引擎版本号 key 未做 |
| C-P1-7 | 档案 IO/设置等由 UI 线程同步做 | 改名/删档可能卡帧 | 说明：`File.Move` 是原子写关键步骤，移出锁不安全，已明确不改；`StatsStore` 只会话一次；完整异步 IO 未做 |
| C-P1-8 | 16ms 无条件重绘 | 菜单/静态牌桌也满帧刷新 | 完成：牌桌/回放 16ms，静态屏 33ms（`de4bedf`） |
| C-P1-9 | 中央板每帧 LINQ 排序、数组、字符串拼接 | 每帧制造小垃圾 | 部分完成：stackalloc 插入排序、去风位数组（`7861db3`）；分数/标题文案按 revision+语言缓存（`6a7c28f`、`d77e8be`）；整块脏检查跳过绘制未做 |
| C-P1-10 | `L.T(key, params)` 每次分配数组、字典、Regex | 每帧几十次本地化产生垃圾 | 部分完成：单参数直替换、模板片段缓存、中央板高频文案缓存（`423d8e4`、`6284d21`、`d77e8be`）；全局快照预格式化未做 |

---

## 4. P2：架构与可维护性

| 编号 | 是什么 | 为什么重要 | 状态 |
|---|---|---|---|
| C-P2-1 | `MatchRuntime` 一个类承担状态机、AI 编排、快照发射、结算明细、审计、事件、存档 | 三千多行，改动牵一发动全身 | 待做；方向只抽 `SettlementBuilder` / `RoundAuditor` / `SnapshotEmitter` |
| C-P2-2 | `AuditRoundResult` 每局无条件跑 | 出货版本无收益开销 | 完成：`debug.audit_round`，Debug 默认开、Release 默认关（`9b416da`） |
| C-P2-3 | `SnapshotBuilder` 直接调用 `engine.EvaluateWinFor` 做规则判定 | UI 投影知道太多规则细节且与 P1-3 重复 | 待做；方向是引擎暴露只读查询，投影只搬运 |
| C-P2-4 | `"九种九牌"`、`"三和子跳庄"` 当逻辑键 | 改一个字静默失效 | 部分完成：新增 `EngineReasons` 常量并集中使用（`0dd5e7d`）；强类型枚举+旧回放兼容解析未做 |
| C-P2-5 | 语言切换用手写屏幕清单刷新，漏档案屏/可能重复 | 新增屏幕漏改、当前界面不换语言 | 完成：补档案屏、去重复、改为订阅 `UiText.LanguageChanged` 并在 Dispose 退订（`a551c5f`） |
| C-P2-6 | `TableScreen` 音效追踪混在 1500+ 行类里 | 难维护/难测试 | 完成：抽出 `SoundCueTracker`，删除旧 `PlayCues` 与状态字段（`205522c`、`df18d57`） |
| C-P2-7 | `MeldPlacements` 跨实例静态可变缓存 | 牌桌/回放/演示缓存错位 | 完成：缓存移到 `TableLayoutSpec` 实例，静态 API 保留（`7a05546`） |

---

## 5. P3：小项

| 编号 | 是什么 | 状态 |
|---|---|---|
| C-P3-1 | `TryEvaluate` 裸 catch 把异常当“该役不成立”且无日志 | 完成：过滤 OOM 并记 `tiisu-error.log`（`1b8297f`） |
| C-P3-2 | `AiPlayer` 判杠每次建 Dictionary/HashSet | 完成：`stackalloc int[36]`、去 HashSet（`fc75eff`） |
| C-P3-3 | `NeighborCount` 每次建偏移数组 | 完成：`static readonly` 偏移表（`fc75eff`） |
| C-P3-4 | `SnapshotBuilder` 在缓存键路径上 `new Settings()` | 完成：共享 `DefaultSettings`（`1b8297f`） |
| C-P3-5 | 数组上 `seats.FirstOrDefault(s => s.Index == ...)` | 完成：按数组下标直取（`1b8297f`） |
| C-P3-6 | 手牌矩形缓存满 128 全清；回放重复结算；`Update` 连调两次快照 | 完成：LRU 淘汰（`c9beada`）；回放结算集中到 `EngineSettlement`（`a2e3bd1`）；TableScreen 快照只取一次（`b919108`） |

---

## 6. D1–D7：设计选择与结果

| 编号 | 问题 | 你的选择 |
|---|---|---|
| D1 | `WinChecker` 竞态先止血还是直接重构 | **B 直接重构**：不可变 Evaluation（已完成） |
| D2 | AI 连走时是否允许不构建全量快照 | **C**：AI 回合只发轻量事件，人类/局末/拉取再构建（尚未落地） |
| D3 | `LegalHand` / 杠字段是否四家都有 | **B**：保留四家字段，加缓存（缓存部分未落地） |
| D4 | 档案 IO 是否移出锁 | **B**：只移 Copy/Move；实际核查发现 Move 是原子写关键步骤，移出会破坏并发安全，已记录不改 |
| D5 | 中文逻辑键怎么收口 | **A 强类型枚举**；目前只做到常量集中 |
| D6 | MatchRuntime 大重构时机/范围 | **C**：只抽 `SettlementBuilder` / `RoundAuditor` / `SnapshotEmitter`（尚未落地） |
| D7 | 帧率策略 | **A**：空闲 33ms，牌桌动画/长考 16ms（已完成） |

---

## 7. 减法路线图：已收口

路线图不是“以后做什么”，而是固定“现在不做什么”。核心定位：

> 离线单机七子麻将；差异是本地、可解释的 7Neuu AI 与角色表现；不做联机/内容扩张/多档 AI。

主线收口结果：

- `main` 合并到当前分支：`66d11c3`（权重外置、下载器、3 存档、AI 信息页带入）
- v2 / 旧权重默认搜索路径：已删除（`edc7904`）
- MCTS / AiPursuit：合并后重新删除（`9c6c38b`）
- `Tiisu.App.csproj` 无内置 `policy_weights*.json`
- 四档/追役/风格设置入口：主线设置页不再暴露
- 旧 DSH 交接/审计归档、旧 ML 脚本、构建残留：已清理
- 旧性能审计、旧皮肤验证器等：按此前确认删除
- 路线图文档已记录合并后状态（`1674d06`、`f833154`）；`SettingsScreen` 旧死方法已删除（权重预设轮换、全桌难度汇总/轮换、旧音量步进），入口仅保留现有设置项
- 减法路线图任务在时间线中标为 done

---

## 8. 发布状态

- 已发布 Pre-release：`8.3.1-dev`
- Tag：`r8.3.1-dev-261216-105c721`
- Release：https://github.com/Pub-Polaris/Tiisu-Mahjong-CSharp/releases/tag/r8.3.1-dev-261216-105c721
- 安装包：`TiisuMahjong-Setup-8.3.1-dev.exe`（56,025,069 bytes）
- SHA-256：`F374FC785B96F2C570572E9BCF2F7DF6F4BC45FDB69E6FA7B82FAECCDB4A177B`
- 全量测试：462 passed
- 对外说明已简化，只列用户可感知变化、预览版注意、安装信息与校验值
- 仅推送 tag，未推送整个 feature 分支

---

## 9. 验证与限制

### 已验证

- 全量测试：462 passed
- 分支构建成功
- 安装包构建成功（NSIS），安装版 exe 与 publish 哈希一致
- 官方 cua 真实点击验证：
  - 主菜单
  - AI 信息页进入、内容展示、返回
  - 新游戏页三存档位/四场次、选中存档 2、返回
  - 继续游戏页三存档列表、恢复存档 3 到牌桌
  - 暂停菜单、主菜单确认框显示、点击「否」取消

### 未验证

- 打完一局后的结算基线修复
- 设置页语言切换实际界面
- 退出重开并恢复存档
- 所有存档位写入/覆盖确认框
- PerfBench 改前基线未采集，现有数值只能作为当前快照，不能证明提升幅度

---

## 10. 长期监视：SNAPSHOT-LTS

2026-12-16 发现第 15 局九种九牌推牌流局结算页显示不存在的「未听返杠 −700」且分数未变。

- 根因：`DeclarePushFlow` 没有清空 `LastFlowPenalties` / `LastFlowTransfers` / `LastFlowPenaltyAudit`，结算读取了上一局缓存
- 立即修复：`DeclarePushFlow` 清空三份缓存；提交 `f0e0af7`；后续 `dff866e` 在 StartNewRound 清空、`8379f99`/`f3f26ee`/`48b659b` 补回归测试、`ff7f90b` 加账实零变化诊断；全量 454 passed；尚未重装安装版
- 2026-12-19：`MatchRuntime` 统一清理入口落地（`ClearPendingInteractions` / `ClearRoundResults` / `ClearPerceptionState`），接入 `ResetAll`、`StartNewRoundInternal`、`ResetCounters`、`FinishRound`；新增 `RoundStateResetTests` 2 条，App 140 → 142；全量 447 passed
- 2026-12-19（SNAPSHOT-LTS-4）：新增 `SnapshotFlowMatrixTests` 7 条，覆盖荒牌有/无罚、连庄/过庄/本场、九种九牌、十三不靠、四风连打、三家和；未改运行时逻辑，Engine 207 → 214；全量 454 passed
- 2026-12-19（SNAPSHOT-LTS-5）：新增 `SnapshotImmutabilityTests` 2 条，验证继续出牌/直接修改引擎后旧 `TableViewModel` 内容不变、新旧集合不共享；未改运行时逻辑，App 142 → 144；全量 456 passed
- 2026-12-19（TableScreen 跨屏）：新增 `TableScreenEpochTests` 2 条，验证迟到旧纪元事件被拒绝、同纪元非结算状态清空旧结算、绘制前纪元不匹配不显示结算；未改运行时逻辑，App 144 → 146；全量 458 passed
- 2026-12-19（SNAP-LTS-6 完成）：`TenpaiHintCache.Key` 补归一化 `Language` 与真实可选役 ID（取代哈希值），补全 `GetHashCode` 字段；`TenpaiHintCacheTests` 扩到 4 条（切语言失效、换局同牌形按纪元失效、四座位槽互不驱逐）；缓存所有权/失效登记见 `SNAPSHOT-LTS-PLAN.md` 第 8 节；App 146 → 149；全量 461 passed
- 2026-12-19（SNAP-LTS-7 完成）：`--audit-games 100 4 1 --jobs 4 --ui` 完成 100/100 场、409 小局（和牌 257 / 流局 154）、异常 0、结算自检 0、UI/提示自检 0；`ledgerMismatch/ghostPenalty/epochMismatch/cacheReuseMismatch` 独立计数全 0 并纳入退出码（`UiInvariantAuditor` 对每个快照绕过缓存重算听牌提示对照）；罚项诊断日志补齐局号/阶段/类型/前后分数/转账摘要（`FlowDiagnosticTests`），App 149 → 150；全量 462 passed；报告见 `docs/DSH/SNAPSHOT-LTS7-BATCH-AUDIT-261219.md`
- 长期计划：`docs/SNAPSHOT-LTS-PLAN.md`
  - RoundEpoch / 快照纪元
  - 结算/罚项缓存登记表与统一清理
  - 账实一致性报警
  - 流局类型矩阵回归
  - 快照只读与缓存失效条件
  - 日志/批量自走监控
- 这是快照系统暴露的第一个人类可见问题，作为长期监视任务 `snapshot-lts` 保留，不因单点修复关闭

---

## 11. 当前暂停与剩余

时间线 `tree-3abc188fee737118` 与 goal 当前 active；archive 任务 `goal-archive` 已记录完整目标与约束。

训练方案（`docs/AI-TRAINING-POPULATION-PROPOSAL.md`）已由用户定下：v4 暂不作教师；新 base 随机初始化纯自博弈 RL；新模型同时学弃牌与叫牌。按用户「先停在笔记」，本轮未写训练代码。

剩余高风险结构项：

1. **P1-2**：AI 连走只发轻量事件、快照按需构建
2. **P1-5 其余**：`fullHand` / `meldTiles` 缓冲复用
3. **P1-6 版本键**：引擎单调版本替代每次重建 Key
4. **P2-1**：从 `MatchRuntime` 抽三个类
5. **P2-3**：引擎只读查询供投影层使用
6. 安装版完整路径验收：打完一局结算、设置页语言、退出重开恢复

约束：

- `honor-limited` 冻结：不修改、不清理、不纳入主线重构
- 未来类似实验性/规则边界代码：执行前必须先向用户确认（本地 AGENTS.md 已记录，且已加入 `.gitignore` 不再对外追踪）
- 实际工程固定 `E:\工程文件\TiisuMahjong\NET`

---

## 12. 一句话总结

- **减法路线图**：主线收口完成
- **审计 P0/P3**：已收口
- **审计 P1/P2**：完成去重、缓存、事件、文案等局部项；剩余高风险结构重构
- **发布**：`8.3.1-dev` Pre-release 已上线
- **最新修复**：推牌流局幽灵罚项 `f0e0af7`，待重装验证
- **长期监视**：`SNAPSHOT-LTS-PLAN.md` 已登记并保留

By DSH
