# yopet Plugin SDK 开发指南

yopet（前身 MyPersonalTool）是一个基于 **Avalonia 12** 的跨平台桌面宠物应用（.NET 10，Windows / macOS / Linux）。
插件是独立的 .NET 10 类库，引用 `yopet.Sdk`，放进程序的 `plugins/` 目录后由宿主在启动时热加载。

- 源码仓库：`D:\A_MyFile\Backend\yopet`
  - `yopet.Sdk/` — 插件唯一需要引用的程序集（命名空间 `yopet.Sdk`）
  - `yopet.Core/` — 共享模型（`ItemType`、`LocalizedDisplay`、`PluginInfo` 等）
  - `plugins/<XxxPlugin>/` — 内置插件源码，可作参考
  - `docs/` — 设计文档（`product-principles.md`、`plugin-custom-ui-guideline.md` 等）
  - `yopet/I18n/zh-CN.json`、`en-US.json` — 统一词条库

> **文档快照：2026-12-21**。覆盖到 `IPluginCatalog`、`[McpAction]` / `[McpParameter]`、`ActionTarget.Api`、`PluginPlatforms`、`PluginBase.InvokeAsync`、MCP 网关（现并入 `plugins/AgentHubPlugin` 的 Gateway 模块）。SDK 有变动时以 `yopet.Sdk/` 源码为准并回写本文档。

> ## ⚠️ 跨平台约束（强制要求）
>
> 1. **禁止裸调用平台专属 API**：不得直接使用注册表、`user32.dll` / `gdi32.dll` P/Invoke、`powershell`、`cmd.exe`、`explorer.exe`、`notepad.exe`、`shutdown` / `powercfg` 等 Windows 专属命令或路径。
> 2. **优先跨平台方案**：剪贴板用 Avalonia `Clipboard`；打开文件/目录/URL 用 `Process.Start` + 按平台分支（macOS `open`、Windows `explorer.exe`）。
> 3. **平台 API 必须守卫**：用 `OperatingSystem.IsWindows()` / `IsMacOS()` 包裹，并提供降级实现（返回 false 或跳过），禁止让整个插件初始化失败。
> 4. **路径与进程跨平台**：路径一律 `Path.Combine`，禁止硬编码 `\`、`C:\`、`python.exe`；可执行文件探测覆盖 `python` / `python3` / `py` 等各平台命名。
> 5. **优雅降级而非依赖异常**：平台不可用时在代码内显式降级，而不是靠宿主 catch 异常兜底。

---

## 1. 项目结构与加载机制

```
yopet.Sdk/
├── Hosting/        PluginBase、PluginContext、PluginAttribute、PluginPermissions、PluginPlatforms
├── Interfaces/     IPlugin、IPluginHost、IPluginLogger、ILocalizer、IPluginScheduler、
│                   IPluginConfig、IPluginEvents、ISession、IPluginCatalog
│   └── Host/       窄能力视图接口：IPluginServices、IPluginActionRegistry、IPluginConfigHost、
│                   IPetSurface、IPluginDialogHost、IPluginSessionHost、IHostSettings、
│                   IPluginServiceRegistry
├── Configuration/  PluginConfigSection / Field / FieldType / Group / Option
├── Events/         PluginEventPool、EventNames、PluginEventScope、IEventBus、NullPluginEvents
├── Files/          IFileDropHandler、FileDropContext
├── Ai/             AiProviderInfo、AiChatMessage、AiChatRequest、AiChatResult、IAiChatService
├── UI/             PluginAction、PluginActionParameter、McpActionAttribute / McpParameterAttribute、
│                   PetAnimation、ThoughtMessage、PromptDialogConfig、AgentApprovalConfig、
│                   ListDialogConfig / ListColumn / ListRowAction / ListToolbarAction、
│                   IDialogView、DialogViewOptions、DialogChrome、NullDispatcherService
├── Scheduling/     NullPluginScheduler
├── Logging/        NullPluginLogger
└── Localization/   Localization、NullLocalizer
```

每个接口都配了空实现（`NullPluginLogger` / `NullLocalizer` / `NullPluginScheduler` / `NullPluginConfig` / `NullPluginEvents` / `NullDispatcherService`）：宿主未就绪、单元测试或 `PluginBase` 无参构造时回退到它们，不会抛空引用。

**依赖链**：插件 → `yopet.Sdk` → `yopet.Core`（`ItemType`、`LocalizedDisplay`、`PluginInfo` 等模型）+ `Lang.Avalonia`。

**加载机制**：
1. 宿主扫描 `plugins/` 目录下每个 `*.dll`，每个 DLL 在独立的可卸载 `AssemblyLoadContext(isCollectible: true)` 中加载（支持热重载）；
2. 扫描程序集中所有非抽象、实现了 `IPlugin` 的类，**加载前**依次做两道准入：
   - **平台校验**：`[Plugin(SupportedPlatforms = ...)]` 不含当前平台 → 跳过该类型（不实例化），记为 rejected；
   - **权限审计**：读 DLL 的引用元数据（不执行代码）与 `[Plugin(Permissions = ...)]` 比对；策略为 `Block` 且存在未声明权限 → 拒绝加载，`Warn`（默认）只告警并继续；
3. 用 `ActivatorUtilities` 构造实例（构造参数可注入 `PluginContext`、SDK 里的窄接口和宿主 DI 服务，例如 `IPluginCatalog`）；
4. 扫描实例上的 **`[McpAction]` 方法**，自动包装成 `PluginAction(Target = Api)` 注册进统一目录（在 `InitializeAsync` 之前）；
5. 调用 `InitializeAsync(host)`；
6. 整个 DLL 里没有任何类型通过准入（平台不符 / 权限拒绝 / 构造失败）时回收 ALC；该类插件会在 `IPluginCatalog.GetPlugins()` 里以 `rejected:<名称>` + `IsHealthy=false` 出现。

单个插件初始化失败只影响它自己（宿主记录 `PluginInfo.Error`）；插件运行在主进程内，**异常会拖垮整个应用 —— 回调里务必自行 try/catch**。

---

## 2. 快速开始

### 2.1 项目文件

仓库内的插件（`plugins/<XxxPlugin>/`）已经被**集中构建管线**接管，csproj 只剩「额外引用了什么」：

```xml
<!-- plugins/MyPlugin/MyPlugin.csproj -->
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <!-- 需要自定义页面 / 编译型 XAML 时才写；版本由 Directory.Packages.props 统一管理，不写 Version -->
    <PackageReference Include="Avalonia" />
    <!-- 可选：Arc 控件库 / 宿主 UI 基类（YopetPageView 等在 yopet.UI） -->
    <PackageReference Include="TKCode.Arc" />
    <ProjectReference Include="..\..\yopet.UI\yopet.UI.csproj" />
  </ItemGroup>
</Project>
```

自动来自仓库级配置、**不需要每个插件重复写**的东西：

| 约定 | 来源 | 说明 |
|------|------|------|
| `TargetFramework=net10.0`、`ImplicitUsings`、`Nullable`、`LangVersion=latest`、`Deterministic` | 根 `Directory.Build.props` | 全解决方案共享 |
| 包版本（Avalonia 12.1.4、TKCode.Arc 0.4.0-preview.1 等） | 根 `Directory.Packages.props` | 中央包管理，csproj 里只写 `PackageReference` 不写 `Version` |
| `yopet.Sdk` 工程引用、`CopyLocalLockFileAssemblies=true`、`IsYopetPlugin=true`、输出目录 `YopetPluginsOutputDir` | `plugins/Directory.Build.props` | 位于 `plugins/` 下的插件自动生效 |
| 构建后把 `$(AssemblyName).dll` 复制到 `yopet/bin/$(Configuration)/net10.0/plugins/` | `plugins/Directory.Build.targets` | 设置 `SkipPluginCopy=true` 可关掉 |

注意：
- 主程序目标框架 `net10.0`，Avalonia **12.1.4**；
- 只用 SDK（气泡、动作、配置、调度、弹窗）时不需要引用 Avalonia；写 `.axaml` 或 `Control` 自定义页面时必须显式引用 `Avalonia`（`Lang.Avalonia` 的依赖把 Build 目标 exclude 掉了，不显式引用会导致 `No precompiled XAML found`）；
- **程序集名 = 插件 ID**：`IPluginCatalog` 里的 `PluginId`、本地化默认前缀 `Localization.<程序集名>.`、调度 jobId 作用域都取自它（文件夹名与程序集名默认一致），改名等于换 ID，要同步改词条前缀；
- 新插件建议同时挂进 `yopet.sln` 的 `Plugins` 解决方案文件夹，随整个解决方案一起构建；
- 仓库外的独立插件要自己写全：`TargetFramework=net10.0`、`ProjectReference yopet.Sdk`、`Avalonia 12.1.4`（写 XAML 时）以及自己的复制步骤。

### 2.2 最小插件

```csharp
using yopet.Sdk;

namespace MyPlugin;

[Plugin("我的插件", Version = "1.0.0", Description = "一个示例插件",
    Permissions = PluginPermissions.None)]
public class MyPlugin : PluginBase
{
    // 推荐：构造函数注入 PluginContext（聚合 Logger / Localizer / Scheduler / Config / Dispatcher / Events）
    public MyPlugin(PluginContext context) : base(context)
    {
    }

    public override string Name => "我的插件";

    public override async Task InitializeAsync(IPluginHost host)
    {
        await base.InitializeAsync(host);   // 保存 Host；DI 已注入的服务不会被覆盖

        host.RegisterAction(new PluginAction
        {
            Name = "打招呼",
            Emoji = "👋",
            Group = "🙋 我的插件",
            Target = ActionTarget.ContextMenu,
            Callback = async () =>
            {
                host.ShowThought("👋 你好！", "这是你的第一个插件！");
            },
        });

        Logger.Info("我的插件已加载");
    }

    public override Task CleanupAsync()
    {
        // 释放资源（主程序退出 / 热重载前调用）
        return base.CleanupAsync();
    }
}
```

没有 DI 构造函数的旧插件（只继承 `PluginBase`、无参构造）仍可通过 `base.InitializeAsync(host)` 兼容运行。

---

## 3. PluginBase 与 PluginContext

`PluginContext`（构造函数注入）：

| 成员 | 说明 |
|------|------|
| `Logger` : `IPluginLogger` | 插件专属日志，来源自动为插件类型名 |
| `Localizer` : `ILocalizer` | 插件专属本地化，key 前缀自动绑定 `Localization.<程序集名>.` |
| `Scheduler` : `IPluginScheduler` | 插件隔离的定时任务（jobId 自动加插件前缀，卸载自动清理） |
| `Config` : `IPluginConfig` | `Get` / `Set` / `SetMany`（键名保持原样，不加前缀） |
| `Dispatcher` : `IDispatcherService` | `Post(Action)` 投递到 UI 线程 |
| `Events` : `IPluginEvents` | 插件级事件注册（自动绑定插件名，卸载自动反注册） |
| `Host` : `IPluginHost?` | 宿主接口；DI 插件构造后即可用 |

`PluginBase` 暴露的快捷成员（受保护，子类可用）：

| 成员 | 说明 |
|------|------|
| `Host` : `IPluginHost?` | `InitializeAsync` 后可用 |
| `Logger` / `Localizer` | 同 PluginContext |
| `Scheduler` / `Config` / `Dispatcher` / `Events` | 同 PluginContext |
| `LocalizationPrefix` | 默认是插件程序集名，可重写 |
| `T(string key)` | 读取本地化文本，自动补 `Localization.<前缀>.` |
| `GetConfig(key)` / `SetConfig(key, value)` / `SaveConfigValues(kv)` | 配置读写 |
| `Post(Action)` | 投递到 UI 线程 |
| `InvokeAsync(Action)` / `InvokeAsync<T>(Func<T>)` / `InvokeAsync(Func<Task>)` / `InvokeAsync<T>(Func<Task<T>>)` | 在 UI 线程执行并等待（`Post` 的等待版，转发到 `Dispatcher.InvokeAsync`） |

`IPlugin` 接口（非 PluginBase 实现者需要自己实现）：`Name`、`Version`、`Description`、`InitializeAsync(IPluginHost)`、`CleanupAsync()`。

> 作用域细节：调度器 jobId 的隔离前缀取**插件类型名**（`{TypeName}:jobId`），本地化前缀取**程序集名**，事件作用域（`Events`）按插件类型名归属。卸载时这一份 `Events` / `Scheduler` 的注册由宿主统一清理。

### 配置注入的其它宿主服务

需要宿主其它服务时直接在构造函数里追加参数，宿主会通过 `ActivatorUtilities` 解析。`PluginServiceProvider` 对以下类型返回插件专属作用域的实例，**其余类型走根容器**（例如 `IPluginCatalog`）：

| 构造函数参数类型 | 拿到的实例 |
|------------------|-----------|
| `PluginContext` | 聚合上下文（Logger / Localizer / Scheduler / Config / Dispatcher / Events / Host） |
| `IPluginLogger` / `ILocalizer` / `IPluginScheduler` / `IPluginConfig` / `IDispatcherService` / `IPluginEvents` / `IEventBus` | 插件专属作用域（jobId 带前缀、事件/总线订阅随卸载解除） |
| `IPluginHost` | 宿主门面（`PluginHostImpl`，同时实现 `IPluginCatalog`、各能力视图接口） |
| `IPluginCatalog` 等根容器里注册的服务 | 宿主单例（见 §5.13） |

```csharp
public MyPlugin(PluginContext context, IPetdexService petdex) : base(context) { }

// 需要统一插件目录（如 Agent 中心的 MCP 模块）时：
public AgentHubPlugin(PluginContext context, IPluginCatalog catalog) : base(context) { }
```

---

## 4. `[Plugin]` 特性与权限声明

```csharp
[Plugin("插件显示名", Version = "1.0.0", Description = "功能描述",
    Permissions = PluginPermissions.Filesystem | PluginPermissions.Network | PluginPermissions.Ui,
    SupportedPlatforms = PluginPlatforms.Windows | PluginPlatforms.MacOS)]
public class MyPlugin : PluginBase { }
```

`Version` 默认 `"1.0.0"`，`Description` 可选，会被 `PluginBase.Description` 自动读取。

### SupportedPlatforms（`[Flags]`，声明支持的运行平台）

| 值 | 含义 |
|----|------|
| `Windows` / `MacOS` / `Linux` | 对应平台（可组合） |
| `All` | 三者都支持（**默认值**，兼容未声明的旧插件） |
| `None` | 不支持任何平台（等价于永远不加载） |

- 宿主在**实例化之前**校验 `SupportedPlatforms.SupportsCurrent()`，当前平台不在集合里就跳过并记入 rejected（`IPluginCatalog` 里能看到原因）；
- 新插件请结合业务代码**显式声明**：涉及平台专属路径/命令却只能在某个系统跑时，写 `PluginPlatforms.Windows` 等；纯跨平台代码才写 `All`。例如 `PinTopPlugin` 声明为 `Windows`（`AgentHubPlugin` 是 `All`，但其中 Reasonix 钩子的 PowerShell 安装脚本仍按 `OperatingSystem.IsWindows()` 做了运行期守卫）；
- 辅助方法：`PluginPlatformsExtensions.Current`、`declared.Supports(platform)`、`declared.SupportsCurrent()`、`ToDisplayString()`。
- 和跨平台约束的关系：能用 `OperatingSystem.IsXxx()` 守卫并降级的，仍应写 `All`；只有**整个插件**都离不开某个平台时才收窄声明。

### PluginPermissions（`[Flags]`，声明插件用到的宿主之外资源）

| 权限 | 含义 |
|------|------|
| `None` | 只用宿主能力（气泡、配置、调度） |
| `Filesystem` | 读写用户文件（拖放处理、扫描目录、缓存） |
| `Process` | 启动/结束外部进程（脚本、外部程序） |
| `Network` | 访问网络（额度查询、更新检查） |
| `Clipboard` | 读写剪贴板 |
| `Ui` | 打开自己的界面（自定义页面、列表弹窗） |
| `Scheduler` | 注册定时任务 / 后台轮询 |

宿主会对插件 DLL 做**静态元数据审计**（只看引用，不执行代码），与声明比对：
- 检测到但未声明 → 按 `PluginPermissionPolicy` 处理：`Off` 不核验 / `Warn` 告警仍加载（默认）/ `Block` 拒绝加载；
- 声明了但没用到 → 提示精简声明；
- 权限结果与 `LoadedPlugins`（`PluginInfo.PermissionsText`、`UndeclaredPermissionsText`）在插件列表里展示。
- 这只是「知情 + 可审计」，不是沙箱 —— 仍按最小权限声明；能通过宿主能力完成的，不要直接申请 `Network` / `Process`。

---

## 5. IPluginHost 全量 API

> 兼容性注意：所有成员都声明在 `IPluginHost` 自身（不是基接口）。按职责拆出的能力视图接口（`IPluginServices`、`IPluginActionRegistry`、`IPluginConfigHost`、`IPetSurface`、`IPluginDialogHost`、`IPluginSessionHost`、`IHostSettings`）是**并列的窄接口**，只适合窄依赖组件使用，不要把它们当作 `IPluginHost` 的父接口。

### 5.1 动作注册

```csharp
host.RegisterAction(new PluginAction
{
    Key = "query_balance",               // 稳定动作 ID（Agent / MCP 用）；为空回退到 Name
    Name = "查询余额",
    Emoji = "💰",
    Description = "查询 API 余额",
    Group = "🔑 我的服务",              // 同 Group 在右键菜单中折叠
    Target = ActionTarget.ContextMenu,   // ContextMenu / RadialMenu / Api
    Callback = async () => { /* ... */ },
    // FileCallback = async paths => { /* RadialMenu 用 */ },
    // AcceptType = ItemType.Both,       // File / Folder / Both
    // FileExtensions = new[] { ".txt", ".md" },
    // CanActivate = true,               // 允许设为默认拖放操作
    // Display = LocalizedDisplay.Of(...) // 动态名称/分组/描述（切语言即时刷新）
    // PluginId = "MyPlugin",            // 归属插件 ID，通常留空由宿主按回调所在程序集推断
    // Parameters = new[] { new PluginActionParameter("account", "string", "账户名", Required: false) },
    // InvokeCallback = async args => { /* 经 IPluginCatalog 带参调用 */ return "余额 12.3"; },
});

host.UpdateActionName("旧名称", "新名称");  // 动态更新已注册动作的显示名称
```

| Target | 出现位置 | 回调 |
|--------|---------|------|
| `ActionTarget.ContextMenu` | 右键宠物菜单 | `Callback: Func<Task>` |
| `ActionTarget.RadialMenu` | 拖放文件弹出的径向菜单 | `FileCallback: Func<string[], Task>` |
| `ActionTarget.Api` | **不显示**在任何菜单，只进统一目录供 Agent / MCP / 其它插件经 `IPluginCatalog` 调用 | `InvokeCallback: Func<IReadOnlyDictionary<string, string?>, Task<string?>>` |

`PluginAction` 关键属性：`Key`、`PluginId`、`Name`、`Emoji`、`Description`、`Group`、`Display`（`LocalizedDisplay?`）、`Target`、`FileExtensions`、`AcceptType`、`Callback`、`FileCallback`、`Parameters`（`IReadOnlyList<PluginActionParameter>?`）、`InvokeCallback`、`CanActivate`。

- `PluginActionParameter(Name, Type = "string", Description = "", Required = false, DefaultValue = null)` 用来生成 Agent / MCP 的参数 schema；
- `InvokeCallback` 返回可读结果文本（空 = 成功无附加信息），失败请抛异常，宿主会转成 `PluginActionResult(Ok=false, Message=异常消息)`；
- 经 `IPluginCatalog` 调用时的回落顺序：`InvokeCallback` →（`RadialMenu`）`FileCallback` → `Callback`；
- 想让 Agent 用一个方法搞定注册，直接写 `[McpAction]`（见 §5.12），不用手写 `RegisterAction`。

### 5.2 气泡消息

```csharp
host.ShowThought("📌 已置顶", "记事本");        // 直接显示，新消息覆盖当前气泡
host.ShowThought("⚠️ 重要通知", "需要立刻看到", prioritize: true); // 插队：默认 false；true 时打断当前非交互气泡/待显示队列（不打断审批等交互气泡）

host.EnqueueThought(new ThoughtMessage          // 排队播放，不打断前一条
{
    Title = "💬 第一条",
    Text = "重要消息",
    DurationMs = 8000,                          // 默认 5000
});
host.ClearThoughtQueue();                       // 清空未播队列

// 自定义气泡内容：把任意 Avalonia 控件嵌进宠物气泡（保持原宽度），可定时自动收起
// 控件需在 UI 线程创建（插件可用 `await InvokeAsync(() => BuildCard())`）；
// 若当前有等待用户操作的弹窗气泡（审批/确认），本次显示会被忽略，不会打断用户。
host.ShowBubbleContent(cardControl, "📊 额度", TimeSpan.FromSeconds(8)); // 默认 prioritize=false：排队等待当前气泡结束
host.ShowBubbleContent(cardControl, "📊 额度", TimeSpan.FromSeconds(8), prioritize: true); // 主动触发插队，立即显示（不打断交互气泡）
```

### 5.3 宠物动画

```csharp
host.ShowReaction("💰", PetAnimation.Jump);     // 短暂 emoji 反应（默认 Wave）

host.StartAnimation(PetAnimation.Running);      // 持续动画
host.StopAnimation();                           // 恢复待机
host.CancelCurrentTask();                       // 取消当前 RunWithAnimation

// 推荐：RunWithAnimation 自动管理动画 + 可取消 + 异常恢复
await host.RunWithAnimation(PetAnimation.Running, async token =>
{
    for (int i = 0; i < 10; i++)
    {
        token.ThrowIfCancellationRequested();   // 用户点进度环取消时抛出
        await Task.Delay(1000, token);
    }
});
await host.RunWithAnimation(new[] { PetAnimation.Running, PetAnimation.Wave, PetAnimation.Jump },
    async token => { /* 长时间任务在多个动画间轮换 */ });
```

`PetAnimation`（对应精灵图行号）：

| 值 | 行号 | 含义 |
|----|------|------|
| `Idle` | 0 | 待机 / 呼吸 |
| `RunningRight` | 1 | 向右跑（活跃、正面） |
| `RunningLeft` | 2 | 向左跑（返回、取消） |
| `Wave` | 3 | 挥手 / 打招呼 |
| `Jump` | 4 | 跳跃 / 惊喜 |
| `Failed` | 5 | 失败 / 沮丧 |
| `Waiting` | 6 | 等待 |
| `Running` | 7 | 忙碌工作（处理中） |
| `Review` | 8 | 审查代码（阅读、分析） |

### 5.4 对话框

```csharp
// 输入框：取消返回 null
string? input = await host.ShowInputDialog("标题", "占位符", "初始值");

// 确认框：true=确认
bool ok = await host.ShowConfirmDialog("确认删除", "确定要删除吗？");

// 选项/输入框：取消返回 null；返回选中的选项或自定义输入列表
IReadOnlyList<string>? selected = await host.ShowPromptDialog(new PromptDialogConfig
{
    Title = "选择一个操作",
    Description = "可多选，或输入自定义回答。",
    Options =
    [
        new PromptOption { Label = "允许一次", Kind = PromptOptionKind.Primary },
        new PromptOption { Label = "拒绝", Kind = PromptOptionKind.Danger },
    ],
    AllowMultiple = false,
    AllowCustom = true,
    CustomLabel = "自定义回答",
    ConfirmLabel = "提交",
    CancelLabel = "取消",
});

// 自定义交互视图（IDialogView<T>）：返回结果，取消为 default
var chosen = await host.ShowDialogAsync(myDialogView);

// 列表弹窗（见 §7）
await host.ShowListDialog(listConfig);

// 自定义页面（见 §8）：显示插件构建的 Control / 编译型 XAML
await host.ShowCustomViewAsync(view, "页面标题");
```

### 5.5 配置读写

```csharp
host.RegisterConfig(section, Name);        // 初始化时注册配置定义
host.ShowConfigDialog("my_config");        // 按 Key 优先、Title 其次匹配
string? v = host.GetConfig("key");
host.SetConfig("key", "value");
host.SaveConfigValues(new Dictionary<string, string?> { ["key"] = "value" });
host.ConfigValueChanged += (_, key) => { /* 保存后触发的 key */ };
```

### 5.6 多步会话（拖放工作流）

```csharp
ISession? session = host.CurrentSession;     // 当前活跃会话或 null
ISession s = host.StartSession("图片整理");  // 需与同名 PluginAction.Name 一致以便自动激活
```

`ISession`：`Title`、`Status`（气泡中展示）、`Progress`（0~1，-1=不确定进度）、`IsActive`、`Context`（`ConcurrentDictionary<string, object>`）、`Complete()`、`Cancel()`、`OnCompleted`、`OnCancelled`。

### 5.7 日志 / 本地化 / 调度器

```csharp
host.Logger.Info("info");  host.Logger.Warn("warn");  host.Logger.Debug("debug");
host.Logger.Error("error", ex);  host.Logger.LogPath = "...";  // 默认 plugins/logs/
var sub = host.Logger.For("SubSource");

string text = host.Localizer.Get("Localization.Dialogs.Ok");

host.Scheduler.Register("job_id", "0 0 * * *", async () => { }, "描述");            // cron（5 字段 Unix 或 6/7 字段 Quartz）
host.Scheduler.RegisterInterval("job_id", 30, async () => { }, "描述");             // 秒级
host.Scheduler.RegisterInterval("job_id", TimeSpan.FromSeconds(1.5), async () => { }, "描述", runImmediately: false);
host.Scheduler.RegisterOnce("job_id", TimeSpan.FromSeconds(15), async () => { }, "超时恢复");
host.Scheduler.Pause("job_id");  host.Scheduler.Resume("job_id");
host.Scheduler.Unregister("job_id");
List<(string JobId, string Description, bool IsRunning)> jobs = host.Scheduler.GetJobs();
```

> **强制约定**：主程序用内置全局调度器（已替换掉 Quartz.NET），插件只能通过 `host.Scheduler` 或基类 `Scheduler` 访问（jobId 自动加插件前缀，卸载时自动清理）。**禁止**插件自建 `Timer` / `PeriodicTimer` / `DispatcherTimer`，也禁止用 `Task.Delay` 循环做周期任务。任务回调里短暂的 `await Task.Delay(...)`（UI 节奏/重试）允许。

### 5.8 宿主外观与状态（设置类插件用）

```csharp
host.GetAnimationSpeedMs(); host.SetAnimationSpeedMs(120);
host.GetDarkTheme();        host.SetDarkTheme(true);
host.GetLanguage();         host.SetLanguage("en-US");   // 如 zh-CN / en-US；触发 LanguageChanged
host.GetFontFamily();       host.SetFontFamily("...");   // 空字符串恢复默认
host.LanguageChanged += (_, lang) => { };
IReadOnlyList<PluginInfo> loaded = host.LoadedPlugins;
IReadOnlyList<PluginConfigSection> sections = host.PluginConfigSections;
```

`PluginInfo`：`Name`、`Version`、`Description`、`LoadMs`、`InitMs`、`Error`、`IsHealthy`、`Permissions`、`PermissionsText`、`UndeclaredPermissions`、`UndeclaredPermissionsText`。

### 5.9 事件池（交互事件）与事件总线（领域事件）

```csharp
// 方式 A（推荐）：PluginBase.Events，类型 IPluginEvents —— 已自动绑定插件名，卸载时自动反注册
// 第三个参数声明「响应事件占用的效果通道」，用于全局冲突判定：
//   EventChannelCatalog.UiBubble（独占，前台气泡展示）
//   EventChannelCatalog.BackgroundAction（可叠加，后台脚本/任务）
Events.Register(EventNames.PetClicked, new Action(() => { /* 单击宠物 */ }), EventChannelCatalog.UiBubble);
Events.Register(EventNames.PetDoubleClicked, new Action(() => { }));
Events.Register(EventNames.PetHoverEntered, new Action(() => { }), EventChannelCatalog.UiBubble);
Events.Register(EventNames.PetHoverExited, new Action(() => { }), EventChannelCatalog.UiBubble);
Events.Unregister(EventNames.PetClicked);
Events.UnregisterAll();

// 方式 B：直接操作事件池 host.Events（类型 PluginEventPool）—— 必须显式传插件名
host.Events.Register(Name, EventNames.PetHoverEntered, new Action(() => { }), EventChannelCatalog.UiBubble);
host.Events.Unregister(Name, EventNames.PetHoverEntered);
IReadOnlyList<(string PluginName, Delegate Handler)> handlers = host.Events.GetHandlers(EventNames.PetClicked);
host.Events.Publish(EventNames.PetClicked);                // 依次调用所有 Action 订阅者
string merged = host.Events.InvokeCombinedText(EventNames.PetHoverEntered);  // 合并所有 Func<string>
IReadOnlyList<PluginEventConflict> conflicts = host.Events.GetConflicts();   // 当前冲突快照
host.Events.ConflictsChanged += (_, e) => { /* e.Conflicts：事件 + 通道 + 插件列表；文案由宿主本地化 */ };

// 强类型事件总线：有载荷的领域事件，编译期有类型
using var sub = host.Bus.Subscribe<PetClickedEvent>(e => { /* e.At */ });   // host.Bus 是根总线，自己 Dispose
host.Bus.Publish(new PluginWorkDoneEvent("MyPlugin", "done"));
```

> 作用域提醒：构造函数注入的 `IEventBus` 是**插件专属作用域**（订阅归属本插件，卸载时统一解除），优先用它；`host.Bus` 是根总线（订阅不归属插件），`IDisposable` 请用 `using` 持有。

`EventNames`：`PetHoverEntered` = `"pet.hover.entered"`、`PetHoverExited` = `"pet.hover.exited"`、`PetClicked` = `"pet.clicked"`、`PetDoubleClicked` = `"pet.doubleclicked"`（处理器类型 `Action`）。事件池规则：同一插件重复注册同名事件 → 静默覆盖旧处理器；多插件注册同一事件 → 按注册顺序合并生效；是否冲突按「同一事件 + 同一独占效果通道」判断（`EventChannelCatalog`：`UiBubble` 独占、`BackgroundAction` 可叠加；未声明通道归入保守的 `generic` 独占通道），冲突变化通过 `ConflictsChanged` 发布结构化快照，由宿主统一本地化提示，SDK 不再拼中文文案。事件目录与通道显示名见 `EventCatalog` / `EventChannelCatalog`。

事件总线内置载荷：`PetClickedEvent(DateTimeOffset At)`、`PetDoubleClickedEvent(DateTimeOffset At)`、`FilesDroppedEvent(IReadOnlyList<string> Paths, bool Handled)`、`PluginWorkDoneEvent(string PluginName, string Summary)`；插件也可以自定义事件 record 类型。

### 5.10 插件间能力注册表（能力传递，不传凭据）

```csharp
// 提供方：注册 / 注销（在 Cleanup 中注销自己的能力）
// owner 用「稳定」字符串（程序集名常量），不要用会随界面语言变化的 Name，否则切语言后注销不掉
const string Owner = "MyPlugin";
host.Services.Register<IAiChatService>(_aiChatService, Owner);
host.Services.Unregister<IAiChatService>(Owner);   // 只有当前实现仍归 Owner 所有才注销，避免误删后来者

// 使用方：按接口取用，未注册返回 null —— 必须做降级
var ai = host.Services.Get<IAiChatService>();
bool available = host.Services.IsRegistered<IAiChatService>();
```

**AI 能力契约**（`yopet.Sdk.Ai`，由 AgentHubPlugin（Agent 中心 · 订阅额度模块，原 AiQuotaPlugin）注册实现）：

```csharp
public enum AiProviderKind { Chat, Agent }
public sealed record AiProviderInfo(string Id, string Name, string Emoji, AiProviderKind Kind,
    bool Configured, IReadOnlyList<string> Models, string DefaultModel);
public sealed record AiChatMessage(string Role, string Content);
public sealed record AiChatRequest(IReadOnlyList<AiChatMessage> Messages,
    string? ProviderId = null, string? Model = null, double Temperature = 0.2, int TimeoutSeconds = 120);
public sealed record AiChatResult(bool Success, string Content, string ProviderId, string Model, string? Error = null);

public interface IAiChatService
{
    IReadOnlyList<AiProviderInfo> Providers { get; }
    Task<AiChatResult> ChatAsync(AiChatRequest request, CancellationToken cancellationToken = default);
}
```

安全约定：调用方永远拿不到 API Key；用户可在 Quota Board 关闭「允许其它插件调用」；错误信息必须脱敏；调用记录不写消息正文或凭据；`ChatAsync` 失败返回 `Success=false`，不要抛凭据异常。取不到 `IAiChatService` 时要降级（离线模板 / 缓存 / 只读展示）。

来源是**数据驱动**的（Agent 中心 · 订阅额度模块）：`%APPDATA%\yopet\ai-providers.json`（首次启动自动生成带注释模板）可新增 / 逐字段覆盖 / `disabled` 停用 AI 来源 —— `kind=http` 由通用 `HttpChatProvider`（OpenAI 兼容 client）执行，`kind=agent` 由通用 `CliChatProvider`（本机 CLI 子进程）执行；凭据支持 `config:键名` / `env:变量` / `auth:文件#a.b` / 字面量。内置只保留 `opencode-go` / `deepseek` / `agent` 与 `claude` / `codex` / `gemini` / `opencode` 的自动探测条目（`detect: command:xxx` / `path:~/xxx`），新增来源不需要改代码。

### 5.11 文件拖放管线

```csharp
// 新式：自动管线。拖入文件后按 Priority 从大到小依次调用（Priority 大的先执行）；
// 没有处理器认领时，宿主回退到原来的径向菜单行为。
host.RegisterFileHandler(new MyDropHandler());

public sealed class MyDropHandler : IFileDropHandler
{
    public int Priority => 100;
    public bool CanHandle(FileDropContext context)        // 快速判定，不要做耗时 I/O
        => context.Extensions.Contains(".md");
    public async Task HandleAsync(FileDropContext context, CancellationToken ct)
    {
        context.State["step"] = "...";     // 在处理器间传递中间结果
        // ... 处理 context.Paths
        context.Result = "已处理 1 个文件";  // 回填到气泡展示
        context.Handled = true;            // true = 终止后续处理器
    }
}
```

`FileDropContext`：`Paths`、`ItemType`、`Extensions`（小写带点）、`State`（`IDictionary<string, object>`）、`Handled`、`Result`。与 `PluginAction(RadialMenu)` 的区别：管线是自动串联的，径向菜单是用户点选。

### 5.12 声明式 Agent / MCP 动作（`[McpAction]`）

标在插件方法上，宿主在 `InitializeAsync` 之前自动扫描并注册成 `PluginAction(Target = Api)` —— 进 `IPluginCatalog` 给 Agent / MCP 调用，不出现在右键或径向菜单，**不用手写 `RegisterAction`**。

```csharp
using yopet.Sdk;

public class MyPlugin : PluginBase
{
    public MyPlugin(PluginContext context) : base(context) { }

    [McpAction("set_shutdown", Name = "定时关机", Description = "设置 N 分钟后自动关闭电脑", Emoji = "⏻")]
    public async Task<string> SetShutdownAsync(
        [McpParameter("多少分钟后关机")] int minutes,
        [McpParameter("关机原因（可选）")] string? reason = null,
        CancellationToken cancellationToken = default)
    {
        // ... 真正执行
        return $"已设置定时关机：{minutes} 分钟后";
    }
}
```

| 规则 | 说明 |
|------|------|
| 方法 | 实例 / 静态、public / non-public 都行；`async` 或同步都行 |
| 返回值 | `void` / `Task`（无附加信息）、`string` / `Task<string?>` / `ValueTask<string?>`（作为调用结果文本）；其它值 `ToString()` 后返回 |
| 参数绑定 | 按参数名从 `arguments` 字典取值（大小写不敏感）；不传且有默认值用默认值，可空/引用类型缺省为 null，否则抛「缺少必填参数」 |
| 参数类型 | `string` / `bool`（也认 `1`/`0`）/ 整型与浮点 / 枚举（忽略大小写）/ `Guid` / `string[]`（JSON 数组，或换行 / 分号 / 竖线分隔）/ 可空包装 |
| `CancellationToken` | 自动注入 `CancellationToken.None`，不进 schema、不算必填 |
| `[McpAction(key)]` | 稳定动作 ID，为空取方法名；`Name` 为空回退 `Key`，`Description` 给 Agent 看（决定它会不会选这个动作），`Emoji` 可选 |
| `[McpParameter("描述")]` | 参数描述，进 schema 帮 Agent 填对参数 |
| 自动生成的描述符 | `Target = ActionTarget.Api`、`PluginId = 程序集名`、`Parameters = 自动推断的 PluginActionParameter`（类型：`boolean` / `integer` / `number` / `array` / `string`，`Required` 与 `DefaultValue` 自动填） |
| 调用线程 | `Api` 动作经 `IPluginCatalog` 调用时**在调用方线程直接执行**（不强制切 UI 线程）；要碰 UI 请自己 `Dispatcher.InvokeAsync` |
| 失败 | 方法抛异常 → `PluginActionResult(Ok=false, Message=异常消息)`，不会外抛 |
| 生命周期 | 每次初始化（含热重载）重新扫描注册；不用在 `CleanupAsync` 反注册 |

> 不要给同一个方法同时写 `[McpAction]` 和手工 `RegisterAction`（会重复注册同名动作，调用时报「匹配到多个实现」）。

### 5.13 统一插件目录（`IPluginCatalog`）

宿主提供的只读插件目录 + 动作调用服务（`PluginHostImpl` / `HostPluginCatalog` 实现，根容器单例）。构造注入即可使用：

```csharp
public class MyPlugin : PluginBase
{
    private readonly IPluginCatalog _catalog;
    public MyPlugin(PluginContext context, IPluginCatalog catalog) : base(context) => _catalog = catalog;
}
```

```csharp
// 记录类型
public sealed record PluginDescriptor(string Id, string Name, string Version, string Description,
    bool IsHealthy, string? Error, int ActionCount);
public sealed record PluginActionDescriptor(string PluginId, string PluginName, string Id, string Name,
    string Description, string Target, string Group, string Emoji, bool AcceptsArguments,
    IReadOnlyList<PluginActionParameter> Parameters);
public sealed record PluginActionResult(bool Ok, string Message);

public interface IPluginCatalog
{
    IReadOnlyList<PluginDescriptor> GetPlugins();
    IReadOnlyList<PluginActionDescriptor> GetActions(string? plugin = null);
    Task<PluginActionResult> InvokeActionAsync(string action, string? plugin = null,
        IReadOnlyDictionary<string, string?>? arguments = null, CancellationToken cancellationToken = default);
}
```

语义：

- `GetPlugins()`：已加载插件 + 被拒绝的插件（后者 `Id = "rejected:<名称>"`、`IsHealthy = false`、`Error` 写原因）；`ActionCount` 按**归属程序集名**统计；
- `GetActions(plugin)`：`plugin` 可传插件 ID（程序集名）或显示名称，忽略大小写；不传/空白返回全部。`Target` 序列化为 `context_menu` / `radial_menu` / `api`；`Id` = `PluginAction.Key ?? Name`；径向动作若没声明 `files` 参数，会自动补一个必填的 `files`（换行/分号/竖线分隔或 JSON 字符串数组）；`AcceptsArguments` = 有 `InvokeCallback` 或有参数；
- `InvokeActionAsync(action, plugin, arguments, ct)`：先按插件过滤（ID 或名称），再按 `Key ?? Name` 或 `Name` 匹配动作，忽略大小写；
  - 插件找不到 → 返回可用插件列表；动作找不到 → 返回可用动作列表；同名动作匹配多个 → 要求指定 `plugin`；
  - `InvokeCallback` 优先，其次径向动作的 `FileCallback`（参数 `files`），最后无参 `Callback`；
  - `Target = Api` 直接在当前线程执行；其它 Target 经宿主 `IDispatcherService` 切到 UI 线程执行；
  - 任何错误都折叠成 `PluginActionResult(false, 消息)`，不抛异常；
- 其它插件也可以直接调它（不必走 MCP）；Agent 中心的 MCP 模块就是它的第一个消费者。

**MCP 网关（`plugins/AgentHubPlugin/Modules/Gateway`，原 `McpPlugin`）**：把 `IPluginCatalog` 包成 MCP 工具 —— 通用三件套 `list_plugins`、`list_actions {plugin?}`、`invoke_action {plugin?, action, arguments?}`，外加 Agent 中心自带的 `get_quota`（订阅额度摘要）与 `get_agent_status`（各 Agent 是否启用 / 在运行 / 正在工作）；其它插件用 `[McpAction]` 声明的动作（如自动化 `list_program_rules` / `run_program_rule` / `run_script`、待办 `list_todos` / `add_todo` / `update_todo` / `delete_todo`、设置 `get_settings` / `set_setting`）会自动出现在 `list_actions` 并可通过 `invoke_action` 调用；用本机 HTTP Streamable JSON-RPC 暴露（`POST http://127.0.0.1:<port>/mcp`，`GET /health` 健康检查，端口默认 `5188`；可用环境变量 `YOPET_MCP_PORT` 或配置键 `mcp_port` 覆盖；配置键 `hub_mcp_enabled=false` 或旧的 `mcp_enabled=false` 关闭整个服务）。协议层支持 `initialize`、`ping`、`tools/list`、`tools/call` 与通知（无 id 返回 202）。MCP 启动成功后会调用 `AlmaMcpRegistration` 把 `http://127.0.0.1:<port>/mcp`（`transport: streamable-http`）写入 Alma 的 `~/.config/alma/mcp.json`（只维护 `mcpServers.yopet`，写前备份 `.yopet.bak`，保留其它条目；目录不存在或 JSON 非法时跳过），并在 Alma 运行时通过 `/api/mcp-servers` 刷新客户端，让 yopet 出现在 Alma 的 MCP 设置里；Alma 没开则下次启动自动读取。

---

## 6. 配置系统

```csharp
host.RegisterConfig(new PluginConfigSection
{
    Key = "my_config",              // 稳定英文 id（切换语言后 ShowConfigDialog 仍能定位）
    Title = T("ConfigTitle"),
    Emoji = "⚙️",
    Groups = new()                  // 可选：字段分组
    {
        new PluginConfigGroup
        {
            Title = "基本设置",
            Emoji = "🖥️",
            FieldKeys = { "my_name", "my_count" },   // 引用 Fields 里的 Key
        },
    },
    Fields = new()
    {
        new() { Key = "my_name", Label = "名称", Type = PluginConfigFieldType.String, DefaultValue = "默认值", Placeholder = "请输入名称", Description = "说明" },
        new() { Key = "my_count", Label = "次数", Type = PluginConfigFieldType.Number, DefaultValue = "10", MinValue = 1, MaxValue = 100 },
        new() { Key = "my_enabled", Label = "启用", Type = PluginConfigFieldType.Boolean, DefaultValue = "true" },
        new() { Key = "my_mode", Label = "模式", Type = PluginConfigFieldType.Dropdown, DefaultValue = "auto",
                Options = new() { new() { Label = "自动", Value = "auto" }, new() { Label = "手动", Value = "manual" } } },
        new() { Key = "my_path", Label = "文件路径", Type = PluginConfigFieldType.FilePath, FileFilter = "图片文件|*.png;*.jpg|所有文件|*.*" },
        new() { Key = "my_dir", Label = "目录", Type = PluginConfigFieldType.FolderPath },
        new() { Key = "my_notes", Label = "备注", Type = PluginConfigFieldType.TextArea, TextAreaRows = 4 },
        new() { Key = "my_cron", Label = "定时", Type = PluginConfigFieldType.CronExpression, CronPresets = new() { new() { Label = "每小时", Value = "0 * * * *" } } },
        new() { Key = "my_color", Label = "颜色", Type = PluginConfigFieldType.Color },
    },
    Validate = values =>            // 保存前校验：返回空列表 = 通过
    {
        var errors = new List<string>();
        if (string.IsNullOrEmpty(values.GetValueOrDefault("my_name"))) errors.Add("名称不能为空");
        return errors;
    },
    // HideFromSettings = true,     // 可设为 true 从统一设置页隐藏（内部编辑表单用）
}, Name);
```

字段类型：`String`、`Password`、`Number`、`Boolean`、`Dropdown`、`FilePath`、`FolderPath`、`TextArea`、`CronExpression`、`Color`。
`PluginConfigSection` 还有 `PluginName`（宿主自动填充）、`HideFromSettings`。

**稳定 Key 很重要**：`ShowConfigDialog` 按 `PluginConfigSection.Key` 优先匹配，其次 `Title`；注册时设英文 `Key`，回调里用 `Key` 定位，不要用运行时 `T()` 拼标题（切语言后会失配打不开）。

---

## 7. 列表弹窗（ListDialogConfig）

```csharp
var config = new ListDialogConfig
{
    Title = "脚本管理器",
    Emoji = "🐍",
    Width = 320,                          // 默认 320
    LayoutMode = ListDialogLayoutMode.Table,
    EmptyTitle = "暂无脚本",
    EmptyDescription = "把脚本拖进宠物即可添加",
    ShowSkeleton = false,                 // 慢 IO 数据源可开启骨架占位

    DataSource = () => Task.FromResult(new List<Dictionary<string, string>>
    {
        new() { ["name"] = "hello.py", ["desc"] = "Hello World", ["status"] = "🟢" },
    }),                                   // 与 Items 互斥，DataSource 优先

    Columns = new()
    {
        new() { Key = "name", Header = "名称", Width = 120 },
        new() { Key = "desc", Header = "描述", Type = ListColumnType.Editable,
                OnCellEdit = async (row, newValue) => { /* 保存 */ } },
        new()
        {
            Key = "actions", Header = "操作", Type = ListColumnType.Action,
            RowActions = new()
            {
                new() { Label = "运行", Emoji = "▶", Callback = row => { /* row["name"] */ return Task.CompletedTask; } },
                new()
                {
                    Label = "更多", Emoji = "⚙️", Type = ListRowActionType.Dropdown,
                    Children = new()
                    {
                        new() { Label = "编辑", Emoji = "📝", Callback = async row => { } },
                        new() { Label = "删除", Emoji = "🗑", Callback = async row => { } },
                    },
                },
            },
        },
    },
    ToolbarActions = new()
    {
        new() { Label = "刷新", Emoji = "🔄", Callback = async () => { config.NotifyDataChanged(); return; } },
    },
};

await host.ShowListDialog(config);
```

- 列类型：`ListColumnType.Text` / `Editable` / `Action`；`Width = double.NaN` 表示自动宽度。
- 行操作：`ListRowAction` 支持 `Compact`（只显示图标）、`Type = Button / Dropdown`、`Children`、`Tooltip`。
- 工具栏：`ListToolbarAction` 支持 `Type = Button / Dropdown`、`IsPrimary`、`Children`、`Callback`。
- 数据变更：从任意线程调用 `config.NotifyDataChanged()` 即可刷新列表。
- 卡片网格：`LayoutMode = ListDialogLayoutMode.CardGrid`、`CardTextKey`、`CardFallbackEmoji`、`CardImageProvider = row => path`、`OnCardClick = async row => true/false`（true=关闭并选中）。

---

## 8. 插件自定义页面（编译型 XAML 或代码构建 Control）

```csharp
// 页面由插件自己创建，宿主只负责在弹窗中展示；点弹窗外部可关闭
await host.ShowCustomViewAsync(new MyPanel(), "我的面板");
await host.ShowCustomViewAsync(view, null);   // 页面自带标题时可传 null
```

约束（详见 `docs/plugin-custom-ui-guideline.md`）：
- 插件页面继承 `yopet.UI.Components.YopetPageView`（`UserControl` 派生）而不是 `UserControl`：默认宽 300 DIP、字体跟随 `AppFontFamily`、图标按钮/字号/间距等规范在基类里，不用每次写 `Width = 300`；需要别的宽高重写 `PageWidth` / `PageHeight`。`.axaml` 页面把根节点写成 `<ui:YopetPageView xmlns:ui="clr-namespace:yopet.UI.Components;assembly=yopet.UI">`；
- 所有尺寸用 DIP，DPI 缩放由 Avalonia 自动处理（`app.manifest` 已声明 PerMonitorV2），基类会按屏幕工作区钳制最大宽高；
- 插件 csproj **必须显式引用 `Avalonia`（12.1.4）**，`.axaml` 才会编译；
- 宿主不按 `avares://` 加载插件资源；页面实例走 `Factory` 方法由插件创建；
- 关闭后释放页面引用，否则热重载卸载会超时。

自定义交互视图可用 `IDialogView<T>` + `host.ShowDialogAsync<T>(dialog)`：

```csharp
public interface IDialogView
{
    Control View { get; }
    DialogViewOptions Options { get; }
    void Cancel();
}
public interface IDialogView<T> : IDialogView
{
    Task<T?> Result { get; }
}
public enum DialogPresentation { Window, Bubble } // Window = 默认独立弹窗；Bubble = 嵌进宠物气泡
public sealed class DialogViewOptions { public bool ShowClose { get; init; } = true; public Func<double>? BottomInset { get; init; } public DialogPresentation Presentation { get; init; } public string? BubbleTitle { get; init; } }
```

`DialogChrome` 提供附加属性（`Inset`、`HostDragBar`、`CloseTop`、`ButtonInset`），用于自定义视图标题行与宿主关闭按钮对齐。`Presentation = DialogPresentation.Bubble` 时不另开窗口，把 `IDialogView.View` 直接嵌进宠物气泡（气泡此时是通用内容宿主，可放任意控件，保持原气泡宽度；`ShowClose`/`BottomInset` 不生效；新内容顶替旧内容时会调用旧弹窗的 `Cancel`）。`BubbleTitle` 不为空时复用气泡原生标题行显示标题（独立于思考气泡标题，字体/位置与原气泡一致），视图内部不要再画一遍标题。`AgentApprovalConfig` 是权限审批弹窗配置模型；宿主不提供固定审批视图，由插件自行实现 `IDialogView<string?>` 呈现（参考 `plugins/AgentHubPlugin/Modules/Hooks/Views/AgentApprovalView.cs`，走气泡内显示）。

---

## 9. 多语言（i18n）

- 词条库统一放在主程序 `yopet/I18n/`：`zh-CN.json`、`en-US.json`，新增词条必须**同时**补两种语言；
- key 命名：`Localization.<插件名>.<类别>.<名称>`，如 `Localization.SettingPlugin.AutoStart.Label`；
- **禁止**插件内另建语言文件再注册（Lang.Avalonia 对同一 `cultureName` 覆盖式合并）；
- `PluginBase.T("Name")` 自动补 `Localization.<程序集名>.` 前缀；非 PluginBase 场景用注入的 `ILocalizer.Get("Localization....")`；静态/UI 类可用进程级 `Localization.T(key)`；
- 一个程序集里承载多个模块（或沿用旧词条前缀）时，用 `ILocalizer.For("Localization.旧前缀")` 取子本地化器，别依赖默认前缀；
- 不要直接访问静态 `I18nManager`；
- 右键菜单动作的语言刷新用 `PluginAction.Display = LocalizedDisplay.Of(name: () => T("..."), group: ..., description: ...)`（每次渲染求值，字段为 null 回退静态字符串）。
- Agent / MCP 看到的是 `PluginAction.Key`（不是本地化名称）—— `Key` 用稳定英文，不随语言变化；`[McpAction]` 的 `Name` / `Description` 会被 Agent 直接读到，建议给中英都说得清的短句或按当前语言取 `T(...)`。

---

## 10. 完整示例参考（`plugins/` 下）

| 插件 | 主要特性 |
|------|---------|
| `TodoPlugin/` | 自定义页面 `ShowCustomViewAsync`、`host.Services.Get<IAiChatService>()`、配置、复杂列表 |
| `AutomationPlugin/` | 多模块插件、列表弹窗（下拉操作）、配置分组、定时任务、进程/脚本执行 |
| `AgentHubPlugin/` | Agent 中心（原 `AgentHooksPlugin` + `AiQuotaPlugin` + `McpPlugin` 三合一）：三页签 `ShowCustomViewAsync` 页面、`ShowPromptDialog`（权限/提问）、`ConfigValueChanged` 启停 Provider、`IAiChatService` 能力提供方（`Services.Register`，owner 用稳定常量）、定时调度、`SupportedPlatforms = All`（Agent 探测走跨平台 `CliLocator`，仅 Reasonix 钩子脚本仍限 Windows）、Agent 活动监测数据驱动（`%APPDATA%\yopet\agent-hooks.json`，内置默认 + 用户按 id 覆盖/追加/禁用；身份/识别/事件来源/钩子接入事件与路径都来自目录，代码只留 `hooks.kind` 适配器：claude-settings / alma-hooks / dsh-cordis / opencode-plugin / reasonix-windows），5 个 Agent（Reasonix / Claude Code / opencode / Alma / DeepSeek Harness），识别到即自动接入钩子、构造注入 `IPluginCatalog`、本机 HTTP JSON-RPC MCP 网关（`McpPlugin.Protocol` / `Tools` / `Transport` 三层拆分，可单测）、`[McpAction]` 暴露 `get_quota` / `get_agent_status`、模块开关 `hub_hooks_enabled` / `hub_quota_enabled` / `hub_mcp_enabled` |
| `EbookReaderPlugin/` | 自定义页面、文件读取 |
| `ImagePickerPlugin/` | 多步会话 `StartSession`（文件流转） |
| `PinTopPlugin/` | `ShowListDialog`、平台守卫（Windows） |
| `MailToMarkdownPlugin/` | 文件转换 |
| `HealthReminder/` | 调度器、配置监听、最简单的插件结构 |
| `SettingPlugin/` | 统一设置页（`ShowCustomViewAsync`）、宿主设置 `IHostSettings` 类 API |
| `SystemUsagePlugin/` | 事件池 `Events.Register(..., EventChannelCatalog.UiBubble)`、触发方式配置（默认单击，可切换双击/悬浮）、`ConfigValueChanged` 动态切换订阅、双栏占用卡片 |

> 目录里还有 `ApiUsagePlugin/`、`DeepSeekPlugin/`、`ProgramSchedulerPlugin/`、`ScriptManagerPlugin/`、`XamlDemoPlugin/` 等旧文件夹，已不在 `yopet.sln` 里（未参与构建，无 `[Plugin]`），不要拿它们当参考。

---

## 11. 最佳实践与避坑

**开发流程**
1. **使用 `RunWithAnimation`** 代替手动 `StartAnimation` / `StopAnimation`，循环里检查 `token.ThrowIfCancellationRequested()`；
2. **配置默认值**合理，用户不改也能用；订阅 `ConfigValueChanged` 即时生效；
3. **`EnqueueThought`** 呈报多条消息，不要互相覆盖；
4. **构造函数注入 `PluginContext`**，直接用基类 `Logger` / `Localizer` / `Scheduler` / `Config` / `Dispatcher` / `Events`，不要自己从 host 重建；
5. **长任务**给进度/状态提示，允许取消；
6. **配置注册用稳定 `Key`**，`ShowConfigDialog` 也传 `Key`；
7. **定时任务一律走 `Scheduler`**（禁止自建 Timer）；
8. **插件之间只传能力**（`host.Services`），不传 Key/Token；取不到能力必须降级；
9. **`Events` 与注入的 `IEventBus`** 订阅随插件卸载自动解除；`host.Bus` 是根总线要自己 `Dispose`；自己新建的非托管资源在 `CleanupAsync` 释放；
10. **务必 try/catch 所有回调**——同进程运行，异常会拖垮整个应用；
11. **给 Agent 用的动作**：能用 `[McpAction]` 就别手写 `RegisterAction`；`Key` 用稳定英文，`Description` 写清「做什么、什么时候用」，参数写 `[McpParameter]` 描述——Agent 只看这些挑工具；
12. **声明 `SupportedPlatforms`**，别让只能在 Windows 跑的插件在别的系统上装成「已加载但啥也不干」；
13. **程序集名不要随便改**：它是 `IPluginCatalog` 的插件 ID，也是本地化默认前缀和 rejected 记录的主键。

**产品原则**（`docs/product-principles.md`，评审准入项）
- 设置页可见字段 ≤ 5 个，其余靠默认值；文案说人话，空状态给下一步提示；
- 共享能力必须有用户开关并说明影响；UI / 日志 / 气泡 / 错误信息里不得出现密钥；
- 网络/AI 失败要能退回本地逻辑并告知用户；
- 数据写入用临时文件 + 原子替换，异常不破坏已有数据；
- 中文 / 英文文案齐全。

**兼容性坑**
- `IPluginHost` 的新成员必须加在接口自身，不能把旧成员挪到基接口（会造成已编译插件 `Method not found`）；
- 插件依赖的 Avalonia / Arc 版本需与主程序保持一致（当前 Avalonia 12.1.4，Arc 0.4.0-preview.1），且由中央包管理统一给版本，csproj 里不要再写 `Version`；
- 插件 DLL 复制到 `yopet/bin/<Config>/net10.0/plugins/` 后被扫描加载；同一个 DLL 里的多个 `IPlugin` 类都会被加载；
- 本快照新增的公开面：`IPluginCatalog`（`PluginDescriptor` / `PluginActionDescriptor` / `PluginActionResult` / `PluginActionParameter`）、`[McpAction]` / `[McpParameter]`、`ActionTarget.Api`、`PluginAction.Key` / `PluginId` / `Parameters` / `InvokeCallback`、`PluginPlatforms` + `[Plugin(SupportedPlatforms = ...)]`、`PluginBase.InvokeAsync(...)`、`IDispatcherService.CheckAccess()`、`IHostSettings` 的字体读写。旧插件不受影响，重新编译即可。
