# Sts2McpTeammate

**仅支持 Windows 版《杀戮尖塔 2》v0.115.0** · [下载 v0.5.1](https://github.com/Auexc/sts2-mcp-teammate/releases/tag/v0.5.1) · [详细安装说明](详细安装说明.md)

开一个多人房间，让 1～3 名本地 AI 队友和你一起爬塔。你也可以邀请真人好友，或通过 MCP 让 Codex、Antigravity 等客户端加入队伍，在游戏里用 F8 和它商量出牌。

本项目基于以下两个优秀的开源项目进行二次开发，扩展了本地模型 AI 队友及 SpireAdvisor 多人模式支持。

- [xueluoww/sts2-mcp-teammate](https://github.com/xueluoww/sts2-mcp-teammate) — 原生 MCP 联机队友框架
- [YuuLuo/spire-advisor](https://github.com/YuuLuo/spire-advisor) — AI 决策辅助
- [YuuLuo/spirenet](https://github.com/YuuLuo/spirenet/releases) — AI 模型权重下载

感谢原作者为本项目提供的技术基础。[SpireAdvisor 多人适配源码](https://github.com/Auexc/spire-advisor/tree/v1.9.0-coop.1)

## 复制给 Agent 一键安装

将下方整段话复制给可访问这台电脑的 Agent。默认安装本地模型模式，首次安装需要联网下载权重和推理依赖。

~~~text
请阅读 https://github.com/Auexc/sts2-mcp-teammate/blob/main/详细安装说明.md ，按文档在我的 Windows 电脑上安装本地模型模式。请检测游戏版本、下载并校验配套整合包，自动准备最新整包权重和推理环境，完成后报告验证结果和游戏内操作步骤。
~~~

<details>
<summary>使用 MCP 对话的另外两种安装方式</summary>

**仅 MCP**

~~~text
请阅读 https://github.com/Auexc/sts2-mcp-teammate/blob/main/详细安装说明.md ，按文档安装仅 MCP 模式，配置我当前使用的客户端和 sts2-coop-strategist Skill，检查安装结果。
~~~

**本地模型与 MCP 混合**

~~~text
请阅读 https://github.com/Auexc/sts2-mcp-teammate/blob/main/详细安装说明.md ，按文档安装混合模式，准备本地模型和多人版 SpireAdvisor，配置我当前使用的 MCP 客户端及配套 Skill，检查安装结果。
~~~

</details>

## 双击安装

1. 退出游戏，从 [Releases](https://github.com/Auexc/sts2-mcp-teammate/releases) 下载 `Sts2McpTeammate-v0.5.1-STS2-v0.115.0.zip`。已有创意工坊版 SpireAdvisor 时先停用并移除同名副本。
2. 完整解压，双击 `一键安装.bat`，选择本地模型、仅 MCP 或混合模式。游戏版本不匹配时，核对当前版本和支持版本，输入 `y` 可强制安装。其他版本可能无法启动或联机。
3. 本地模型和混合模式缺少权重时，安装器会列出缺少的角色并打开 [SpireNet 下载页](https://github.com/YuuLuo/spirenet/releases)。按回车自动下载，或手动放入模型后选 `2` 重新扫描。选 `3` 可先装完 Mod，稍后补齐权重。
4. 从 Steam 启动游戏，允许加载 Mod。在主菜单打开「AI 队友」，设置角色、人数和地图偏好。本地模式点击「重新扫描本地模型」确认权重，保存后创建多人房间。
5. 使用 MCP 时点击「启动 MCP 服务」，刷新客户端并对它说“加入我的杀戮尖塔 2 多人房间”。

## 你可以怎样组队

| 功能 | 游戏内体验 |
|---|---|
| 本地 AI 队友 | 默认 1 名，可选 0～3 名。模型在本机推理，无需云端模型 API。 |
| 六角色自由搭配 | 铁甲战士、静默猎手、故障机器人、储君、亡灵契约师、愚者均可选，同一角色可以重复。 |
| 多人版 SpireAdvisor | 房主查看决策建议和胜率，虚拟队友各自根据所在座位的牌组、手牌和局面决策。 |
| 真人与 AI 混排 | 在多人房间里邀请好友，给 AI 留出空位。游戏总人数上限为 4 人。 |
| MCP 对话 | 按 F8 和 MCP 队友讨论集火、格挡、选牌等策略。本地模型队友自主行动，聊天指令只发给 MCP 队友。 |
| 控制模式 | 每个座位可选本地模型、MCP 或简单规则，地图可跟随房主或独立投票。 |
| 战斗与其他房间 | 处理出牌、药水、事件、奖励、商店、篝火和宝箱。 |
| 存档续玩 | 从多人读档大厅恢复队伍，AI 加入可用的存档座位。 |

## 主菜单 AI 队友设置面板

![主菜单 AI 队友设置面板，显示六个权重已就绪、队友角色、控制模式和地图偏好](docs/images/ai-teammate-settings.jpg)

## 设置与排障

- 队友配置在 `%LOCALAPPDATA%\Sts2McpTeammate\config.json`。六个角色的 `.pt` 文件直接放在 `%LOCALAPPDATA%\SpireAdvisor\models\`。
- 本地模型需使用整合包内的 SpireAdvisor 多人版、`server` 和 `vocab`。官方单人版缺少队友推理接口。
- MCP 默认端点为 `http://127.0.0.1:15529/mcp`。按 F8 展开或收起聊天，Shift+F8 隐藏，Esc 退出输入。客户端可安装[联机策略 Skill](skill/sts2-coop-strategist/SKILL.md)。
- 退出游戏后双击 `一键卸载.bat` 恢复备份。安装、卸载、更新和排障见[详细安装说明](详细安装说明.md)。
- [反馈问题](https://github.com/Auexc/sts2-mcp-teammate/issues)时，请附上游戏和 Mod 版本、队伍构成、发生问题的房间及复现步骤。

<details>
<summary>18 个原生 MCP 工具</summary>

| 工具名 | 作用 |
| --- | --- |
| `sts2_status` | 查看当前阶段（主菜单 / 新建大厅 / 读档大厅 / 局内）、虚拟队友、兼容告警与未读聊天摘要 |
| `sts2_teammate_join` | 以虚拟本地队友身份加入当前多人房主大厅（支持自定义昵称、选角、自动准备及读档续局自动匹配槽位） |
| `sts2_teammate_lobby_action` | 在大厅中切换角色、切换准备状态或离开房间 |
| `sts2_observe` | 读取队友视角局内状态（默认精简模式 `verbose=false` 省上下文；含精确 `tactical_summary` 来袭伤害预计算、精简 `discard_pile`/`draw_pile` 摘要、`event_room.votes`、`map.can_vote_next_act`） |
| `sts2_execute_turn_batch` | 单次 MCP 往返批量执行整回合确定性操作（`play_card` / `use_potion` / `discard_potion` / `react` / `chat` / `end_turn`），支持 `choice_combat_card_ids` 已知牌堆内联预选、目标提前阵亡防空放及动态弹窗捕捉 |
| `sts2_play_card` | 让队友打出指定单张手牌（内置存活目标与在手牌校验） |
| `sts2_end_turn` | 让队友结束回合（或取消结束回合） |
| `sts2_use_potion` | 使用或丢弃指定槽位药水 |
| `sts2_map_vote` | 投票地图路线节点 `(col, row)` 或投票进入下一幕（`next_act: true`） |
| `sts2_room_action` | 非战斗房间操作：`claim_rewards`（1 轮一键领完金币/药水并自动选牌/跳过）、`reward_select`、`reward_skip`、`event_option`、`rest_option`、`rest_skip`、`shop_buy`、`treasure_pick` |
| `sts2_answer_choice` | 响应异步 `PlayerChoice` 选牌弹窗（兼容单数 `index`/`combat_card_id`/`canonical_card_id` 与复数数组，自动兜底 `DeckCard` 与 `Index` 映射） |
| `sts2_react` | 发送游戏内联机表情（`ThumbUp` / `Heart` / `Skull` / `Exclamation` 等） |
| `sts2_wait_for_change` | 长轮询（最长 300s）等待可行动的游戏状态更新或玩家游戏内悬浮窗消息，自动过滤鼠标悬停噪音与过渡帧 |
| `sts2_chat_send` | 向游戏内悬浮聊天窗发送实时回复（支持标签与 `auto_expand`） |
| `sts2_chat_read` | 读取游戏内悬浮窗消息并回写 `✓ 已读` 回执 |
| `sts2_claim_session` | 声明当前对话为主控会话，防止多窗口串台 |
| `sts2_inspect_mods` | 自省当前加载的全部第三方 Mod 清单与动态扩展工具 |
| `sts2_local_model` | 查看本地模型服务、重新扫描权重或切换单个队友控制模式 |

</details>

## 从源码构建

准备 Windows、.NET 9 或更高版本 SDK、游戏 v0.115.0 及两个仓库。队友项目使用本机游戏程序集。整合包构建时会在本地生成供顾问编译使用的引用。

~~~powershell
git clone --branch v0.5.1 https://github.com/Auexc/sts2-mcp-teammate.git
git clone --branch v1.9.0-coop.1 https://github.com/Auexc/spire-advisor.git
Set-Location .\sts2-mcp-teammate
.\package.ps1 -GameDir '你的游戏根目录' -AdvisorRoot ..\spire-advisor
~~~

仅编译队友 Mod 可执行 `.\build.ps1 -GameDir '你的游戏根目录'`。完整发行包及 SHA-256 校验文件输出到 `release`。

## 许可证

本项目沿用 [MIT](LICENSE) 许可证。整合包附带原项目和 [SpireAdvisor](https://github.com/YuuLuo/spire-advisor/blob/v1.9.0/LICENSE) 的版权及许可声明。

<details>
<summary>版本记录</summary>

## 更新日志（近期）

- **`v0.5.1`** 适配游戏 v0.115.0 和 SpireAdvisor v1.9.0 多人版。队友连接会跟随托管服务切换端口，检查多人推理能力，并使用当前游戏版本初始化观测帧。
- **`v0.5.0`**：加入 SpireAdvisor 本地模型队友桥接。支持按座位编码多人观测、调用本地 TCP 推理服务并映射战斗、地图、事件、奖励、商店和宝箱动作。加入本地服务生命周期管理、角色权重扫描、MCP 断开后的本地模式保持和简单规则切换。
- **`v0.4.7`**：修复多人篝火转场黑屏。队友会等当前选择和奖励结算完再投票。微型帐篷还有可用选项时，可继续使用，或用 `rest_skip` 明确离开。
- **`v0.4.6`**：
  - 共享事件（`event_room`）新增 `votes` 实时暴露队友投票状态并挂钩即时唤醒（含宝箱投票唤醒）；
  - 新增 `SafeEventLoc` 非侵入式注入 `EventModel.DynamicVars`，彻底修复事件动态数值导出与本地化格式化报错；
  - `sts2_answer_choice` 同时兼容单数 `index`/`combat_card_id`/`canonical_card_id` 与复数数组，并拦截漏传参数防止误选 0 号位。
- **`v0.4.5`**：
  - 修复目标阵亡从 `CombatState.Creatures` 移除后仍出牌空放的问题，新增手牌存活校验；
  - 新增唯一路线自动预选（`AutoVoteSinglePath`）与 Boss 跨幕自动跟投 + `map.can_vote_next_act` 提示；
  - 修复商店删牌 `DeckCard` 类型错配与奖励集已关闭时重复跳过报错。
- **`v0.4.4`**：
  - `sts2_room_action` 新增 `claim_rewards` 一步领奖选牌（战后耗时从 3 轮压至 1 轮）；
  - `sts2_execute_turn_batch` 支持 `choice_combat_card_ids` 已知牌堆内联预选与动态选牌弹窗捕捉；
  - 紧凑快照新增精简 `discard_pile`/`draw_pile` 摘要。

</details>
