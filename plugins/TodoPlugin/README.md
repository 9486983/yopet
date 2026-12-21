# TodoPlugin · 个人待办

把 **Azure DevOps 最近更新的票据**、**已登录的 Outlook Web** 邮件和手动输入统一整理成个人待办清单。

## 功能

- **待办清单**：右键宠物 → 📋 待办清单，按「待办中 / 全部 / 已完成」筛选
- **日期筛选**：按「这条记录加入应用的日期」筛选（不是邮件收到时间，也不是截止日期），默认今天；日期旁显示健康色：全部完成 = 绿，高优先级已完成但仍有未完成 = 黄，任意高优先级未完成 = 红；点开月历后每一天也按同样规则着色
- **新增 / 编辑**：和清单同宽的表单，Arc 输入框 + 状态/优先级选择器，编辑标题、描述、状态、优先级、截止日期、标签
- **完成 / 重新打开 / 删除**：列表行内一键操作
- **同步数据**：分两段刷新——Azure DevOps 票据先落盘并刷新列表，Outlook 邮件抓取 + AI 汇总完成后再刷新一次；自动做语义关联去重
- **待办工作区（大页面）**：点待办看板右上角放大按钮进入；默认是全宽的紧凑票据列表（类型/编号/状态与标题同行，一屏可看更多），点击条目展开右侧详情（描述、评论、关联邮件、跳转 DevOps / Outlook），详情顶部「收起明细」可收回到列表视图
- **默认类型 / 状态筛选**：数据全部加载，但默认优先显示类型 `Bug / Defect / Requirement`、状态 `Active / Failed / Fixed / In Progress / New / Not Started`；可通过下拉切换到「全部」或单独某个状态（如 `Retest`、`Fixed`、`Resolved`）或具体类型
- **汇报邮件**：勾选已处理的票据 / 邮件 → 底部「写汇报邮件」→ 填写收件人 / 抄送 / 主题 / 正文，发送时自动在末尾附上所选条目的编号、类型、状态、标题与链接；优先经 Outlook Web（Alma 内置浏览器 → Edge CDP）发送，找不到发送按钮时保留草稿，最后回退到系统默认邮件客户端（mailto）
- **导出日报**：把已有待办生成 `todo-YYYY-MM-DD.md` 并打开（不是导出邮件）
- **定时导入**：每天按设定时间自动同步（默认关闭）

## 数据源：Azure DevOps

- 读取项目里「最近更新」的工作项（WIQL 按 `System.ChangedDate` 倒序，默认最近 14 天，最多 100 条），并批量取字段与评论
- 认证优先使用本机 `az login`（`az account get-access-token` 换取 Azure DevOps 令牌，不落盘密钥）；也可以设置环境变量 `YOPET_DEVOPS_PAT` / `AZURE_DEVOPS_EXT_PAT`，或高级配置项 `todo_devops_pat`
- 默认组织/项目为通用占位 `your-organization` / `Your Project`，请用高级配置 `todo_devops_org` / `todo_devops_project`（以及 `todo_devops_days`）填入自己的组织与项目
- 票据进入待办时以 `devops:{org}/{project}:{id}` 为 `SourceKey`，标题带 `#编号`；DevOps 状态为 Closed/Done/Removed 时同步关闭对应待办

## 语义关联与去重（工作区）

```text
Azure DevOps 票据 ─┐
                   ├─→ TicketEmailLinker ─→ TicketEmailLink[] ─→ WorkspaceQuery
Outlook 邮件 ──────┘     ① 显式编号              │
                          ② AI 语义                ├─ 已关联票据的邮件：挂在票据下，不再单独出现
                          ③ 关键词/编号/标题回退   └─ 未关联票据的邮件：作为独立「邮件主体」展示
```

- **以 DevOps 数据为准**：票据是主体；邮件一旦绑定到票据，工作区与待办清单都不再重复出现该邮件（未完成的邮件待办会被吸收，已完成的保留作历史）
- **邮件先独立、票据出现后绑定**：每次同步都会用全部票据重新匹配已存的邮件，DevOps 新出现的票据会自动认领之前独立的邮件
- 关联证据随链接保存（`explicit` / `ai` / `keyword`、置信度、原因），右侧「关联邮件」里可见
- 邮件与票据的快照、关联表存在 `yopet_todo_workspace.json`（与待办文件同目录），原子写入

## 数据源：Outlook Web

插件**不读本地 `.eml` 文件夹，也不直接调用 Outlook / Microsoft Graph API**。它复用已经登录的 Outlook Web 页面：

- 地址：`https://outlook.cloud.microsoft/mail/inbox/` 与 `/sentitems`
- 浏览器通道：优先 **Alma 内置浏览器（`alma iab`）**；没有 Alma 时自动使用 **Edge 独立配置目录**（`%LOCALAPPDATA%\yopet\edge-outlook`，首次弹窗登录一次，之后保留登录态）
- 收件箱：读取 `[role="option"][data-convid]` 行，提取发件人、主题、时间、摘要，并按 `convId` 去重
- 已发送：读取主题，用于判断「本人是否已经回复」
- 邮件链接：`https://outlook.cloud.microsoft/mail/inbox/id/<URL-encoded convId>`
- 登录失效 / 页面停在 `login.microsoftonline.com` 时明确报错，不编造邮件内容

> 两条通道都不可用时明确提示登录 / 安装 Edge，**不会退回本地文件**。

### 已实现 / 待实现（对照提示词文档）

已实现：

- 收件箱 + 已发送交叉读取
- 24 小时窗口提示、主题去重、Outlook 深链
- AI 分类（待办 / 会议 / FYI）、重点关注、是否需要本人行动
- 已回复主题注入提示词，辅助模型判「已闭环」
- 没有预览的邮件会打开阅读窗格读取完整会话，再交给 AI（Alma 通道）
- 同一会话的回复不会覆盖原待办；回复归为无需本人行动时自动闭环
- 登录态检测、失败明确报错

待实现：

- `.open_items.json` 跨日未闭环跟踪与停滞天数
- Edge 通道读取完整正文（当前 Edge 仍用列表预览）
- 周末口径与更精细的 `今天 / 昨天` 分组切分

## 统一输入模型

所有来源都先转成 `TodoDraft`，再交给 `TodoStore` 去重落盘：

```text
Outlook Web / 手动 / 后续来源
        ↓  ITodoSource.CollectAsync
     TodoDraft
        ↓  TodoStore.AddOrUpdate
   yopet_todos.json
        ↓
   列表 / Markdown 日报
```

- `TodoDraft` 字段：Title、Description、Source、IsReply、SourceKey、SourceRef、DueAt、Priority、Tags、Category、Focus、Engine
- `SourceKey` 用于幂等导入：同一封邮件重复导入只更新，不会无限新增
- 同一会话的回复不会覆盖原待办的标题/描述，也不会在没有原待办时单独新增一条；明确写了「已修复 / 已解决」的回复会把原待办自动置为 Done
- 已完成 / 已取消的条目不因为再次导入而复活
- 手动创建的待办永远不会被去重合并
- 只有「待办」分类或「是否需要我做 = 是」的邮件才进入清单；FYI 不会因为 focus=true 就变成待办

### 新增一个来源

在 `Sources/` 下实现 `ITodoSource`（无参构造），插件启动时会通过 `TodoSourceRegistry` 自动发现。不需要改存储、列表或编辑页。

### 目录结构

```text
Core/        统一模型与配置（TodoItem / TodoStore / TodoOptions，HtmlText）
Sources/     ITodoSource 与 Outlook Web 来源
Devops/      Azure DevOps 客户端、认证、工作项模型与草稿映射
Workspace/   工作区模型 / 存储 / 语义关联器 / 同步服务
Views/       TodoBoardView（小看板）、TodoWorkspaceView（大页面）、
             TicketDetailView / EmailDetailView / WorkspaceEntryCard 等 UserControl
```

## AI 能力：由 Quota Board 统一提供

本插件**不保存、不读取任何 API Key**。它通过宿主能力注册表取用 `IAiChatService`，由 Agent 中心（AgentHubPlugin，原 AiQuotaPlugin 订阅额度模块）在内部解析凭据并完成调用：

```text
TodoPlugin ──IAiChatService──> Quota Board
                                  ├─ OpenCode Go（Key / 本机 auth.json）
                                  ├─ DeepSeek（deepseek_api_key）
                                  └─ 本机 Agent CLI
```

- 来源顺序：OpenCode Go → DeepSeek → 本机 Agent；调用方只看得到“是否可用 + 模型列表”，拿不到 Key、Token 或 Authorization 头。
- 用户可在 Quota Board 的「AI 能力」里关闭「允许其它插件调用 AI」；关闭后本插件自动使用离线模板。
- 没有可用来源、网络失败或超时都会降级到离线关键词模板，并在导入结果里注明。
- 本插件因此不需要申请网络权限。

## 设置页（只保留 3 项）

面向不懂技术的用户，设置页只显示：

1. **每天自动导入**（开关）
2. **导入时间**（常用预设）
3. **你主要负责什么？**（可选，一句话）

其余全部使用默认值，高级用户可以直接改 `config.json` 里的
`todo_store_file` / `todo_report_dir` / `todo_focus_keywords` / `todo_window_hours` /
`todo_max_mails` / `todo_ai_provider` / `todo_ai_model`。

## 数据文件

默认 `文档/yopet_todos.json`，可用高级配置项 `todo_store_file` 修改。示例：

```json
[
  {
    "Id": "a1b2c3d4e5f6",
    "Title": "修复 BOM 数量计算",
    "Description": "背景…\n\n需要做什么：…\n\n来源：Alex · 2026-12-10 02:27 · 待办",
    "Status": "open",
    "Priority": "high",
    "Tags": ["PLM", "BOM"],
    "Source": "email",
    "SourceKey": "email:8f3c1a2b9d0e",
    "SourceRef": "https://outlook.cloud.microsoft/mail/inbox/id/…",
    "DueAt": "2026-12-15",
    "Category": "待办",
    "Focus": true,
    "CreatedAt": "2026-12-13T09:00:00+08:00",
    "UpdatedAt": "2026-12-13T09:00:00+08:00",
    "CompletedAt": null,
    "Engine": "OpenCode Go · deepseek-v4.1-flash"
  }
]
```

写入采用临时文件 + 原子替换；文件损坏时会先改名为 `.bad-时间戳` 再重新开始，不静默覆盖。

## 默认配置

| 项 | 默认值 |
| --- | --- |
| 待办文件 | `文档/yopet_todos.json` |
| 日报输出目录 | `文档/todo_reports` |
| 邮件时间窗口 | 24 小时 |
| 单次最多邮件 | 40 |
| 定时导入 | 关闭，cron `0 8 * * *` |

## 已知边界

- 需要 Alma 内置浏览器或 Edge 独立配置目录已登录 Outlook
- 不直接驱动 Outlook 网页以外的客户端，不读取 `.eml` / `.msg`
- Edge 登录态保存在 `%LOCALAPPDATA%\yopet\edge-outlook`，只用于读取 Outlook
- 未闭环状态由模型根据单封邮件与已发送主题判断，不会回查历史会话
- 邮件链接需要登录对应邮箱后才能打开
