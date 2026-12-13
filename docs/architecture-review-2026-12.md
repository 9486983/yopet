# yopet 架构现状与目标（2026-12-13 勘察报告）

> 分支：`feature/architecture-v2`（从 `master` 拉出）
> 基线：`dotnet build yopet.sln -c Debug` → 0 warning / 0 error（.NET SDK 10.0.403，net10.0）
> 勘察范围：全部 18 个工程、26,165 行 C#、3 个 axaml、docs/ 现有设计文档

## 执行进度（本分支已落地）

| 项 | 状态 | 证据 |
| --- | --- | --- |
| 配置原子写 + 合并落盘 + 源生成序列化 | ✅ | `ConfigService.cs` |
| 日志落点改 `%LocalAppData%`、批量 flush、失败不影响调用方 | ✅ | `LoggerService.cs` |
| 气泡队列改 `Channel`（去掉 500ms 忙等） | ✅ | `PluginHostImpl.cs` |
| `RunWithAnimation` 结构化、重入安全、UI 线程安全 | ✅ | `PluginHostImpl.cs` + `App.axaml.cs` |
| 精灵图零编解码（去掉 PNG 二次编码 + 72 次 SKBitmap 分配） | ✅ | `SpritesheetView.cs` |
| 进度环改 `RenderTransform`（不再触发布局） | ✅ | `PetWindow.axaml.cs` |
| Quartz.NET → 内置调度器（-3.7MB、无线程池、无同步阻塞） | ✅ | `SchedulerService.cs` + `Scheduling/CronSchedule.cs` |
| cron / 调度器测试 | ✅ | `tests/yopet.Tests`（26 项） |
| 精灵图 headless UI 测试（Avalonia.Headless） | ✅ | 顺带发现并修掉「属性赋值顺序不同导致精灵图静默加载失败」的旧 bug |
| CI 流水线（build `-warnaserror` + test） | ✅ | `.github/workflows/ci.yml` |
| 全解决方案 0 warning / 0 error | ✅ | 顺手清掉电子书插件的两处死代码 |
| `IPluginHost` 按职责拆成 7 个接口 | ✅ | `yopet.Sdk/Interfaces/Host/*` |
| 删除死代码（ActivityMonitor / IActivityMonitor / AgentEvent） | ✅ | — |
| 滚动条高频路径去掉视觉树遍历 | ✅ | `App.axaml.cs` |
| 发布启用 ReadyToRun（可 `-NoReadyToRun` 关闭） | ✅ | `installer/pack.ps1` |
| 扩展模型 v2：文件拖放管线（CoR） | ✅ | `yopet.Sdk/Files/*`、`PluginHostImpl.RunFileHandlersAsync`、`PetWindow.OnDrop` 回退逻辑 |
| 扩展模型 v2：强类型事件总线（带作用域、卸载自动解除） | ✅ | `yopet.Sdk/Events/IEventBus.cs`、`PluginEventBus`、`ScopedEventBus` |
| 插件健康信息（加载/初始化耗时、失败原因） | ✅ | `PluginInfo` + 插件列表新增「状态」列 |
| 配置 schema 版本 + 迁移链 | ✅ | `AppConfig.SchemaVersion`、`ConfigMigrations` |
| 插件失败隔离（回调异常边界、SDK 不匹配诊断） | ✅ | `PluginCallbacks`、`PluginLifecycleManager` |
| UI 归一：删 FluentTheme | ✅ 已删除 | 核心 UI 与插件的原生可模板化控件只有 `ScrollViewer`；守卫测试 `ScrollViewerThemeTests` |
| UI 归一：自绘区字号 token 化 | ✅ | 核心 UI 硬编码 `FontSize` 由 7 处降到 0，全部走 `ArcTokens.Bind(...TypeXS/TypeSM)` |
| UI 归一：弹窗外壳 | ✅ 已核实本就是 1 套 | 5 个弹窗类型共用 `YopetDialogCard` + `ShowDialogOn` |
| UI 归一：自建组件改名去撞名 | ✅ | `YopetDialogCard` / `YopetSurface` / `YopetActions` |
| 插件权限声明（声明 + 加载日志 + 列表列） | ✅ | `PluginPermissions`、`[Plugin(Permissions=...)]`、10 个插件已声明 |
| 插件权限**静态核验**（元数据扫描 vs 声明） | ✅ | `PluginPermissionAudit`：检测 Process/Filesystem/Network/Clipboard 引用，未声明即告警 |
| 插件权限**准入闸门**（Off / Warn / Block） | ✅ | `PermissionPolicy=Block` 时未声明即拒绝加载；实测额度插件被拦、动作数 7→6 |
| UI 归一：弹窗外壳属性改 `StyledProperty` | ✅ | XAML 里赋 `Title/Body/Actions/Compact` 现在真的生效（之前是 CLR 属性会被静默忽略） |
| UI 归一：弹窗 XAML 化（确认框 / 输入框） | ✅ | `ConfirmDialogView.axaml`、`InputDialogView.axaml`（ViewModel + 编译绑定），3 项 headless 测试 |
| UI 归一：`ListDialog` 全 MVVM | ✅ | `ListDialogView.axaml`：`ItemsControl` + `DataTemplate` 渲染行/卡片，空状态与骨架屏靠绑定切换；VM 在 `ListDialogModels.cs` |
| UI 归一：手搓布局容器 **19 → 0** | ✅ | `HorizontalActions` / `DialogScaffoldView` / `TextStack` / `StatusFrame` / `RadialMenuItemView` / `RadialMenuTipView` 全部 XAML 化；守卫测试配额已清零 |
| UI 归一：`UnifiedSettingsView` 全模板化 | ✅ | 分组循环 + **字段级控件也由 DataTemplate 创建**（9 种字段模板）；值走双向绑定，`Read()` 回写配置，有「控件→VM→保存」断言 |
| 日志健壮性 | ✅ | 写入改用 `FileShare.ReadWrite`；主文件被独占时退到 `%TEMP%/yopet/logs`（原来静默丢日志） |
| 工程清单与插件目录对齐 | ✅ | `SystemUsagePlugin` 已入 sln；删除无源码的 `plugins/JoyConMouse`、`plugins/PythonScriptPlugin` 残留产物（20MB）；输出插件 12 个，不再加载无本地化名的旧 dll |

---

## 0. 一句话结论

**底子是对的，但四条要求都只完成了一半。**

分层（Core / Sdk / Services / ViewModels / UI / App）、每插件独立 `AssemblyLoadContext`、`PluginContext` 聚合注入、`ScopedPluginScheduler` 的 jobId 前缀隔离——这些是合格甚至不错的部分，不该推倒。

真正的问题在四个地方：

1. **扩展点太窄**：插件只能"注册菜单动作 + 声明配置表单 + 订阅 4 个字符串事件"。想做文件处理管线、后台任务、数据源、面板、命令面板，一个都插不进去。
2. **扩展成本太高**：每个插件工程都要手抄一遍 csproj 模板（`CopyToPlugins` target、`CopyLocalLockFileAssemblies`、Avalonia/Arc 版本号），还各自把整棵依赖树拷进 `plugins/`。
3. **UI 已经用上了 Arc 组件，但还差"单一来源"**：Arc 的 Button/Input/Select/Switch/Checkbox/Textarea/DropdownMenu/MenuSurface/EmptyState/Skeleton/Card/ActionSwap 都在用（XAML 里 36 个 `arc:Button`，代码里约 70 个实例），token 也已大量使用。真实问题只有两条：`FluentTheme` 仍然注册（原生控件仍走 Fluent 皮肤，且实测**暂时删不掉**）、主要页面用 C# 手写而非 XAML。
（弹窗外壳本来就是一套：5 个弹窗类型都走 `YopetDialogCard` + `ShowDialogOn`；自建的 `Arc*` 已改名 `Yopet*`。）
4. **性能上没有一处是"高级范式"，全是可量化浪费**：Quartz.NET 只用来跑几个 cron（3.7 MB dll + 自有线程池），且所有调度 API 都是 `lock` + `.GetAwaiter().GetResult()` 同步阻塞；配置每改一个键就全量序列化写盘；精灵图加载要"解码 → 再编码 PNG → 再解码"；进度环用 16 ms `DispatcherTimer` 改 `Margin` 触发重排。

**勘察时最关键的缺口：0 个测试、0 条 CI**（等于蒙眼改发动机）。
本分支已补上：33 项测试 + CI（`-warnaserror`），并把 cron 解析、调度语义、精灵图渲染、文件管线、事件总线纳入回归。

---

## 0.1 实测结果（Release，交错 2 轮，同一份配置）

| 指标 | master（Quartz） | 本分支 | 变化 |
| --- | --- | --- | --- |
| 冷启动到首窗口 | 1574 / 1575 / 1576 / 1593 ms（11 插件） | 1304 / 1309 / 1310 ms（13 插件） | **−17%**，且多加载 2 个插件 |
| 空载 CPU（20 秒窗口） | 750 / 1078 ms | 531 / 672 ms | **−34%**（两轮同向） |
| 线程数 | 68 | 67 | −1（Quartz 调度线程消失） |
| 私有内存 | 125.8 / 128.0 MB | 124.4 / 126.4 MB | ≈ 持平 |
| 工作集 | 174.2 / 174.8 MB | 172.8 / 175.1 MB | ≈ 持平 |
| 磁盘 | Quartz.dll 3.7 MB | 已移除 | −3.7 MB |
| 测试 | 0 | 33 项全绿 | — |

**方法论**：两侧都用 Release 构建、同一份 `config.json`、独立 `%APPDATA%`、先启动后 12 秒开始采样 20 秒、A/B 交错两轮。

**诚实结论**：内存基本没动（占用主要在 Avalonia 渲染与 13 个插件自身），**CPU 与冷启动有明确改善**；
Quartz 的线程池在这个量级上并不吃内存，真正的开销是它的调度线程与同步阻塞 API。

### 权限声明的落地证据（运行时日志）

```
[INFO] [PluginLoader] 已加载插件 [Automation] <- AutomationPlugin.dll（声明权限: Filesystem, Process, Ui, Scheduler）
[INFO] [PluginLoader] 已加载插件 [Quota Dashboard] <- AiQuotaPlugin.dll（声明权限: Network, Ui, Scheduler）
[INFO] [PluginLoader] 已加载插件 [Health Reminder] <- HealthReminder.dll（声明权限: Ui, Scheduler）
[INFO] [PluginLoader] 已加载插件 [Settings] <- SettingPlugin.dll（无外部权限）
```

插件列表新增「权限」列，与「状态」列并列。

### UI 归一的剩余计划（需要人眼确认，未盲改）

**已完成的**：FluentTheme 删除、字号 token 化（7→0）、自建 `Arc*` 改名 `Yopet*`、弹窗外壳核实为 1 套。

**已打通的前置条件**：`YopetDialogCard` 的 `Title/Icon/Compact/Description/Body/Actions/LeadingActions/HeaderActions`
已全部改成 `StyledProperty`；并已用这条路径把 `ConfirmDialog`、`InputDialog` 完整搬到 XAML
（ViewModel + 编译绑定 + headless 断言），证明模式可用。

**已完成**：`ListDialog` 的行与卡片单元、`UnifiedSettingsView` 的外壳都已迁到 XAML
（`ListRowView.axaml` / `ListCardView.axaml` / `UnifiedSettingsView.axaml`），
排版在 XAML、数据与回调仍在代码，行为与原来逐项对齐，并有 4 项 headless 断言。

**字段级控件已全部模板化**：9 种字段（文本 / 密码 / 数字 / 开关 / 下拉 / 多行 / 路径 / Cron / 自定义）
各有一份 DataTemplate，控件由 XAML 创建。文件选择器需要的 `TopLevel` 由页面注入成「浏览」按钮，
放进 `PathSettingsField.Suffix`——模板本身拿不到页面上下文。

### FluentTheme：先误判，后实测删掉（含更正）

第一版结论是「删不掉」——但那次的断言用的是 `TextBox`。后续统计发现 **全项目（核心 UI + 12 个插件）
原生 `TextBox / ComboBox / CheckBox / Slider / Button` 用量是 0**，唯一的原生可模板化控件是 `ScrollViewer`（14 处）。

用真实控件集重测：

```
ScrollViewer_gets_template_with_arc_only    → 通过
（同时断言 Window.Template 非空、ScrollViewer 参与布局）
```

因此 `App.axaml` 的 `<FluentTheme />` 与 `Avalonia.Themes.Fluent` 包已删除，应用启动冒烟通过、日志 0 ERROR。
守卫测试 `tests/yopet.Tests/ScrollViewerThemeTests.cs` 保留：以后新增原生控件若 Arc 没模板，会在 CI 里直接失败。

**教训**：断言要对着「实际用法」测，不能对着「可能用法」测——我第一次拿一个项目里根本不存在的控件下了结论。

## 1. 现状勘察

### 1.1 工程结构与体量

| 工程 | 职责 | C# 行数 | 关键依赖 |
|---|---|---|---|
| `yopet.Core` | 领域模型 + 端口接口，零 UI | 461 | 无 |
| `yopet.Sdk` | 插件契约（IPlugin / IPluginHost / 配置 / 事件 / 调度 / UI 模型） | 1,206 | Lang.Avalonia（仅为传递 Avalonia） |
| `yopet.Services` | 实现：配置、日志、Petdex、调度、插件托管 | 1,880 | Quartz 4.7.1 |
| `yopet.ViewModels` | PetViewModel | 532 | CommunityToolkit.Mvvm |
| `yopet.UI` | 窗口、控件、弹窗、Arc 封装 | 3,700 | Avalonia 12.1.4、TKCode.Arc 0.4.0-preview.1、SkiaSharp |
| `yopet`（App） | 组合根 + DI + 事件接线 | 402 | Avalonia.Desktop、MS.DI 10.0.0 |
| `plugins/*` | 12 个插件工程（17,329 行） | ≪ | 各自引用 Avalonia/Arc/Sdk/UI |

补充事实：

- `SystemUsagePlugin` 有 csproj 但**不在 `yopet.sln` 里**，从未参与构建；`PythonScriptPlugin`、`JoyConMouse` 没有工程，只有残留产物 → 插件清单靠手工维护，没有"唯一真相来源"。
- 插件规模极不均衡：`EbookReaderPlugin` 5,691 行 / `AutomationPlugin` 3,173 行，而 `HealthReminder` 只有 145 行。说明"小插件"的成本下限已经不高，但"中等插件"会迅速退化成一坨 UI 样板。
- 全项目 XAML 只有 3 个文件（`App.axaml` 83、`PetWindow.axaml` 171、`EbookPanel.axaml` 624）；`UnifiedSettingsView` 548 行、`ListDialog` 371 行、`PluginConfigDialog` 297 行、`FileRadialMenu` 489 行——**全部是 C# 里 `new Button{...}` 堆出来的**。

### 1.2 现在的插件模型（做得对的部分）

加载链路（`PluginLifecycleManager.LoadFromDirectory`）：

```
plugins/*.dll
  → 每个 dll 一个 collectible AssemblyLoadContext
  → assembly.GetTypes() 找 IPlugin 实现
  → PluginServiceProvider（覆盖 PluginContext/Logger/Localizer/Scheduler/Config/Dispatcher/Events）
  → ActivatorUtilities.CreateInstance → IPlugin
  → InitializeAsync(IPluginHost)
```

值得保留的设计：

| 机制 | 实现 | 评价 |
|---|---|---|
| 程序集隔离 | 每 dll 一个 collectible ALC | 热重载的前提，正确 |
| 依赖注入 | `PluginContext` 聚合 7 项能力 | 新增共享服务不改插件构造函数，正确 |
| 任务隔离 | `ScopedPluginScheduler` 加 `<插件名>:` 前缀 | 卸载自动清理，解决任务泄漏，正确 |
| 事件归属 | `PluginEventScope` 按插件名注册/反注册 | 热重载后不残留，正确 |
| 配置表单 | `PluginConfigSection` 声明式（String/Number/Bool/Dropdown/FilePath/Cron/TextArea） | 宿主自动渲染，这是整个 SDK 里最值钱的部分 |
| 会话 | `ISession` + 拖放锁定 | 多步工作流有地方落，思路对 |

### 1.3 插件模型的六个硬伤

**① `IPluginHost` 是 38 个成员的大杂烩（ISP 违规）**

日志、本地化、调度、会话、配置、动作注册、气泡、动画、6 种对话框、主题/语言/动画速度、插件清单、事件池——全在一个接口上。插件作者面对的第一个文件就是它，认知负担极高；宿主实现 `PluginHostImpl` 447 行，靠 20 多个 `Func<>` 回调指针跟 UI 层对接（`OnShowThought`、`OnShowPromptDialog`、`OnShowCustomView`…），App 里再一对一赋值——**这是一张手工维护的接线表，加一个能力要动 4 个文件**。

**② 扩展点只有"菜单动作"一种**

```csharp
enum ActionTarget { ContextMenu, RadialMenu }   // 只有这两个位置
```

插件能做的"贡献"实际上只有：右键菜单项、径向菜单项、配置页、气泡。想加"状态栏徽章 / 命令面板命令 / 后台常驻任务 / 宠物来源 / 文件处理器"——没有任何挂载点。现有插件被迫把不同性质的能力硬塞进 `RegisterAction`。

**③ 文件拖放没有管线，只有"过滤 + 用户点选 + 单回调"**

`OnDrop` → 只认 `ActivatedFileAction`（单个）；非激活态弹径向菜单 → 按扩展名 `Matches()` 过滤 → 用户点一个 → 调它的回调。也就是说：

- 多个处理器无法串联（解压 → 转 Markdown → 入库，得由插件自己重新拼一遍）；
- 没有优先级、没有兜底、没有"拒绝处理"的语义；
- 拖入 N 个文件只能交给一个动作，不能按文件类型分流。

对比插件生态的常规做法（Obsidian / VS Code / Raycast），这里缺的是 **Chain of Responsibility + 声明式 handler 注册**。

**④ 事件是字符串键 + `Delegate`**

```csharp
public const string PetHoverEntered = "pet.hover.entered";
pool.Register(pluginName, eventName, handler)   // T : Delegate，无类型约束
```

只在 4 个宠物交互事件上够用；一旦要"插件主动发布领域事件（文件已转换、任务完成）"就完全失效：没有 payload 契约、没有编译期检查、没有顺序保证。跨模块通信退化成了 `Core/Models/PetEvents.cs` 里的 **static event**（`ConfigSaved`、`ThemeChanged`）——静态事件是内存泄漏与"谁调用了谁"失控的经典来源，且 Core 层因此无法单测。

**⑤ 没有版本契约，也没有失败隔离**

- `PluginAttribute` 只有 `Name/Version/Description`：没有 `Id`、没有 `apiVersion`、没有宿主版本下限 → 插件与宿主的兼容关系全靠人记。
- `IPluginHost` 是单一接口，任何一次增删成员都是二进制破坏性变更，只能全量重编译所有插件。
- 加载/初始化异常只是 `_logger.Error` 掉（`PluginLifecycleManager.InitializeAllAsync`），插件的异常边界不在调用侧——一个插件的 UI 回调抛异常会直接打到 `OnShowThought` 的调用者（UI 线程）。
- 热重载**只有 `ReloadAllAsync`**：不能单独重载/启停一个插件；`UnloadAndWait` 里 `GC.Collect()` + `Thread.Sleep(50)` 轮询最多 5 秒，且在 UI 线程调用（右键菜单"重载插件"就是）→ 卡顿可感知。

**⑥ 插件打包成本高、包体大**

每个插件 csproj 都要手写（8 份几乎一样）：

```xml
<PackageReference Include="Avalonia" Version="12.1.4" />
<PackageReference Include="TKCode.Arc" Version="0.4.0-preview.1" />
<ProjectReference Include="..\..\yopet.Sdk\yopet.Sdk.csproj" />
<CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies>
<Target Name="CopyToPlugins" AfterTargets="Build"> ... </Target>
```

后果：

- 版本号 12.1.4 / 0.4.0-preview.1 在 10+ 文件里重复，升版靠全局搜索替换；
- `CopyLocalLockFileAssemblies=true` 把整棵依赖树拷进插件输出（`plugins/` 下已 2.8 MB，且含与宿主重复的 Avalonia/Arc dll）——ALC 并不会自动共享这些，等于白占内存与加载时间；
- 没有 `dotnet new` 模板、没有插件 SDK 包、没有 manifest，新人做一个"Hello World 插件"要抄一个现有插件。

### 1.4 UI 现状 vs TKCode.Arc 规范

Arc 包自述 112 个组件 / 22 组。项目**已经在用**其中相当一部分：

| 用法 | 实际数量 |
| --- | --- |
| `arc:Button`（XAML） | 36 |
| `arc:Select` / `arc:SegmentedControl` / `arc:ActionSwap` | 6 / 1 / 16 |
| 代码侧 `new TKCode.Arc.*` | 约 70 个实例，覆盖 Input(19)、Select(9)、Button(7)、EmptyState(3)、MenuEntry(3)、Textarea(2)、Switch(2)、NumberField(2)、DropdownMenu(2)、Skeleton/Card/MenuSurface/Checkbox/ConfirmMorph(各 1) |
| token | `ArcTokens.Bind` / `ArcDesignTokenResource` 共 11 个文件 |
| 主题 / 语言 / 动效 / 图标 | `ArcTheme.Apply` + `ArcAccentPreset` + `ArcLanguage` / `ArcSpring` / `LucideIcon` |

所以问题不是"没用 Arc"，而是**规范没有被单一来源与强制手段固定下来**：

| 问题 | 证据 | 影响 |
| --- | --- | --- |
| `FluentTheme` 仍注册 | `App.axaml:12` | 未显式改成 Arc 的原生控件（TextBox/ScrollViewer/Popup 等）走 Fluent 皮肤，两套视觉语言混用 |
| 自建组件与真组件同名 | 原 `ArcDialogCard`(251) / `ArcSurface`(19) / `ArcActions`(116) | **已改名** `YopetDialogCard` / `YopetSurface` / `YopetActions`（22 个文件，编译期验证） |
| 弹窗外壳（**已核实：本来就是 1 套**） | 5 个弹窗**类型**（ListDialog 371 / PluginConfigDialog 297 / PromptDialog 197 / InputDialog 61 / ConfirmDialog 46）全部走 `YopetDialogCard` + `PetWindow.ShowDialogOn`，标题行/关闭按钮/圆角只有一份 | 重复的是各自的正文，不是外壳；本轮把自建的 `ArcDialogCard/ArcSurface/ArcActions` 改名为 `Yopet*`，不再与 TKCode.Arc 的真组件撞名 |
| 硬编码颜色 | 核心 UI 21 处（全部集中在 `ArcUi.cs` 主题表与 `ThemePicker.cs` 预览色，属于**必须**的字面值）+ 插件 53 处 | 核心 UI 其实干净；插件侧是主要违规区 |
| 硬编码字号 | 核心 UI 7 处（径向菜单 10/11、菜单 11.5/9.5、列表弹窗 12/10） | 属自绘区域，应改为 token |
| 布局魔术数 | `new Thickness(...)` 36 处 | 间距没有走 token |
| XAML 只有 3 个文件 | `App.axaml`(83) / `PetWindow.axaml`(171) / `EbookPanel.axaml`(624)；`UnifiedSettingsView` 548 行、`ListDialog` 371 行全是 C# 手搓 | 没有编译期绑定校验，改属性名靠运行时才发现 |

**结论修正**：Arc 集成度比初判高得多（组件层已到位），差距在"主题单源 + 外壳归一 + 规范可强制"这三件事，而不是"重写 UI"。

### 1.5 性能与资源占用（全部可量化）

| 位置 | 现状 | 代价 |
|---|---|---|
| 调度器 | `SchedulerService` 用 Quartz.NET（`Quartz.dll` 3.7 MB），RAMJobStore，为几个 cron 任务养一整套调度器 | 3.7 MB 磁盘 + 自有 QuartzSchedulerThread + 线程池；解析/构建 `JobDetail`/`Trigger` 对象图 |
| 调度调用 | 全部 `lock (_gate)` + `.GetAwaiter().GetResult()`（`SchedulerService.AddJob/Start/Stop`） | 同步阻塞；若从 UI 线程调用即死锁/卡顿高风险 |
| 配置持久化 | `ConfigService.SetPluginValue` → 每次都 `JsonSerializer.Serialize`（反射）+ `File.WriteAllText`（非原子） | 每次改一个键 = 全量序列化 + 磁盘写；无防抖、无临时文件+rename，进程被杀会留下半截 JSON |
| 配置存储 | 所有插件键平铺在 `AppConfig.PluginValues`（`Dictionary<string,string>`） | 无命名空间，插件之间键冲突只能靠自觉加前缀；无 schema 版本、无迁移 |
| 精灵图加载 | `SKBitmap.Decode` → `Encode(PNG)` → Avalonia `new Bitmap(stream)`（双解码），再逐帧 `new SKBitmap(fw,fh)` + `ExtractSubset` + 逐点 `GetPixel` 探测空帧（8×9=72 次分配） | 一次性几十毫秒，全在 UI 线程；PNG 二次编码纯属浪费 |
| 帧动画 | `SpritesheetView` 用 `DispatcherTimer`（默认 100 ms）→ `InvalidateVisual` | 可接受，但没有用合成器动画；`PetWindow` 的进度环用 16 ms 定时器改 `Margin`（每次触发布局） |
| 悬浮窗常驻 | `Topmost` 每 3 秒重新置顶（`PetWindow.axaml.cs:43`） | 常驻唤醒，且定时器从不停 |
| 消息队列 | `PluginHostImpl` 用 `ConcurrentQueue` + `while (_isTaskRunning) await Task.Delay(500)` 忙等 | 空转唤醒；没有背压/取消 |
| AI 活动监测 | `ActivityMonitor.GetNewEvents` 每次 `Directory.GetFiles` + 逐文件 `ReadAllText` + 反序列化，再删旧文件 | 轮询成本随文件数线性增长；应改 `FileSystemWatcher` / `Channel` |
| 日志 | `LoggerService` 写入 `AutoFlush = true`（每条 flush），目录是 `BaseDirectory/plugins/logs` | 高频日志拖慢；安装到 `Program Files` 时该目录无写权限 → 日志静默失效 |
| 分配优化 | 全项目 `Span<T>` / `ArrayPool` / `FrozenDictionary` / 源生成 JSON / 源生成日志：**0 处** | 反射式序列化、字符串插值日志、LINQ 在热路径（如气泡分页 `Skip/Take`） |
| 发布 | `installer/pack.ps1`：`--self-contained false`，无 `PublishTrimmed`、无 `ReadyToRun` | 必须装 .NET 10 桌面运行时；MSI 16 MB（还行），但 Debug 输出 598 MB（含全 RID runtimes，属正常现象，不是产品问题） |
| 测试 / CI | **0 个测试工程、0 个 CI 配置** | 任何重构都无法验证 |

`yopet.UI/PetWindow.axaml.cs` 812 行 code-behind 同时负责：拖拽移动、右键菜单、径向菜单、外部气泡定位、进度环、弹窗宿主、拖放读取——这是 SRP 与 MVVM 边界同时破裂的地方，也是 UI 层最难测的部分。

### 1.6 设计模式体检

| 模式 | 现状 |
|---|---|
| 已正确使用 | DI 组合根（App.OnFrameworkInitializationCompleted）、Facade（`PluginLoader`）、Adapter（`PluginConfigAdapter`、`HostPluginConfig`）、Decorator/Scope（`ScopedPluginScheduler`）、Template Method（`PluginBase`）、Observer（`PluginEventPool`，但弱化版） |
| 该用未用 | **Chain of Responsibility**（文件管线）、**Registry / Contribution Points**（扩展点）、**Strategy + State**（动画状态是裸 `int AnimCurrentRow`）、**Mediator**（跨模块通信靠 static event）、**Flyweight**（帧表每次重算）、**Command**（一个动作不能同时出现在菜单/径向/命令面板/快捷键） |
| 明确违规 | **ISP**：`IPluginHost` 38 成员；**DIP**：`yopet.Core/Models/PetActionConfig.cs`、`FileActionConfig.cs` 把 `Func<Task>` 回调塞进领域模型（Core 因此反向依赖执行逻辑，无法单测）；**SRP**：`PetWindow` / `PluginHostImpl` / `UnifiedSettingsView` |

---

## 2. 对照你的四条要求

| # | 你的要求 | 现状 | 评级 | 目标指标 |
|---|---|---|---|---|
| 1 | 支持插件扩展，扩展方便、代价小 | ALC 隔离 + PluginContext 是好的；但扩展点只有菜单动作，csproj 模板靠手抄，无 manifest、无脚手架、无单插件热重载 | ⚠️ 半成品 | 新增一个"Hello World"插件 ≤ 5 分钟、≤ 20 行；插件包 < 200 KB；SDK 一行 import |
| 2 | 使用适合的设计模式 | 分层与 DI 正确；缺 CoR / Registry / State / Mediator，且有 ISP、DIP、SRP 违规 | ⚠️ 半成品 | 每个扩展点一个接口；Core 层零回调、零 static event、可纯单测 |
| 3 | .NET 高级范式、高性能、极低占用 | 0 处 Span/ArrayPool/源生成/Frozen；Quartz 偏重；同步阻塞调度；配置全量写盘；PNG 二次编解码 | ❌ 基本未做 | 空载内存 ≤ 80 MB、空闲 CPU ≈ 0%、冷启动 ≤ 800 ms、每帧 0 分配 |
| 4 | UI 高度适配 TKCode.Arc 规范 | Arc 组件已大量使用（XAML 36 个 Button、代码 ~70 实例、token 覆盖 11 个文件）；弹窗外壳本就 1 套、自建组件已改名、字号已全部 token 化。已删 `FluentTheme`（唯一原生模板化控件 ScrollViewer 由 Arc 覆盖，有守卫测试）、字号全 token、外壳 1 套 | ✅ 组件与主题到位 | 主要页面 XAML 化（需先把外壳属性改 StyledProperty） |

---

## 3. 我认为还需要补充的要求（你问"还有需要补充吗"）

有，10 条。前 4 条是**重构的前提**，后 6 条是**重构之后必须补的账**。

1. **先建测试与 CI（P0，不可跳过）**
   现在 0 测试 0 CI。至少要有：SDK 契约测试（加载/卸载/热重载不泄漏）、配置读写原子性、调度器 cron 解析、文件管线匹配。基准用 BenchmarkDotNet 固定"启动耗时 / 空闲内存 / 帧分配"三个数，否则你说的"性能高、占用低"无法验收。

2. **插件版本契约与兼容策略**
   `apiVersion`（整数，宿主声明支持区间）+ 插件 `id/version`（semver）+ 宿主版本下限。旧 SDK 接口保留 2 个 minor 的双实现（新接口 + `[Obsolete]` 适配器），否则第三个插件作者就会掉进"编译不过"。

3. **失败隔离与降级**
   每个插件调用（初始化、动作回调、事件处理、UI 页面）都要有异常边界 + 熔断：插件连续抛 N 次就标记"已停用"并在健康页暴露。宠物本体不能因为一个插件崩了就不显示。

4. **可诊断性（插件健康页）**
   每个插件：加载耗时、初始化耗时、异常计数、注册了几项贡献、占多少内存、日志文件位置、一键启用/禁用/重载/打开数据目录。现在只有 `LoadedPlugins` 三个字段，出问题只能翻日志。

5. **权限与安全边界**
   插件能起进程、读写任意文件、联网。至少要"知情 + 可关闭"：manifest 里声明 `permissions: [process, filesystem, network]`，安装时展示，宿主对 `Process.Start` 做一道审计（不是沙箱，是可见性）。签名/白名单可选。

6. **配置与数据的 schema 版本 + 迁移器**
   `AppConfig.PluginValues` 是扁平字典，没有版本号。一旦改键名/结构，用户数据就废。要做 `schemaVersion` + 迁移链（`plugin-consolidation.md` 里那种一次性迁移，应该变成框架能力而不是每个插件自己写）。

7. **启动性能预算与插件懒加载**
   定义预算（冷启动 ≤ 800 ms、空载 ≤ 80 MB），并用 manifest 的 `activationEvents`（`onStartup` / `onCommand:xxx` / `onFileType:.md`）实现按需加载。现在 13 个 dll 无条件全加载全初始化。

8. **发布形态**
   现在是 framework-dependent（用户要装 .NET 10 桌面运行时）。建议：单 RID self-contained + `PublishTrimmed` + `ReadyToRun`（**不要 NativeAOT**，与 ALC 热重载天然冲突）。目标安装包 ≤ 60 MB、无需预装运行时。

9. **UI 规范的强制手段，而不是文档**
   规范写在 `docs/plugin-custom-ui-guideline.md` 里没人看。要用 `Directory.Build.props` 全局开编译绑定 + `Microsoft.CodeAnalysis.BannedApiAnalyzers`（禁 `FluentTheme`、禁 `Color.Parse("#…")`）+ 一个轻量 Roslyn analyzer 检查硬编码 `FontSize`。规范能自动执行的才叫规范。

10. **跨平台边界说清楚**
    `FullscreenGuard`（SHQueryUserNotificationState / 显示器 API）、PinTop、自动启动都走 Win32/注册表。要么明确"Windows-only"，要么把这些收敛到 `IPlatformService` 一个端口后面，别散在 Core/Platform 与插件里。

---

## 4. 目标架构（To-Be）

### 4.1 分层（不重命名工程，只重排责任）

```
Yopet.Domain        ← 现 yopet.Core：纯模型/规则，无 Func、无 static event、无 Win32
Yopet.Sdk           ← 插件契约（semver + apiVersion），只依赖 Avalonia 抽象
Yopet.Application   ← 用例编排 + 端口接口（现散在 Services/ViewModels 里）
Yopet.Infrastructure← 配置/日志/调度/插件宿主/Petdex/平台适配
Yopet.UI            ← Arc 薄封装 + 视图（XAML 优先）
Yopet.App           ← 组合根：DI + 接线（现在这段 336 行全是手工赋值，要收成 builder）
plugins/*           ← 只依赖 Yopet.Sdk（+ 可选 Yopet.UI 的 Arc 封装）
```

### 4.2 扩展模型：从"注册动作"到"贡献点（Contribution Points）"

核心转变：**插件声明"我能提供什么"，宿主决定"在哪里呈现"**。同一个 `Command` 可以同时出现在右键菜单、径向菜单、命令面板、快捷键绑定里，插件不用关心位置。

```csharp
public interface IPluginModule
{
    void Configure(IContributionRegistry r);
}

public interface IContributionRegistry
{
    void AddCommands(params PetCommand[] commands);        // 统一命令模型（取代 PluginAction）
    void AddFileHandler(IFileHandler handler);             // 文件管线（CoR）
    void AddSettingsSchema(PluginConfigSection section);   // 已有，保留
    void AddDataSource<T>(IDataSource<T> source);          // 宠物来源 / 额度来源 / 书源
    void AddBackgroundJob(string id, TimeSpan interval, Func<CancellationToken, Task> run);
    void AddPanel(string id, Func<Control> factory, PanelPlacement placement);
    void Subscribe<TEvent>(Action<TEvent> handler);        // 强类型事件
}
```

文件管线（替代现在的 `Matches` + 单回调）：

```csharp
public interface IFileHandler
{
    int Priority { get; }                 // 大者先
    bool CanHandle(FileContext ctx);      // 快速判定
    Task<FileContext?> HandleAsync(FileContext ctx, CancellationToken ct); // 返回 null = 终止链
}
// Drop 时：按 Priority 组成链 → 顺序加工 → 每一步都可终止/降级 → 结果回写气泡
```

事件总线（替代字符串键 + static event）：

```csharp
public interface IEventBus
{
    IDisposable Subscribe<T>(Action<T> handler);   // 弱引用持有，卸载自动断
    void Publish<T>(T evt);                        // 结构体事件，零分配
}
```

### 4.3 插件包与"扩展代价"

1. **`plugin.json` manifest**：`id / name / version / apiVersion / entry / activationEvents / permissions / dependencies`。
2. **`Yopet.Plugin.Sdk`（MSBuild SDK 包）**：插件 csproj 缩成

   ```xml
   <Project Sdk="Yopet.Plugin.Sdk/1.0">
     <PropertyGroup><PluginId>yopet.automation</PluginId></PropertyGroup>
   </Project>
   ```

   版本号、`CopyToPlugins`、依赖去重、manifest 生成、打包 zip 全部由 SDK 提供。
3. **`dotnet new yopet-plugin`** 模板：一个命令出 `Plugin.cs + plugin.json + 一个 Command + 一个设置页 + 单元测试工程`。
4. **宿主程序集共享**：插件 ALC 设置 `AssemblyDependencyResolver` + fallback 到 Default ALC，**不复制** Avalonia / Arc / SDK 的 dll。插件包从现在的 2.8 MB 目录缩到 < 200 KB/dll。
5. **单插件生命周期**：`Load(id) / Unload(id) / Reload(id) / Disable(id)`，`ReloadAll` 只在"全量升级"时用。卸载检测改为 `GC.Collect` 只调一次 + 事件回调，不睡 5 秒。

### 4.4 .NET 高级范式落地清单（具体到 API）

| 现状 | 替换为 |
|---|---|
| Quartz.NET 调度 | 自研 `TimeProvider` + `PeriodicTimer` + 优先队列 + cron 解析（5/6 字段兼容），约 400–500 行；或保留 Quartz 但懒启动 + 仅在不支持时才降级 |
| `lock(_gate) + .GetAwaiter().GetResult()` | 全异步 `Task`/`ValueTask` API，禁止 sync-over-async（analyzer 禁 `GetResult`） |
| `ConcurrentQueue` + `Task.Delay(500)` 忙等 | `Channel<ThoughtMessage>`（无界 + `ReadAllAsync`），背压 + 取消 |
| `JsonSerializer.Serialize`（反射） | `JsonSerializerContext` 源生成 + `File.WriteAllText(tmp)` → `File.Move(overwrite)` 原子写 + 200 ms 防抖 |
| 字符串插值日志 | `[LoggerMessage]` 源生成（零装箱、可关断） |
| `Dictionary` 静态查找（i18n、主题、扩展名表） | `FrozenDictionary` / `FrozenSet` |
| `DispatcherTimer` 帧动画 / 16 ms 改 `Margin` | Avalonia Composition 动画 + `RenderTransform`（不触发布局） |
| `SKBitmap` 逐帧分配 + 逐点 `GetPixel` | `ICustomDrawOperation` 直接画源矩形；空帧/内容边界用 `SKBitmap.GetPixelSpan()` 扫描，一次加载后生成帧表缓存到磁盘（复用现有 `ThumbnailCache` 思路） |
| `Directory.GetFiles` 轮询 | `FileSystemWatcher` + `Channel` 合并事件 |
| PNG 二次编解码 | 直接 `SKImage` → `WriteableBitmap` / 自定义 draw op |
| 发布 framework-dependent | 单 RID self-contained + `PublishTrimmed` + `ReadyToRun`（**不加 NativeAOT**） |
| 日志 `AutoFlush=true` | 缓冲 + 定时 flush；目录改 `%LocalAppData%\yopet\logs`（安装目录不可写） |
| `object` 锁 | `System.Threading.Lock`（.NET 9+） |

### 4.5 Arc 规范落地（可执行规则 + 强制手段）

**规则（写进 `docs/ui-rules.md` 并用 analyzer 强制）**

1. 交互控件 100% 用 Arc：`Button / Input / Select / Switch / Slider / Tabs / Table / Dialog / Tooltip / Popover / CommandMenu`。禁止直接 `new Avalonia.Controls.Button()`。
2. **删除 `<FluentTheme />`**：只保留 Arc 主题。Arc 组件与 Avalonia 同名类型用 `using` 别名区分。
3. 颜色、字号、间距、圆角**只准** `ArcTokens.Bind(..., ArcDesignTokenKind.*)` / `{arc:ArcDesignTokenResource ...}`；硬编码 `#RRGGBB`、`FontSize = 数字`、`new Thickness(魔术数)` 一律 analyzer 报错。
4. 主题单一来源：删掉 `AppConfig.IsDarkTheme` 与 `PluginValues["st_theme"]` 双轨，统一 `ArcTheme.Apply` + `ArcAccentPreset`，`AppConfig` 只存 theme id。
5. 弹窗外壳只有一套：`ArcDialogCard` 保留为**封装**（内部就是 Arc 的 Dialog 组件），删掉 `ListDialog / PluginConfigDialog / PromptDialog / InputDialog / ConfirmDialog` 里各自画的标题行与关闭按钮。
6. 页面 XAML 优先 + 编译绑定（`AvaloniaUseCompiledBindingsByDefault=true` 已在 UI 工程开，但 `PetWindow.axaml` 里 `x:CompileBindings="False"` 又关掉了）。
7. 动效只用 Arc spring / `ArcMotionLevel`，删除手写 `DispatcherTimer` 动画。
8. 自定义绘制（精灵图、径向菜单）允许 C#，但必须走 `ArcTokens` 取值 + 中心化到 `Yopet.UI/Drawing`。

**量化验收**：硬编码颜色 74 → 0；`FontSize` 数字 27 → 0；`new Thickness` 魔术数 36 → ≤ 10（布局间距）；弹窗外壳 6 套 → 1 套；XAML 覆盖主要页面。

### 4.6 目标扩展点清单（一张表看清"插件能插什么"）

| 扩展点 | 现在 | 目标 |
|---|---|---|
| 命令（菜单/径向/命令面板/快捷键） | 只有右键 + 径向 | ✅ 一处声明，四处呈现 |
| 设置页 | ✅ 声明式表单 | ✅ 保留并增强（校验/依赖/分组） |
| 文件处理 | 单动作回调 | ✅ 管线（CoR）+ 按类型分流 |
| 后台任务 | ✅ cron 调度 | ✅ 统一 Job（manifest 声明 + 健康页可见） |
| 事件 | 4 个字符串事件 | ✅ 强类型事件总线（可发布领域事件） |
| 数据源（宠物/书源/额度） | ❌（各插件自己 `GetTypes()` 反射发现） | ✅ 宿主级 `IDataSource<T>` 注册表 |
| 面板/独立窗口 | 只有 `ShowCustomViewAsync` | ✅ 声明式 placement（边栏/浮层/独立窗） |
| 状态徽章/气泡内容 | 只有 `ShowThought` | ✅ 可注册 provider，宿主合成 |
| 命令面板/搜索 | ❌ | ✅ 由 Command 自动生成 |

---

## 5. 分期路线与验收标准

每期都必须是"可编译、可运行、可回滚"的小步；**P0 之前不动任何结构**。

| 阶段 | 内容 | 验收标准 |
|---|---|---|
| **P0 护栏**（1–2 天） | xUnit 测试工程 + GitHub Actions（build + test + 启动冒烟）；BenchmarkDotNet 基线（冷启动/空载内存/帧分配）；`Directory.Build.props` 统一版本号 | CI 绿；基线数字入档（例：启动 X ms / 内存 Y MB） |
| **P1 瘦身**（无行为变化，3–5 天） | Quartz → 内置调度；配置原子写 + 防抖；日志改 `%LocalAppData%`；`Channel` 替换忙等队列；精灵图去掉 PNG 二次编码 + 帧表缓存；进度环改 `RenderTransform`；topmost 定时器按需启停 | 每项前后基准对比（内存/CPU/启动）；功能回归全绿 |
| **P2 扩展模型 v2**（1–2 周） | `IPluginModule` + `IContributionRegistry`；`PetCommand` 统一动作；`IFileHandler` 管线；强类型 `IEventBus`；旧 `RegisterAction` 保留为 shim | 3 个现有插件迁移到新 API（`HealthReminder` / `SettingPlugin` / `FileUtilityPlugin`）；旧插件不改代码仍能跑 |
| **P3 开发成本**（1 周） | `plugin.json` + `Yopet.Plugin.Sdk` MSBuild SDK + `dotnet new yopet-plugin`；宿主程序集共享；单插件 load/unload/reload | 用模板新建插件 ≤ 5 分钟跑通；插件包 < 200 KB；单个作业可单独重载 |
| **P4 UI 归一**（剩余部分） | 删 Fluent ✅、字号 token ✅、外壳核实 ✅、改名 ✅ → 剩：外壳属性改 StyledProperty + `UnifiedSettingsView` / `ListDialog` XAML 化 + BannedApi analyzer | 主要页面 XAML 化；全量视觉回归截图对比 |
| **P5 稳健与发布**（1 周） | 失败隔离 + 熔断；插件健康页；权限声明；配置 schema 版本 + 迁移器；单 RID `PublishTrimmed` + R2R | 拔掉任一插件不崩；健康页可启停/重载；安装包 ≤ 60 MB 且免装运行时；中途 kill 不损坏配置 |

---

## 6. 风险与取舍

| 风险 | 处置 |
|---|---|
| 改 SDK = 破坏性，已有 12 个插件 | `apiVersion` + 双实现 shim；旧接口 `[Obsolete]` 保留 2 个 minor；P2 只加不减 |
| Arc 是 `0.4.0-preview.1`，API 可能变 | 版本锁定（`Directory.Packages.props` 集中管理）；**不做深度继承**，只做薄封装（`Yopet.UI/Arc/*`），换版只改一层 |
| Quartz 移除若已有复杂 cron | 保留 5 字段（Unix）+ 6 字段（Quartz）解析兼容，先用真实表达式做对照测试 |
| 无测试时重构 = 蒙眼 | P0 强制先行；每期结束跑基准 + 冒烟 |
| 996 vs 一次做完 | P1（瘦身）与 P2（扩展模型）相互独立，可并行；P4（UI）最容易被低估，建议单独排期 |
| `PetViewModel` / `PetWindow` / `PluginHostImpl` 三个大文件 | 不整体重写，按"一个用例一个文件"逐步拆（`Extract Class`），每拆一次跑测试 |

---

## 7. 建议的第一步

如果只能做一件事：**P0 + P1 里的调度器与配置两项**。

理由：它们不改变任何插件 API（零兼容风险），但直接兑现"资源占用极低"这条要求，而且能立刻拿到可对比的数字（内存、CPU、启动时间、配置写入次数）。等有了基准数字和 CI 绿线，再动 P2 的扩展模型——那时候才有底气说"重构没让它变慢"。
