# 字体与 GB18030-2022

日期：2026-12-05

## 当前内置字体

| 字体 | 文件 | 许可 | cmap 字符 | 汉字 |
|---|---|---|---:|---:|
| 文渊圆体 WenYuan Rounded SC VF | `Assets/fonts/WenYuanRoundedSCVF.ttf` | SIL OFL 1.1 | 33,033 | 30,645 |
| 霞鹜新晰黑＋ LXGW Neo XiHei Plus | `Assets/fonts/LXGWNeoXiHeiPlus.ttf` | IPA Font License 1.0 | 33,520 | 29,083 |

两款字体均完整覆盖：

- CJK Unified Ideographs（URO）：20,992 / 20,992
- CJK Extension A：6,592 / 6,592

URO + Ext-A 合计 27,584 个汉字，对应 GB18030-2022 实现级别 1 的汉字主体。

## 实现级别 2 说明

GB18030-2022 实现级别 2 在级别 1 基础上增加 196 个编码汉字。已抽查公开回归样本中的扩展区字符：

- U+2B4E7
- U+2CD02
- U+29F7E
- U+2B127
- U+2B806

两款字体均包含这些字符，并已写入 `FontCoverageTests`。

但这不是 CESI 符合性认证：要宣称“完整级别 2 合规”，仍需用 CESI 官方测试样本逐字跑完 196 个字符。当前文档只能证明字体覆盖了 URO、Ext-A 和已抽查的级别 2 样本。

## 选择与加载

- 默认：文渊圆体（完整字体）
- 可选：霞鹜新晰黑＋
- 设置 → 基础 → 界面字体
- 字体切换即时生效；不需要重启
- 字体文件缺失或加载失败时回退系统字体

## 许可

- 文渊圆体：SIL OFL 1.1，许可证随包
- 霞鹜新晰黑＋：IPA Font License 1.0，许可证随包
- 未修改字形；未把字体文件用于字体再分发之外的用途
- 游戏内「开源信息」可查看两份许可证全文
