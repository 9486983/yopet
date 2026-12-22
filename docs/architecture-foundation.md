# yopet 架构基础（2026-12-20）

> 目标：分层清晰、目录按职责拆分、构建与依赖单一来源、插件/MCP 扩展低成本；`tests/yopet.Tests/ArchitectureTests.cs` 提供护栏。

## 1. 分层与依赖方向

```
yopet (App / Composition / Platform)
  ├─> yopet.UI            （视图 / 控件 / 主题 / 动画）
  ├─> yopet.ViewModels    （宠物与设置状态）
  ├─> yopet.Services      （宿主基础设施 + 插件宿主实现）
  └─> yopet.Sdk           （插件契约：IPluginHost 能力视图 / IPluginCatalog / 动作）
        └─> yopet.Core    （纯模型与接口，无外部依赖）

plugins/*  ──> yopet.Sdk（+ 可选 yopet.UI），禁止引用 Services / ViewModels / App
```

- `yopet.Core` 零 NuGet、零 Avalonia 依赖，保持纯领域模型。
- `yopet.Sdk` 是插件编译期唯一必须依赖的宿主契约；能力接口并列（`IPluginServices`、`IPluginActionRegistry`、`IPluginCatalog` 等）。
- `yopet.Services` 不引用 UI/ViewModels/入口工程；Avalonia 相关 UI 回调由 App 通过委托注入（如 `OnApplyFontFamily`、`OnShowCustomView`）。
- 入口工程只做生命周期编排与适配器：`Composition/` 放宿主↔UI 桥接、热重载协调；`Platform/` 放 Avalonia 平台适配（调度器、滚动条淡入淡出等）。

## 2. 目录职责

| 目录 | 职责 |
| --- | --- |
| `yopet.Core/Models`、`Interfaces` | AppConfig、PluginInfo、动作模型配置、IConfigService/IDispatcherService 等纯领域接口 |
| `yopet.Sdk/Hosting` | PluginBase、PluginContext、PluginAttribute、平台声明 `PluginPlatforms` |
| `yopet.Sdk/Interfaces/Host` | IPluginHost 的窄能力视图（日志/配置/动作/UI/事件/会话） |
| `yopet.Sdk/UI` | PluginAction（含 Api 可编程动作）、`[McpAction]`/`[McpParameter]`、通用 UI 模型 |
| `yopet.Services/Configuration` | ConfigService（原子写/迁移/插件键值） |
| `yopet.Services/Logging` | LoggerService、PluginLogger（缓冲刷盘/回退目录） |
| `yopet.Services/Localization` | Localizer |
| `yopet.Services/Scheduling` | ISchedulerService、SchedulerService、PluginScheduler、CronSchedule |
| `yopet.Services/Events` | PluginEventBus（强类型事件总线） |
| `yopet.Services/Sessions` | SessionImpl |
| `yopet.Services/Petdex` | PetdexService（本地宠物资源发现） |
| `yopet.Services/PluginHosting` | PluginHostImpl 门面 + 协作者（HostActionStore / HostPluginCatalog / HostFileDropPipeline / HostThoughtQueue / HostTaskRunner / HostSessionManager / HostSettingsService / AttributedActionScanner / PluginLifecycleManager / LoadedPlugin 等） |
| `yopet.Services/DependencyInjection` | `[AutoRegister]` / `[AutoRegisterFactory]` + Attribute 扫描器 |
| `yopet/Composition` | `PluginHostUiBridge`（插件 UI 桥接）、`PluginReloadCoordinator`（互斥热重载） |
| `yopet/Platform` | `AvaloniaDispatcherService`、`ScrollFadeBehavior` |
| `plugins/AgentHubPlugin/Modules/Gateway` | 原 `McpPlugin`（已并入 Agent 中心）：`Transport/`（TcpListener HTTP）、`Protocol/`（JSON-RPC MCP）、`Tools/`（插件目录工具 + `get_quota` / `get_agent_status`） |

## 3. 构建基础

- 根 `Directory.Build.props`：统一 `net10.0`、`LangVersion=latest`、`Nullable`、`ImplicitUsings`、`Deterministic`。
- 根 `Directory.Packages.props`：启用 NuGet 集中包版本管理（CPM），工程文件不写 `Version`。
- `plugins/Directory.Build.props`：统一插件 SDK 引用、`CopyLocalLockFileAssemblies`、输出目录；`plugins/Directory.Build.targets` 统一 `CopyToPlugins`。
- 新增插件工程只需声明自己的额外 PackageReference / ProjectReference（如 `Avalonia`、`yopet.UI`）。

## 4. 扩展机制

### DI 自动注册
- 业务类标注 `[AutoRegister]`：自动注册自身 + 实现接口（共享单例实例），可指定 `ServiceTypes` / `Lifetime`。
- 需要外部路径/特殊构造的服务用 `[AutoRegisterFactory(typeof(IXxx))]` 静态工厂方法。
- App 启动只调用 `services.AddAutoRegistered(...)`，不写手写 `AddSingleton<...>`。

### 插件生命周期与平台准入
- `[Plugin(..., SupportedPlatforms = PluginPlatforms.Windows | ...)]` 声明支持平台；加载前按当前运行平台校验，不匹配则跳过并记入 `RejectedPlugins`（不实例化、不初始化）。
- 权限静态审计（`PluginPermissionAudit`）+ 策略（Off/Warn/Block）+ 可卸载 ALC 热重载（预算化异步卸载）。

### 动作与 MCP 网关
- 插件动作统一注册到 `HostActionStore` / `HostPluginCatalog`：菜单、径向文件动作、`ActionTarget.Api` 动作。
- 标注 `[McpAction("key", Name=..., Description=...)]` 的插件方法由 `AttributedActionScanner` 在初始化时自动生成 Action（参数 schema 根据方法签名推导），无需手写注册代码；`[McpParameter]` 补充参数说明。
- `AgentHubPlugin`（Agent 中心）内的 MCP 模块启动本地 MCP Streamable HTTP（`http://127.0.0.1:5188/mcp`），工具 `list_plugins` / `list_actions` / `invoke_action` / `get_quota` / `get_agent_status` 经 `IPluginCatalog` 与 Agent 中心状态访问全部插件与全部 Action；它同时承载活动监测（原 `AgentHooksPlugin`）与订阅额度（原 `AiQuotaPlugin`）两个模块。
- 其它插件用 `[McpAction]` 挂出的 Api 动作会自动进入 `list_actions` / `invoke_action`：`AutomationPlugin`（`list_program_rules` / `list_scripts` / `run_program_rule` / `stop_program_rule` / `run_script`）、`TodoPlugin`（`list_todos` / `add_todo` / `update_todo` / `delete_todo`）、`SettingPlugin`（`get_settings` / `set_setting`）。
- MCP 启动成功时由 `AlmaMcpRegistration` 把 yopet 端点登记进 `~/.config/alma/mcp.json` 的 `mcpServers.yopet`（`url` + `transport: streamable-http`，写前备份 `.yopet.bak`，保留其它条目），并在 Alma 运行时调 `/api/mcp-servers` 触发刷新——Alma 的 MCP 设置不自动发现本机 HTTP 服务，需要这条登记。

## 5. 架构护栏（测试）

`ArchitectureTests` 校验：
- 分层依赖只向下（SDK 不引用 Services/ViewModels/UI；Services 不引用 UI/ViewModels；ViewModels 不引用 UI）。
- `yopet.Core` 不引用 Avalonia / 宿主程序集。
- Services 根目录无散落 `.cs`，职责目录齐全。
- 中央构建属性、CPM、插件共享 SDK 引用与共享复制管线生效；插件工程不手写 `CopyToPlugins`、不写包版本、不引用宿主内部层。
- App 平台适配器位于 `Platform/`。
