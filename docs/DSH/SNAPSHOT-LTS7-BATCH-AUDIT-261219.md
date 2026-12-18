# SNAPSHOT-LTS-7 首轮批量自走扫描

日期：2026-12-19
基线提交：`2089433` + 本轮 `snapshot-lifetime` 计数器（见该提交后 git log）
环境：.NET SDK 10.0.402（user-local）

## 命令

```powershell
dotnet tools/Tiisu.DevTools/bin/Release/net10.0-windows10.0.19041/Tiisu.DevTools.dll `
  --audit-games 100 4 1 --jobs 4 --ui
```

## 输出

```text
  并行 4 路（CPU 20 线程）
audit-games: count=100 mode=4 start=1 jobs=4
  完成 100/100（异常 0）· 总小局 409（和牌 257 / 流局 154）
  结算自检问题: 0
  UI/提示自检问题: 0
snapshot-lifetime: ledgerMismatch=0 ghostPenalty=0 epochMismatch=0 cacheReuseMismatch=0
```

退出码：0。

## 覆盖范围

- 100 场半庄自走（四家 AI，seed 1..100），共 409 小局：和牌 257、流局 154。
- `--ui`：`UiInvariantAuditor` 对每个状态快照逐项对照引擎，检查自摸/荣和按钮、和牌提示、听牌提示与规则判定。
- 结算自检：`MatchRuntime.AuditIssueCount` 为 0，未出现账实不一致。
- 新增独立计数器（归零才算通过）：
  - `ledgerMismatch`：结算 `PenaltyAudit` 非空（罚项账本与分数变化不一致）；
  - `ghostPenalty`：特殊流局仍带罚项/转账，或转账非空但分数与局前相同；
  - `epochMismatch`：快照或结算的 `RoundEpoch` 与当时引擎纪元不一致；
  - `cacheReuseMismatch`：UI 审计器把快照中的听牌提示与当场绕过缓存重算的结果逐项对照，不一致即计数。
- 罚项诊断日志已补齐：`hand / phase / kind / reason / scoresBefore / scores / transfers`，异常时可直接从 `tiisu-error.log` 还原现场。

## 限制

- 本次是命令行批量自走，不是安装版真实对局验收。

By DSH
