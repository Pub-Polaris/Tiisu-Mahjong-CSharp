# Tiisu Mahjong 性能审计报告：分配 / 搜索 / 并行

- 日期：2026-12-01

- 代码位置：`E:\工程文件\TiisuMahjong\NET`

- 审计对象：当前工作区（`feature/honor-limited` 未提交改动也包含在内；这些改动主要是规则原型，不是本报告的主要性能来源）

- 审计方式：静态调用链 + 分配点扫描 + 复杂度分析

- 当前状态：**尚未执行 BenchmarkDotNet / dotnet-counters / dotnet-trace**，因此本报告区分“已确认的代码事实”和“需要测量验证的怀疑”

> 一句话结论：当前最值得优化的是 **UI 每帧分配**，其次是 **AI 的 Shanten/Ukeire 重复分配**，再次是 **MCTS 的 flat rollout** 和 **快照事件分配**。不是 C\# 语言层，也不是 C++。


## 1. 执行模型

### 1.1 线程

| 线程 | 职责 | 频率 | 备注 |
| - | - | - | - |
| UI 线程 | WinForms 消息、Skia 绘制、输入 | 60Hz（`Timer.Interval = 16`） | `ScreenHost.Draw` 每帧走一次 |
| `Tiisu.GameSession` | 引擎、AI、快照、日志 | 按事件/回合 | 单线程串行消费命令 |
| 音频线程 | 混音 | 按 buffer | 有 `lock (_gate)` |
| `Task.Run` | 本地语音缓存生成 | 非帧路径 | `LocalVoiceCache` |
| 无其他并行池 | — | — | AI/引擎/渲染都没有内部并行 |


关键位置：

- `src/Tiisu.App/Ui/ScreenHost.cs:141`：16ms 定时器

- `src/Tiisu.App/Ui/ScreenHost.cs:443`：每帧 `new SkiaCanvas`

- `src/Tiisu.App/Runtime/GameSession.cs:23`、`:69`：单 worker 线程

- `src/Tiisu.App/Runtime/GameSession.cs:115`：命令循环

### 1.2 数据流

```
UI 线程
  MainForm
    -> ScreenHost.Draw
      -> new SkiaCanvas
      -> Screen.Draw
        -> TableLayoutSpec.Draw / Overlay / Menu
          -> SkiaCanvas.DrawText / FillRect / DrawImage

GameSession 线程
  command queue
    -> MatchRuntime.Execute
      -> engine
      -> AI decision
      -> SnapshotBuilder.Build
      -> RoundLogWriter / StatsStore
    -> Dispatch events back to UI
```

结论：

- **UI 是 60Hz 热路径**

- **引擎/AI 是事件级**（但 AI MCTS 单次可达 200ms）

- **日志/存储是低频但可能阻塞**

- UI 只读不可变快照，设计上避免了锁竞争，这是对的


## 2. 热路径地图

### 2.1 UI 每帧路径

```
ScreenHost.Draw
  new SkiaCanvas(canvas, atlas)          // 每帧新对象
  Screen.Draw(ctx, t)
    TableLayoutSpec.Draw
      StaticLayerCache.TryDraw / Draw    // 静态层命中还好
      DrawCenterInfo / DrawSeat / DrawRivers
        SkiaCanvas.DrawText
          new SKPaint
          GetFont -> new SKFont (跨帧缓存失效)
          DrawRubyText -> new SKFont
        FillShadow -> new SKPaint + SKMaskFilter
        FillLinearGradient -> new SKShader + new[] { color, color }
        BuildPath -> new SKPathBuilder + SKPath
```

### 2.2 AI 决策路径

```
MatchRuntime.AiTurn
  -> TieredAi.Decide / RankCandidates
       -> Shanten.Calculate           // 每个候选一次
       -> Ukeire.Calculate            // 每个候选 34 次 Shanten
       -> ThreatModel.Danger          // 每个候选扫描牌河/副露
  -> 可选 MctsAi.ChooseDiscard
       -> 每个候选 N 次 RunRollout
            -> 每次摸牌 Shanten.Calculate
            -> 每次弃牌完整候选评估
```

### 2.3 快照/日志路径

```
MatchRuntime.EmitState
  -> SnapshotBuilder.Build
       -> 每座位 List<TileView> / List<MeldView> / List<TileView> 牌河
       -> L.T 格式化字符串
  -> RoundLogWriter.Record
       -> lock + JsonObject / JsonArray / StringBuilder
       -> File.AppendAllText
```


## 3. UI 分配审计

### 3.1 总表

| ID | 位置 | 问题 | 频率 | 严重度 | 说明 |
| - | - | - | - | - | - |
| UI-01 | `src/Tiisu.App/Ui/ScreenHost.cs:443` | 每帧 `new SkiaCanvas` | 每帧 | **P0** | 所有实例级缓存每帧重建 |
| UI-02 | `src/Tiisu.App/Rendering/SkiaCanvas.cs:19` | `_fonts` 实例字典，注释称“每帧复用”，但实例每帧新建 | 每帧 | **P0** | 跨帧完全不命中 |
| UI-03 | `SkiaCanvas.cs:312` | `DrawText` 每次 `new SKPaint` | 每个文字 | **P0** | 一帧几十到上百个 |
| UI-04 | `SkiaCanvas.cs:333` | 阴影文字每次 `new SKPaint` | 每个阴影文字 | **P1** | 与 UI-03 叠加 |
| UI-05 | `SkiaCanvas.cs:355` | `DrawRubyText` 每次 `new SKFont` | 注音文字 | **P1** | 注音页/日文 |
| UI-06 | `SkiaCanvas.cs:398-401` | `MeasureScaled` 每次 `new SKFont` | 测量/命中 | **P1** | 绕过了字体缓存 |
| UI-07 | `SkiaCanvas.cs:407-408` | 静态 `Measure` 每次 `new SKFont` | 布局/测量 | **P2** | 命中测试路径 |
| UI-08 | `SkiaCanvas.cs:285-288` | `FillShadow` 每次 `new SKPaint` + `SKMaskFilter` | 每阴影 | **P1** | 可缓存 |
| UI-09 | `SkiaCanvas.cs:200-210` | `FillLinearGradient` 每次 `new SKShader` + 颜色数组 | 每渐变 | **P2** | 静态层外 |
| UI-10 | `SkiaCanvas.cs:242-265` | `FillPolygonGradient` 每次 `new SKShader` + 颜色数组 | 每渐变 | **P2** | 2.5D 桌面 |
| UI-11 | `SkiaCanvas.cs:219-227` | `BuildPath` 每次 `new SKPathBuilder` + `SKPath` | 每多边形 | **P2** | 牌桌/装饰 |
| UI-12 | `src/Tiisu.App/Rendering/StaticLayerCache.cs:65-84` | 每帧命中都 `lock` | 每帧 | P3 | 锁很短，但可无锁读 |
| UI-13 | `ScreenHost.cs:141-142` | 16ms 定时器无条件 `invalidate` | 每帧 | P2 | 静止页面也重绘 |
| UI-14 | `src/Tiisu.App/Table/TableLayoutSpec.cs:914-937` | 每帧 `L.T` + 字符串拼接 + `UiText.Tr` | 每帧 | P1 | 可缓存到 VM/布局 |
| UI-15 | `TableLayoutSpec.cs:817` | 每帧 `Where(...).ToArray()` | 每帧/座位 | P1 | 副露绘制 |
| UI-16 | `TableLayoutSpec.cs:845-889` | `List<MeldView>[]` / `List<MeldTilePlacement>` / `ToArray` | 每帧/座位 | P2 | 可在布局期缓存 |
| UI-17 | `src/Tiisu.App/Ui/SettlementOverlay.cs` 多处 | 每帧大量 `L.T` + `string` 拼接 | 结算页 | P2 | 结算页非游戏帧，但仍耗 GC |
| UI-18 | `SkiaCanvas.cs:473-484` | 字体注释与实际生命周期不符 | — | P1 | 文档/实现不一致，易误判 |
| UI-19 | `SkiaCanvas.cs:514-519` | `Dispose` 清空字体缓存 | 每帧 | P3 | 随 UI-01 放大 |
| UI-20 | `SkiaCanvas.cs:458-460` | 字体变体数组仅首次加载，非热点 | 初始化 | P4 | 冷路径，不建议改 |


### 3.2 关键细节

#### UI-01 / UI-02：每帧新建画布

`ScreenHost.Draw`：

```
using (var ctx = new SkiaCanvas(canvas, _atlas) { ... })
{
    _previous?.Draw(ctx, t);
    _current.Draw(ctx, t);
}
```

`SkiaCanvas` 的 `_fonts`：

```
private readonly Dictionary<(bool Bold, float Size, string Family), SKFont> _fonts = new();
```

由于 `_fonts` 是实例字段，而实例每帧重建：

- 第 1 帧：`_fonts` 空，每个字号建一次 `SKFont`

- 第 2 帧：又是空，再建一次

- 同帧内相同字号能复用，但跨帧不能

这不是“少量分配”，是**每秒 60 次重建所有字体缓存**。

#### UI-03：每个文字一个 SKPaint

```
using var paint = new SKPaint { IsAntialias = true, Color = ToSk(c), MaskFilter = null };
```

`SKPaint` 是 native 对象，不能指望 JIT 消掉；它被传给 Skia 原生调用，必然逃逸。

#### UI-06：测量也 new 字体

```
private float MeasureScaled(string text, TextStyle style)
{
    using var font = new SKFont(GetTypeface(style.Bold, style.Family), ...);
    return font.MeasureText(text);
}
```

`DrawText` 明明已经通过 `GetFont` 缓存，`MeasureScaled` 却绕过缓存。  
命中测试、布局、按钮测量都会走这里。

### 3.3 建议

**P0：**

1. `ScreenHost` 持有单个 `SkiaCanvas`，每帧只 `Rebind(canvas)`，`TextScale` 更新属性

2. `SkiaCanvas` 缓存：

   - `_textPaint`（复用，按需改 Color/Shader/MaskFilter）

   - `_shadowPaint`

   - `_blurFilter` 按 blur 值

   - `_gradientShader` 按颜色/方向（或按 Rect 键缓存）

   - `_rubyFont` 按字号缓存

3. `MeasureScaled` 走 `GetFont` 缓存

**验收：**

- 一帧内 `SKPaint` / `SKFont` 分配次数为 0（首次除外）

- `dotnet-counters` 的 Gen0 GC 在静止页面显著下降

- 静止 60 秒，GC 次数接近 0


## 4. 快照 / Runtime 分配审计

| ID | 位置 | 问题 | 频率 | 严重度 |
| - | - | - | - | - |
| RT-01 | `src/Tiisu.App/Runtime/SnapshotBuilder.cs:35-122` | 每次状态变化全量重建 `SeatView` / `TileView` / `MeldView` / 牌河 | 每事件 | P1 |
| RT-02 | `SnapshotBuilder.cs:42-58` | 每个牌/副露 `new TileView` | 每事件 | P2 |
| RT-03 | `SnapshotBuilder.cs:154-195` | 听牌提示列表、`ToArray`、胜役名数组 | 每事件 | P2 |
| RT-04 | `SnapshotBuilder.cs:181` | `settings ?? new Settings()` 每次回退 | 每事件 | P3 |
| RT-05 | `SnapshotBuilder.cs:240` | `L.T` 格式化 HUD 文案 | 每事件 | P2 |
| RT-06 | `src/Tiisu.App/Runtime/TenpaiHintCache.cs:37-47` | 命中也要 `lock` | 每事件/帧 | P3 |
| RT-07 | `src/Tiisu.App/Runtime/RoundLogWriter.cs:70` | 记录事件时 `lock` | 每事件 | P1 |
| RT-08 | `RoundLogWriter.cs:73-96` | 每事件构造 `JsonObject` / 多个 `JsonArray` | 每事件 | P1 |
| RT-09 | `RoundLogWriter.cs:178` | `File.AppendAllText` 同步写盘，但只在**每局 Flush 一次** | 每局 | P2（IO） |
| RT-10 | `src/Tiisu.App/Runtime/StatsStore.cs:69-123` | 局末 `lock` + 同步读写 | 每局 | P2 |
| RT-11 | `src/Tiisu.App/Runtime/PerfProbe.cs:89` | 日志/统计锁 | 每测量 | P3 |
| RT-12 | `src/Tiisu.App/Runtime/GameSession.cs:125` | 每条命令 `PerfProbe.Measure` | 每命令 | P3 |
| RT-13 | `MatchRuntime` 的 `BuildObservation` / 事件记录 | 每次 AI 决策构造观察数组/列表 | 每 AI 步 | P2 |
| RT-14 | `MatchRuntime` 的 `EmitState` | 每步快照 + 事件 dispatch | 每步 | P2 |


### 说明

`SnapshotBuilder` 的分配不是每帧，而是每次引擎状态变化。  
正常对局频率不高；自走、回放、快速连续操作时会放大。

`RoundLogWriter.Step` 只把事件放进内存 list，**每局结束 Flush 一次**才同步写盘；不是每步 IO。  
风险低于先前判断，暂不列为 P0；单局事件特别多时再评估异步。

**建议：**

- 日志已经是「每局一次 Flush」，暂不需要异步；只在日志量异常大时再评估

- `SnapshotBuilder` 按 revision 增量更新，或至少复用数组

- `TileView` 改成 struct/只读字段

- HUD 文案在快照里缓存，避免每帧 `L.T`


## 5. AI 分配审计

### 5.1 总表

| ID | 位置 | 问题 | 频率 | 严重度 |
| - | - | - | - | - |
| AI-01 | `src/Tiisu.Engine/Ai/Shanten.cs:55` | 每次 `Calculate` `new int[36]` | 每次调用 | **P0** |
| AI-02 | `Shanten.cs:107-228` | 标准形 DFS 全量搜索，无记忆化 | 每次调用 | P1 |
| AI-03 | `src/Tiisu.Engine/Ai/Ukeire.cs:60` | 34 种牌每种 `new List<Tile>` | 每次 Ukeire | **P0** |
| AI-04 | `Ukeire.cs:48` | `new List<UkeireEntry>` | 每次 Ukeire | P2 |
| AI-05 | `Ukeire.cs:67` | `UkeireEntry` 是 class record | 每有效进张 | P2 |
| AI-06 | `src/Tiisu.Engine/Ai/TieredAi.cs:185` | 每个候选 `new List<Tile>` | 每决策 | **P0** |
| AI-07 | `TieredAi.cs:172` | `new List<AiCandidate>` + 13 个 class record | 每决策 | P1 |
| AI-08 | `TieredAi.cs:181` | `GroupBy(...).Count(...)` LINQ | 每决策 | P2 |
| AI-09 | `TieredAi.cs:444` | `Dictionary<Tile,int>` 计数 | 每决策 | P2 |
| AI-10 | `TieredAi.cs:242` | `AiCandidate` class | 每候选 | P2 |
| AI-11 | `TieredAi.cs:384-432` | 副露/威胁输入列表、`Select(...).ToList()` | 每决策 | P2 |
| AI-12 | `src/Tiisu.Engine/Ai/MctsAi.cs:120-123` | 每个候选 `new List<Tile>` | 每次 MCTS | P1 |
| AI-13 | `MctsAi.cs:156` | 每次模拟 `new int[34]` | 每模拟 | **P0（开 MCTS 时）** |
| AI-14 | `MctsAi.cs:246` | 每次 rollout `new List<Tile>` | 每模拟 | **P0（开 MCTS 时）** |
| AI-15 | `MctsAi.cs:355` | 每次弃牌评估 `new bool[36]` | 每模拟/弃牌 | P1 |
| AI-16 | `MctsAi.cs:271-285` | 每次摸牌/弃牌重算 Shanten | 每模拟 | P1 |
| AI-17 | `src/Tiisu.Engine/Ai/ThreatModel.cs:55-203` | 每张候选牌重扫全部牌河/副露 | 每候选 | P1 |
| AI-18 | `MctsAi.cs:92-230` | 不是树搜索，是候选级 flat rollout | 每次 MCTS | 算法问题 |
| AI-19 | `MctsAi.cs:112-230` | 无对手手牌确定化、无吃碰杠分支 | 每次 MCTS | 算法问题 |
| AI-20 | `MctsAi.cs:74-82` | 任何异常都静默回退 Hard | 异常时 | P2（可观测性） |
| AI-21 | `src/Tiisu.Engine/Ai/AiCallPolicy.cs:110` | 每个候选 `new List<Tile>` / `.ToArray()` | 每次鸣牌判断 | P2 |
| AI-22 | `src/Tiisu.Engine/Ai/NeuralPolicyAi.cs` | 锁、诊断数组、每次推理分配 | 仅实验档 | P3 |


### 5.2 关键细节

#### Shanten 每次 new int\[36\]

```
var counts = new int[TileKindSlots];  // 36
```

调用次数估算（Hard 档一次弃牌决策）：

- `TieredAi`：13 个候选 × 1 次 `Shanten`

- `Ukeire`：每个候选 34 次 `Shanten`

- 合计约 `13 + 13×34 = 455` 次 `Shanten`/决策

MCTS 开启后：

- 100/300 次模拟 × 最多 12 次摸牌 × 每次摸牌/弃牌多次 `Shanten`

- 一次决策几千到上万次 `Shanten`

**这是当前 AI 最大的分配源。**

#### Ukeire 的 34 个 trial list

```
var trial = new List<Tile>(hand.Count + 1);
trial.AddRange(hand);
trial.Add(candidate);
var after = Shanten.Calculate(trial, melds);
```

可以完全避免：

- 先建 `int[36]` counts

- 直接 `counts[candidate.Index]++`

- 用 counts 重载的 `Shanten`

这样每个候选 34 次 `Shanten` 仍在，但不再有 34 个 `List<Tile>`。

#### TieredAi 每个候选建 remaining list

```
var remaining = new List<Tile>(ctx.Hand.Count - 1);
for (...) remaining.Add(...);
```

可以改成：

- 预分配一个 `Tile[]`/`Span<Tile>` 缓冲区

- 或直接用 counts + 移除/恢复

- 候选评分不需要每次生成完整列表

#### ThreatModel 重复扫描

`Danger` 对每个候选调用一次，每次 `CountVisible` 都遍历：

- 四家牌河

- 四家副露

- 自家手牌

更好的做法：

- 决策开始时预计算 `int[36] visible`

- 每个候选的 `Danger` 只做 O(1)/O(小常数) 计算

- 现物/筋/壁判断也可以基于同一可见表

#### MCTS 的真实性质

当前 `MctsAi` 不是树搜索：

- 没有节点树

- 没有 UCT

- 没有访问计数

- 没有对手手牌确定化

- rollout 不模拟吃碰杠/荣和

- 候选来自 Hard 排名前 8

它是**候选级 Monte Carlo 评估**。优化分配能让它快，但不会让它变成真正的 MCTS。


## 6. 搜索复杂度

### 6.1 Shanten

- 标准形：34 种牌的 DFS，带剪枝；最坏分支较宽

- 七对/国士：线性

- 每次调用 `new int[36]`

当前没有：

- 记忆化

- 增量向听

- 手牌哈希缓存

- 预计算搭子/面子

### 6.2 Ukeire

- 34 种牌全枚举

- 每种牌复制手牌 + `Shanten`

- 复杂度约 `O(34 × ShantenCost)`

### 6.3 TieredAi

- 手牌 13/14 张

- 每张候选：

  - 一次 `Shanten`

  - 一次 `Ukeire`（34 次 `Shanten`）

  - 一次 `ThreatModel.Danger`（扫描牌河）

- 总计约 `13 × (35 + 扫描)` 次向听/扫描

### 6.4 MCTS

- 候选 K=8

- 模拟 100/300 次

- rollout 最多 12 次摸牌

- 每次摸牌/弃牌多次 `Shanten`

- 无树、无转置、无增量

结论：

> **搜索层的第一个问题不是“搜索不够聪明”，是“每次搜索都重新分配 + 重新全量算 Shanten”。**


## 7. 并行 / 锁审计

### 7.1 当前并行度

| 子系统 | 并行 | 说明 |
| - | - | - |
| UI 绘制 | 1 线程 | Skia 绘制在 UI 线程 |
| 引擎/AI | 1 线程 | `GameSession` 单 worker |
| 音频 | 1 线程 | 独立混音，lock |
| 本地语音 | `Task.Run` | 非帧路径 |
| AI 搜索 | 0 | 没有 `Parallel` / `Task` |
| 快照 | 0 | 引擎线程同步构建 |


### 7.2 锁

| 位置 | 锁 | 频率 | 评价 |
| - | - | - | - |
| `StaticLayerCache` | `Gate` | 每帧 | 短，但可无锁读 |
| `PerfProbe` | `_gate` / `_logGate` | 每测量 | 诊断用 |
| `RoundLogWriter` | `_gate` | 每事件 | 与 IO 同锁 |
| `StatsStore` | `_gate` | 每局 | 低频 |
| `PlayerProfileStore` | `_gate` | 低频 | 文件操作在锁内 |
| `AudioMixer` | `_gate` | 每 buffer | 音频线程 |
| `NeuralPolicyAi` | `WeightLock` / `DiagnosticsLock` | 实验档 | 只在实验路径 |


没有发现明显死锁路径；风险主要在“锁内做 IO”。

### 7.3 AI 并行化的障碍

如果要把 MCTS rollout 并行：

1. `IRandomSource` 是共享的，直接并行会破坏“同 seed 同决策”

2. 需要每线程独立 RNG（按 candidate/round 派生）

3. 合并顺序必须固定，否则结果不确定

4. 200ms 预算下并行 overhead 可能吃掉收益

5. `Shanten` 目前分配多，并行会放大 GC 压力

**建议顺序：先消分配，再测并行；不要先上 `Parallel.For`。**

### 7.4 UI 并行

不建议并行 Skia 绘制：

- 单画布线程模型简单

- 静态层已经缓存

- 拆图层会增加同步和命令缓冲复杂度

优先做“少画/少分配”，不是“多线程画”。


## 8. C\# / .NET 能否做底层优化

### 8.1 能

| 能力 | 用途 |
| - | - |
| `stackalloc` + `Span<T>` | `Shanten` 的 `int[36]`、Ukeire 的 counts |
| `ArrayPool<T>` | MCTS 每模拟的 `int[34]`/`bool[36]` |
| `readonly struct` / `[InlineArray]` | `AiCandidate`、`TileView` |
| `ref` / `in` | 避免大 struct 拷贝 |
| `Unsafe` / `MemoryMarshal` | 极热点、确认安全后 |
| `Vector256<T>` / `Vector128<T>` | 显式 SIMD |
| `[MethodImpl(AggressiveInlining)]` | 小函数 |
| `NativeAOT` | 启动/体积，不是万能的峰值性能 |


### 8.2 JIT 不会自动做的

- 不会把每帧 `new SKPaint` 变成复用

- 不会把逃逸的 `new int[36]` 自动栈分配

- 不会做跨方法的对象池

- 不会重排数据布局

- 不会消除所有接口/委托间接调用

- 不会对复杂循环可靠自动 SIMD 化

具体到本仓库：

- `Shanten.Calculate` 的 `new int[36]` 是**逃逸到递归调用**的，JIT 不会消

- `SkiaCanvas.DrawText` 的 `SKPaint` 被传给 native，JIT 不会消

- `List<Tile>` trial 被传给 `Shanten`，JIT 不会消

### 8.3 所以“编译器会优化好”不成立

JIT 能优化**局部、简单、无逃逸**的代码；  
但当前热点是**对象生命周期、数据布局、算法重复**。  
这些必须靠代码设计，不是靠 JIT。


## 9. 改造优先级

### P0：低风险、高收益

| 编号 | 改动 | 验收 |
| - | - | - |
| P0-1 | `SkiaCanvas` 生命周期改为宿主复用；缓存 paint/font/shader/mask | 每帧分配接近 0；静止 60 秒 GC 次数下降 |
| P0-2 | `Shanten.Calculate` 增加 `Span<int>` scratch 重载；调用方 `stackalloc` | 每次 Shanten 0 数组分配 |
| P0-3 | `Ukeire` 用 counts 直接计算，不再建 `List<Tile>` trial | Ukeire 0 trial list |
| P0-4 | MCTS 每模拟复用 `int[34]`、rollout 复用 `List`/数组 | MCTS 分配量降一个数量级 |
| P2-6 | `RoundLogWriter` 仅在单局日志量异常大时评估异步 | 先测实际写盘耗时 |


### P1：需要一点设计

| 编号 | 改动 | 验收 |
| - | - | - |
| P1-1 | `TieredAi` 候选评分去掉 `List<Tile>` 和 LINQ | 每决策分配下降 |
| P1-2 | `ThreatModel` 预计算 `visible[36]` | Danger 从 O(牌河) 降到 O(1) |
| P1-3 | `SnapshotBuilder` 增量/池化 | 事件分配下降 |
| P1-4 | UI HUD 文案缓存，去掉每帧 `L.T` | 每帧字符串分配下降 |
| P1-5 | `AiCandidate`/`TileView` 改 struct 或数组 | GC 压力下降 |


### P2：算法/架构

| 编号 | 改动 | 说明 |
| - | - | - |
| P2-1 | MCTS 改真树（节点、UCT、复用） | 先有评测基线 |
| P2-2 | 对手手牌确定化 | 质量提升，成本高 |
| P2-3 | 搜索并行 | 先消分配，再测 200ms 预算 |
| P2-4 | 神经网络推理优化 | 当前实验档，不是主线 |
| P2-5 | 静态层/帧调度优化 | 静止页面不重绘 |


### 不建议现在做

- 全量 C++ 迁移

- 为 UI 拆多线程绘制

- 在未 profile 前手写 SIMD

- 把冷路径（设置页、许可页、局末存储）当热点


## 10. 测量方案

### 10.1 工具

- `BenchmarkDotNet`：Shanten、Ukeire、TieredAi、MCTS、SnapshotBuilder

- `dotnet-counters`：Gen0/Gen1/Gen2、分配速率、GC 暂停

- `dotnet-trace` / PerfView：`ai.turn`、`command.queue`、`event.dispatch`

- `TIISU_STATIC_LAYER=off`：对照静态层收益

### 10.2 基准用例

| 用例 | 输入 | 指标 |
| - | - | - |
| Shanten | 随机 13/14 张手牌 10k 次 | ns/op、alloc/op |
| Ukeire | 固定 13 张 + 牌河 | ns/op、alloc/op |
| TieredAi Hard | 固定上下文 | ms/decision、alloc/decision |
| MCTS 100/300 | 固定种子、固定上下文 | ms/decision、alloc/decision、胜率 |
| SnapshotBuilder | 固定引擎状态 | alloc/build |
| Skia frame | 固定窗口/固定页面 | alloc/frame、frame time、GC |


### 10.3 验收原则

- 不改变 golden/行为

- 同 seed 同决策

- 优化前后用同一组基准

- UI 分配目标：每帧 0 个 `SKPaint`/`SKFont`（首次除外）

- AI 分配目标：`Shanten`/`Ukeire` 每调用 0 个临时数组

- 不以“微基准变快”替代实际对局帧时间


## 11. 附录

### 11.1 扫描命令

```
# UI 分配
Select-String -Path src\Tiisu.App\**\*.cs -Pattern 'new SKPaint|new SKFont|new SKShader|new List<|ToArray\(|L\.T\('

# AI 分配
Select-String -Path src\Tiisu.Engine\Ai\*.cs -Pattern 'new List<|new int\[|new bool\[|ToArray\(|GroupBy'

# 并行/线程
Select-String -Path src\**\*.cs -Pattern 'Parallel\.|Task\.|ThreadPool|new Thread|lock \('
```

### 11.2 文件清单

- UI：`ScreenHost.cs`、`SkiaCanvas.cs`、`StaticLayerCache.cs`、`TableLayoutSpec.cs`、`SettlementOverlay.cs`

- Runtime：`GameSession.cs`、`SnapshotBuilder.cs`、`RoundLogWriter.cs`、`StatsStore.cs`、`PerfProbe.cs`

- AI：`Shanten.cs`、`Ukeire.cs`、`TieredAi.cs`、`MctsAi.cs`、`ThreatModel.cs`、`AiCallPolicy.cs`

- Engine：`MahjongEngine*.cs`

### 11.3 未确认项

- `SkiaCanvas` 每帧分配的实际 GC 影响（需 counters）

- `TableLayoutSpec` 的 `L.T` 是否每帧都执行（取决于页面）

- MCTS 在真实对局中的耗时分布（需 trace）

- `RoundLogWriter` 在目标机器磁盘上的实际延迟

- 神经网络档是否在生产路径启用

### 11.4 结论

1. **UI 每帧分配是当前最确定、最值得先修的问题。**

2. **AI 的 Shanten/Ukeire 重复分配是第二个大问题。**

3. **MCTS 目前是 flat rollout，不是树搜索；先优化分配，再谈算法。**

4. **并行度目前为 1，没必要先上并行。**

5. **C\# 能做数据导向优化，但 JIT 不会替你缓存对象；C++ 不是当前答案。**


## 13. 2026-12-01 第二轮：AI 分配

- `Shanten.Calculate` 改为线程内复用 `int[36]` scratch；不再每调用 `new int[36]`。先试过 stackalloc，Span 递归明显变慢，最终用 thread-static 数组。
- 新增 `Shanten.CalculateWithTile`，Ukeire 不再为 34 种候选各建一个 `List<Tile>`。
- `TieredAi` 每决策只复用一个 `Tile[]` remaining 缓冲，不再每候选建 List。
- `TieredAi` 去掉 `GroupBy` / `Dictionary` 计数，改为 36 格计数数组。
- `ThreatInput` 增加预计算 `VisibleCounts` / `RiverPresence`，TieredAi 每决策只算一次，候选 `Danger` 不再重扫牌河。
- MCTS 复用 `unseen[34]`；弃牌评估的 `bool[36]` 改 `stackalloc`。
- 全量测试：439 passed。

仍待做：MCTS rollout 的 List 池化、SnapshotBuilder、日志异步 IO、渐变/path 缓存。

By DSH
## 14. 2026-12-01 第三轮：MCTS rollout

- 新增 `Shanten.Calculate(ReadOnlySpan<Tile>)` 重载。
- MCTS `RunRollout` 的暗手缓冲改为 `stackalloc Tile[]`，不再每次模拟 `new List<Tile>`。
- `IsUselessDraw` / `DiscardRolloutTile` 改为 `Span<Tile>` + count，不再 `RemoveAt/Insert` List。
- `DiscardRolloutTile` 返回新的 count，rollout 主循环同步维护。
- 全量测试：439 passed。

仍待做：`SnapshotBuilder`、日志异步 IO、UI 渐变/path 缓存、profiler 基线。

By DSH
## 15. 2026-12-01 第四轮：SnapshotBuilder

- `SnapshotBuilder` 的座位、手牌、副露、牌河从 `List<T>` 改为定长数组。
- 每座位不再创建 4 个 List 对象；`SeatView.Hand/Melds/Discards` 直接持有数组。
- `TileView` 本来就是 readonly record struct，数组连续存放，渲染侧无需改。
- 全量测试：439 passed。

仍待做：profiler / allocation 基线、UI 渐变/path、NeonPolicy / MCTS 进一步优化。

By DSH
## 16. 2026-12-01 性能基线（PerfBench）

新增无依赖基线工具：[tools/Tiisu.PerfBench/Program.cs](<tools/Tiisu.PerfBench/Program.cs>)  
运行：`dotnet run -c Release --project tools/Tiisu.PerfBench`

对比基线：`db1a289`（7.7.7 发布版） vs 当前工作区。  
固定手牌、固定种子；Release；预热后统计 `GC.GetAllocatedBytesForCurrentThread`。

| 用例 | 基线 ms/op | 当前 ms/op | 基线 B/op | 当前 B/op |
|---|---:|---:|---:|---:|
| `Shanten.Calculate` | 0.012 | 0.012 | 205 | 37 |
| `Ukeire.Calculate` | 0.470 | 0.464 | 12,798 | 1,444 |
| `TieredAi.Decide(Hard)` | 2.962 | 2.970 | 164,422 | 27,332 |
| `MctsAi.ChooseDiscard(64 sims)` | 19.450 | 18.027 | 1,480,583 | 29,945 |

结论：

- 耗时基本持平或略降，没有用 CPU 换分配。
- Ukeire 分配降低约 **89%**。
- Hard 决策分配降低约 **83%**。
- MCTS 决策分配降低约 **98%**。
- 全量测试：439 passed。

注意：这是 **AI 引擎基线**，不含 UI 帧分配与 Skia 绘制；UI 部分应另开 counters 帧测试。

By DSH
## 17. 2026-12-01 UI 帧基线

新增命令：`--perf-ui [menu|table|...] [frames]`，复用同一个 `SkiaCanvas` 连续绘制同一屏幕。

对比基线 `db1a289`（7.7.7 发布版）vs 当前工作区：

| 屏幕 | 基线 ms/frame | 当前 ms/frame | 基线 B/frame | 当前 B/frame |
|---|---:|---:|---:|---:|
| menu | 3.145 | 2.178 | 15,840 | 12,288 |
| table | 4.285 | 4.315 | 23,833 | 17,361 |

结论：

- menu 帧时间下降约 31%，分配下降约 22%。
- table 帧时间基本持平（4.3 ms，单次 7.5 ms 是系统负载离群值），分配下降约 27%。
- 当前 table 主要成本已不在每帧 new SKPaint / SKFont；剩余是 Skia 实际绘制和动态牌面。
- 没有测 GPU/GL 路径，也没有安装版长时间帧率采样。

By DSH
## 18. 2026-12-01 渐变 shader 缓存实验

尝试把 `FillLinearGradient` / `FillPolygonGradient` 的 `SKShader` 按 rect/color 缓存，想减少 table 动态牌的 shader 创建。

结果：

- `B/frame` 基本不变（约 17.3 KB/frame）。
- 在当前系统负载下，table 帧时间反而从约 4.3 ms/frame 漂到 5.5–7 ms/frame。
- 无法证明收益，已回退，不保留这个改动。

结论：**不是所有“少分配”都值得**；如果分配不在 GC 热路径，缓存字典本身可能更贵。后续先测 table 帧分配来源，再决定是否重做。

By DSH
## 19. 2026-12-01 UI table 分配下降与基准修正

发现 `--perf-ui table` 的基准本身有噪声：`TableScreen(TileAtlas)` 的演示快照每帧调用 `TableDemoModel.Create(1)`，每帧重建整套 `SeatView`。

修正：

- 演示快照改为 `Lazy<TableViewModel>`，只建一次。
- `MeldTilePlacements` 从 LINQ + `List` 改为定长数组，并按 `SeatView` 引用缓存副露槽位。
- 与实际 `GameSession.LatestSnapshot` 的“快照不变、连续多帧”行为对齐。

当前结果：

| 屏幕 | ms/frame | B/frame |
|---|---:|---:|
| menu | 2.2 | 12,288 |
| table | 4.4 | 7,969 |

注意：table 的旧 17.3 KB/frame 含有“基准每帧重建演示快照”的假分配；7.97 KB 才是稳定快照下的真实绘制分配。生产路径本来就使用稳定快照，所以这是基准修正 + 副露槽位缓存，不是产品语义变化。

全量测试：439 passed。

By DSH
## 20. 2026-12-01 UI 收尾

- `ActionBar.Build` 的临时 `List` 改为实例复用，避免每帧新列表。
- 演示快照稳定化、副露槽位缓存、定长数组都保留。
- 当前 `--perf-ui table`：约 4.4–5.9 ms/frame，7,986 B/frame。
- 剩余分配主要是少量 HUD 格式化字符串和 Skia 内部对象；每帧 8 KB 在 60Hz 下约 0.5 MB/s，GC 压力已经很低。
- 渐变 shader 缓存实验已回退（见 §18）。

全量测试：439 passed。

By DSH
## 21. 2026-12-01 Release 启动采样

方法：Stopwatch 计时到主窗口句柄出现；每次启动后关闭进程。

| 版本 | 启动 ms | 备注 |
|---|---:|---|
| 已安装 7.7.7 | 1,228 | 旧构建 |
| 当前 Release（首次） | 1,406 | 含首次冷启动噪声 |
| 当前 Release（缓存后） | 1,072 / 1,093 | 两次连续启动 |

同时做了两处启动/构造路径优化：

- `YakuData.LoadDefault()` 改为进程级 `Lazy`，不再每次构造判役器都解析内嵌 ike.json。
- `PointsConfig.LoadDefault()` 同样改为进程级 `Lazy`。

全量测试：439 passed。

注意：这是“Release 可执行文件 + 已有数据目录”的采样，不是安装包静默安装后的验收；安装包版本仍是 7.7.7，未重新发布。

By DSH
## 22. 2026-12-01 ActionBar 缓存

- `ActionBar.Build` 增加快照签名缓存：Phase / Actions / 手牌数 / ActionLabels / 布局矩形 / 语言不变时直接复用已建按钮。
- 新增 `--perf-ui table-actions`，用带 5 个语义动作按钮的稳定 demo 快照测动作条。

当前：

| 屏幕 | ms/frame | B/frame |
|---|---:|---:|
| table | 约 4.4–5.9 | 约 8,000 |
| table-actions | 约 4.5 | 约 13,000 |

动作条现在只在动作集合/布局/语言变化时重建，不再每帧 new Button。

全量测试：439 passed。

By DSH
## 23. 2026-12-01 NeuralPolicy 基线

在 PerfBench 中加入 `NeuralPolicy.ScoreDiscards`（v4 权重可用时）：

| 用例 | ms/op | B/op |
|---|---:|---:|
| `NeuralPolicy.ScoreDiscards` | 0.043 | 3,272 |

结论：NeuralPolicy 单次推理约 43 µs、3.2 KB，不是当前瓶颈；没有继续改它的必要。

当前 AI 基线：

| 用例 | ms/op | B/op |
|---|---:|---:|
| Shanten | 0.013 | 37 |
| Ukeire | 0.502 | 1,544 |
| TieredAi Hard | 2.871 | 27,330 |
| MCTS 64 sims | 17.930 | 29,945 |
| NeuralPolicy | 0.043 | 3,272 |

全量测试：439 passed。

By DSH
## 24. 2026-12-01 实际 Release 对局采样

启动当前 Release，进入「一局」，PerfProbe 开启（config `[perf] enabled=true`），采样约 30 秒；日志：`%TEMP%\tiisu-perf.log`。

| 指标 | n | avg | p50 | p95 | max |
|---|---:|---:|---:|---:|---:|
| `ui.frame` | 1024+ | 0.36–0.48 ms | 0.18–0.24 ms | 0.37–0.53 ms | 22–35 ms（窗口/切换瞬间） |
| `ai.turn` | 35 | 6.5–12.0 ms | 3.7–4.5 ms | 26–84 ms | 84 ms |
| `snapshot.build` | 116 | 0.55 ms | 0.09 ms | 1.9 ms | 20 ms |
| `settlement.draw` | 181 | 0.38 ms | 0.21 ms | 0.39 ms | 25.7 ms |
| `event.dispatch` | 117 | 0.03 ms | 0.01 ms | 0.14 ms | 0.2 ms |

进程内存：约 **116 MB Working Set / 175 MB Private**（进入对局后）。

`command.queue` 的 p50 约 244 ms 不代表 CPU：它包住 `RunLoop`，其中包含 AI 节奏等待与整段 AI 回合推进，不是单次 UI 处理耗时。

结论：

- 实际 UI 帧耗时远低于 16.7 ms 预算（p95 < 0.6 ms）。
- AI 单回合 p95 < 90 ms，snapshot p95 < 2 ms。
- 没有发现新的持续卡顿热点。
- 本次是 Release 可执行文件采样，不是安装包静默安装验收；安装包仍为 7.7.7。

By DSH