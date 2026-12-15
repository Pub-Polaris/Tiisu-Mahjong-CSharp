# AGENTS.md — Tiisu Mahjong

本文件是本项目的硬规则。优先级高于默认的“跑通编译/测试就算完成”。

## 1. 最高优先级：人真的能点到

**完成 = 已安装的 exe 里，用户用鼠标能从可见入口走到结果页/结果动作。**

以下都不算完成：

- 只有 `dotnet test` 绿，没有实际点击路径
- 只有 DevTools / 渲染图 / 控制台命令能出结果
- 只有快捷键能触发，鼠标没有入口
- 屏幕类写好了，但 `ScreenHost` 没接到 `OnMenuAction`
- 构造函数把回调传成 `null`
- 页面只显示启动时缓存的数据，打完一局再打开仍是旧数据
- 语言设置改了，当前界面没有立即换语言
- 只建了 Screen/按钮而没有 `OnClick` 命中区域

出现以上任一情况，必须明确标记“未完成”，不能报“已实现”。

## 2. 每个 UI 功能必须检查的四层

1. **入口**：菜单按钮、牌桌按钮、页内返回/翻页按钮、暂停菜单按钮
2. **路由**：`ScreenHost.OnMenuAction` 或对应回调有 case / 有实例
3. **数据**：进入页面时重新读取（战绩、成就、回放、日志、设置），不能只读构造时快照
4. **反馈**：点击后进入正确页面；再次点击/返回后状态正确

特别检查：

- `StatsScreen.Reload()` 在菜单进入时调用
- `AchievementsScreen.Reload()` 在进入时调用
- `ReplayScreen.Reload()` 在菜单进入时调用
- `TableScreen` 的 `openSettings`/`backToMenu` 回调确实非 null
- `Settings.CopyFrom` 与 `Clone` 必须带上全部字段，尤其是 Language / UiTextScale / VoiceEnabled
- 牌桌规则：吃/碰后是「无摸牌出牌回合」，不得出现和牌/杠/流局动作，必须打出一张；明杠/暗杠/加杠都有岭上补摸，仍可摸牌和牌
- 语言切换必须：重载 `UiText` 翻译、重载战绩/成就/回放、清除许可全文缓存、`ApplySettings` 刷新快照，并实际切一次看当前屏
- 语言切换走 `UiText.LanguageChanged` 并触发界面重绘
- 主线 AI 只有 7Neuu + 角色表现；四档/MCTS/追役入口不得重新出现

## 3. 按键不是入口

用户要求的鼠标可达操作，不能只靠快捷键实现。

- 牌桌动作必须在 ActionBar 有按钮
- 暂停、设置、主菜单必须有可点击按钮
- 翻页、返回、下一局必须有可见按钮
- 若暂时保留键盘快捷键，它只能是辅助，不能是唯一入口

## 4. 验收顺序

1. 读代码，确认入口、路由、回调、数据刷新都存在
2. `dotnet test Tiisu.slnx` 全绿
3. `installer/build_installer.ps1 -CopyToDesktop`
4. 静默安装到 `%LOCALAPPDATA%\Programs\TiisuMahjong`
5. 启动**刚安装的** exe（不是 Debug 进程）
6. 用鼠标完成完整路径：菜单 → 页面 → 数据 → 返回
7. 截图并实际看图，不要只看命令成功
8. 在最终回复列出路径、结果、截图证据

## 5. 本地化验收

- 中/英/日切换后当前页面立即生效
- 语言只影响显示，不破坏对局状态
- 汉字圈写「七子」，拉丁语言写 `Tiisu`
- 马牌相关术语用「卯」；马赏指示牌读「卯先（うさき）」
- 振假名 `{汉字|假名}` 必须实际出图确认，不能只检查 JSON
- `check-font` 缺字必须为 0；`check-i18n` 无缺失

## 6. 发布

- 发布前必须完成上述“人可调用”验收
- 未经用户明确确认，不把未验证的构建标成正式发布
- Release notes 只写已验证内容

## 7. 实验性代码与工程位置

- 对于未来类似的待加入代码/实验性 feature/规则边界测试（例如 `honor-limited`），**执行前必须先向用户确认**；未经确认不得修改、清理、重构、合并或把它的 diff 混入主线清理。
- 这类代码视为独立的规则边界/引擎性测试 feature；审计、减法路线图和主线更新不得改动它的实现。
- 本会话的工作区标签可能在 `C:\Users\rksk1\Documents\deepseek-harness\default-workspace`，但实际工程永远位于 `E:\工程文件\TiisuMahjong\NET`；这个路径关系未来不做修改。
