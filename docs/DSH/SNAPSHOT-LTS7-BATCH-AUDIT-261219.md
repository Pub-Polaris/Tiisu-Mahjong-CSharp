# SNAPSHOT-LTS-7 首轮批量自走扫描

日期：2026-12-19
基线提交：`2089433`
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
```

退出码：0。

## 覆盖范围

- 100 场半庄自走（四家 AI，seed 1..100），共 409 小局：和牌 257、流局 154。
- `--ui`：`UiInvariantAuditor` 对每个状态快照逐项对照引擎，检查自摸/荣和按钮、和牌提示、听牌提示与规则判定。
- 结算自检：`MatchRuntime.AuditIssueCount` 为 0，未出现账实不一致。

## 限制（因此 SNAP-LTS-7 仍为部分完成）

- 现有 `--audit-games` 没有单独统计「幽灵罚项」「跨局缓存误复用」「快照纪元不匹配」的计数器。
- `tiisu-error.log` 的零分账诊断目前记录局号、结果类型和转账数，未带阶段与前后分数全量明细。
- 本次是命令行批量自走，不是安装版真实对局验收。

By DSH
