# yopet — 桌面电子宠物 🐱

基于 **Avalonia UI** (.NET 9) 的 Windows 桌面宠物应用。宠物悬浮在所有窗口之上，响应点击交互，播放精灵图逐帧动画，监测 AI 助手活动，定时推送健康提醒，并支持热加载插件系统。

> 新功能与插件开发请先阅读 **[产品原则](docs/product-principles.md)**：设置页面对非技术用户保持精简、插件间只传能力不传密钥、失败要能降级。

---

## ✨ 功能特性

### 🐱 Petdex 宠物系统
- **精灵图动画** — 8×9 网格 (192×208 px/帧) 的 WebP/PNG 精灵图，SkiaSharp 解码渲染
- **Petdex 集成** — 扫描 `~/.codex/pets/` + `~/.petdex/pets/` 目录下的已安装宠物
- **宠物图鉴** — 弹窗展示所有已安装宠物，一键切换或通过 `npx petdex install <name>` 安装
- **缩略图缓存** — 首次加载提取第一帧保存到 `~/.petdex/thumbs/`，下次即时预览
- **空白帧过滤** — 自动检测并跳过尾部空白帧，每行只播放有效帧
- **速度可调** — 30~300ms/帧，设置页滑块调节，即时生效
- **自动随机动画** — 每约 30 秒随机切换到非 idle 行，2 秒后恢复
- **交互反馈** — 单击挥手、双击打开图鉴、右键弹出动作菜单

### 💬 AI 助手活动监测
- **事件文件轮询** — 监控 `~/.petdex/events/*.json`
- **对话气泡** — 宠物上方弹出显示 AI 响应内容（前 120 字）

### 🧘 健康提醒
| 类型 | 默认间隔 | 提示语示例 |
|------|---------|-----------|
| 久坐 | 55 分钟 | "起来活动一下吧～坐太久尾巴要长在椅子上啦！🐱" |
| 用眼 | 25 分钟 | "看看窗外吧～一直盯着屏幕，眼睛会变成熊猫眼的🐼" |
| 喝水 | 40 分钟 | "喝水时间到！你的身体正在喊「我好渴啊～」💧" |

- 跨天自动重置
- 间隔通过插件设置自定义（15~120 分钟）

### 🪟 窗口特性
| 特性 | 实现方式 |
|------|---------|
| 置顶悬浮 | `Topmost=True` + 每 3 秒重设防沉底 |
| 透明背景 | `TransparencyLevelHint="Transparent"` |
| 无边框 | `WindowDecorations="None"` |
| 位置记忆 | 保存到 `~/.petdex/config.json`，启动时恢复 |
| 开机自启 | Windows 注册表 `HKCU\...\Run` |
| 宠物为主窗口 | 启动仅显示宠物，设置窗按需打开 |

### 🔌 插件系统
支持热加载的插件系统，提供丰富的 SDK。插件在启动时从 `plugins/` 目录加载。

| 插件 | 说明 |
|------|------|
| 📌 **PinTopPlugin** | Ctrl+Alt+T 置顶/取消置顶窗口，带可定制的半透明边框指示 |
| 🤖 **AgentHubPlugin** | Agent 中心 —— 一个入口整合三块能力：本机 AI 助手活动监测（Reasonix、Claude Code、opencode、Alma）、订阅额度看板（DeepSeek 余额 + OpenCode Go 订阅用量，并向其它插件提供 AI 对话能力），以及本机 MCP 网关（`http://127.0.0.1:5188/mcp`，工具 `list_plugins` / `list_actions` / `invoke_action` / `get_quota` / `get_agent_status`） |
| 📋 **TodoPlugin** | 个人待办：从已登录 Outlook Web（收件箱 + 已发送）提取待办，支持列表展示、编辑描述、完成/删除、导出 Markdown 日报；通过宿主 AI 能力调用模型，自身不保存密钥 |
| 🧘 **HealthReminder** | 久坐/用眼/喝水定时提醒（现已实现为插件） |
| 🤖 **AutomationPlugin** | 自动化：固定时段启停外部程序 + 拖入 .py/.bat/.cmd/.ps1/.sh/.js/.vbs 脚本挂载，支持运行/编辑/删除/Cron 定时执行，并可绑定宠物单击/双击事件 |
| ⚙️ **SettingPlugin** | 设置中心 —— 开机自启（跨平台）、动画速度、深色模式、插件列表 |
| 🎧 **AirPodsPlugin** | 打开 AirPods 耳机仓时像 iPhone 那样弹出电量卡片：旋转的 3D 耳机模型、左右耳与充电仓电量、充电状态；进程内监听 BLE 广播（WinRT，无独立进程） |

### ⏱️ 全局统一定时任务（内置调度器）
- 主程序通过 DI 注册唯一的**内置**调度器（`SchedulerService`），以构造函数注入的方式全局共享，插件统一通过 `host.Scheduler` 使用。不再依赖 Quartz.NET：空载时只有一个挂起的 `await`，没有额外线程池。
- 支持 cron（5 字段 Unix 与 6/7 字段 Quartz，含 `*/n`、范围、列表、`MON-FRI` 名称）、固定间隔、一次性延时，以及暂停/恢复/移除。
- 注册与控制 API 都是同步非阻塞的（没有 `lock` + `GetAwaiter().GetResult()`）；同一个任务不会并发执行。
- 不支持的 Quartz 语法（`L`、`W`、`#`）在注册时直接抛异常，而不是静默永不触发。
- 插件禁止自建定时器；自动查询、健康提醒、悬浮刷新、超时恢复、后台清理等全部走该全局调度器。

### 🧩 插件依赖注入
- 插件通过宿主 DI 容器（`ActivatorUtilities`）构造，构造函数只接收一个 **`PluginContext`**，其中聚合了 `Logger`、`Localizer`、按插件隔离的 `Scheduler`、`Config`、`Dispatcher`、插件级 `Events` 与 `Host`。
- 后续新增公共能力只需扩展 `PluginContext`，所有插件构造函数无需改动。
- 任务 id 自动按插件加前缀，插件卸载时自动清理，热重载不再泄漏定时任务。
- 插件级事件自动绑定插件名并在清理时反注册；配置键名保持原样，兼容已有插件数据。

### ⚙️ 设置功能（SettingPlugin）
原设置窗口已移除，设置功能现由 **SettingPlugin** 提供（右键宠物 → ⚙️ 设置）：

| 设置项 | 实现 |
|--------|------|
| 🚀 开机自启 | 跨平台（Windows 注册表 / macOS LaunchAgents / Linux autostart） |
| 🐱 动画速度 | 30–300 ms/帧 滑块 |
| 🎨 深色模式 | 主题切换 |
| 🌐 语言 | zh-CN / en-US 下拉，即时生效 |
| 🧩 插件列表 | 浏览已加载插件 |

### 🌐 多语言（i18n）

基于 **Lang.Avalonia**（MIT）。所有界面文本集中在 `yopet/I18n/` 词条库：

| 文件 | 语言 |
|------|------|
| `I18n/zh-CN.json` | 简体中文（默认） |
| `I18n/en-US.json` | English |

- **切换语言**：右键宠物 → ⚙️ 设置 → 语言下拉（即时生效，菜单/动作就地刷新）
- key 遵循 `Localization.<模块>.<名称>`（如 `Localization.PetWindow.MenuPetdex`）；key 缺失时回退显示原始 key 便于发现
- **插件文本共用统一词条库**——插件词条并入同一 `I18n/*.json`（见 `skills/yopet-sdk.md` 第 9 章）

---

## 🏗️ 项目架构

```
yopet.sln
├── yopet.Core/           纯领域模型 + 接口（无 UI 依赖）
│   ├── Models/           PetDefinition、AppConfig、事件模型
│   └── Interfaces/       IConfigService、IPetdexService 等
├── yopet.Sdk/            插件 SDK（命名空间统一为 `yopet.Sdk`；完整开发指南见 `skills/yopet-sdk.md`）
│   ├── Interfaces/       IPlugin、IPluginHost、IPluginCatalog、日志/本地化/调度/配置/事件接口
│   ├── Hosting/          PluginBase、PluginContext、PluginAttribute、PluginPermissions、PluginPlatforms
│   ├── Configuration/    PluginConfig* 配置模型与回退实现
│   ├── Events/           事件池、插件级事件作用域、IEventBus
│   ├── Files/            IFileDropHandler、FileDropContext
│   ├── Ai/               IAiChatService 契约（插件间共享的 AI 能力）
│   ├── Scheduling/       调度器回退实现
│   ├── Logging/          日志回退实现
│   ├── Localization/     本地化与回退实现
│   └── UI/               动作、[McpAction]、气泡/列表模型、动画、UI 调度回退
├── yopet.Services/       服务实现层
│   ├── ConfigService.cs          JSON 配置持久化
│   ├── PetdexService.cs          Petdex 宠物扫描/加载
│   ├── ActivityMonitor.cs        AI 事件监控
│   ├── PluginLoader.cs           插件发现与加载
│   ├── PluginHostImpl.cs         插件宿主实现（含宿主设置 API）
│   └── SchedulerService.cs       全局内置调度器（DI 单例，主程序与插件共用）
├── yopet.ViewModels/     MVVM ViewModel 层
│   └── PetViewModel.cs           宠物逻辑 + 交互
└── yopet/                Avalonia 应用层
    ├── App.axaml/.cs             应用入口 + DI 容器
    ├── PetWindow.axaml/.cs       宠物悬浮窗（透明置顶）
    ├── Controls/                 自定义控件（SpritesheetView）
    ├── Views/                    对话框页面（Petdex、插件配置等）
    └── Styles/Themes/            深色 & 浅色主题
```

**依赖链**：`Core ← Services ← ViewModels ← App`

---

## 🛠️ 技术栈

| 组件 | 版本说明 |
|------|---------|
| .NET | 10.0 |
| Avalonia | 12.1.4 (FluentTheme) |
| CommunityToolkit.Mvvm | 8.4.0（源生成器） |
| SkiaSharp | 3.119.4-preview.1.1 |
| 调度器 | 内置（`SchedulerService`）—— cron / 间隔 / 一次性 |
| 目标平台 | Windows (x64) · macOS (osx-x64/osx-arm64) · Linux |

---

## 🚀 构建与运行

```bash
# 构建
dotnet build yopet.sln

# 运行
dotnet run --project yopet\yopet.csproj

# 测试（cron 解析 + 调度器语义）
dotnet test tests\yopet.Tests\yopet.Tests.csproj
```

### MSI 安装包
使用 `installer/pack.ps1` PowerShell 脚本通过 WiX Toolset 生成 MSI 安装包：

```powershell
# 确保已安装 WiX，然后执行：
.\installer\pack.ps1
```

---

## 🐾 安装宠物

```bash
# 浏览可用宠物
# 访问 https://petdex.crafter.run

# 安装宠物
npx petdex install kirby
npx petdex install boba

# 或在宠物图鉴的输入框中直接输入安装命令
```

---

## 📦 精灵图规格

| 属性 | 标准值 |
|------|--------|
| 总尺寸 | 1536 × 1872 px |
| 网格 | 8 列 × 9 行 |
| 单帧尺寸 | 192 × 208 px |
| 格式 | WebP 或 PNG |
| 空白帧 | 尾部空白自动跳过 |

**动画行对照：**

| 行 | 状态 | 说明 |
|-----|------|------|
| 0 | idle | 待机/呼吸 |
| 1 | running-right | 向右跑 |
| 2 | running-left | 向左跑 |
| 3 | waving | 挥手 |
| 4 | jumping | 跳跃 |
| 5 | failed | 失败/沮丧 |
| 6 | waiting | 等待 |
| 7 | running | 忙碌工作 |
| 8 | review | 审查代码 |

---

## ⚙️ 配置文件

**应用配置** — `%APPDATA%\yopet\config.json`

```json
{
  "WindowWidth": 420,
  "WindowHeight": 768,
  "PetName": "yopet",
  "CurrentPetId": "petdex:kirby",
  "PetWindowX": 1200,
  "PetWindowY": 100,
  "IsDarkTheme": true,
  "EnableAutoStart": false,
  "AnimFrameDurationMs": 100.0
}
```

**其他路径：**

| 路径 | 用途 |
|------|------|
| `~/.codex/pets/<slug>/` | Petdex 宠物安装目录（Codex） |
| `~/.petdex/pets/<slug>/` | Petdex 宠物安装目录（Petdex CLI） |
| `~/.petdex/events/` | AI 助手事件文件 |
| `~/.petdex/thumbs/` | 宠物缩略图缓存 |
| `~/.petdex/telemetry.json` | Petdex 遥测 |

---

## ⌨️ 快捷键与交互

| 操作 | 效果 |
|------|------|
| 单击宠物 | 宠物挥手回应，切换到 waving 动画行 |
| 双击宠物 | 打开宠物图鉴 |
| 右键宠物 | 打开动作菜单（切换宠物 / 插件动作 / 设置 / 退出） |
| 拖动宠物 | 任意位置拖动宠物窗口 |
| Enter (图鉴输入框) | 执行 `npx petdex install` |
| 🔄 (图鉴) | 刷新宠物列表 |

---

## 📄 许可证

MIT 许可证 — 详见 [LICENSE](LICENSE) 文件。

---

## 🙏 致谢

- **Petdex** — 宠物共享生态，由 [Crafter](https://crafter.run) 提供
- **Avalonia** — 跨平台 UI 框架
- **SkiaSharp** — 2D 图形库
- **CommunityToolkit.Mvvm** — MVVM 源生成器
