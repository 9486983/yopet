# TodoPlugin · 个人待办

把邮件、手动输入以及后续接入的任何来源，统一整理成个人待办清单。

## 功能

- **待办清单**：右键宠物 → 📋 待办清单，按「待办中 / 全部 / 已完成」筛选
- **新增 / 编辑**：编辑标题、描述、状态、优先级、截止日期、标签
- **完成 / 重新打开 / 删除**：列表行内一键操作
- **从邮件导入**：扫描邮件导出目录，把需要本人行动的邮件提炼成待办
- **拖放导入**：把 `.eml` / `.md` / `.txt` 拖到宠物上，直接从这些文件提取待办
- **导出日报**：生成 `todo-YYYY-MM-DD.md` 并打开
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

在 `Sources/` 下实现 `ITodoSource`（构造函数接收 `HttpClient` 或无参），插件启动时会通过
`TodoSourceRegistry` 自动发现。不需要改存储、列表或编辑页。

## 汇总引擎

按以下顺序选择，显式选择的引擎不可用时自动回退：

1. **OpenCode Go**（推荐）：复用额度插件里配置的 `opencode_go_key`，或自动读取本机
   `~/.local/share/opencode/auth.json` 的 `opencode-go` 登录信息。模型默认
   `deepseek-v4.1-flash`。
2. **DeepSeek**：复用 `deepseek_api_key`，模型 `deepseek-chat`。
3. **本地 Agent CLI**：默认 `opencode run --model opencode-go/deepseek-v4.1-flash {prompt}`。
4. **离线模板**：按关键词分类，断网或未配置凭据时兜底。

OpenCode Go 请求需要 `x-opencode-session` 头，插件为每次导入生成一个会话 id。

## 邮件输入

- 目录：设置里的「邮件导入目录」，默认 `文档/email_inbox`
- 支持：`.eml`、`.md`、`.txt`
  - `.eml`：内置轻量 MIME 解析（multipart / base64 / quoted-printable / UTF-8 / GBK）
  - `.md` / `.txt`：兼容「邮件转 Markdown」插件的输出格式
  - `.msg`：暂不支持，请先用「邮件转 Markdown」转换
- 同一会话（主题 + 发件人）只保留最新一封，避免重复
- 只有需要本人行动的邮件才会进入待办（待办类、直接点名本人、或重点关注且未闭环）

## 数据文件

默认 `文档/yopet_todos.json`，可在设置中修改。示例：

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

## 默认配置

| 项 | 默认值 |
| --- | --- |
| 待办文件 | `文档/yopet_todos.json` |
| 邮件导入目录 | `文档/email_inbox` |
| 日报输出目录 | `文档/todo_reports` |
| 汇总引擎 | OpenCode Go |
| 模型 | `deepseek-v4.1-flash` |
| 单封邮件超时 | 120 秒 |
| 邮件时间窗口 | 24 小时 |
| 单次最多邮件 | 40 |
| 定时导入 | 关闭，cron `0 8 * * *` |

## 已知边界

- 不直接驱动 Outlook 网页，需要先把邮件导出到导入目录（或拖入文件）
- 不读取已读状态、收件箱折叠分组等 Outlook 专有信息
- 未闭环状态由模型根据单封邮件判断，不会回查历史会话；模型证据不足时会标为「待确认」
- 邮件链接需要登录对应邮箱后才能打开
