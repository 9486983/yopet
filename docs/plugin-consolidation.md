# 插件收敛设计：设置 / 程序定时启停 / 脚本管理器

> 状态：**P1 / P2 已落地**（2026-12-11），P3 待做
> 分支：`feature/plugin-consolidation`
> 涉及插件：`SettingPlugin`、`ProgramSchedulerPlugin`、`ScriptManagerPlugin`
>
> 落地结果：`ProgramSchedulerPlugin` + `ScriptManagerPlugin` 合并为 `AutomationPlugin`
> （`Programs` / `Scripts` 两个子模块，配置键与脚本目录保持不变，历史数据零迁移）。
> 剩下 P3：`SettingPlugin` 瘦身（把自启 / 动画 / 语言 / 主题交还核心）。

## 1. 现状盘点

| 能力 | 设置 `SettingPlugin` | 程序定时启停 `ProgramSchedulerPlugin` | 脚本管理 `ScriptManagerPlugin` |
| --- | --- | --- | --- |
| 列表弹窗 + 行内下拉操作 | 插件列表（只读） | ✅ | ✅ |
| 用「隐藏配置段 + ConfigValueChanged」充当编辑表单 | — | ✅ `psp_edit_*` | ✅ 每个脚本一条 `cron_<file>` |
| 注册 cron 定时任务 | — | ✅ `psp_{id}_start` / `psp_{id}_stop` | ✅ `cron_<file>` |
| 启动外部程序 / 脚本 | — | ✅ `ProgramLauncher`（进程树、优雅关闭） | ✅ 解释器探测、参数提示、输出捕获 |
| 进程生命周期管理 | — | ✅ 停止 / 强制结束 | ❌ 起完就不管 |
| 宠物单击 / 双击绑定 | — | — | ✅ |
| 应用级设置（主题 / 语言 / 动画 / 自启） | ✅ | — | — |

### 1.1 三个真正的冗余点

1. **「到点执行某样东西」有两套实现**
   `ProgramScheduler` 与 `ScriptManager` 各自维护一份规则数据、一套 cron 注册、一套列表 + 编辑 UI。
   同一个目标（如 `backup.bat`）可以被两边同时调度，互不知情 → 并发执行、无法统一停用。

2. **「运行进程」有两套轮子**
   `ProgramLauncher` 会跟踪进程、`CloseMainWindow` 超时后杀进程树；`ScriptManager` 只负责起进程和读输出。
   两者对工作目录、参数转义、编码、失败提示的处理不一致。

3. **「设置入口」出现两次**
   `SettingPlugin` 自己注册了一段配置（自启 / 动画速度 / 语言），`UnifiedSettingsView` 又聚合了**所有**插件（含它自己）的配置段。
   而主题、语言、动画速度、开机自启本质属于**应用设置**，不该由一个可卸载插件持有取值。

### 1.2 现有实现里值得顺手修掉的坑

- `ProgramSchedulerPlugin` 用 `psp_edit_*` 一堆散装配置键当表单，靠 `ConfigValueChanged` + 200ms 去重来"保存"：
  没取消、没校验回显、保存一次触发多条 key，新增和编辑走同一条路径容易重复插入。
- `ScriptManagerPlugin` 1345 行里约一半是列表/编辑/确认弹窗的样板代码，与 `ProgramScheduler` 高度重复。
- 两套 jobId 命名体系（`psp_*` 与 `cron_*`）让"暂停所有定时任务"这种统一操作做不到。

## 2. 目标结构

```
plugins/
  SettingsPlugin         → 瘦身：只做「应用设置 + 插件管理」入口，不持有业务配置
  AutomationPlugin       → 新增：程序 / 脚本 / 触发 三合一
shared/
  AutomationKit          → RuleStore<T>、ProcessRegistry、ActionExecutor、TriggerBinder
  PluginUiKit（可选）    → 统一的规则列表页 + 分步编辑向导
```

一句话：**能力收敛成两个插件，运行时收敛成一套。**

- `SettingsPlugin` 管"怎么用这个宠物"（外观、语言、自启、插件开关）。
- `AutomationPlugin` 管"宠物能替你做什么"（定时、点击、开机，跑程序、跑脚本、开链接、弹提醒）。

### 2.1 统一数据模型

一条规则 = **触发器** + **动作** + **停止策略**：

```jsonc
{
  "version": 2,
  "rules": [
    {
      "id": "r_01",
      "name": "开工环境",
      "enabled": true,
      "trigger": { "type": "daily-window", "start": "09:00", "stop": "18:00" },
      "action":  { "type": "program", "path": "D:/Tools/dev.exe", "args": "", "workDir": "D:/Work" },
      "stopPolicy": "close-main-window"      // none | close-main-window | kill-tree
    },
    {
      "id": "r_02",
      "name": "一键备份",
      "enabled": true,
      "trigger": { "type": "pet-click", "button": "double" },
      "action":  { "type": "script", "file": "backup.py", "interpreter": "python" }
    }
  ]
}
```

**触发器**

| type | 说明 | 来源 |
| --- | --- | --- |
| `manual` | 只在列表里手动运行 | 新增 |
| `cron` | 标准 cron 表达式 | 两个插件已有 |
| `daily-window` | 每天固定时段：到点启动，到点停止 | 程序定时启停 |
| `pet-click` / `pet-double-click` | 宠物单击 / 双击 | 脚本管理器 |
| `startup` | yopet 启动时 | 新增 |
| `idle` | 空闲 N 分钟 | 新增（可选） |

**动作**

| type | 说明 |
| --- | --- |
| `program` | 启动外部程序，可带参数 / 工作目录 / 停止策略 |
| `script` | 运行脚本库中的脚本，复用解释器探测与参数提示 |
| `url` | 打开链接 / 文件 |
| `notify` | 只弹一个气泡（提醒类） |

这样 `daily-window` 只是"带结束时间的触发器"，不必再和脚本定时各写一套；`stopPolicy` 也从规则字段下沉到动作里，语义更清楚。

### 2.2 运行时收敛

```
AutomationPlugin
 ├── TriggerBinder     把每个 enabled 规则翻译成 Scheduler.Register / Events.Register
 ├── ActionExecutor    唯一的"怎么跑"入口（程序 / 脚本 / 链接 / 提醒）
 └── ProcessRegistry   记录由 yopet 启动的进程 pid + 规则 id，提供运行状态与停止
```

关键约束：

1. **同一条规则同时只有一个实例在跑**（`ProcessRegistry` 去重），解决现在两插件互相踩的问题。
2. **所有定时都走 `Scheduler`**，jobId 统一 `auto_{ruleId}` / `auto_{ruleId}_stop`，便于整体暂停。
3. **脚本库独立于规则**：脚本仍是"资产"（拖入、编辑、删除、快照备份），规则只是引用文件名，删除脚本时提示哪些规则会失效。

### 2.3 设置插件瘦身

| 现有职责 | 去向 |
| --- | --- |
| 开机自启 | 核心：`StartupService`（注册表 / LaunchAgent / autostart，代码照搬 `AutoStartHelper`） |
| 动画速度、语言、主题 | 核心设置，由 `IConfigService` 持有，`UnifiedSettingsView` 直接读写 |
| 统一设置中心 | 保留 `UnifiedSettingsView`，作为核心视图（不再是插件的 `ShowCustomView`） |
| 插件列表 | 升级为「插件管理」：启用 / 禁用、热重载、打开数据目录、看日志 |

> 也就是说 `SettingPlugin` 最终只剩「插件管理 + 关于」，或者干脆并入核心 UI 的一个页签。
> 判断标准：**卸载这个插件之后，宠物的外观/语言/自启还应该正常工作。**

### 2.4 消除 UI 样板

把现在散在两处的模式抽成可复用构件：

- `RuleListPage`：标题 + 表格 + 行内下拉 + 工具栏（新增/刷新/全部暂停），替掉两份几乎一样的 `ListDialogConfig`。
- `RuleEditorWizard`：分步向导（选触发 → 选动作 → 填参数 → 确认），基于 `IDialogView<T>` 而不是"隐藏配置段 + ConfigValueChanged"。
- `RuleStore<T>`：JSON 持久化 + 原子写入 + 版本号 + 迁移钩子。

## 3. 迁移方案

旧数据 → 新模型（首次启动 `AutomationPlugin` 时执行一次，写 `migrated: 2` 标记）：

| 旧数据 | 新规则 |
| --- | --- |
| `psp_rules`（Window） | `trigger: daily-window` + `action: program` + `stopPolicy: close-main-window` |
| `psp_rules`（Once） | `trigger: cron`（启动时间）+ `action: program` + `stopPolicy: none` |
| `cron_<file>` | `trigger: cron` + `action: script` |
| `event_single_click_script` | `trigger: pet-click` + `action: script` |
| `event_double_click_script` | `trigger: pet-double-click` + `action: script` |

迁移期策略：旧插件保留一个版本，**只读不写**（导出完就停用调度），确认用户数据无误后删除。
脚本目录从 `plugins/.../scripts` 迁到 `%AppData%/yopet/automation/scripts`（插件目录会被覆盖/重装清空，这是现存隐患）。

## 4. 分期落地

| 阶段 | 内容 | 产出 |
| --- | --- | --- |
| P0 | 本分支：额度查询插件扩展（DeepSeek + OpenCode Go） | 已完成 |
| P1 | 抽 `AutomationKit`：`ProcessRegistry` / `ActionExecutor` / `RuleStore`，两个旧插件改为引用 | 行为不变，去掉重复轮子 |
| P2 | 新建 `AutomationPlugin`（规则模型 + 列表 + 向导），实现一次性迁移 | 新入口可用，旧插件只读 |
| P3 | 下线 `ProgramSchedulerPlugin`、`ScriptManagerPlugin`；`SettingPlugin` 瘦身为插件管理 | 三插件 → 两插件 |
| P4 | `PluginUiKit`（列表页 / 向导）推广到其它插件 | 后续插件不再复制样板 |

每阶段的验收标准：**同一能力只有一个入口、一份数据、一条执行路径**；旧数据迁移后手动触发一次，行为与迁移前一致。

## 5. 待确认

1. `SettingPlugin` 是保留为「插件管理」页，还是彻底并入核心 UI？
2. 自动化规则是否需要一个"全局暂停"开关（开会 / 演示时一键停掉所有定时）？
3. 脚本库迁到用户数据目录后，是否需要保留旧目录的一次性导入？
