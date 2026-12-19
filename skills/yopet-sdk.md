# yopet Plugin SDK 开发指南

yopet（前身 MyPersonalTool）是一个基于 **Avalonia 12** 的跨平台桌面宠物应用（.NET 10，Windows / macOS / Linux）。
插件是独立的 .NET 10 类库，引用 `yopet.Sdk`，放进程序的 `plugins/` 目录后由宿主在启动时热加载。

- 源码仓库：`D:\A_MyFile\Backend\yopet`
  - `yopet.Sdk/` — 插件唯一需要引用的程序集（命名空间 `yopet.Sdk`）
  - `yopet.Core/` — 共享模型（`ItemType`、`LocalizedDisplay`、`PluginInfo` 等）
  - `plugins/<XxxPlugin>/` — 内置插件源码，可作参考
  - `docs/` — 设计文档（`product-principles.md`、`plugin-custom-ui-guideline.md` 等）
  - `yopet/I18n/zh-CN.json`、`en-US.json` — 统一词条库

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
├── Hosting/        PluginBase、PluginContext、PluginAttribute、PluginPermissions
├── Interfaces/     IPlugin、IPluginHost、IPluginLogger、ILocalizer、IPluginScheduler、
│                   IPluginConfig、IPluginEvents、ISession
│   └── Host/       能力视图接口：IPluginServices、IPluginActionRegistry、IPluginConfigHost、
│                   IPetSurface、IPluginDialogHost、IPluginSessionHost、IHostSettings
├── Configuration/  PluginConfigSection / Field / FieldType / Group / Option
├── Events/         PluginEventPool、EventNames、PluginEventScope、IEventBus、NullPluginEvents
├── Files/          IFileDropHandler、FileDropContext
├── Ai/             AiProviderInfo、AiChatMessage、AiChatRequest、AiChatResult、IAiChatService
├── UI/             PluginAction、PetAnimation、ThoughtMessage、PromptDialogConfig、
│                   ListDialogConfig / ListColumn / ListRowAction / ListToolbarAction、
│                   IDialogView、DialogViewOptions、DialogChrome、AgentApprovalConfig
├── Scheduling/     NullPluginScheduler
├── Logging/        NullPluginLogger
└── Localization/   Localization
```

**依赖链**：插件 → `yopet.Sdk` → `yopet.Core`（`ItemType`、`LocalizedDisplay`、`PluginInfo` 等模型）+ `Lang.Avalonia`。

**加载机制**：
- 宿主扫描 `plugins/` 目录下每个 `*.dll`，每个 DLL 在独立的可卸载 `AssemblyLoadContext(isCollectible: true)` 中加载（支持热重载）；
- 扫描程序集中所有非抽象、实现了 `IPlugin` 的类，用 `ActivatorUtilities` 构造（可 DI 注入 `PluginContext` 及宿主服务）并调用 `InitializeAsync(host)`；
- 单个插件初始化失败只影响它自己（宿主记录 `PluginInfo.Error`）；
- 插件运行在主进程内，**异常会拖垮整个应用 —— 回调里务必自行 try/catch**。

---

## 2. 快速开始

### 2.1 项目文件

```xml
<!-- plugins/MyPlugin/MyPlugin.csproj -->
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\..\yopet.Sdk\yopet.Sdk.csproj" />
    <!-- 需要在插件里写编译型 XAML / 自定义页面时：显式引用 Avalonia，版本与主程序一致（12.1.4） -->
    <PackageReference Include="Avalonia" Version="12.1.4" />
    <!-- 可选：Arc 控件库（已有插件在用） -->
    <PackageReference Include="TKCode.Arc" Version="0.4.0-preview.1" />
  </ItemGroup>
  <!-- 构建后复制 DLL 到主程序 plugins/ 目录 -->
  <Target Name="CopyToPlugins" AfterTargets="Build">
    <MakeDir Directories="..\..\yopet\bin\$(Configuration)\net10.0\plugins" />
    <Copy SourceFiles="$(OutputPath)$(AssemblyName).dll"
          DestinationFolder="..\..\yopet\bin\$(Configuration)\net10.0\plugins" />
  </Target>
</Project>
```

注意：
- 主程序实际目标框架是 `net10.0`，Avalonia 版本 **12.1.4**；
- 只用 SDK（气泡、动作、配置、调度、弹窗）时不需要引用 Avalonia；写 `.axaml` 或 `Control` 自定义页面时必须显式引用 `Avalonia`（`Lang.Avalonia` 的依赖把 Build 目标 exclude 掉了，不显式引用会导致 `No precompiled XAML found`）。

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

`IPlugin` 接口（非 PluginBase 实现者需要自己实现）：`Name`、`Version`、`Description`、`InitializeAsync(IPluginHost)`、`CleanupAsync()`。

### 配置注入的其它宿主服务

需要宿主其它服务（如 `IPetdexService`）时直接在构造函数里追加参数，宿主会通过 `ActivatorUtilities` 注入：

```csharp
public MyPlugin(PluginContext context, IPetdexService petdex) : base(context) { }
```

---

## 4. `[Plugin]` 特性与权限声明

```csharp
[Plugin("插件显示名", Version = "1.0.0", Description = "功能描述",
    Permissions = PluginPermissions.Filesystem | PluginPermissions.Network | PluginPermissions.Ui)]
public class MyPlugin : PluginBase { }
```

`Version` 默认 `"1.0.0"`，`Description` 可选，会被 `PluginBase.Description` 自动读取。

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
    Name = "查询余额",
    Emoji = "💰",
    Description = "查询 API 余额",
    Group = "🔑 我的服务",              // 同 Group 在右键菜单中折叠
    Target = ActionTarget.ContextMenu,   // ContextMenu / RadialMenu
    Callback = async () => { /* ... */ },
    // FileCallback = async paths => { /* RadialMenu 用 */ },
    // AcceptType = ItemType.Both,       // File / Folder / Both
    // FileExtensions = new[] { ".txt", ".md" },
    // CanActivate = true,               // 允许设为默认拖放操作
    // Display = LocalizedDisplay.Of(...) // 动态名称/分组/描述（切语言即时刷新）
});

host.UpdateActionName("旧名称", "新名称");  // 动态更新已注册动作的显示名称
```

| Target | 出现位置 | 回调 |
|--------|---------|------|
| `ActionTarget.ContextMenu` | 右键宠物菜单 | `Callback: Func<Task>` |
| `ActionTarget.RadialMenu` | 拖放文件弹出的径向菜单 | `FileCallback: Func<string[], Task>` |

`PluginAction` 关键属性：`Name`、`Emoji`、`Description`、`Group`、`Display`（`LocalizedDisplay?`）、`Target`、`FileExtensions`、`AcceptType`、`Callback`、`FileCallback`、`CanActivate`。

### 5.2 气泡消息

```csharp
host.ShowThought("📌 已置顶", "记事本");        // 直接显示，新消息覆盖当前气泡

host.EnqueueThought(new ThoughtMessage          // 排队播放，不打断前一条
{
    Title = "💬 第一条",
    Text = "重要消息",
    DurationMs = 8000,                          // 默认 5000
});
host.ClearThoughtQueue();                       // 清空未播队列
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
// 事件池：宿主定义的交互事件，按事件名注册（同一插件重复注册会覆盖旧处理器；多插件共存会提示）
host.Events.Register(EventNames.PetClicked, new Action(() => { /* 单击宠物 */ }));
host.Events.Register(EventNames.PetDoubleClicked, new Action(() => { }));
host.Events.Register(EventNames.PetHoverEntered, new Action(() => { }));
host.Events.Register(EventNames.PetHoverExited, new Action(() => { }));
host.Events.Unregister(EventNames.PetClicked);
host.Events.UnregisterAll();

// 强类型事件总线：有载荷的领域事件，编译期有类型，订阅随插件卸载自动解除
using var sub = host.Bus.Subscribe<PetClickedEvent>(e => { /* e.At */ });
host.Bus.Publish(new PluginWorkDoneEvent("MyPlugin", "done"));
```

`EventNames`：`PetHoverEntered` = `"pet.hover.entered"`、`PetHoverExited` = `"pet.hover.exited"`、`PetClicked` = `"pet.clicked"`、`PetDoubleClicked` = `"pet.doubleclicked"`（处理器类型 `Action`）。

事件总线内置载荷：`PetClickedEvent(DateTimeOffset At)`、`PetDoubleClickedEvent(DateTimeOffset At)`、`FilesDroppedEvent(IReadOnlyList<string> Paths, bool Handled)`、`PluginWorkDoneEvent(string PluginName, string Summary)`；插件也可以自定义事件 record 类型。

### 5.10 插件间能力注册表（能力传递，不传凭据）

```csharp
// 提供方：注册 / 注销（在 Cleanup 中注销自己的能力）
host.Services.Register<IAiChatService>(_aiChatService, Name);
host.Services.Unregister<IAiChatService>(Name);

// 使用方：按接口取用，未注册返回 null —— 必须做降级
var ai = host.Services.Get<IAiChatService>();
bool available = host.Services.IsRegistered<IAiChatService>();
```

**AI 能力契约**（`yopet.Sdk.Ai`，由 AiQuotaPlugin / Quota Board 注册实现）：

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
public sealed class DialogViewOptions { public bool ShowClose { get; init; } = true; public Func<double>? BottomInset { get; init; } }
```

`DialogChrome` 提供附加属性（`Inset`、`HostDragBar`、`CloseTop`、`ButtonInset`），用于自定义视图标题行与宿主关闭按钮对齐。`AgentApprovalConfig` 是权限审批弹窗配置模型。

---

## 9. 多语言（i18n）

- 词条库统一放在主程序 `yopet/I18n/`：`zh-CN.json`、`en-US.json`，新增词条必须**同时**补两种语言；
- key 命名：`Localization.<插件名>.<类别>.<名称>`，如 `Localization.SettingPlugin.AutoStart.Label`；
- **禁止**插件内另建语言文件再注册（Lang.Avalonia 对同一 `cultureName` 覆盖式合并）；
- `PluginBase.T("Name")` 自动补 `Localization.<程序集名>.` 前缀；非 PluginBase 场景用注入的 `ILocalizer.Get("Localization....")`；静态/UI 类可用进程级 `Localization.T(key)`；
- 不要直接访问静态 `I18nManager`；
- 右键菜单动作的语言刷新用 `PluginAction.Display = LocalizedDisplay.Of(name: () => T("..."), group: ..., description: ...)`（每次渲染求值，字段为 null 回退静态字符串）。

---

## 10. 完整示例参考（`plugins/` 下）

| 插件 | 主要特性 |
|------|---------|
| `TodoPlugin/` | 自定义页面 `ShowCustomViewAsync`、`host.Services.Get<IAiChatService>()`、配置、复杂列表 |
| `AiQuotaPlugin/` | 额度看板、`IAiChatService` 能力提供方（`Services.Register`）、定时调度、网络 |
| `AutomationPlugin/` | 多模块插件、列表弹窗（下拉操作）、配置分组、定时任务、进程/脚本执行 |
| `AgentHooksPlugin/` | `ShowDialogAsync` + `IDialogView<T>`、`ShowCustomViewAsync`、列表刷新 |
| `EbookReaderPlugin/` | 自定义页面、文件读取 |
| `HealthReminder/` | 调度器、配置监听、最简单的插件结构 |
| `SettingPlugin/` | 统一设置页（`ShowCustomViewAsync`）、宿主设置 `IHostSettings` 类 API |
| `SystemUsagePlugin/` | 事件池 `Events.Register(EventNames.PetHoverEntered, ...)`、悬浮展示 |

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
9. **`Events` / `Bus` 订阅**随插件卸载自动解除；自己新建的非托管资源在 `CleanupAsync` 释放；
10. **务必 try/catch 所有回调**——同进程运行，异常会拖垮整个应用。

**产品原则**（`docs/product-principles.md`，评审准入项）
- 设置页可见字段 ≤ 5 个，其余靠默认值；文案说人话，空状态给下一步提示；
- 共享能力必须有用户开关并说明影响；UI / 日志 / 气泡 / 错误信息里不得出现密钥；
- 网络/AI 失败要能退回本地逻辑并告知用户；
- 数据写入用临时文件 + 原子替换，异常不破坏已有数据；
- 中文 / 英文文案齐全。

**兼容性坑**
- `IPluginHost` 的新成员必须加在接口自身，不能把旧成员挪到基接口（会造成已编译插件 `Method not found`）；
- 插件依赖的 Avalonia / Arc 版本需与主程序保持一致（当前 Avalonia 12.1.4，Arc 0.4.0-preview.1）；
- 插件 DLL 复制到 `yopet/bin/<Config>/net10.0/plugins/` 后被扫描加载；同一个 DLL 里的多个 `IPlugin` 类都会被加载。
