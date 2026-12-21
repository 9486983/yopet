# AgentHooksPlugin

更新时间：2026-11-04  
分支：`feature/opencode-agent-hook`

## 当前状态

- 权限审批使用 `AgentStatus`（NeedsInput），提问继续使用 `PromptDialog`。
- 单选/多选 question 已在 opencode + yopet 中完成端到端验证。
- 权限回复也已完成一次端到端验证（`client.v1`）。
- opencode 需要以 `--port 4096` 启动，插件才有可用的 HTTP 服务；默认 TUI 的 `serverUrl` 是 fallback，不会监听端口。
- 用户在 yopet 中确认后写入：
  `~/.config/opencode/yopet-hooks-replies.jsonl`

## 实现结构

1. yopet 启动时，`OpencodeHookProvider` 安装/更新：
   `~/.config/opencode/plugin/yopet-hooks.js`（当前 v3）
2. opencode 插件把事件追加到：
   `~/.config/opencode/yopet-hooks.jsonl`
3. `AgentHooksPlugin` 监听日志，识别：
   - `permission_asked`
   - `question_asked`
4. yopet 使用 `AgentStatus` 显示权限审批，使用 `PromptDialog` 显示单选/多选问题和自定义输入。
5. 用户选择后，C# 写入：
   `~/.config/opencode/yopet-hooks-replies.jsonl`
6. opencode 插件轮询回复文件，尝试调用 opencode API 完成确认。

## 涉及文件

- `plugins/AgentHooksPlugin/OpencodeHookProvider.cs`
  - 安装 opencode 插件脚本
  - 解析权限/提问事件
  - 写回复文件
  - 记录 `permission_reply_debug` / `question_reply_debug`
- `plugins/AgentHooksPlugin/JsonlHookProviderBase.cs`
  - 新增 `HandleInteractiveEvent` 扩展点
- `yopet.Sdk/UI/PromptDialogConfig.cs`
  - 通用选项/输入弹窗配置
- `yopet.UI/Views/PromptDialog.cs`
  - 基于 `ArcDialogCard` 的权限/提问弹窗
- `yopet.Sdk/Interfaces/IPluginHost.cs`
  - `ShowPromptDialog`
- `yopet.Services/PluginHostImpl.cs`
  - 弹窗回调接线
- `yopet/App.axaml.cs`
  - UI 线程弹窗接线

## 已确认的现场日志

yopet 日志中可以看到：

```text
[OpencodeHook] permission prompt yopet per_...
```

回复文件中能看到：

```json
{"id":"per_...","kind":"permission","action":"reply","reply":"once"}
```

但 opencode 日志中仍出现权限请求等待，随后 TUI 侧仍需要人工处理。说明 yopet 的回复文件已经写出，真正的问题是 opencode 插件没有把回复落到正确的 permission 状态上。

## 当前最可能的原因

1. opencode 插件拿到的 `client` 是 v1 SDK：
   - 有 `client.postSessionIdPermissionsPermissionId(...)`
   - 没有 `client.permission.reply(...)`
   之前的代码优先调用了不存在的 `client.permission.reply`，失败后被静默吞掉。
2. TUI 模式下 `serverUrl` 可能不是可写的 TCP listener，直接 HTTP 回退可能无法命中正确的实例。
3. opencode 较新版本存在 v1/v2 permission 状态存储分离问题，插件通过 SDK 回复可能返回成功但没有真正 resolve。
4. 回答 question 时同样需要优先使用 `/api/session/{sessionID}/question/{requestID}/reply`，旧 `/question/{requestID}/reply` 不一定存在。

## 最近一次未验证修复

`OpencodeHookProvider.cs` 中的 v3 脚本现在按以下顺序尝试权限回复：

1. `client.postSessionIdPermissionsPermissionId({ path, body: { response } })`
2. HTTP `/session/{sessionID}/permissions/{permissionID}`，body `{ response }`
3. HTTP `/api/session/{sessionID}/permission/{requestID}/reply`，body `{ reply }`
4. HTTP `/permission/{requestID}/reply`，body `{ reply }`
5. `client.permission.reply(...)`（如果当前 client 是 v2）

每一步之后等待 `permission.replied` 事件确认；只有收到事件才认为成功。

question 回复按以下顺序尝试：

1. `/api/session/{sessionID}/question/{requestID}/reply`
2. `/question/{requestID}/reply`
3. `client.question.reply(...)`（如果存在）

question 拒绝同理尝试 v2/v1/客户端。

## 调试入口

重启 yopet 后，opencode 插件会写入初始化诊断：

```text
yopet_plugin_init
```

内容包含：

- `serverUrl`
- `directory`
- `client_v1_permission` 是否存在
- `client_v2_permission` 是否存在
- `client_v2_question` 是否存在

每次回复尝试后会写入：

```text
permission_reply_debug
question_reply_debug
```

内容包含每一步的尝试结果，例如：

```json
{"id":"per_...","reply":"once","ok":false,"attempts":[["client.v1","no-event"],["http.v1","HTTP 404"]]}
```

## 明天继续排查的顺序

1. 重启 opencode，确保加载最新 `yopet-hooks.js`（yopet 启动会覆盖安装）。
2. 触发一次 `.env` 读取权限。
3. 依次检查：
   - `~/.config/opencode/yopet-hooks.jsonl` 中的 `yopet_plugin_init`
   - `permission_reply_debug` 的 `attempts`
   - `~/.local/share/opencode/log/opencode.log` 中 `asking id=...` 之后是否出现 `replied`
4. 如果 `client.v1` 返回 `no-event`，但 opencode 日志显示已 replied，则说明 UI store 没同步，需要改用 `permission.ask` hook 或 TUI 控制通道。
5. 如果所有 attempt 都报 `missing` / `HTTP 404`，下一步应优先抓取真实 `serverUrl` 和实际可用的 API 路径。
6. 如果 `client_v1_permission` 为 `undefined`，需要改用 v2 SDK 或直接构造 v2 HTTP 请求。
7. question 功能还要确认当前 agent 是否真的启用了 question 工具。

## 多个 opencode 实例

- 所有实例共享 `yopet-hooks.jsonl` / `yopet-hooks-replies.jsonl`，request id 全局唯一，回复按 id 路由。
- yopet 已串行化审批/提问弹窗，避免多个实例同时弹出互相遮挡。
- 每个 TUI 实例都必须显式指定不同的端口，例如 `--port 4096`、`--port 4097`；否则 `serverUrl` 不可达，回复会失败。
- 审批界面会显示实例所在项目名，便于区分。

## 备注

- yopet 会覆盖安装 `~/.config/opencode/plugin/yopet-hooks.js`，所以修改 `OpencodeHookProvider.cs` 后需要重启 yopet，再重启 opencode。
- 当前分支尚未合并到 `master`。

## Alma Provider（2026-12-12）

`AlmaHookProvider` 监测本机 Alma 桌面助手（yopet 开发者自己在用的 Agent）。

### 为什么不用 hooks.json

Alma 确实有文件式 hooks（`~/.config/alma/hooks.json`，`sh -c` 执行、载荷从 stdin 进），
但**桌面端的回合跑在 Go 侧，不经过 Node 的 hooks 总线**：实测 `thread_generated` 之类
只有 API / `alma thread send` 发起的回合才会触发，你在应用里正常聊天一条都不会触发。
所以这条路上限太低，已弃用（插件启动时会清掉之前写进 `hooks.json` 的残留条目）。

### 现在走 Alma 的实时通道

`ws://127.0.0.1:<port>/ws/threads`（端口从 `~/.config/alma/api-spec.md` 的 Base URL 里读，
读不到用 23001）。这条流覆盖所有回合，包括桌面端：

| 事件 | 用途 |
|---|---|
| `generating_snapshot` | 连上时已经在生成中的会话 → 直接进工作动画 |
| `thread_generating` `{isGenerating}` | 开始 / 结束工作动画 |
| `message_delta` 的 `part_add` / `tool_input_append` / `tool_output_set` | 工具调用 → 推 `🔧 工具名 · 命令摘要` 气泡 |
| `message_updated`（只取 `role=assistant` 的 `type=text` parts） | 拿最终正文，避免混进 reasoning |
| `generation_completed` `{assistantMessageId}` | 用上面拿到的正文推气泡，结束动画 |

- 断线每 10 秒重连，Alma 没起也不会崩
- 正文只存在内存（最多 4000 字/条），不落盘、不轮询、不起子进程
- 正文只取 `text` 类型 part：流式 `text_append` 分不清思考和正文，气泡里会冒出内心独白
- 工具气泡默认开启（`alma__show_commands`），内容优先取 `description`，其次 `command`
- 配置项：`alma__enabled`、`alma__show_commands`、`alma__max_length`
- 时间点：`thread_generating(isGenerating=true)` 或首个 delta 时立刻推 `开始工作 🚀` 气泡并进工作动画（`session_start`），
  `generation_completed` 时结束动画并推回复正文气泡（`stop`）

## 钩子自动接入（数据驱动：agent-hooks.json）

Agent 的身份、识别方式（detect）、事件来源（source）、钩子接入方式/事件映射/路径（hooks）全部写在
`%APPDATA%\yopet\agent-hooks.json`（首次启动由内置模板生成；改完重启 yopet 生效）——
和 `ai-providers.json` 一样：内置默认 + 用户按 `id` 覆盖/追加/禁用（`"disabled": true`），
新增 Agent 复用已有的 `hooks.kind` 与 `source.kind` 即可，不用改 C#。

- `hooks.kind`：`claude-settings` / `alma-hooks`（兼 `alma-ws` 回退）/ `dsh-cordis` / `opencode-plugin` / `reasonix-windows`
- `source.kind`：`jsonl`（日志文件）/ `events-dir`（事件目录）/ `alma-ws`（WebSocket）
- 代码里只保留各 `kind` 对应的行为适配器；事件名、路径、识别命令/进程全部来自目录配置。
- 识别到已安装就自动把钩子接好（`EnsureHookInstalled`，跟监测开关无关）；动第三方配置前先备份，写入幂等。

| Agent | 接入方式 |
|---|---|
| opencode | 写 `<hooks.root>/plugin/yopet-hooks.js`（事件/路径来自目录） |
| Reasonix（Windows） | 写 `<hooks.root>/hooks/reasonix-event.ps1` + 合并 `<hooks.root>/settings.json` |
| Alma | 优先使用 Alma 官方 Hooks 设置（REST `/api/hooks` + `hooks.json`，事件默认 `chat.message.willSend` / `tool.willExecute` / `chat.message.didReceive`），桥接脚本 `~/.config/alma/yopet-hooks/alma-hook.mjs` 写事件目录；Alma 在 Windows 上用 `sh -c` 执行 hook 命令，PATH 没有 `sh` 时（如 Git 只挂了 `Git\cmd`）自动退回官方实时通道 `ws://127.0.0.1:<port>/ws/threads` |
| Claude Code | 写 `<hooks.scriptDir>/pet-hook.ps1`（非 Windows 为 `pet-hook.mjs`），按 `hooks.events` 映射合并进 `<hooks.configPath>`（只增删含 `yopet-hooks` 标记的条目，首次修改前备份 `.yopet.bak`）；兼容 `PET_HOOK_` 旧前缀 |
| DeepSeek Harness（dsh） | 往每个 dsh profile 写 Cordis 插件 `<hooks.pluginDir>/index.mjs`，并在 profile 的 `cordis.patch.yml` 插入带标记的 `insert` 项（备份 `.yopet.bak`）；插件订阅 `session/event` 写到 `source.path` 事件目录（路径与 `hooks.events` 由目录注入模板） |

## DeepSeek Harness Provider（dsh）

- 识别：PATH 里的 `dsh` 命令（含 npm 全局目录）、运行中的 `DeepSeek Harness` 进程、或设置里的 `dsh_launch_path`
- 配置项：`dsh__enabled`、`dsh__show_commands`（默认开）、`dsh__max_length`、`dsh_launch_path`
- 事件目录：`${DSH_HOME:-~/.dsh}/yopet-hooks/events`
