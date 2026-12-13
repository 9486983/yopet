# TodoPlugin · 个人待办

把邮件、手动输入以及后续接入的任何来源，统一整理成个人待办清单。

## 功能

- **待办清单**：右键宠物 → 📋 待办清单，按「待办中 / 全部 / 已完成」筛选
- **新增 / 编辑**：编辑标题、描述、状态、优先级、截止日期、标签
- **完成 / 重新打开 / 删除**：列表行内一键操作
- **从邮件导入**：扫描邮件导出目录，把需要本人行动的邮件提炼成待办
- **拖放导入**：把 `.eml` / `.md` / `.txt` 拖到宠物上，直接从这些文件提取待办
- **导出日报**：把**已有待办**生成 `todo-YYYY-MM-DD.md` 并打开（不是导出邮件）
- **定时导入**：按 cron 自动扫描邮件（默认关闭）

## 统一输入模型

所有来源都先转成 `TodoDraft`，再交给 `TodoStore` 去重落盘：

```text
邮件 / 手动 / Agent / 文件 …
        ↓  ITodoSource.CollectAsync
     TodoDraft
        ↓  TodoStore.AddOrUpdate
   yopet_todos.json
        ↓
   列表 / Markdown 日报
```

- `TodoDraft` 字段：Title、Description、Source、SourceKey、SourceRef、DueAt、Priority、Tags、Category、Focus、Engine
- `SourceKey` 用于幂等导入：同一封邮件重复导入只更新，不会无限新增
- 已完成 / 已取消的条目不因为再次导入而复活
- 手动创建的待办永远不会被去重合并

### 新增一个来源

在 `Sources/` 下实现 `ITodoSource`（无参构造），插件启动时会通过 `TodoSourceRegistry`
自动发现。不需要改存储、列表或编辑页。

## AI 能力：由 Quota Board 统一提供

本插件**不保存、不读取任何 API Key**。它通过宿主能力注册表取用
`IAiChatService`，由 Quota Board（AiQuotaPlugin）在内部解析凭据并完成调用：

```text
TodoPlugin ──IAiChatService──> Quota Board
                                  ├─ OpenCode Go（Key / 本机 auth.json）
                                  ├─ DeepSeek（deepseek_api_key）
                                  └─ 本机 Agent CLI
```

- 来源顺序：OpenCode Go → DeepSeek → 本机 Agent；调用方只看得到“是否可用 + 模型列表”，
  拿不到 Key、Token 或 Authorization 头。
- 用户可在 Quota Board 的「AI 能力」里关闭「允许其它插件调用 AI」；关闭后本插件自动使用离线模板。
- 没有可用来源、网络失败或超时都会降级到离线关键词模板，并在导入结果里注明。
- 本插件因此不需要申请网络权限。

## 邮件数据从哪来

插件**不连接 Outlook / Exchange，也不会自动读取收件箱**。它只读本地文件：

1. 默认目录 `文档/email_inbox`：把导出的 `.eml` / `.md` / `.txt` 放进去；
2. 或直接把邮件文件拖到宠物上。

放好后，打开待办清单 → 点「导入邮件」。没有导入之前，清单是空的，
「导出待办日报」也只会导出已有待办（不会去抓邮件）。

## 邮件输入

- 目录：默认 `文档/email_inbox`，可在清单页「更多 → 打开邮件文件夹」打开
- 支持：`.eml`、`.md`、`.txt`
  - `.eml`：内置轻量 MIME 解析（multipart / base64 / quoted-printable / UTF-8 / GBK）
  - `.md` / `.txt`：兼容「邮件转 Markdown」插件的输出格式
  - `.msg`：暂不支持，请先用「邮件转 Markdown」转换
- 同一会话（主题 + 发件人）只保留最新一封，避免重复
- 只有需要本人行动的邮件才会进入待办（待办类、直接点名本人、或重点关注且未闭环）
- `.msg` 需要先转换；插件不会为了解析它去申请额外的进程/网络权限

## 数据文件

默认 `文档/yopet_todos.json`，可用高级配置项 `todo_store_file` 修改。示例：

```json
[
  {
    "Id": "a1b2c3d4e5f6",
    "Title": "修复 BOM 数量计算",
    "Description": "背景…\n\n需要做什么：…\n\n来源：Meredith · 2026-12-10 02:27 · 待办",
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

## 设置页（只保留 3 项）

面向不懂技术的用户，设置页只显示：

1. **每天自动导入**（开关）
2. **导入时间**（常用预设）
3. **你主要负责什么？**（可选，一句话）

邮件文件夹不在设置里出现：默认使用 `文档/email_inbox`，需要时从待办清单页的
「更多 → 打开邮件文件夹」直接打开，或把邮件文件拖到宠物上。
其余全部使用默认值，高级用户可以直接改 `config.json` 里的
`todo_store_file` / `todo_report_dir` / `todo_focus_keywords` / `todo_window_hours` /
`todo_max_mails` / `todo_ai_provider` / `todo_ai_model`。

| 项 | 默认值 |
| --- | --- |
| 待办文件 | `文档/yopet_todos.json` |
| 日报输出目录 | `文档/todo_reports` |
| 邮件时间窗口 | 24 小时 |
| 单次最多邮件 | 40 |
| 定时导入 | 关闭，cron `0 8 * * *` |

## 已知边界

- 不直接驱动 Outlook 网页，需要先把邮件导出到导入目录（或拖入文件）
- 不读取已读状态、收件箱折叠分组等 Outlook 专有信息
- 未闭环状态由模型根据单封邮件判断，不会回查历史会话；模型证据不足时会标为「待确认」
- 邮件链接需要登录对应邮箱后才能打开
