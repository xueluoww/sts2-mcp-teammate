# Sts2McpTeammate — 《杀戮尖塔 2》原生内置 MCP AI 联机队友 Mod

![Version](https://img.shields.io/badge/version-v0.4.6-blue)
![Game](https://img.shields.io/badge/Slay%20the%20Spire%202-v0.114.0-orange)
![Protocol](https://img.shields.io/badge/MCP-Streamable%20HTTP%202025--03--26-brightgreen)
![Zero Proxy](https://img.shields.io/badge/Architecture-Zero%20Proxy%20%7C%20In--Process-purple)
![License](https://img.shields.io/badge/license-MIT-lightgrey)

一个直接运行在《杀戮尖塔 2》（Godot 4 + `.NET 9`）进程内部的 **原生 MCP（Streamable HTTP `2025-03-26`）本地 AI 队友 Mod**。

**零外部代理 · 零反代进程 · 零双开游戏**：你的 AI（如 Google Antigravity 或任意支持 MCP Streamable HTTP 的客户端）直接连接 `http://127.0.0.1:15529/mcp`，以**单进程内存虚拟玩家（`VirtualPeerNetHost`）**的身份加入你的多人联机房间，和你（以及你的 Steam 真人好友）一起组队爬塔，并可通过**游戏内实时悬浮聊天窗**全程无缝交流，打牌无需切出游戏！

---

## 实机效果一览

| 联机大厅 & 游戏内悬浮窗实时对话 | 局内地图投票 & 实时动作日志 |
| :---: | :---: |
| ![联机大厅与悬浮窗](docs/images/lobby-chat.jpg) | ![地图投票与悬浮窗](docs/images/map-vote.jpg) |

| Act 2 Boss 战协作实况（含右上角悬浮胶囊） | 战后奖励 & 悬浮窗战术播报 |
| :---: | :---: |
| ![Act 2 Boss 战实况](docs/images/boss-coop-battle.jpg) | ![战后奖励与悬浮窗](docs/images/boss-loot-chat.jpg) |

| AI 队友遗物与构筑面板（23 件遗物 + 41 张卡） | 悬浮聊天窗近景 & 快捷战术指令 |
| :---: | :---: |
| ![AI 队友遗物与牌组](docs/images/teammate-deck.jpg) | ![悬浮聊天窗近景](docs/images/chat-overlay-detail.png) |

| 人类与 AI 同框挑战 Boss 节点 | 跨幕战报总结 & 上下文管理 |
| :---: | :---: |
| ![Boss 节点同框](docs/images/boss-map-node.jpg) | ![跨幕战报总结](docs/images/act-summary.jpg) |

---

## 核心特性

- **原生内置 MCP Streamable HTTP（零反代）**：直接由游戏进程内 `HttpListener` 暴露 `http://127.0.0.1:15529/mcp`（健康检查 `GET /health`），无需任何 Python/Node 代理进程或 stdio 桥接。
- **游戏内启动菜单 + 实时悬浮聊天窗**：
  - 主菜单注入原生风格入口 **「AI 队友 (Antigravity)」**，默认待机不抢占端口，支持**启动并一键创建多人房**、改端口/昵称、复制配置。
  - 全局 `CanvasLayer` 可拖拽悬浮胶囊 / 聊天窗，支持 `F8` 一键展开收起、`Shift+F8` 隐藏、`Esc` 退出输入；输入框自动接入 `NHotkeyManager` 屏蔽层，打字绝不误触出牌或结束回合快捷键。
  - 内置 5 个战术快捷短语按钮与 `✓ 已读` 回执，发消息毫秒级唤醒 AI。
- **单进程虚拟联机 & 支持 2~3 真人 + 1 AI 混排**：
  - 通过 Harmony 装饰 `NetHostGameService._netHost`（同时兼容 `SteamHost` 与 `ENetHost`），100% 复用官方联机同步器与校验和系统，支持**新建联机与读档续玩（`LoadRunLobby`）**。
  - 清单声明 `affects_gameplay: false`，**你当房主即可，Steam 真人好友无需安装本 Mod**，也能直接通过大厅「邀请」进房一起三排/四排。
- **低延迟与省上下文深度优化（`v0.4.6`）**：
  - **整回合单次批处理**（`sts2_execute_turn_batch`）：一次 MCP 往返顺序执行药水、出牌、表情、聊天和结束回合，并支持已知牌堆选牌内联预填（如「武装」升级、「头槌」弃牌堆置顶）、目标提前阵亡自动防空放（`target_dead`）。
  - **战后一键领奖**（`sts2_room_action(kind="claim_rewards")`）：1 轮直接领完金币/空位药水并自动完成三选一拿牌或跳过。
  - **唯一路线与跨幕自动跟投**：当下一层只有一条路（或 Boss 战后房主已点进入下一幕且奖励已领完）时自动预选，省掉无意义等待轮次（商店房绝不自动离房）。
  - **共享事件实时同步与动态变量完整导出**：支持共享事件投票（`event_room.votes`）秒级唤醒与 `DynamicVars` 精确文本格式化，彻底告别切出游戏沟通。
  - **第三方 Mod 泛化自省**：动态读取任意第三方 Mod 新增卡牌/遗物/药水/Buff 文本与关键字，支持与数十个创意工坊 Mod 共存。

---

## 快速安装指南

### 方式一：一键自动安装（推荐，最快 30 秒）

1. 前往本仓库右侧 [**Releases**](https://github.com/xueluoww/sts2-mcp-teammate/releases/latest) 页面，下载最新版压缩包（如 `Sts2McpTeammate-v0.4.6.zip`）。
2. 解压到任意文件夹，**双击运行 `一键安装.bat`**。
3. 脚本会自动完成以下 3 件事（**不改动任何原版游戏文件，且自动备份原配置文件**）：
   - 自动检测 Steam《杀戮尖塔 2》安装路径，复制 Mod 到 `<游戏目录>\mods\Sts2McpTeammate\`；
   - 安装配套多人协作策略 Skill 到 `%USERPROFILE%\.gemini\config\skills\sts2-coop-strategist\`；
   - 自动备份并合并写入 Antigravity 的 `mcp_config.json`（直连 `http://127.0.0.1:15529/mcp`）。
4. **重启或刷新 Antigravity**（点击对话面板的刷新 MCP / 重开一个新对话），使 `sts2_*` 工具生效。

> 如需完全无痕卸载，直接双击压缩包内的 **`一键卸载.bat`** 即可清理 Mod、Skill 并还原配置。

### 方式二：手动安装 / 接入其他 MCP 客户端

1. **安装 Mod**：将发布包内的 `mods\Sts2McpTeammate\` 整个文件夹复制到：
   ```text
   <Slay the Spire 2 安装目录>\mods\Sts2McpTeammate\
   ```
   确认目录内包含 `Sts2McpTeammate.dll` 与 `Sts2McpTeammate.json`。
2. **（可选，强烈推荐）安装策略 Skill**：将 `skill\sts2-coop-strategist\` 复制到：
   ```text
   %USERPROFILE%\.gemini\config\skills\sts2-coop-strategist\
   ```
   > 配套 Skill 内含战斗伤害/格挡核算流水线、批量出牌与战后一键领奖规范、多人礼仪和 `/compact` 节奏，能让 AI 队友的打牌水平和速度大幅提升。
3. **配置 MCP 客户端直连**：在 Antigravity 的 `~/.gemini/antigravity/mcp_config.json`（或任意支持 Streamable HTTP MCP 的客户端配置）中加入：
   ```json
   {
     "mcpServers": {
       "sts2-teammate": {
         "url": "http://127.0.0.1:15529/mcp"
       }
     }
   }
   ```

### 方式三：从源码自行编译与打包

环境要求：Windows + Visual Studio 2022（含 Roslyn `csc.exe`）+ 已安装的《杀戮尖塔 2》（`.NET 9` 引用直接从游戏自带的 `data_sts2_windows_x86_64\` 读取）。

```powershell
# 1. 仅编译（输出到 dist\Sts2McpTeammate\）
.\build.ps1 -GameDir "D:\steam\steamapps\common\Slay the Spire 2"

# 2. 编译并直接安装到游戏 mods 目录
.\build.ps1 -GameDir "D:\steam\steamapps\common\Slay the Spire 2" -Install

# 3. 编译并生成完整发布目录与 ZIP 安装包（输出到 release\）
.\package.ps1 -GameDir "D:\steam\steamapps\common\Slay the Spire 2"
```

---

## 保姆级开玩流程

1. **启动游戏并加载 Mod**：打开 Steam 启动《杀戮尖塔 2》，首次加载 Mod 时按游戏提示允许加载自定义 Mod。
2. **开启内置 MCP 服务并建房**：
   - 在游戏主菜单点击新增的 **「AI 队友 (Antigravity)」** 按钮；
   - 点击 **「启动并一键创建多人房」**（自动启动本地 `15529` 端口、呼出悬浮聊天窗并直接进入多人主机大厅）；
   - 如果要和真人好友一起三排/四排，直接在大厅点 **「邀请」** 拉好友进房即可（好友无需装本 Mod）。
   - 如果要接续上次的多人存档，点击「仅启动 MCP 服务」，再从游戏正常入口点 **多人游戏 → 继续联机存档** 即可。
3. **唤醒 AI 队友入队**：
   - 在 Antigravity 中新开一个专用对话，发送一句：
     > **“进入杀戮尖塔 2 队友模式，选铁甲战士进房跟我一起打，开局后全程在游戏内悬浮窗沟通”**
   - 几秒后 AI 会自动加入大厅、选好角色、点准备，并在游戏内悬浮聊天窗里向你打招呼。
4. **全程不切屏协作爬塔**：
   - 房主点「开始游戏」发车，之后**全程留在游戏画面里即可**；
   - 按 **`F8`** 随时展开/收起悬浮聊天窗，直接打字或点快捷短语（如`这回合怎么打?`、`先别结束回合`、`帮我挡一下`）指挥队友；
   - **长局防降智小贴士**：每打完一幕进入 Act 2 / Act 3 的间隙，可以在 Antigravity 对话里发一次 `/compact` 压缩历史上下文，再继续爬下一幕，决策质量会一直保持巅峰。

---

## 快捷键与配置文件

### 局内快捷键

| 快捷键 | 作用 |
| --- | --- |
| `F8` | 展开 / 最小化（胶囊态）游戏内悬浮聊天窗 |
| `Shift + F8` | 完全隐藏 / 重新显示悬浮聊天窗 |
| `Enter` | 在输入框聚焦时发送消息（自动屏蔽游戏热键） |
| `Esc` | 退出聊天输入框焦点，恢复游戏操作 |

### 配置文件（`%LOCALAPPDATA%\Sts2McpTeammate\config.json`）

也可直接在游戏主菜单「AI 队友」面板或悬浮窗右上角「设置」中可视化修改：

```json
{
  "Port": 15529,
  "BindHost": "127.0.0.1",
  "DefaultTeammateName": "Antigravity",
  "AutoAcceptLobbySync": true,
  "AutoStartServer": false,
  "ShowOverlayOnStart": true,
  "ShowActionLogsInChat": true,
  "AutoVoteSinglePath": true
}
```

| 配置项 | 默认值 | 说明 |
| --- | --- | --- |
| `Port` / `BindHost` | `15529` / `127.0.0.1` | 原生 MCP HTTP 监听地址 |
| `DefaultTeammateName` | `"Antigravity"` | 虚拟队友在游戏内显示的昵称 |
| `AutoStartServer` | `false` | 是否在进入游戏主菜单时自动启动 MCP 端口（默认待机） |
| `ShowOverlayOnStart` | `true` | 启动服务后是否自动显示右上角悬浮胶囊 |
| `ShowActionLogsInChat` | `true` | 是否在悬浮窗内实时打印 AI 的出牌、用药水、投票等动作日志 |
| `AutoVoteSinglePath` | `true` | 下一层只有唯一路线、或 Boss 战后房主已点跨幕且奖励领完时自动预选跟投 |

---

## 常见问题与排障

- **Q：AI 说连接 `127.0.0.1:15529` 被拒绝？**
  - Mod 默认待机不自启端口。请先在游戏主菜单点击 **「AI 队友 (Antigravity)」→「启动 MCP 服务」**，或在设置中勾选开机自启。
- **Q：Antigravity 里看不到 `sts2_*` 工具？**
  - 检查 `%USERPROFILE%\.gemini\antigravity\mcp_config.json` 中是否已有 `"sts2-teammate": { "url": "http://127.0.0.1:15529/mcp" }`，然后点击客户端的刷新 MCP 配置或重开一次对话。
- **Q：开局卡在涅奥房间离不开？**
  - 请检查是否安装了 **`MpLib`**（如 `MpLib v0.0.5`）。实测 `MpLib` 会跳过非本机虚拟队友的涅奥回放导致离房死锁，在游戏模组管理中暂时禁用 `MpLib` 即可（本 Mod 也会在启动时自动给出兼容提示）。
- **Q：开了多个 Antigravity 对话导致抢控制权怎么办？**
  - 本 Mod 内置**主控会话锁**，同一时间只有一个对话控制队友。若需切换当前对话接管，让该对话调用 `sts2_claim_session` 即可。

---

## 暴露的 17 个原生 MCP 工具一览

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

---

## 目录结构

```text
Sts2McpTeammate/
├── src/
│   ├── ModEntry.cs               # Mod 入口、配置持久化、按需启停
│   ├── McpHttpServer.cs          # 原生 MCP Streamable HTTP 服务端与主控会话锁
│   ├── McpToolRegistry.cs        # 17 个原生 MCP 工具、批处理与一键领奖引擎
│   ├── McpExtensionRegistry.cs   # 第三方桥接 Mod 运行时动态扩展口
│   ├── MainThreadDispatcher.cs   # HTTP 线程 -> Godot 主线程安全派发器
│   ├── VirtualPeerNetHost.cs     # NetHost 装饰器（单进程内存虚拟 Peer）
│   ├── VirtualTeammateManager.cs # 虚拟队友动作注入、协议应答与自动跟投
│   ├── PlayerChoiceTracker.cs    # 异步 PlayerChoice 候选采集与暂停动作追踪
│   ├── StateObserver.cs          # 引擎级战斗伤害预计算、精简快照与 Mod 自省
│   ├── HarmonyPatches.cs         # Harmony 钩子（联机、选牌、事件/地图/跨幕同步）
│   ├── TeammateChatHub.cs        # 进程内双向聊天队列与已读回执
│   ├── MainMenuIntegration.cs    # 主菜单原生入口与一键建房
│   └── InGameOverlayUi.cs        # 全局悬浮胶囊、聊天窗与启动控制面板
├── scripts/
│   ├── install.ps1               # 一键安装脚本（自动探测 Steam、备份配置）
│   └── uninstall.ps1             # 一键卸载还原脚本
├── skill/sts2-coop-strategist/   # 配套 AI 多人协作策略手册 Skill
├── docs/images/                  # 实机运行截图
├── build.ps1                     # Roslyn .NET 9 编译脚本
├── package.ps1                   # 一键打包发布脚本
├── Sts2McpTeammate.json          # STS2 Mod 清单
└── test_mcp.py                   # 本地 MCP 冒烟测试脚本
```

---

## 更新日志（近期）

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
