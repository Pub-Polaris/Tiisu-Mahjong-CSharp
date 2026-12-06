# 角色化 AI（Persona AI）

当前分支实现，未进入 8.2.1 正式发布。

## 角色

首版 8 个角色：

| id | 名字 | 原型 |
|---|---|---|
| `yan` | 砚 | 稳守 |
| `sun` | 隼 | 激进 |
| `xian` | 弦 | 门清/追役 |
| `deng` | 灯 | 观察/慢热 |
| `shuang` | 霜 | 防守 |
| `ye` | 野 | 波动 |
| `yue` | 月 | 均衡 |
| `ling` | 铃 | 副露/速攻 |

- 每个 AI 座位按 `MatchSeed` 稳定分配角色，人类座位不分配。
- 角色种子独立于 MatchSeed，每场重抽；同一场多局内保持稳定。
- AI 的显示名来自角色名。
- 牌桌 HUD / AI 小标显示角色名、原型、节奏；压力高时显示 `!`。

## 角色特质

`AiPersona`：

- 攻 / 守 / 副露 / 打点 / 追役：0..2，1 为中性
- 节奏 `Tempo`
- 波动 `Volatility`
- 基础反应、抖动、压力敏感度

特质当前接入：

- Normal/Hard 弃牌评分
- 7Neuu 普通弃牌的有界攻守重排（中性不改变原 argmax）
- 报听期望/危险阈值
- 副露极端倾向
- 追役路径原有风格

## 节奏与压力

- `AiPacing`：120–1800ms 逻辑时间，同 seed 可复现；牌桌只显示快/正常/慢。
- `TablePressure`：由公开反应、副露、和牌驱动；每座位独立，按手重置。
- 人类思考时间也记录为公开 `reaction`，并更新压力；覆盖出牌、过牌、副露、杠、自摸、荣和。
- AI 的副露/报听/荣和窗口也会记录 reaction 并更新压力。
- 压力只来自公开信息，不读隐藏手牌或牌山。

## 设置

`settings.json` 新增：

```json
{
  "aiPersonaMode": true,
  "aiPersonaStyle": false,
  "aiPersonaRotate": true,
  "aiSeatPersonas": ["", "", "", ""],
  "aiReactionScale": 1.0
}
```

- `aiPersonaMode`：角色名、节奏、压力显示，默认开。
- `aiPersonaStyle`：角色特质是否改变决策，默认关，保持纯 7Neuu 强度。
- `aiPersonaRotate`：每场是否重抽角色，默认开；关闭后同一会话固定阵容。
- `aiSeatPersonas` 空字符串 = 按 seed 自动分配。
- 旧 `aiStyle` 仍保留兼容；设置页不再展示 5 条全局滑条。
- 设置页 AI 页签提供角色化开关、反应倍率、南/西/北角色选择，以及可左右翻看的角色预览。

## 事件

新增公开事件：

- `pass`：AI 副露/报听窗口、人类过牌窗口
- `reaction`：`thinkMs` / pace

`--export-runtime-events` 导出全 AI 对局，包含角色名、pass、reaction。

## 训练实验

- `--export-selfplay --persona-style`：带角色标签的自走样本
- `--export-selfplay --persona-neural-style`：用 7Neuu 教师生成角色风格样本
- 1000 局 / 46,668 样本（Hard 风格数据）
- 8 个 `339→128→34` 角色策略头
- 1000 局 A/B：`persona-policy` 明显更差（avgRank 3.193 vs 2.398），未接入默认
- `persona-neural`（7Neuu + 有界风格）5000 局 avgRank 差 `-0.0008`，CI 跨 0，按中性处理
- 将风格系数提到 `0.55` 后 1000 局 A/B：avgRank 差 `+0.0040`，CI `-0.0240 ~ +0.0310`，仍按中性处理
- 修正 A/B baseline 为纯 7Neuu 后 1000 局：avgRank 差 `+0.0090`，CI 跨 0；和牌率 `-1.07pp`，放铳率 `-0.51pp`，全部按中性/观察处理
- 7Neuu 教师数据训练的 500 局版本验证集 top1 约 0.22–0.27，仍未达可用强度

## 默认策略

- 默认仍是 7Neuu v4；角色策略头只作实验 A/B。
- 未达到替换门槛前不改变默认强度。

## 已知限制

- 角色特质的 `Meld` 只在极端值生效。
- 7Neuu 角色风格只做有界重排，不是完整人格策略。
- 小数据策略头未达到可用强度。
- 最终去滑条版截图已用安装版 `PrintWindow` 验证，但本机安装的是测试构建，不是正式 8.2.1。

By DSH
