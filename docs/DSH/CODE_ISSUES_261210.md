# 当前问题清单（261210）

只列**现在仍然存在**的问题，不含历史对照（对照见 `CODE_AUDIT_261210.md`）。
行号以当前工作区为准（含未提交改动）。不评判规则，只谈代码。

规模：P0 5 条 · P1 10 条 · P2 7 条 · P3 6 条 · **待定夺 7 项**。

编号规则：`C-P<级别>-<序号>`，后续修复提交可直接引用；待定夺项为 `D-<序号>`。

---

## 待定夺（D1-D7）

> 本节每张卡片自带背景，**不依赖任何会话上下文**，可整节复制给 DSH 直接裁定。
> 卡片之外的条目都是局部改动、不改变对外行为，默认照改法执行。

### D1 判和竞态：先止血还是直接重构

**背景**
`WinChecker` 把判和入参写进实例字段（`src/Tiisu.Core/WinChecker.cs:355-362`：`_concealedHand`、`_melds`、`_ankanCount` 等 10 个）。调用方是两个共享单例：`src/Tiisu.Engine/Ai/TieredAi.cs:110` 与 `src/Tiisu.Engine/Ai/AiCallPolicy.cs:40`，都是 `static Lazy<WinChecker>`。
现在 `tools/Tiisu.DevTools/DevCommands.cs:75` 已用 `Parallel.For` 并行跑多局自走，两个线程会同时进入同一个 checker。
现有并发测试 `tests/Tiisu.Core.Tests/WinCheckerConcurrencyTests.cs` 让所有线程打**同一副手牌**，写入值相同，测不出竞态。

**选项**

| | 做法 | 代价 | 完成时间 |
| --- | --- | --- | --- |
| A 止血 | 判和调用点改成 `new WinChecker(_yakuData)`（约 5 处）。`WinChecker` 只持 `YakuData` 引用和几个集合，构造很轻 | 每次判和一次小对象分配 | 当天 |
| B 重构 | 入参打包成不可变 `Evaluation`，`CheckOne` 不再写字段 | `CheckOne` 内约 30 处 `_xxx` 引用要改，需跑全量 golden | 2-3 天 |
| C 先 A 后 B | A 当天上线，B 排进下个迭代 | 无 | — |

**建议** C。并行自走已经在跑，竞态是真实可达的，不能等重构。

**需要你定的一句话**：判和热路径允许多一次小对象分配吗？（这是 A 的唯一代价；不允许就只能直接上 B）

---

### D2 快照发射：保住时机，还是改成按需构建

**背景**
`MatchRuntime.cs:2763 EmitState` 有 28 个调用点。摸牌、出牌、每个副露都全量重建快照并发给 UI。
音效靠「每帧比对新快照」触发（`src/Tiisu.App/Ui/Screens.cs:749 PlayCues`），成就也是收到新快照才上报。

**选项**

| | 做法 | 收益 | 风险 |
| --- | --- | --- | --- |
| A 只去重 | 消除同一手牌建两遍、复用不变字段 | 约 30% | 无，行为完全不变 |
| B 按需构建 | 只在「进入人类阶段 / 局末 / UI 主动拉取」时构建 | 最大（AI 连走时几乎零构建） | 音效与成就的驱动方式要改成引擎事件；改错会「有动作没声音」 |
| C 折中 | AI 回合只发轻量事件（不发快照），人类回合维持现状 | 约 70% | 只影响 AI 连走，人类侧零风险 |

**建议** C。它不碰人类手感的代码路径。

**需要你定的一句话**：AI 连走时，允许 UI 不刷新快照、只播事件吗？（不允许就只能选 A）

---

### D3 快照字段契约：AI 座位要不要也算

**背景**
`SnapshotBuilder.cs:104` 只在报听后算 `LegalHand`，该计算对 14 张手牌逐张判形，是当前最大热点。`HasAnkan` / `HasKakan`（`:136/147`）也是每步都算。
若只为人类座位算，AI 座位的这些字段会变成空数组 / `false`。

**选项**

| | 做法 | 风险 |
| --- | --- | --- |
| A 只给人类算 | AI 座位字段为空 | 回放、DevTools 的 `--smoke-*`、调试面板若读 AI 座位字段会行为变化 |
| B 保留但缓存 | 手牌变化才重算 | 无行为变化，收益小一些 |
| C 不动 | — | — |

**建议** A，但要先 grep 全部消费方。这属于**对外契约变更**，不该我替你定。

**需要你定的一句话**：`LegalHand` / `HasAnkan` / `HasKakan` 的契约是「四家都有」还是「只有人类需要」？有没有外部工具或回放依赖 AI 座位的这些字段？

---

### D4 档案 IO：移出锁，还是宁可卡一下

**背景**
`PlayerProfileStore.cs` 在 `_gate` 内做 `Directory.CreateDirectory`（`:243/322/442/480/539/667/702`）、`File.Copy`（`:461/485`）、`File.Move`（`:580/705`），且由 UI 线程调用。改名、删档时会卡帧。
`_gate` 现在是「串行化整个读改写」的唯一保护。

**选项**

| | 做法 | 风险 |
| --- | --- | --- |
| A 全移出锁 | 锁内取快照，锁外读写 | 两个写者可能同时写同一 profile 文件，需要额外文件级互斥 |
| B 只移 Copy/Move | `CreateDirectory` 留在锁内 | 低；收益已覆盖大部分卡顿 |
| C 不动 | 承认改名时卡一下 | 无 |

**建议** B。

**需要你定的一句话**：改名 / 删档卡 100ms 左右，能接受吗？能接受就选 C，把预算让给别处。

---

### D5 中文串当逻辑键：改枚举，还是加约束

**背景**
`MatchRuntime.cs:1742` 把引擎返回的 `"九种九牌"` 映射成 `"nine_orphans"`；`MatchRuntime.cs:2313` 用 `transfer.Reason is "三和子跳庄"` 做分支。改一个汉字就静默失效，编译器不报错。
源头在 `MahjongEngine.cs:594/952/957`。

**选项**

| | 做法 | 风险 |
| --- | --- | --- |
| A 引擎出枚举 | 文本只留在本地化层 | 要同步改测试断言；若回放/日志已把中文串当数据持久化，需要兼容层 |
| B 抽常量类 | 仍是 `string`，但不再散落字面量 | 编译器仍不校验跨层；成本最低 |
| C 不动只加注释 | — | 下次改名继续踩 |

**建议** A，前提是回放文件里没有把这些串当机器可读字段。

**需要你定的一句话**：回放文件和日志里的这些理由串，是**给人看的文本**，还是会被程序读回？（决定 A 的兼容成本）

---

### D6 大重构时机

**背景**
`MatchRuntime.cs` 3017 行、7 个职责、28 处 `EmitState`。工作区当前有 8 个 `.cs` 未提交改动（含该文件）。

**选项**

| | 做法 | 风险 |
| --- | --- | --- |
| A 现在整体拆 | 3-5 天，纯移动 | 与你手上的在途改动冲突，合并成本高 |
| B 发版后拆 | 冻结期不动大文件 | 债继续滚 |
| C 只抽 3 个新类 | `SettlementBuilder` / `RoundAuditor` / `SnapshotEmitter` | 小步，可随时停 |

**建议** C。

**需要你定的一句话**：下一个发版窗口大概什么时候？有明确期限就选 C，没有就选 A。

---

### D7 帧率策略

**背景**
`ScreenHost.cs:144-146`：`Timer{ Interval = 16 }` 无条件 `invalidate()`，菜单、静止牌桌都满帧重绘。

**选项**

| | 做法 | 风险 |
| --- | --- | --- |
| A 空闲降 33ms | 一行改动，空转减半 | 长考计时器、闪烁光标可能变粗 |
| B 无动画时事件驱动 | 理论上零空转 | 要逐屏确认刷新源，漏一个就「不刷新」 |
| C 保持 16ms | — | 纯耗电 |

**建议** A，再逐步 B。

**需要你定的一句话**：有没有必须 60fps 才对的观感（牌桌倾斜动画、发牌）？有的话 A 只在非牌桌屏生效。

---

### 不需要定夺（默认执行）

这些不改变对外行为，改法与成本已在正文列出：

C-P0-2（`Phase` 屏障）、C-P0-3/4/5（异常记日志）、C-P1-3/4（判和 / 杠去重）、C-P1-5（判和分配）、C-P1-6（听牌缓存键）、C-P1-9（中央板脏检查）、C-P1-10 ①（高频文案预格式化）、C-P2-2（审计开关）、C-P2-5（语言事件）、C-P2-7（静态槽改实例）、全部 C-P3。

---

## P0 正确性与线程（5）

### C-P0-1 `WinChecker` 共享可变状态，两个静态单例共存

```csharp
// src/Tiisu.Core/WinChecker.cs:355-362
_winTile = winTile;
_winCtx = context;
_concealedGroups = null;
_concealedHand = hand.ToList();
_ankanCount = ankanCount;
_minkanCount = minkanCount;
_melds = melds.ToList();
_selfDraw = selfDraw;
```

| 项 | 内容 |
| --- | --- |
| 现象 | 判和把入参写进实例字段；调用方是两个 `static Lazy<WinChecker>`（`TieredAi.cs:110`、`AiCallPolicy.cs:40`） |
| 为什么是问题 | 这是 261108 的 P2-2，当时靠「单线程自走」侥幸安全。现在 DevTools 已能 `Parallel.For` 并行自走（`DevCommands.cs:75`、`:5823`），两个线程同时判和会互相覆盖 `_concealedHand` / `_forcedGroups`，结果不可复现 |
| 为什么没被发现 | `tests/Tiisu.Core.Tests/WinCheckerConcurrencyTests.cs:12-42` 让 8 个线程打**同一副手牌**：每次写入的值完全相同，撕裂也读不出差别，属假阳性 |
| 改法 | 把 `CheckOne` 的入参打包成不可变 `Evaluation` 结构，`CheckOne` 只读它、不写字段；`YakuData` 与 `_optionalEnabled` 继续共享。同时把并发测试改成「每线程不同手牌 + 比对与单线程结果一致」 |
| 成本 | 中（机械替换，`CheckOne` 内部约 30 处 `_xxx` 引用）；必须先做，其它性能改造会碰这块 |

> 有第三种选择：判和时 `new WinChecker(_yakuData)`。`WinChecker` 只持有 `YakuData` 引用和几个集合，构造成本低，能立刻消除竞态；代价是每次判和一次分配。先做这个止血，再做 `Evaluation` 重构。

### C-P0-2 `GameSession.Phase` 跨线程无屏障

| 项 | 内容 |
| --- | --- |
| 位置 | `GameSession.cs:81` `public MatchPhase Phase => _runtime.Phase;` → `MatchRuntime.cs:191` 普通字段、`:267` 普通 getter |
| 现象 | 引擎线程写 `_phase`，UI 线程读，无 `Volatile` / 锁 |
| 影响 | 当前 UI 几乎都读 `LatestSnapshot.Phase`（有 `Volatile.Read`），所以是潜伏 bug；一旦有人用这个属性做门控就会读到旧值 |
| 改法 | 删掉该属性；或 `Phase` 与 `_phase` 都走 `Volatile.Read` / `Volatile.Write` |
| 成本 | 极小 |

### C-P0-3 `Emit` 吞掉所有 UI 异常且不留痕

| 项 | 内容 |
| --- | --- |
| 位置 | `MatchRuntime.cs:2783-2793`，`catch { }` 内只有一行注释 |
| 影响 | 渲染 / 音效 / 成就的真实 bug 永远查不到来源；UI 偶发不刷新只能靠猜 |
| 改法 | `catch (Exception ex) when (ex is not OutOfMemoryException)` → 写 `tiisu-error.log`（项目里已有该文件约定，见 `MatchRuntime.cs:2429`）；只吞 `InvalidOperationException` / `ObjectDisposedException` |
| 成本 | 小 |

### C-P0-4 `Dispatch` 只捕 `InvalidOperationException`

| 项 | 内容 |
| --- | --- |
| 位置 | `GameSession.cs:180-190` `_uiContext.Post(...)` |
| 影响 | 其它异常穿回引擎线程，被 `WorkerLoop` 兜住，但**该事件已丢**；表现为「某一步 UI 没反应」 |
| 改法 | 捕 `Exception` 并记日志，同时保留「关闭中丢弃」的语义 |
| 成本 | 小 |

### C-P0-5 `LocalVoiceCache` 后台任务无异常出口

| 项 | 内容 |
| --- | --- |
| 位置 | `LocalVoiceCache.cs:81` `Task.Run(GenerateMissing);` |
| 影响 | SAPI 失败、磁盘满、路径不存在全部静默；缓存目录里少文件，表现为「某些语音一直没声音」 |
| 改法 | 存 `Task` 字段，`ContinueWith(..., OnlyOnFaulted)` 写错误日志；或 `await` 到 UI 线程再用 `Emit` 报一次 |
| 成本 | 小 |

---

## P1 性能（10）

四个维度：**复杂度**（同一状态算几遍）、**调度**（谁在等谁）、**内存/GC**、**无效工作**。
改之前先取数：`PerfProbe.Enabled` 打开后看 `snapshot.build` / `ai.turn` / `ui.frame` / `table.static.rebuild`，或跑 `tools/Tiisu.PerfBench`。

### C-P1-1 报听后逐张判形（复杂度）

| 项 | 内容 |
| --- | --- |
| 位置 | `SnapshotBuilder.cs:104` → `SnapshotBuilder.cs:280 LegalDiscards` → `MahjongEngine.Call.cs:211` / `:234 WaitShapeMaskFor` |
| 现象 | 对 14 张手牌**逐张**跑一次 34 张牌形扫描，约 14×34 次判形 |
| 频率 | 每次 `EmitState`，即摸牌后、出牌后各一次；AI 回合也在算（AI 不需要这个字段） |
| 改法 | ① 只给人类座位算；② 判形只跑一次，得到 `WaitMask` 后判断「打掉这张是否仍等于 `CalledWaitMask`」（等价于对 34 张待牌做一次裁剪，而不是对 14 张牌各判一次） |
| 成本 | 中；须先确认「锁手」语义只在人类侧使用（`CallAllowsDiscard` 的其它调用点） |

### C-P1-2 每步全量重建快照（复杂度 + 调度）

| 项 | 内容 |
| --- | --- |
| 位置 | `MatchRuntime.cs:2763 EmitState`，28 处调用点 |
| 现象 | 每次 `Build` 全量重建 4 家 `SeatView` / `TileView` / 牌河 / 副露，再算 `AvailableActions()` + `ActionLabels()`，即使这一帧 UI 根本不需要（AI 连走时中间态没人看） |
| 改法 | 只在「进入人类阶段」「局末」「被 UI 拉取」时构建；中间态只递增 revision。`ActionBar` 已有 `BuildSignature` 脏检查可复用 |
| 成本 | 中高；须先确认音效与成就只依赖累计差异（`Screens.cs:749 PlayCues` 本来就是帧差检测） |

### C-P1-3 同一手牌判和两遍（复杂度）

| 项 | 内容 |
| --- | --- |
| 位置 | `MatchRuntime.cs:2622 AiPlayer.CheckTsumo` 与 `SnapshotBuilder.cs:190 engine.EvaluateWinFor` |
| 改法 | `AvailableActions` 把判和结果作为返回值带出，快照直接消费 |
| 成本 | 小 |

### C-P1-4 杠判定两遍（复杂度）

| 项 | 内容 |
| --- | --- |
| 位置 | `SnapshotBuilder.cs:136/147`（`CanAnkan` / `CanKakan`）与 `MatchRuntime.cs:2641/2649` |
| 改法 | 一次算完，`HasAnkan` / `HasKakan` 随 `AvailableActions` 一起返回 |
| 成本 | 小 |

### C-P1-5 判和热路径每种拆分 4 个 List（GC）

| 项 | 内容 |
| --- | --- |
| 位置 | `WinChecker.cs:264-270` 对每种拆分调 `CheckOne`；`CheckOne` 内 `:358` `hand.ToList()`、`:361` `melds.ToList()`、`:364` `new List<Tile>`、`:372` `new List<Tile>` |
| 现象 | 分配量 = 拆分数 × 4 个 List；一手牌可有多种拆法，AI 每次决策还要乘听牌枚举次数 |
| 改法 | 手牌/副露的复制提到循环外；`meldTiles` / `fullHand` 用调用方传入的缓冲或 `Span`；`fullHand` 可预先算好一份 |
| 成本 | 中；改完用 `PerfBench` 对比 `ai.turn` |

### C-P1-6 听牌提示缓存是单槽，且键比命中还贵（缓存）

| 项 | 内容 |
| --- | --- |
| 位置 | `TenpaiHintCache.cs:37/40`（`lock` + 单槽）、`:83-107`（`Key.From` 每次重建 2 个 `int[]`，`OrderBy` + `Select` + `ToArray`） |
| 现象 | 命中一次也要付一次建键成本；只有引擎线程调用，`lock` 纯开销 |
| 改法 | 键改成引擎侧单调递增的 hand / meld 版本号；单槽改 4 槽（按座位）；删掉 `lock` 并注释线程约束 |
| 成本 | 小 |

### C-P1-7 UI 线程做文件 IO（调度）

| 项 | 内容 |
| --- | --- |
| 位置 | `PlayerProfileStore.cs`：`_gate` 内 `Directory.CreateDirectory`（`:243/322/442/480/539/667/702`）、`File.Copy`（`:461/485`）、`File.Move`（`:580/705`）；`Settings.cs:161 Save`；`ScreenHost.cs:187 new StatsStore()` |
| 现象 | 改名、删档、切档、改设置、开局统计都在 UI 线程同步落盘，最坏情况卡到可见 |
| 改法 | IO 移出 `_gate`（先在锁内取快照，锁外读写）；`StatsStore` 复用会话内的实例，别在 `ScreenHost` 里 new |
| 成本 | 中；注意 `_gate` 现在的语义是「串行化整个读改写」，移出时要保证同文件不被并发写 |

### C-P1-8 16ms 无条件重绘（无效工作）

| 项 | 内容 |
| --- | --- |
| 位置 | `ScreenHost.cs:144-146` `Timer{ Interval = 16 }` + `invalidate()` |
| 现象 | 菜单、设置页、静止牌桌都满帧重绘；笔记本上纯耗电 |
| 改法 | 有动画/长考计时才跑 16ms；否则降到 33/66ms 或事件驱动。牌桌内部再配合 C-P1-9 的脏检查 |
| 成本 | 小 |

### C-P1-9 中央板每帧排序 + 字符串拼接（无效工作 + GC）

| 项 | 内容 |
| --- | --- |
| 位置 | `TableLayoutSpec.cs:955 DrawCenterInfo`，`:965-991` |
| 现象 | 每帧 `Enumerable.Range(0,4).OrderByDescending().ThenBy().ToArray()` + `new int[4]` + `new[]` 风位 + 每人一次字符串拼接 |
| 改法 | 按 `vm.Revision` 脏检查；顺位改 4 家插入排序；文案随快照预格式化 |
| 成本 | 小 |

### C-P1-10 `L.T(key, params)` 每次分配（GC）

| 项 | 内容 |
| --- | --- |
| 位置 | `Localization.cs:64-89`：元组数组 + `:74 ToDictionary` + `Regex.Replace`（`:17` 已 `Compiled`） |
| 现象 | 牌桌每帧几十次调用，全部产生字符串垃圾 |
| 改法 | ① 高频文案在快照里预格式化；② 参数 0/1 个时走无分配重载；③ 模板按 key 预编译成片段数组，避免每次 `Regex.Replace` |
| 成本 | 小到中；先做 ①，量最大也最安全 |

---

## P2 架构与可维护性（7）

### C-P2-1 `MatchRuntime` 一个类 7 个职责、3017 行、28 处 `EmitState`

| 项 | 内容 |
| --- | --- |
| 现状 | 状态机 + AI 编排 + 快照发射 + 结算明细 + 审计 + 事件记录 + 存档 |
| 拆法 | `SettlementBuilder`（`:1838 BuildSettlementDetail`）、`RoundAuditor`（`:2227`）、`SnapshotEmitter`（`:2763`）；主类只留「循环 + 阶段」 |
| 成本 | 中（纯移动，但要一次做完再测，别边拆边测） |

### C-P2-2 开发期自检每局无条件执行

| 项 | 内容 |
| --- | --- |
| 位置 | `MatchRuntime.cs:2227 AuditRoundResult` |
| 现象 | 含 LINQ、字符串格式化、记账重算，出货版本每局都跑 |
| 改法 | 挂到 `TiisuConfig` 开关（与 `PerfProbe` 同级）；默认仅 Debug 开启 |
| 成本 | 极小 |

### C-P2-3 UI 投影层直接做规则判定

| 项 | 内容 |
| --- | --- |
| 位置 | `SnapshotBuilder.cs:190 engine.EvaluateWinFor`（另有 C-P1-3 / C-P1-4 的重复来源） |
| 现象 | 投影层需要知道「能不能和、多少赋」，于是绕过引擎自己算 |
| 改法 | 引擎暴露只读查询（`engine.CurrentWin`），投影层只搬运 |
| 成本 | 中 |

### C-P2-4 中文串当逻辑键

| 项 | 内容 |
| --- | --- |
| 位置 | `MatchRuntime.cs:1742`（`"九种九牌" => "nine_orphans"`）、`:2313`（`transfer.Reason is "三和子跳庄"`）；`MahjongEngine.cs:594/952/957` 生成这些串 |
| 影响 | 改一个汉字就静默失效，编译器不报错 |
| 改法 | 引擎出枚举或常量类，文本只在本地化层出现 |
| 成本 | 小到中（要跟着改测试断言） |

### C-P2-5 语言切换手写枚举，清单已漏项

| 项 | 内容 |
| --- | --- |
| 位置 | `ScreenHost.cs:342-351` |
| 现象 | `_profilesScreen` 不在清单里；`_table` 被列一次，`_current` 可能再列一次 → 重复调用 |
| 改法 | 用现成的 `UiText.LanguageChanged`（`UiText.cs:15`，`MainForm.cs:70` 已订阅），各屏构造时自订阅、销毁时退订；删掉这份清单 |
| 成本 | 小（8 个屏各加两行） |

### C-P2-6 `TableScreen` 一个类 1593 行

| 项 | 内容 |
| --- | --- |
| 位置 | `Screens.cs`，`Draw`（`:323`）、`HandleKey`、`HitTest`、暂停菜单、布局编辑器、长考、二次确认、牌山查看器、`PlayCues`（`:749`） |
| 改法 | 抽 `SoundCueTracker`（`:749-814` 自成一类，收益最直接）、`PauseMenu`、`ThinkTimer`、`ConfirmGate` |
| 成本 | 中；先抽 `SoundCueTracker`，纯搬运 |

### C-P2-7 `MeldPlacements` 是跨实例的静态可变缓存

| 项 | 内容 |
| --- | --- |
| 位置 | `TableLayoutSpec.cs:280` `static readonly MeldPlacementCacheSlot?[] ... = new ...[4]` |
| 现象 | 正式牌桌 / 回放 / 演示共用同一份槽，靠 `SeatView` 引用相等兜底；场景切换后首个快照必重建 |
| 改法 | 移到实例字段；若要保留静态，显式按场景 key 分组 |
| 成本 | 小 |

---

## P3 小项（6）

| 编号 | 位置 | 现象 | 改法 |
| --- | --- | --- | --- |
| C-P3-1 | `WinChecker.cs:1052-1062 TryEvaluate` | 裸 `catch` 把单役求值异常当成「该役不成立」 | 加 `when (ex is not OutOfMemoryException)` 并记日志 |
| C-P3-2 | `AiPlayer.cs:317/324/344` | 判杠每次 `new Dictionary` + `new HashSet`（手牌 ≤14 张） | 用 34 格计数数组 / 栈上 `Span<int>` |
| C-P3-3 | `AiPlayer.cs:268-269` | 每次调用都在栈上建 `int[] offsets = { -2, -1, 1, 2 }` | 改 `stackalloc` 或 `static readonly` |
| C-P3-4 | `SnapshotBuilder.cs:182` | `settings ?? new Settings()` 在缓存键路径上可能分配 | 调用方保证非空 |
| C-P3-5 | `SnapshotBuilder.cs:214` | 数组上用 `seats.FirstOrDefault(s => ...)` | 索引直取（`SeatView.Index` 与数组下标一致） |
| C-P3-6 | `TableLayoutSpec.cs:787`；`ReplayDriver.cs:361/385`；`Screens.cs:142/146` | ① 手牌矩形缓存满 128 全清（抖动，应 LRU）；② 回放自带一套 `BuildSettlement`，与 `EngineSettlement` 重复；③ `Update` 里 `_snapshot()` 连调两次 | 分别改 LRU、合并结算、提到方法入口 |

---

## 不要回退（现有正确做法）

- `ActionBar.cs:131-137` 签名脏检查 —— 牌桌其余部分照此推广。
- `StaticLayerCache` + 布局缓存的思路正确，只需修 C-P3-6 的全清策略。
- `GameSession` 的「UI 只碰不可变快照」边界清晰，别为性能让 UI 直接读引擎。
- `RoundLogWriter.cs:139-184` 攒批一次 `AppendAllText`；`StatsStore.cs:194-209` 先 `.tmp` 再 `File.Replace`；`Settings.cs:167-172` 原子写 + 读失败 `.corrupt`。
- `PerfProbe.Enabled` 关闭时零开销，四个打点位置选得准。
- 判和/判杠不要为了省分配改成 `static` 可变状态（那正是 C-P0-1）。

## 动手顺序

1. **C-P0-1**（先止血：判和时 `new WinChecker`；再重构）；同时修假阳性测试。
2. **C-P1-3 / C-P1-4 / C-P1-1**（重复计算，收益最大）。
3. **C-P1-2**（快照按需构建）+ **C-P1-8 / C-P1-9 / C-P1-10**（帧内无效工作）。
4. **C-P2-2**（审计加开关，一行）。
5. **C-P1-5**（判和分配）+ **C-P1-6**（听牌缓存）。
6. **C-P2-1**（拆 `MatchRuntime`）、**C-P2-5**（语言事件）。
7. **C-P1-7**（IO 出锁）、**C-P2-6**（抽 `SoundCueTracker`）。

## 未逐行覆盖

`ReplayDriver.cs`、`TieredAi.cs`、`Shanten.cs`、`ThreatModel.cs`、`MistakeModel.cs`、`AudioMixer.cs`、`GlScreenHost.cs`、`GlHostWindow.cs`、`Markdown*.cs`、`SvgExporter.cs`、`Steam*.cs`、`tools/Tiisu.DevTools`。
以上只做模式扫描，未做逐行结论。

## 处理结果（2026-12-16）

> 本表按 `feature/honor-limited` 当前实现记录；未完成项不冒充完成。

| 编号 | 状态 | 说明 / 提交 |
|---|---|---|
| C-P0-1 | 部分 | 不可变 `Evaluation` 上下文，属性以 with 更新；仍为每线程引用。并发测试改不同手牌。`e9865cf` |
| C-P0-2/3/4/5 | 完成 | 基线提交：volatile phase、Emit/Dispatch/voice 异常日志 |
| C-P1-1 | 待做 | 尚未缓存/裁剪报听合法弃牌 |
| C-P1-2 | 待做 | AI 连走仍构建全量快照 |
| C-P1-3 | 待做 | 判和仍由 AvailableActions 与 SnapshotBuilder 各算一次 |
| C-P1-4 | 部分 | 加杠无复制重载 `0b481f0`；重复判定仍未合并 |
| C-P1-5 | 待做 | WinChecker 内部 List 分配未动 |
| C-P1-6 | 部分 | 4 座位槽位 + 去锁；版本号键未做 |
| C-P1-7 | 不改 | File.Move 是原子写关键步骤，移出锁不安全；Copy 仅一次性迁移 |
| C-P1-8 | 完成 | 牌桌/回放 16ms，静态屏 33ms。`de4bedf` |
| C-P1-9 | 部分 | 排名去 LINQ/数组；分数/标题文案按 revision+语言缓存；未做整块跳过绘制 |
| C-P1-10 | 部分 | 单参数直替换、模板片段缓存、中央板文案缓存；未全面快照化 |
| C-P2-1 | 待做 | MatchRuntime 未拆分 |
| C-P2-2 | 完成 | `debug.audit_round`，Release 默认关。`9b416da` |
| C-P2-3 | 待做 | 投影层仍做规则查询 |
| C-P2-4 | 部分 | 两个理由常量集中；未改强类型枚举 |
| C-P2-5 | 完成 | 补档案屏、去重复刷新；改为 ScreenHost 集中订阅 UiText.LanguageChanged 并在 Dispose 退订。`a551c5f` |
| C-P2-6 | 完成 | `SoundCueTracker` 抽取并删旧方法。`205522c`、`df18d57` |
| C-P2-7 | 完成 | 副露槽位缓存移到 TableLayoutSpec 实例。`7a05546` |
| C-P3-1..6 | 完成 | 异常过滤+日志、去小集合、静态偏移、去临时 Settings、座位直取、LRU、回放结算合并、快照复用。`fc75eff`、`b919108`、`c9beada`、`a2e3bd1` |

### 本轮验收

- `dotnet test Tiisu.slnx`：411 passed（Core 73 / Engine 193 / App 120 / DevTools 18 / Updater 7）
- 构建：通过
- PerfBench(Release) 当前快照：Shanten 0.012ms/36B；Ukeire 0.480ms/1601B；TieredAi.Decide(Hard) 2.938ms/27330B；NeuralPolicy.ScoreDiscards 0.041ms/3272B。改前基线未预先采集。
- 安装：`TiisuMahjong-Setup.exe` 覆盖安装成功，安装版哈希与 publish 一致，PID 20684（后已变，按运行进程为准）。`cua` 已验证主菜单、AI 信息页/返回、新游戏三存档位、存档 2 选中、继续游戏列表、存档 3 恢复牌桌、暂停菜单、主菜单确认框显示与取消。尚未验证打完一局结算、设置页语言切换、退出重开恢复。

