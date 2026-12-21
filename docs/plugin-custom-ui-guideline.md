# 插件自定义 UI（dll 内嵌 XAML）开发指南

> 状态：已落地（§一–§六为 2026-08 spike 记录；SDK 侧能力已在 `yopet.Sdk` 实现，页面规范见 §七）· 更新：2026-12-21 · 适用 Avalonia **12.1.4**
> 相关文档：`docs/hover-radial-menu.md`、`docs/avalonia-animation-libs.md`、`skills/yopet-sdk.md`（§8 插件自定义页面）
> 版本说明（2026-12-21）：主程序与插件已统一到 Avalonia **12.1.4**（`Directory.Packages.props` 中央包管理），`EbookReaderPlugin` 的编译型 `.axaml` 页面在 12.1.4 下构建、加载正常；下文 12.0.3 的历史限制不再适用。

## 一、结论与验证依据

**插件 dll 可以内嵌编译型 XAML（.axaml）构建自定义页面，且与热重载（collectible AssemblyLoadContext）完全兼容。** 已通过 spike 实证：

| 验证项 | 结果 |
|---|---|
| collectible ALC 加载插件 dll（热重载同款） | ✅ |
| 编译型 .axaml 页面实例化（`x:Class` + `InitializeComponent`） | ✅ |
| 控件树构建 / DataContext 绑定生效 | ✅ |
| 工厂方法把页面实例交给宿主 | ✅ |
| 页面引用释放后 ALC 完整卸载（热重载可行） | ✅ |

**关键前提**：插件必须显式引用 `Avalonia`（与主程序同版本，当前 **12.1.4**；见 §四.1）。

## 二、架构总览

```
插件 dll（collectible ALC）
├── Views/MyPanel.axaml        → 编译为 UserControl 派生类
├── MyPanel.axaml.cs           → InitializeComponent()
├── PageFactory.cs             → public static Control CreatePage() => new MyPanel();
└── MyPlugin.cs                → host.ShowCustomViewAsync(PageFactory.CreatePage())
                                    │
                                    ▼
宿主（主程序，默认 ALC）
├── IPluginHost.ShowCustomViewAsync(Control, title)   ← SDK 新增
├── PluginHostImpl（回调 OnShowCustomView）
└── PetWindow.ShowDialog(control)                     ← 现有弹窗承载
```

要点：**页面实例由插件自己创建（走 `Load(object)` 机制，天然兼容 collectible ALC），宿主只负责展示**；宿主**不**按 `avares://` Uri 加载插件资源（那条路在热加载下不可行，见 §五）。

## 三、SDK 需要修改的清单

### 1. `yopet.Sdk/Interfaces/IPluginHost.cs` — 新增一个方法

```csharp
// ── 插件自定义页面 ──

/// <summary>
/// 在宿主弹窗中显示插件自定义页面（编译型 XAML 或代码构建的 Control）。
/// 页面实例由插件创建，宿主仅负责展示；调用方需确保页面被关闭且无外部引用后
/// 可被热重载卸载（见 docs/plugin-custom-ui-guideline.md）。
/// </summary>
/// <param name="view">插件构建的页面实例（建议由工厂方法创建）</param>
/// <param name="title">可选标题（页面自带标题时传 null）</param>
Task ShowCustomViewAsync(Control view, string? title = null);
```

- `Control` 类型来自 Avalonia——`yopet.Sdk` 经 `Lang.Avalonia` 传递引用 Avalonia（当前 12.1.4），**SDK csproj 无需新增包引用**。
- 本节写于 2026-08，现已全部落地；`PluginHostImpl` 等文件已归档到 `yopet.Services/PluginHosting/`，以当前源码和 `skills/yopet-sdk.md` §8 为准。
- 返回值 `Task`：约定"页面被关闭后完成"，便于插件等待用户操作结果；当前实现可先 `Task.CompletedTask`。

### 2. `yopet.Services/PluginHostImpl.cs` — 实现

```csharp
/// <summary>显示插件自定义页面的 UI 回调（由 App 层设置，传入已实例化的 Control）</summary>
public Func<Control, string?, Task>? OnShowCustomView { get; set; }

public Task ShowCustomViewAsync(Control view, string? title = null)
    => OnShowCustomView != null ? OnShowCustomView(view, title) : Task.CompletedTask;
```

### 3. `yopet/App.axaml.cs` — 接线到现有弹窗

```csharp
pluginHost.OnShowCustomView = (view, title) =>
{
    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        var popup = PetWindow.ShowDialogOn(petWindow, view); // 复用 DialogPopup
        // 关闭交互（如点外部/Esc/页面内按钮）以最终实现为准；
        // 关闭时必须释放 view 引用，否则热重载卸载会超时（现有 UnloadAndWait 警告）
    });
    return Task.CompletedTask;
};
```

### 4. 可选：关闭约定

若希望 `ShowCustomViewAsync` 的 Task 在页面关闭时完成，宿主侧用 `TaskCompletionSource` + Popup 关闭事件（`popup.Closed` 或自定义关闭按钮）。本期文档不做强制要求，实现时二选一即可。

## 四、插件开发者使用步骤

### 1. 插件 csproj：必须显式引用 Avalonia（12.1.4）

仓库内插件（`plugins/` 下）的目标框架、`yopet.Sdk` 引用、复制到输出目录都已由 `plugins/Directory.Build.props` / `Directory.Build.targets` 统一接管，csproj 只需补自己额外的引用；版本来自 `Directory.Packages.props`（中央包管理），**不要写 `Version`**：

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <!-- 关键：显式引用 Avalonia（Lang.Avalonia 传递的 Avalonia exclude 了 Build 目标，
         .axaml 的 XamlIl 编译需要本包提供的 MSBuild 目标；版本由 Directory.Packages.props 统一为 12.1.4） -->
    <PackageReference Include="Avalonia" />
    <!-- 页面基类 YopetPageView / YopetDialogCard 所在工程（见 §七） -->
    <ProjectReference Include="..\..\yopet.UI\yopet.UI.csproj" />
  </ItemGroup>
</Project>
```

仓库外的独立插件：`<TargetFramework>net10.0</TargetFramework>`、`ProjectReference` 指向 `yopet.Sdk`、`<PackageReference Include="Avalonia" Version="12.1.4" />`，并自己加复制到宿主 `plugins/` 的构建目标。

> ⚠️ **不要**只靠 `yopet.Sdk` 传递的 Avalonia——`Lang.Avalonia` 的依赖声明 `exclude="Build,Analyzers"`，XAML 编译目标不会传递，`.axaml` 不会编译成资源，实例化会报 `No precompiled XAML found`。

### 2. 编写 .axaml 页面

`Views/MonitorPanel.axaml`：

```xml
<UserControl xmlns="https://github.com/avaloniaui"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             x:Class="MyPlugin.Views.MonitorPanel"
             x:CompileBindings="False"
             Width="300">
  <StackPanel Spacing="8" Margin="12">
    <Border Background="#3319c8b9" CornerRadius="8" Padding="8">
      <TextBlock Text="我的插件页面" FontSize="15" FontWeight="Bold"/>
    </Border>
    <TextBlock Text="{Binding Status}"/>
    <Button Content="关闭" Click="OnCloseClick"/>
  </StackPanel>
</UserControl>
```

`Views/MonitorPanel.axaml.cs`：

```csharp
using Avalonia.Controls;

namespace MyPlugin.Views;

public partial class MonitorPanel : UserControl
{
    public MonitorPanel() => InitializeComponent();
}
```

### 3. 页面工厂（把实例交给宿主）

```csharp
using Avalonia.Controls;
using MyPlugin.Views;

namespace MyPlugin;

public static class PageFactory
{
    public static Control CreateMonitorPage() => new MonitorPanel();
}
```

### 4. 插件主体调用宿主通道

```csharp
public override Task InitializeAsync(IPluginHost host)
{
    // 例如右键动作：点击弹出插件页面
    host.RegisterAction(new PluginAction
    {
        Name = "打开监控面板",
        Emoji = "📊",
        Target = ActionTarget.ContextMenu,
        Callback = async () => await host.ShowCustomViewAsync(PageFactory.CreateMonitorPage()),
    });
    return Task.CompletedTask;
}
```

### 5. 绑定注意

- `.axaml` 里用 `{Binding}`（运行时绑定）时，给 `UserControl` 加 `x:CompileBindings="False"`（spike 采用方式）；
- 想用编译绑定（`x:CompileBindings="True"`）则必须给每个 `{Binding}` 提供 `x:DataType`，否则编译报 `AVLN2100`。

## 五、关键约束与注意事项

| 约束 | 说明 |
|---|---|
| **Avalonia 版本统一 12.1.4** | 12.1.x 早期的 XAML 编译回归已解除：当前 `EbookReaderPlugin/Views/EbookPanel.axaml` 在 12.1.4 下构建、加载正常（2026-12-21 验证）。版本走 `Directory.Packages.props`，插件 csproj 不写 `Version` |
| **插件与主程序 Avalonia 版本一致** | 插件与主程序同为 12.1.4；不一致会程序集绑定冲突（`Could not load Avalonia.Controls, Version=...`） |
| **页面由插件实例化** | 宿主**不要**按 `avares://插件程序集/...` Uri 加载（`AssetLoader` 无 collectible ALC 感知，`Assembly.Load` 全局找不到插件程序集）；插件代码内 `Load(object)` 机制天然可用 |
| **字符串 XAML 不可用** | Avalonia 12.x 无 `AvaloniaXamlLoader.Parse(string)` 公共 API |
| **热重载卸载** | 页面实例释放引用后 ALC 可卸载（spike ⑦ 通过）；宿主弹窗关闭时必须释放 `view` 引用，否则 `UnloadAndWait` 超时告警 |
| **样式/主题** | 页面内联样式（`Background`/`CornerRadius` 等）可直接写；跨程序集 `DynamicResource` 引用主程序主题色**未验证**，需要时另行 spike |
| **图标素材** | 可引入 `Svg.Controls.Avalonia`（12.0.0.15）等，见 `docs/avalonia-animation-libs.md` |

## 六、落地实施顺序（后续按需推进）

1. SDK：`IPluginHost.ShowCustomViewAsync` + `PluginHostImpl` 回调 + `App.axaml.cs` 接线（≈30 行）
2. 弹窗关闭交互与 `Task` 完成约定（`TaskCompletionSource`）
3. 用本项目一个插件（如 SystemUsagePlugin 的配置页）改造为 .axaml 页面，端到端验证
4. 按需补充：跨程序集主题资源桥接 spike

## 七、页面 UI 规范（2026-12 起，新页面必须遵守）

| 项目 | 规范 |
|---|---|
| **外壳** | 一律用 `yopet.UI.Components.YopetDialogCard`。标题 + 内容 + 底部操作，别自己拼 Surface |
| **页面基类** | 插件页面一律继承 `yopet.UI.Components.YopetPageView`（`UserControl` 派生），不要再写 `Width = 300`：默认宽 300 DIP、高度随内容；需要别的窗口尺寸时重写 `PageWidth` / `PageHeight`（如汇报页 480、工作区 1120×720），页面控件本身永远不设固定宽高。字体家族跟随 `AppFontFamily`，字号走 Arc token；图标按钮用基类 `CreateIconButton`（24×24、图标 13），正文/说明用 `CreateBodyText` / `CreateCaptionText`，间距用 `SectionSpacing` / `RowSpacing` |
| **DPI** | 所有尺寸都是 DIP，系统缩放 125% / 150% / 200% 由 Avalonia 自动放大，页面里不要自己乘缩放系数。`app.manifest` 已声明 PerMonitorV2；`YopetPageView` 挂载和跨屏缩放变化时会按所在屏幕工作区钳制最大宽高（高缩放 / 小屏不裁切）。`.axaml` 页面把根节点从 `<UserControl>` 换成 `<ui:YopetPageView xmlns:ui="clr-namespace:yopet.UI.Components;assembly=yopet.UI">` 即可 |
| **右上角操作** | 放进 `ArcDialogCard.HeaderActions`，只放**图标按钮**：`Variant=Ghost`、`24×24`、`MinWidth/MinHeight=0`、`CornerRadius=6`、`Padding=0`、配 `ToolTip`。不要用带文字的大按钮（Settings / Refresh 那种） |
| **与关闭按钮对齐** | 由 `DialogChrome.CloseTop` + `ArcDialogCard.SyncChrome()` 自动完成：关闭按钮 32×32、距窗口右 6px，标题行图标按钮与它**同圆心**（`cy` 相同）、间隙同样 6px（`reservedRight = 32 + 6*2 - 1`）。一个按钮还是多个都走这套，**不要**手动调 margin |
| **左上角操作** | 返回、面包屑之类的**前置**按钮放 `ArcDialogCard.LeadingActions`（和标题同一行、同样 24×24），不要自己往标题文本里塞箭头 |
| **页面外壳** | 页面自己有 `ArcDialogCard` 就直接用；没有的话宿主会包一层（`DialogPageHost.Prepare`），标题行/关闭按钮/边距因此全局一致，页面内不要再画第二条标题栏 |
| **窗口拖动** | 标题行自己处理 `BeginMoveDrag`。宿主那条透明拖拽条已默认关闭（`DialogChrome.HostDragBar=false`）—— 它会吃掉顶部点击 |
| **加载态** | 用 `SkeletonPlaceholder.Cards(...)` / `Rows(...)`，占位高度必须等于真实内容高度，保证数据回来窗口不跳。慢 IO 才用，内存数据不要铺 |
| **列表弹窗** | 走 `ListDialog.ShowAsync`；异步数据源若要骨架，设 `ListDialogConfig.ShowSkeleton = true` |
| **尺寸** | 看板类默认 300（`YopetPageView.DefaultPageWidth`）、内容区 `MaxHeight` 按内容给（额度看板 268）；配置弹窗宽 420 |

## 八、怎么扩展（额度来源 / Agent 钩子）

### 1. 新增一个额度来源

1. 在 `plugins/AgentHubPlugin/Modules/Quota/Providers/` 新建类，继承 `QuotaProviderBase`
2. 实现：`Id`、`DisplayName`、`Emoji`、`Order`、`ConfigFields`、`QueryAsync`
3. 必须提供 `public XxxProvider(QuotaProviderContext context)` 构造函数 —— `DiscoverProviders()` 靠反射 + 这个构造函数自动加载
4. 注册后会**自动**出现在：Agent 中心 → 订阅（一张卡 + 概览摘要）、设置中心（一个分组）、`QueryAllAsync` 汇总气泡、MCP 工具 `get_quota`

不用改插件主体、不用改设置页。

### 2. 新增一个 Agent 钩子来源

1. 在 `plugins/AgentHubPlugin/Modules/Hooks/` 新建类，继承 `HookProviderBase`（JSONL 事件流可直接用 `JsonlHookProviderBase`）
2. 实现 `Id` / `Name` / `Emoji` / `Description` / `ConfigPrefix` / `ConfigSection`，重写 `Start` / `Stop`
3. 在 `AgentHooksModule.Initialize` 里加一行 `RegisterProvider(new XxxHookProvider(), ownerName);`
4. 之后会自动出现在 Agent 中心概览的 Agent 列表 + 设置中心对应分组 + MCP 工具 `get_agent_status`

### 3. 新增一个插件页面

```csharp
var view = new MyView();                    // 自己用 ArcDialogCard 组好
await host.ShowCustomViewAsync(view, "标题"); // 宿主负责窗口、关闭按钮、定位
```

宿主会自动处理：透明窗口、页面外壳（没有 `ArcDialogCard` 时自动包一层）、关闭按钮对齐、**窗口底部对齐气泡底部**（气泡开着就贴气泡平底，没气泡就贴宠物头顶 -26）、ESC 关闭、点击外部关闭、释放引用。

> 底部对齐是硬编码行为，没有开关：所有页面都从同一个位置往上「长」，页面高度不同也不会飘。
