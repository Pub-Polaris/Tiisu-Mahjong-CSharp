# 安全政策

## 支持范围

- 只支持官方仓库当前发布版本及最近一个版本。
- 派生版本的安全问题由派生版本作者负责。
- 旧版本不承诺安全修复。

## 报告方式

不要在公开 issue 中提交可利用细节、密钥、个人信息或完整攻击链。

优先通过 GitHub Security Advisory 私密报告；如果不可用，联系仓库所有者并只提供最小必要信息。

## 响应

- 确认收到后评估影响。
- 修复前不公开细节。
- 修复后按需要发布说明；不承诺固定 SLA。

## 不属于安全问题

- 派生版本改动导致的问题
- 用户自行修改代码/资源导致的问题
- 第三方依赖的上游漏洞（会转告，但不承诺修复时间）

## 其他……

- 在您进行仓库分支（Fork）或（与）提交时，请保留 [LICENSE-MITNC-CN](LICENSE-MITNC-CN) 与 [LICENSE-MITNC](LICENSE-MITNC) 原文。

## 对于`MITNC-1.1`的附加提醒……

[MITNC-1.1](https://github.com/the-shop/mitnc) 不是标准的 **OSI** 开源规范。在本项目中，主许可证仍为 **Apache-2.0**；

尽管如此，`MITNC-1.1` 作为附加的排除性声明/补充条件存在，亦依然用于表达对其中所列 **“指定实体”** 的 **排除意图**。它不构成对 Apache-2.0 的修改，也不改变任何第三方依赖按其原始许可证生效的事实。

对于未落入该排除范围的实体，本项目仍按 **Apache-2.0** 的授权条款提供。

同时，本项目自 [r8.1.0](https://github.com/Pub-Polaris/Tiisu-Mahjong-CSharp/releases/tag/r8.1.0-261204-f12a341) 之前的 `MIT` 协议下的 Release 与 Source code 的  `MIT`协议依然有效；您基于上述版本（及之前版本）进行分支时，依然允许使用 [MITNC-1.0](https://github.com/the-shop/mitnc) 作为附属 License。
