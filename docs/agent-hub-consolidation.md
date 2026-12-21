# Agent 能力整合评估：Agent Hooks + 额度看板 + MCP 网关 → 一个「Agent 中心」插件

> 状态：**已实施（P1–P3 合并完成）** · 评估日期：2026-12-21 · 实施日期：2026-12-21
> 评估范围：`plugins/AgentHooksPlugin`、`plugins/AiQuotaPlugin`、`plugins/McpPlugin`，以及它们用到的 `yopet.Sdk` / `plugins/TodoPlugin`（`IAiChatService` 的消费方）
> 关联文档：`docs/plugin-consolidation.md`（上一轮 Automation 合并的写法）、`skills/yopet-sdk.md`（SDK 快照 2026-12-21）、`docs/product-principles.md`

---

## 0. 结论

**能合并，技术上没有硬阻塞。** 三个插件都继承 `PluginBase`、只通过 `PluginContext` + `IPluginHost` 拿宿主能力，彼此之间零代码依赖；合并是「装配层」的合并，三块业务逻辑可以原样搬。

合并后对「Agent 和我的订阅」的便利来自四件事：

1. **一个入口**：右键菜单一个「🤖 Agent 中心」，里面三个页签（订阅额度 / Agent 活动 / MCP 服务）。现在 MCP 连菜单入口和配置分区都没有（`mcp_enabled` / `mcp_port` 只能手改配置文件），端口被占或想关掉都没有地方点。
2. **一次配置、能自动推断**：三个插件其实围着同一批本机 Agent 转 —— 配额去读 `~/.local/share/opencode/auth.json`，钩子往 `~/.config/opencode/plugin/` 装脚本并盯 `~/.config/opencode/yopet-hooks.jsonl`，AI 对话默认 `opencode run --model opencode-go/...`，Alma 钩子从 `~/.config/alma/api-spec.md` 读端口。合并后可以「检测到本机装了什么 Agent → 自动推荐启用对应来源」，不用三个地方各配一遍。
3. **Agent ↔ 订阅闭环**：看板知道「订阅还剩多少」，钩子知道「哪个 Agent 正在干活」，合并后可以把这两个状态用 `[McpAction]` 暴露给 Agent（例如 `get_quota` / `get_agent_status`），Agent 直接通过 MCP 问 yopet「我还能用多少」。现在 MCP 只有通用三件套 `list_plugins` / `list_actions` / `invoke_action`，查不到这些。
4. **一个生命周期**：一个调度命名空间、一个日志前缀、一次热重载、一页总览（本机 Agent 状态 + 订阅余额 + MCP 地址/端口）。

要付的代价也清楚：**权限与平台取并集**（`Process` 权限、Windows-only）、**一个 DLL 不能再单独卸载某一块**（要用模块级开关补）、**程序集名变了 = 插件 ID 变了**、**旧 dll 必须先删掉**（否则会和合并版抢 5188 端口、双份定时刷新）。

推荐做法：新建一个工程 `plugins/AgentHubPlugin/`，内部保留原来的三套命名空间与全部配置键（零数据迁移），入口类只留一个 `[Plugin]`，旧的三个入口类降级为普通模块类；配模块级开关 + 一个菜单入口 + 三页签。分 P0→P3 四步落地。

---

## 1. 现状盘点

### 1.1 三个插件各自是什么

| 维度 | `AgentHooksPlugin` | `AiQuotaPlugin`（额度看板） | `McpPlugin` |
|------|--------------------|------------------------------|-------------|
| 声明 | `[Plugin("Agent 钩子", Version="1.2.0")]`<br>`Permissions = Filesystem \| Ui`<br>`SupportedPlatforms = Windows` | `[Plugin("额度查询", Version="3.1.0")]`<br>`Permissions = Network \| Filesystem \| Ui \| Scheduler \| Process`<br>`SupportedPlatforms = All` | `[Plugin("MCP 服务", Version="1.0.0")]`<br>`Permissions = Network`<br>`SupportedPlatforms = All` |
| 规模 | 10 个 .cs，约 2100 行 | 15 个 .cs，约 1770 行 | 6 个 .cs，约 650 行 |
| 菜单入口 | 右键菜单「Agent 钩子设置」（`ShowCustomViewAsync` 卡片页：4 个 Provider 启停 + 进各自配置） | 右键菜单「📊 额度看板」（`QuotaDashboardView`，打开即查，15 秒静默刷新） | **无** |
| 配置分区（`RegisterConfig`） | 4 个：`agent_reasonix` / `agent_claude` / `agent_opencode` / `agent_alma`<br>键前缀 `reasonix_` `claude_` `opencode_` `alma_` | 1 个：`deepseek`（分组：DeepSeek / OpenCode Go / 定时 / AI）<br>键：`deepseek_*`、`opencode_go_*`、`deepseek_auto_query`、`deepseek_interval`、`quota_timeout_seconds`、`ai_share_enabled`、`ai_agent_command` | **无**（只读 `mcp_enabled`、`mcp_port` 两个键） |
| 对外能力 | 无 | `host.Services.Register<IAiChatService>(_aiChatService, Name)` —— `TodoPlugin` 在用 | 本机 HTTP MCP 网关：`POST 127.0.0.1:5188/mcp`（`GET /health`），工具 `list_plugins` / `list_actions` / `invoke_action`，背后是 `IPluginCatalog` |
| 依赖外部系统 | Reasonix 钩子脚本 + `.petdex/events`；Claude Code `~/.claude/pet-hooks.jsonl`；opencode 插件脚本 `~/.config/opencode/plugin/yopet-hooks.js` + `yopet-hooks.jsonl` / `yopet-hooks-replies.jsonl`；Alma `ws://127.0.0.1:<port>/ws/threads`（端口读 `~/.config/alma/api-spec.md`，默认 23001） | `api.deepseek.com/user/balance`；`opencode.ai/inference/go/v1/usage`；opencode 登录态 `~/.local/share/opencode/auth.json`（`opencode-go` 的 key）；本机 Agent CLI（默认 `opencode run --model opencode-go/deepseek-v4.1-flash {prompt}`） | 只监听本机回环；不访问外网 |
| 用到的宿主 API | `RegisterConfig`、`ConfigValueChanged`、`ShowCustomViewAsync`、`ShowPromptDialog`、`ShowThought` / `EnqueueThought`、`Scheduler`、`ShowConfigDialog`、`StartAnimation` / `StopAnimation`（Agent 工作动画，`PetAnimation.Running`） | `RegisterConfig`、`ConfigValueChanged`、`RegisterAction`、`ShowCustomViewAsync`、`ShowConfigDialog`、`ShowThought` / `ShowReaction`、`Scheduler`（自动查询 + 看板 15s 刷新）、`Services.Register/Unregister` | 构造注入 `IPluginCatalog`；`GetConfig`；`Logger` |
| 统一词条库条目 | `Localization.AgentHooksPlugin.*` 47 条（中/英齐） | `Localization.AiQuotaPlugin.*` 83 条（中/英齐） | **0 条**（名称、描述、工具说明都硬编码中文） |
| 测试引用 | 无 | 无 | `tests/yopet.Tests/McpProtocolTests.cs`（`using McpPlugin.Protocol; using McpPlugin.Tools;`），`yopet.Tests.csproj` 直接引 `McpPlugin.csproj`，靠 `Properties/AssemblyInfo.cs` 的 `InternalsVisibleTo("yopet.Tests")` |

### 1.2 三者其实是同一条链路的两端

```
                 本机 Agent（Reasonix / Claude Code / opencode / Alma）
                    │                                       ▲
        hooks / jsonl / websocket                  MCP tools/call（JSON-RPC）
                    ▼                                       │
        ┌────────────────────┐                  ┌────────────────────┐
        │ AgentHooksPlugin   │                  │ McpPlugin          │
        │ 活动 → 气泡/动画    │                  │ list_plugins       │
        │ 权限/提问 → 弹窗    │                  │ list_actions       │
        └────────────────────┘                  │ invoke_action      │
                    │                           └─────────┬──────────┘
                    │                                     │ 读
                    │                           ┌─────────▼──────────┐
                    │                           │ IPluginCatalog     │
                    │                           │ （宿主统一插件目录） │
                    │                           └────────────────────┘
        ┌───────────▼────────────┐
        │ AiQuotaPlugin          │──→ IAiChatService（TodoPlugin 等消费）
        │ DeepSeek 余额           │──→ 同一份 opencode 登录态 auth.json
        │ OpenCode Go 订阅用量     │──→ 本机 Agent CLI（opencode run）
        └────────────────────────┘
```

**共用的事实源**（现在各读各的）：

- opencode：`~/.local/share/opencode/auth.json`（配额读 key 自动登录）、`~/.config/opencode/plugin/yopet-hooks.js` + `~/.config/opencode/yopet-hooks.jsonl`（钩子装脚本 + 盯日志）、`opencode run`（AI 对话能力）；
- Alma：`~/.config/alma/api-spec.md` 里的端口（钩子连 WebSocket）；
- 「本机装了哪些 Agent CLI」既是钩子要不要启用的依据，也是配额里 `AgentChatProvider` 能不能用的依据（`CanRun(command)`）。

**夹缝里现成的 3 个缺口**（合并时顺手修）：

1. `McpPlugin` 没有 `RegisterConfig`、没有菜单入口、没有词条：想关掉 MCP 或换端口只能改配置文件；界面语言英文时它仍显示中文名和中文工具说明。
2. `AiQuotaPlugin` 用 `Name`（即 `T("Name")`，会随界面语言变化）当 `Services.Register/Unregister` 的 owner：注册时是中文名、切到英文后再注销就对不上，能力注册残留。合并时应改成常量 owner。
3. MCP 只暴露了通用 `invoke_action`：Agent 想知道「订阅还剩多少 / 哪个 Agent 在线」得先 `list_actions` 找动作再调，而且现在根本没有对应的 Api 动作可调。

---

## 2. 「更方便」落到具体体验

| 场景 | 现在 | 合并后（Agent 中心） |
|------|------|---------------------|
| 打开入口 | 右键菜单找「额度看板」或「Agent 钩子设置」；MCP 没入口 | 右键菜单一个「🤖 Agent 中心」，打开是同一页三个页签 |
| 看状态 | 看余额要开看板；看 Agent 在不在跑要看宠物动画或钩子页；MCP 起没起只能看日志 | **概览页**一行一个卡片：本机 Agent × 4（状态/开关）、订阅余额 × 2（摘要）、MCP 服务（运行中 `http://127.0.0.1:5188/mcp` / 已停止 / 端口被占） |
| 配订阅 | 在「额度查询」配置页填 key / 勾自动读取 | 自动探测 `auth.json` / `opencode` / `claude` 目录是否存在，检测到就直接可查；只有要手填 key 才进设置 |
| 配 Agent 活动 | 在 4 个 `agent_*` 配置分区里逐个开关 | 概览页每个 Agent 一个开关（沿用原 `*_enabled` 键）；细节（命令展示、最大长度）收进「高级」 |
| 让 Agent 用 yopet | Agent 只能 `list_actions` → `invoke_action` | 额外暴露 `get_quota`（订阅摘要）和 `get_agent_status`（各 Agent 是否在线/正在工作），Agent 一次调用拿到 |
| 统一总开关 | 要分别停三处 | 模块级开关：`hub_quota_enabled` / `hub_hooks_enabled` / `hub_mcp_enabled`（缺省都按旧状态推断） |
| 语言 | 英文界面下 MCP 仍中文 | 给 MCP 补中英词条，三个模块共用一套 i18n |

对应产品原则（`docs/product-principles.md`）：能自动推断的不要问、设置页可见字段 ≤ 5、空状态给下一步、跨插件能力必须有用户开关。

---

## 3. 合并的代价与风险

| 项 | 现状 | 合并后 | 对策 |
|----|------|--------|------|
| **权限并集** | 钩子 `Filesystem \| Ui`；配额 `Network \| Filesystem \| Ui \| Scheduler \| Process`；MCP `Network` | 一个 `[Plugin]` 只能声明并集：`Filesystem \| Process \| Network \| Ui \| Scheduler` | 现状里只有合并前的 AiQuota 用到 `Process`，并集等于「配额的最大集」，不算扩大；但权限审计列表里三块能力会显示在同一行。可接受 |
| **平台并集** | 钩子 `Windows`；配额 / MCP `All` | 并集只能取交集 → 整包 `Windows`（mac/Linux 上配额和 MCP 也会一起消失） | 短期先声明 `Windows`（和现状等价：钩子本来 Windows-only）；想恢复跨平台，先把钩子 4 个 Provider 做跨平台守卫（它们读的都是 `~/.config`、`~/.claude`、WebSocket，理论可移植，`ReasonixHookProvider` 里的 PowerShell 片段要换），再放宽到 `All`。这是产品决策，见 §7 |
| **故障域** | 一个插件初始化失败只影响自己 | 三个模块同进程同插件：入口 `InitializeAsync` 里某块抛异常会让整个插件被标 unhealthy | 入口对每个模块的初始化 / 清理分别 `try/catch`，互不影响；MCP 端口占用只记日志不抛 |
| **粒度** | 三个 DLL 可分别删/禁 | 不能单独卸载某块 | 模块级开关（配置键）+ 概览页开关；`hub_*_enabled=false` 时该模块不启动、不注册配置分区（MCP 不再监听端口、钩子不再装脚本、配额不再定时） |
| **插件 ID** | `AgentHooksPlugin` / `AiQuotaPlugin` / `McpPlugin` | 统一为程序集名（建议 `AgentHubPlugin`）；`IPluginCatalog` 里 `PluginId`、`list_plugins` 返回的 `id`、`list_actions` 的 `plugin` 过滤值都变成新的 | 对外文档 / MCP 提示词里更新；`invoke_action` 本身按「动作 ID 全局唯一」也能调到原来的动作（`Key` 没变），受影响的是按旧 `plugin=` 过滤的调用方 |
| **i18n 前缀** | 两套现成 `Localization.AgentHooksPlugin.*`（47）和 `Localization.AiQuotaPlugin.*`（83）；MCP 无 | 默认前缀变成 `Localization.AgentHubPlugin.*`，`T("Name")` 全部失配 | **不改词条 key**：模块内用 `Localizer.For("Localization.AgentHooksPlugin")` / `Localizer.For("Localization.AiQuotaPlugin")` 取子本地化器；新词条（MCP、概览页）放 `Localization.AgentHubPlugin.*`。`HookProviderBase.Start` 里已经硬编码 `host.Localizer.For("Localization.AgentHooksPlugin")`，不用动 |
| **配置键** | 4 个 `agent_*` 分区 + `deepseek` 分区 + 两个 `mcp_*` 键 | 全部保持原键名 | 旧配置零迁移；`ShowConfigDialog` 的稳定 Key（`agent_reasonix`… / `deepseek`）保留 |
| **`IAiChatService` 能力** | `AiQuotaPlugin` 注册，`TodoPlugin` 通过 `Services.Get<IAiChatService>()` 取用，owner 用本地化 `Name` | owner 必须换成稳定常量；接口与行为不变 | `Services.Register<IAiChatService>(_aiChatService, "AgentHubPlugin")` + 同常量 `Unregister`；`TodoPlugin` 无需改动 |
| **测试** | `McpProtocolTests` 直接引用 `McpPlugin.Protocol` / `McpPlugin.Tools` 内部类型，靠 `InternalsVisibleTo("yopet.Tests")` | 程序集名变了 | 合并工程保留两套命名空间（`McpPlugin.Protocol` / `McpPlugin.Tools`）与 `[assembly: InternalsVisibleTo("yopet.Tests")]`；测试只改 `ProjectReference` 与 `using yopet.Tests` 不变 |
| **旧 dll 冲突** | `plugins/` 下旧三个 dll | 若旧 dll 还在 → 两个 MCP 抢 5188（后者启动失败）、双份配额定时刷新、钩子重复装脚本 | 构建/安装侧删旧 dll（参考 `AiQuotaPlugin.csproj` 里 `CleanLegacyAssembly` 删 `DeepSeekPlugin.dll` 的做法，在新工程里删 `AgentHooksPlugin.dll` / `AiQuotaPlugin.dll` / `McpPlugin.dll`）；或旧入口类加「检测到 AgentHubPlugin 就自行退出」 |
| **一个现成的坑** | `AiQuotaPlugin` 的 `ShowDashboardAsync` 每次打开都 `RegisterInterval(15s)`，关闭时 `Unregister` | 原样搬即可 | 不需要改 |

---

## 4. 目标结构

```
plugins/
  AgentHubPlugin/                    ← 新工程（程序集名即插件 ID）
    AgentHubPlugin.csproj            ← 合并三个 csproj 的引用：Avalonia、TKCode.Arc、yopet.UI；删旧 dll 的 CleanLegacyAssembly
    AgentHubPlugin.cs                ← 唯一 [Plugin] 入口：装配三个模块 + 菜单入口 + 概览页
    Modules/
      Hooks/                         ← 原 AgentHooksPlugin/*（命名空间保持 AgentHooksPlugin）
        HookProviderBase.cs / JsonlHookProviderBase.cs
        ReasonixHookProvider.cs / ClaudeCodeHookProvider.cs / OpencodeHookProvider.cs / OpencodeHookScript.cs / OpencodePayload.cs / AlmaHookProvider.cs
        AgentHooksModule.cs          ← 原 AgentHooksPlugin.cs，去掉 [Plugin] / PluginBase，改成 Initialize(host) / Toggle / Dispose
      Quota/                         ← 原 AiQuotaPlugin/*（命名空间保持 AiQuotaPlugin.*）
        Providers/…  Ai/…  Views/…
        QuotaModule.cs               ← 原 AiQuotaPlugin.cs，同上；IAiChatService owner 改常量
      Gateway/                       ← 原 McpPlugin/*（命名空间保持 McpPlugin.*）
        Protocol/  Tools/  Transport/  Properties/AssemblyInfo.cs（合并进工程级 InternalsVisibleTo）
        McpModule.cs                 ← 原 McpPlugin.cs，同上；新增 RegisterConfig（mcp_enabled / mcp_port）+ 状态属性
    Views/
      AgentHubView.cs                ← 三页签：概览 / 订阅额度 / Agent 与 MCP（页签内复用原 AgentHooksView、QuotaDashboardView）
    Localization 子本地化器          ← HooksT = Localizer.For("Localization.AgentHooksPlugin")，QuotaT = Localizer.For("Localization.AiQuotaPlugin")
```

入口骨架：

```csharp
[Plugin("Agent 中心", Version = "1.0.0",
    Description = "Agent 活动监测、订阅额度看板与 MCP 网关",
    Permissions = PluginPermissions.Network | PluginPermissions.Filesystem | PluginPermissions.Ui
                | PluginPermissions.Scheduler | PluginPermissions.Process,
    SupportedPlatforms = PluginPlatforms.Windows)]
public sealed class AgentHubPlugin : PluginBase
{
    public AgentHubPlugin(PluginContext context, IPluginCatalog catalog) : base(context)
    {
        _hooks  = new HooksModule(context);           // 用各自前缀的子 Localizer
        _quota  = new QuotaModule(context);           // 原 AiQuotaPlugin 逻辑
        _mcp    = new McpModule(context, catalog);    // 原 McpPlugin 逻辑
    }

    public override async Task InitializeAsync(IPluginHost host)
    {
        await base.InitializeAsync(host);
        TryInit(_hooks, host);   // 每块独立 try/catch：一块失败，其余照常
        TryInit(_quota, host);
        TryInit(_mcp, host);
        host.RegisterAction(new PluginAction { Key = "agent_hub", Name = T("Action.Open"), /* ShowCustomViewAsync(AgentHubView) */ });
    }
}
```

> 注意：三个旧入口类都继承了 `PluginBase`（即 `IPlugin`）。合并后**必须**去掉它们的 `[Plugin]` 并让它们不再实现 `IPlugin`，否则宿主会把同一个 DLL 里的 4 个 `IPlugin` 都实例化。

配置（全部沿用旧键，新增只有模块开关）：

| 分区 Key | 来源 | 键 | 去向 |
|----------|------|----|------|
| `agent_reasonix` / `agent_claude` / `agent_opencode` / `agent_alma` | 原 AgentHooks | `reasonix_*` `claude_*` `opencode_*` `alma_*` | 原样注册（`HideFromSettings` 可按需要收进高级） |
| `deepseek` | 原 AiQuota | `deepseek_*` `opencode_go_*` `deepseek_auto_query` `deepseek_interval` `quota_timeout_seconds` `ai_share_enabled` `ai_agent_command` | 原样注册 |
| `agent_hub`（新增） | Agent 中心 | `hub_quota_enabled` / `hub_hooks_enabled` / `hub_mcp_enabled`（默认 `true`）、`mcp_enabled`、`mcp_port` | 概览页/设置页只露前三个开关 + MCP 端口（按「可见字段 ≤ 5」） |

Agent 侧新增动作（`[McpAction]`，不占菜单）：

```csharp
[McpAction("get_quota", Name = "订阅额度", Description = "返回 DeepSeek 余额与 OpenCode Go 订阅用量的当前摘要")]
public Task<string> GetQuotaAsync() => ...;

[McpAction("get_agent_status", Name = "Agent 状态", Description = "返回各本机 Agent（reasonix/claude/opencode/alma）是否在监听、是否正在工作")]
public string GetAgentStatus() => ...;
```

---

## 5. 分期落地

| 阶段 | 内容 | 涉及文件 | 产出 / 验收 |
|------|------|----------|-------------|
| **P0**（先摘低垂果实，不合并也能做） | ① `McpPlugin` 注册 `mcp` 配置分区（`mcp_enabled` / `mcp_port`）+ 补中英词条；② `AiQuotaPlugin` 的能力 owner 改常量 `"AiQuotaPlugin"`；③ 给额度加 `[McpAction("get_quota")]` | `plugins/McpPlugin/McpPlugin.cs`、`plugins/AiQuotaPlugin/AiQuotaPlugin.cs`、`yopet/I18n/*.json` | 设置页能开关 MCP/改端口；切语言后 `IAiChatService` 注销正常；Agent 能通过 MCP 查额度 |
| **P1** | 新建 `AgentHubPlugin` 工程：迁入三套源码（命名空间不变），旧入口类降级为模块；合并 csproj 与 `InternalsVisibleTo`；`AgentHubPlugin` 做唯一 `[Plugin]`；删旧工程、更新 `yopet.sln`、`yopet.Tests.csproj` 引用；构建时 `CleanLegacyAssembly` 删旧三个 dll | 新目录 + `yopet.sln` + `tests/yopet.Tests/yopet.Tests.csproj` + `yopet/I18n/*.json`（新增 `AgentHubPlugin` 节点） | 功能与合并前逐项一致：配额看板能开、钩子卡片能开/能弹权限、MCP `/health` 200 且三个工具齐全、`TodoPlugin` 的 AI 总结正常、`McpProtocolTests` 通过 |
| **P2** | 统一入口与界面：右键菜单只留「🤖 Agent 中心」；`AgentHubView` 三页签（复用 `QuotaDashboardView` / `AgentHooksView`）；模块开关接通；MCP 状态展示（地址/端口/运行中/端口被占） | `AgentHubPlugin.cs`、`Views/AgentHubView.cs` | 一个入口覆盖全部能力；关掉某模块重启后该块不启动且其余正常 |
| **P3** | 跨模块体验：概览页自动探测（`auth.json`、opencode/claude 目录）+ `get_quota` / `get_agent_status` 动作；README / SDK 文档补充；决定钩子是否跨平台后调整 `SupportedPlatforms` | `Views/AgentHubView.cs`、`Modules/…`、README、`skills/yopet-sdk.md` §10 | Agent 能自己查到订阅与 Agent 状态；未配置时概览页给下一步提示（产品原则） |

每阶段验收标准沿用 `docs/plugin-consolidation.md` 的口径：**同一能力只有一个入口、一份数据、一条执行路径**；合并前后用同一份旧配置启动，行为一致。

---

## 6. 不合并行不行？

- **只做 P0** 是「不合并」的底线方案：补上 MCP 的配置/入口、修 owner、加 `get_quota`，不动工程结构，风险最低；但仍然是三个入口、三份配置、三份状态。
- **只合并两个**意义不大：Hooks 和 MCP 是同一条 Agent 链路的两端，配额是同一批订阅/Agent 的账本，两两合并都会留下一个孤立项。
- 建议：**按 P0 → P3 做全量合并**；如果暂时不想动平台声明，P1 先以 `SupportedPlatforms = Windows` 合并，等钩子跨平台化后再放宽到 `All`。

---

## 7. 待确认（已拍板：按推荐项实施）

1. **插件名 / 程序集名**：`AgentHubPlugin`（显示名「Agent 中心」）。
2. **平台策略**：先 `Windows` 合并（和今天的钩子现状等价，最快）；钩子跨平台化后再放宽到 `All`。
3. **入口形式**：一个「🤖 Agent 中心」+ 三页签（概览 / 订阅 / MCP），原三个菜单项全部收掉。
4. **MCP 默认状态**：继续默认开启（监听 `127.0.0.1:5188`）；概览页与 MCP 页签里一键开关，端口在设置页可改（`mcp_port`）。
5. **旧插件处置**：直接删除三个旧工程与旧 dll，新工程构建时 `CleanLegacyAssembly` 顺手清掉旧三个 dll。

---

## 8. 附：评估时对应的 SDK 能力（2026-12-21 快照）

- `[Plugin(SupportedPlatforms = ...)]`（`PluginPlatforms`）→ 合并后平台声明只能取交集，是 §3 里的第一个约束；
- `IPluginCatalog`（`GetPlugins` / `GetActions` / `InvokeActionAsync`）→ MCP 网关的底座，合并只换构造注入位置；
- `[McpAction]` / `[McpParameter]` + `ActionTarget.Api` → P0/P3 给 Agent 暴露 `get_quota` / `get_agent_status` 的最短路径（加个特性就行，不用手写 `RegisterAction`）；
- `PluginBase(PluginContext)` + 构造注入 → 三个模块都能拿到同一份 `Logger` / `Scheduler` / `Dispatcher` / `Config`，并在 `Host` 单例上注册能力；
- `IPluginServiceRegistry`（`host.Services`）→ `IAiChatService` 的提供方合并后不变，只把 owner 换稳定常量；
- `ILocalizer.For(prefix)` → 保留旧词条前缀，零迁移成本。

---

## 9. 实施结果（2026-12-21）

### 9.1 落地结构

```
plugins/AgentHubPlugin/
  AgentHubPlugin.csproj              Avalonia + TKCode.Arc + yopet.UI；CleanLegacyAssembly 删旧三 dll
  AgentHubPlugin.cs                  唯一 [Plugin] 入口 + agent_hub 配置 + [McpAction] get_quota / get_agent_status
  Modules/Hooks/                     原 AgentHooksPlugin（命名空间 AgentHooksPlugin 保留）→ AgentHooksModule
  Modules/Quota/                     原 AiQuotaPlugin（命名空间 AiQuotaPlugin.* 保留）→ QuotaModule
  Modules/Gateway/                   原 McpPlugin（命名空间 McpPlugin.* 保留）→ McpModule + Tools/HubTools.cs
  Views/AgentHubView.cs              三页签：概览（Agent 列表 + 订阅摘要 + MCP 开关）/ 订阅 / MCP
  Properties/AssemblyInfo.cs         InternalsVisibleTo("yopet.Tests")
```

- `yopet.sln`：三个旧工程换成 `AgentHubPlugin`；`tests/yopet.Tests/yopet.Tests.csproj` 改为引用 `AgentHubPlugin.csproj`；`McpProtocolTests` 新增 2 条 Hub 工具用例（工具清单/调用、`ok=false` 标为错误）。
- 三个旧工程目录已删除；输出目录里残留的 `AgentHooksPlugin.dll` / `AiQuotaPlugin.dll` / `McpPlugin.dll` 由 `CleanLegacyAssembly` 构建时删除。

### 9.2 关键实现说明

- **本地化前缀陷阱**：`PluginContext.Localizer` 已带 `Localization.<程序集名>` 前缀；要读旧词条必须从宿主的根本地化器派生 — `host.Localizer.For("Localization.AgentHooksPlugin")` / `.For("Localization.AiQuotaPlugin")`。旧词条零改动，新增词条放 `Localization.AgentHubPlugin.*`（中英各 48 条），旧 `AgentHooksPlugin` 块补 1 条 `MonitorOffTooltip`。
- **能力归属**：`IAiChatService` 注册/注销统一用常量 `AgentHubPlugin.OwnerId`，切换语言不再失配。
- **权限**：三插件并集 `Filesystem | Process | Network | Ui | Scheduler` 之外，再诚实补一个 `Clipboard`（MCP 页签的「复制地址」用），最终声明 `Filesystem | Process | Network | Ui | Scheduler | Clipboard`。
- **配置**：沿用 `agent_reasonix` / `agent_claude` / `agent_opencode` / `agent_alma` / `deepseek` 五个旧分区与全部旧键；新增 `agent_hub` 分区（`hub_hooks_enabled` / `hub_quota_enabled` / `hub_mcp_enabled` 三个模块开关 + `mcp_port`）。MCP 开关同时写 `hub_mcp_enabled` 与旧的 `mcp_enabled`，旧值不会把新开关卡住；旧键 `mcp_enabled=false` 仍能关闭服务。
- **模块开关实时生效**：三个模块都监听 `ConfigValueChanged`；关闭活动监测 → 停掉全部 Provider（单 Provider 开关保留记忆）、关闭订阅 → 反注册 `IAiChatService` 并停定时、关闭 MCP → 停止监听（改动端口自动重启）。
- **MCP 工具**：通用三件套保持原样（`PluginCatalogTools.CreateDefault` 不动，测试仍断言 3 个工具）；通过 `HubTools.Create(...)` 额外注册 `get_quota`（订阅摘要 JSON）与 `get_agent_status`（各 Agent 启用/运行/工作中 JSON），同时入口类上挂 `[McpAction("get_quota")]` / `[McpAction("get_agent_status")]`，`list_actions` / `invoke_action` 也能调到。
- **故障隔离**：入口对三个模块的 `Initialize` 分别 `try/catch`；MCP 端口被占用只记日志并在界面显示「启动失败 + 原因」，不影响其它两个模块。
- **体验**：右键菜单只有一个「🤖 Agent 中心」；窗口标题行右上角固定「设置 + 刷新」，设置按钮随页签切换（订阅页签打开 `deepseek` 订阅设置，其余打开 `agent_hub` 设置）；概览页默认展开 Agent 列表（逐个启停/设置）+ 订阅摘要行（一行一个来源）+ MCP 状态与开关；MCP 页签可复制地址、看工具清单；空状态与总开关关闭都有下一步提示。15 秒静默刷新只在中心页面打开时运行（经 `IPluginScheduler`），关闭即注销。

### 9.3 验证

- `dotnet build yopet.sln -c Debug`：0 错误。
- `dotnet test tests/yopet.Tests/yopet.Tests.csproj -c Debug`：182 通过 / 0 失败（含新增的 2 条 MCP Hub 工具用例 + 3 条 Agent 中心入口/词条对称用例）。
- 输出目录 `yopet/bin/Debug/net10.0/plugins/` 只剩 `AgentHubPlugin.dll`（旧三个 dll 已被清理）。
