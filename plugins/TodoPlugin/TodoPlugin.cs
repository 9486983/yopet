using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using TodoPlugin.Core;
using TodoPlugin.Devops;
using TodoPlugin.Outlook;
using TodoPlugin.Report;
using TodoPlugin.Sources;
using TodoPlugin.Views;
using TodoPlugin.Workspace;
using yopet.Core.Models;
using yopet.Sdk;
using yopet.Sdk.Ai;

namespace TodoPlugin;

/// <summary>
/// 个人待办插件 —— 统一收口 Outlook Web / 手动 / 后续来源的待办，
/// 提供列表展示、描述编辑、完成 / 重新打开、删除和 Markdown 日报导出。
///
/// 数据流：来源 → TodoDraft → TodoStore（去重 + 原子落盘）→ 列表 / 日报。
/// 新增来源只需实现 <see cref="ITodoSource"/>，界面与存储不需要改。
/// </summary>
[Plugin("待办清单", Version = "1.0.0",
    Description = "个人待办：从 Outlook Web 提取待办，支持展示、编辑描述、完成与日报导出",
    SupportedPlatforms = PluginPlatforms.All,
    Permissions = PluginPermissions.Filesystem | PluginPermissions.Network
                  | PluginPermissions.Ui | PluginPermissions.Scheduler | PluginPermissions.Process)]
public sealed class TodoBoardPlugin : PluginBase
{
    private const string AutoImportJobId = "todo_auto_import";

    private static readonly JsonSerializerOptions McpJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly SemaphoreSlim _importLock = new(1, 1);

    private IPluginHost? _host;
    private TodoBoardView? _boardView;
    private TodoWorkspaceView? _workspaceView;
    private TodoStore? _store;
    private string? _storePath;
    private WorkspaceStore? _workspaceStore;
    private string? _workspacePath;
    private IReadOnlyList<ITodoSource> _sources = Array.Empty<ITodoSource>();

    public TodoBoardPlugin(PluginContext context)
        : base(context)
    {
    }

    public override string Name => T("Name");

    public override string Description => T("Description");

    private static DateTimeOffset Now => DateTimeOffset.Now;

    // ──────────────────────────────────────────────
    //  初始化
    // ──────────────────────────────────────────────

    public override async Task InitializeAsync(IPluginHost host)
    {
        _host = host;
        await base.InitializeAsync(host);

        RegisterConfig(host);
        RegisterActions(host);

        _sources = TodoSourceRegistry.Discover();
        host.ConfigValueChanged += OnConfigChanged;
        RestartSchedule();

        Logger.Info($"待办插件已加载，来源: {string.Join(", ", _sources.Select(source => source.Id))}");

        if (Environment.GetEnvironmentVariable("YOPET_TODO_AUTO_OPEN") == "1")
            Post(() => _ = ShowBoardAsync());
    }

    public override Task CleanupAsync()
    {
        if (_host is not null)
        {
            Scheduler.Unregister(AutoImportJobId);
            _host.ConfigValueChanged -= OnConfigChanged;
        }

        return base.CleanupAsync();
    }

    private void RegisterActions(IPluginHost host)
    {
        host.RegisterAction(new PluginAction
        {
            Name = T("ActionBoard"),
            Emoji = "📋",
            Description = T("ActionBoardDesc"),
            Group = T("Group"),
            Target = ActionTarget.ContextMenu,
            Display = LocalizedDisplay.Of(
                name: () => T("ActionBoard"),
                group: () => T("Group"),
                description: () => T("ActionBoardDesc")),
            Callback = ShowBoardAsync,
        });

        host.RegisterAction(new PluginAction
        {
            Name = T("ImportEmail"),
            Emoji = "📥",
            Description = T("ActionImportEmailDesc"),
            Group = T("Group"),
            Target = ActionTarget.ContextMenu,
            Display = LocalizedDisplay.Of(
                name: () => T("ImportEmail"),
                group: () => T("Group"),
                description: () => T("ActionImportEmailDesc")),
            Callback = () => ImportAsync(manual: true),
        });
    }

    private void RegisterConfig(IPluginHost host)
    {
        // 面向非技术用户：只暴露 4 项，其余走默认值（高级用户可手动改 config.json）
        host.RegisterConfig(TodoConfigSchema.Create(T), Name);
    }

    // ──────────────────────────────────────────────
    //  Agent / MCP 可调用动作（[McpAction] 声明式暴露）
    // ──────────────────────────────────────────────

    [McpAction("list_todos",
        Name = "查看待办",
        Description = "列出 yopet 待办清单（JSON，含统计）。status 支持 open / doing / done / cancelled / all，默认返回未完成（open+doing）；可按关键词过滤标题与描述。",
        Emoji = "📋")]
    public Task<string> ListTodosAsync(
        [McpParameter("状态过滤：open / doing / done / cancelled / all（默认未完成 open+doing）")] string? status = null,
        [McpParameter("标题或描述关键词过滤（可选）")] string? keyword = null,
        [McpParameter("最多返回条数，默认 50，最大 200")] int limit = 50)
    {
        return InvokeAsync(() =>
        {
            var allItems = GetStore().All;
            var stats = TodoStore.ComputeStats(allItems, Now);

            var rawStatus = (status ?? "").Trim().ToLowerInvariant();
            var includeAll = rawStatus is "all" or "*";
            var activeOnly = rawStatus.Length == 0;
            HashSet<string>? allowed = null;
            if (!includeAll && !activeOnly)
            {
                allowed = rawStatus
                    .Split([',', ';', '|', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(ParseStatus)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            }

            IEnumerable<TodoItem> query = allItems;
            if (!includeAll)
                query = activeOnly
                    ? allItems.Where(item => !TodoStatus.IsClosed(item.Status))
                    : allItems.Where(item => allowed!.Contains(item.Status));

            var keywordText = keyword?.Trim() ?? "";
            if (keywordText.Length > 0)
            {
                query = query.Where(item =>
                    item.Title.Contains(keywordText, StringComparison.OrdinalIgnoreCase)
                    || item.Description.Contains(keywordText, StringComparison.OrdinalIgnoreCase));
            }

            var filtered = query.ToList();
            var cap = Math.Clamp(limit <= 0 ? 50 : limit, 1, 200);
            var items = filtered.Take(cap).Select(ToMcpItem).ToList();

            return JsonSerializer.Serialize(new
            {
                stats,
                total = filtered.Count,
                returned = items.Count,
                items,
            }, McpJsonOptions);
        });
    }

    [McpAction("add_todo",
        Name = "新增待办",
        Description = "新增一条手动待办（source=manual）。title 必填；priority 支持 high / normal / low；dueAt 支持 yyyy-MM-dd；tags 可传字符串数组或分号/换行分隔文本。返回新待办 JSON（含 id）。",
        Emoji = "📝")]
    public Task<string> AddTodoAsync(
        [McpParameter("待办标题（必填）")] string title,
        [McpParameter("详细描述（可选）")] string? description = null,
        [McpParameter("优先级：high / normal / low（默认 normal）")] string? priority = null,
        [McpParameter("截止日期 yyyy-MM-dd（可选）")] string? dueAt = null,
        [McpParameter("标签数组，或分号/换行分隔文本（可选）")] string[]? tags = null)
    {
        return InvokeAsync(() =>
        {
            if (string.IsNullOrWhiteSpace(title))
                throw new InvalidOperationException("title 不能为空");

            var draft = new TodoDraft
            {
                Title = title.Trim(),
                Description = description?.Trim() ?? "",
                Priority = ParsePriority(priority, allowEmpty: true),
                DueAt = NormalizeDueAt(dueAt),
                Tags = NormalizeTags(tags),
                Source = "manual",
            };

            var item = draft.ToItem(Now);
            GetStore().Upsert(item, Now);
            NotifyBoard();
            return JsonSerializer.Serialize(ToMcpItem(item), McpJsonOptions);
        });
    }

    [McpAction("update_todo",
        Name = "更新待办",
        Description = "更新一条待办：可修改 title、description、status（open/doing/done/cancelled）、priority（high/normal/low）、dueAt（yyyy-MM-dd，传空字符串清空）、tags；未传的参数保持不变。返回更新后的待办 JSON。",
        Emoji = "✏️")]
    public Task<string> UpdateTodoAsync(
        [McpParameter("待办 ID（可用 list_todos 查看）")] string id,
        [McpParameter("新标题（可选）")] string? title = null,
        [McpParameter("新描述（可选）")] string? description = null,
        [McpParameter("新状态：open / doing / done / cancelled（可选）")] string? status = null,
        [McpParameter("新优先级：high / normal / low（可选）")] string? priority = null,
        [McpParameter("新截止日期 yyyy-MM-dd（可选；传空字符串清空）")] string? dueAt = null,
        [McpParameter("新标签数组或分号/换行分隔文本（可选，传入即替换）")] string[]? tags = null)
    {
        return InvokeAsync(() =>
        {
            if (string.IsNullOrWhiteSpace(id))
                throw new InvalidOperationException("id 不能为空");

            var store = GetStore();
            var item = store.GetById(id.Trim())
                       ?? throw new InvalidOperationException($"未找到待办：{id}");

            if (title is not null)
            {
                if (string.IsNullOrWhiteSpace(title))
                    throw new InvalidOperationException("title 不能为空");
                item.Title = title.Trim();
            }
            if (description is not null)
                item.Description = description.Trim();
            if (status is not null)
                item.Status = ParseStatus(status);
            if (priority is not null)
                item.Priority = ParsePriority(priority);
            if (dueAt is not null)
                item.DueAt = dueAt.Length == 0 ? null : NormalizeDueAt(dueAt);
            if (tags is not null)
                item.Tags = NormalizeTags(tags);

            store.Update(item, Now);
            NotifyBoard();
            return JsonSerializer.Serialize(ToMcpItem(item), McpJsonOptions);
        });
    }

    [McpAction("delete_todo",
        Name = "删除待办",
        Description = "永久删除一条待办（不可恢复）。id 为待办 ID（可用 list_todos 查看）。",
        Emoji = "🗑️")]
    public Task<string> DeleteTodoActionAsync(
        [McpParameter("待办 ID（可用 list_todos 查看）")] string id)
    {
        return InvokeAsync(() =>
        {
            if (string.IsNullOrWhiteSpace(id))
                throw new InvalidOperationException("id 不能为空");

            var trimmed = id.Trim();
            if (!GetStore().Delete(trimmed))
                throw new InvalidOperationException($"未找到待办：{id}");

            NotifyBoard();
            return JsonSerializer.Serialize(new { ok = true, id = trimmed }, McpJsonOptions);
        });
    }

    private object ToMcpItem(TodoItem item) => new
    {
        id = item.Id,
        title = item.Title,
        description = item.Description,
        status = item.Status,
        priority = item.Priority,
        dueAt = item.DueAt ?? "",
        tags = item.Tags,
        source = item.Source,
        sourceRef = item.SourceRef,
        overdue = item.IsOverdue(Now),
        createdAt = item.CreatedAt,
        updatedAt = item.UpdatedAt,
        completedAt = item.CompletedAt,
    };

    private static string ParseStatus(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
    {
        "open" => TodoStatus.Open,
        "doing" or "inprogress" or "in-progress" => TodoStatus.Doing,
        "done" or "completed" or "finished" => TodoStatus.Done,
        "cancelled" or "canceled" or "dropped" => TodoStatus.Cancelled,
        _ => throw new InvalidOperationException("status 仅支持 open / doing / done / cancelled（列表过滤还可用 all）"),
    };

    private static string ParsePriority(string? raw, bool allowEmpty = false)
    {
        var text = (raw ?? "").Trim().ToLowerInvariant();
        if (text.Length == 0 && allowEmpty) return TodoPriority.Normal;
        return text switch
        {
            "" or "normal" or "p2" => TodoPriority.Normal,
            "high" or "p1" or "urgent" => TodoPriority.High,
            "low" or "p3" or "later" => TodoPriority.Low,
            _ => throw new InvalidOperationException("priority 仅支持 high / normal / low"),
        };
    }

    private static string? NormalizeDueAt(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return TodoDraft.NormalizeDueAt(raw)
               ?? throw new InvalidOperationException("dueAt 格式无效，请使用 yyyy-MM-dd");
    }

    private static List<string> NormalizeTags(IEnumerable<string>? tags) =>
        (tags ?? Array.Empty<string>())
            .Select(tag => tag.Trim())
            .Where(tag => tag.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(6)
            .ToList();

    // ──────────────────────────────────────────────
    //  列表
    // ──────────────────────────────────────────────

    private async Task ShowBoardAsync()
    {
        var host = _host;
        if (host is null) return;

        if (_boardView is not null)
        {
            _boardView.Reload();
            return;
        }

        var view = new TodoBoardView(
            load: BuildRowData,
            localize: T,
            add: () => ShowEditorAsync(null),
            import: () => ImportAsync(manual: true),
            refresh: () =>
            {
                GetStore().Reload();
                GetWorkspaceStore(); // 确保工作区文件路径已初始化
                return Task.CompletedTask;
            },
            export: ExportDigestAsync,
            openSettings: () =>
            {
                host.ShowConfigDialog("todo");
                return Task.CompletedTask;
            },
            toggle: ToggleAsync,
            edit: id => ShowEditorAsync(GetStore().GetById(id)),
            openSource: OpenSourceAsync,
            delete: DeleteFromBoardAsync,
            expand: ShowWorkspaceAsync);

        _boardView = view;
        view.DetachedFromVisualTree += (_, _) =>
        {
            if (ReferenceEquals(_boardView, view)) _boardView = null;
        };

        await host.ShowCustomViewAsync(view, T("BoardTitle"));
    }

    // ──────────────────────────────────────────────
    //  工作区（票据 + 邮件大页面）
    // ──────────────────────────────────────────────

    private async Task ShowWorkspaceAsync()
    {
        var host = _host;
        if (host is null) return;

        if (_workspaceView is not null)
        {
            _workspaceView.Reload();
            return;
        }

        var view = new TodoWorkspaceView(
            load: () => WorkspaceQuery.Build(GetWorkspaceStore().Load()),
            localize: T,
            sync: () => SyncFromWorkspaceAsync(),
            openUrl: reference => OpenUrlAsync(reference, silent: true),
            collapse: () =>
            {
                _workspaceView = null;
                _ = ShowBoardAsync();
                return Task.CompletedTask;
            },
            compose: ShowReportComposeAsync);

        _workspaceView = view;
        view.DetachedFromVisualTree += (_, _) =>
        {
            if (ReferenceEquals(_workspaceView, view)) _workspaceView = null;
        };

        await host.ShowCustomViewAsync(view, T("WorkspaceTitle"));
    }

    private async Task SyncFromWorkspaceAsync()
    {
        await ImportAsync(manual: true);
        _workspaceView?.Reload();
    }

    /// <summary>勾选已处理条目后打开汇报邮件撰写页。</summary>
    private async Task ShowReportComposeAsync(IReadOnlyList<string> keys)
    {
        var host = _host;
        if (host is null || keys.Count == 0) return;

        var snapshot = WorkspaceQuery.Build(GetWorkspaceStore().Load());
        var entries = keys
            .Select(snapshot.Find)
            .Where(entry => entry is not null)
            .Select(entry => entry!)
            .ToList();
        if (entries.Count == 0) return;

        var sender = new OutlookMailSender();
        var view = new TodoReportComposeView(
            entries,
            snapshot.MyEmail,
            T,
            async report =>
            {
                var result = await sender.SendAsync(report);
                if (result.Sent)
                {
                    host.ShowReaction("📧");
                    host.ShowThought(T("MailSentTitle"), result.Message);
                }
                else if (result.DraftOpened)
                {
                    host.ShowThought(T("MailDraftTitle"), result.Message);
                }

                return result;
            });

        await host.ShowCustomViewAsync(view, T("ComposeTitle"));
    }

    private IReadOnlyList<TodoRowData> BuildRowData()
    {
        var now = Now;
        return GetStore().All
            // 有截止日期的排前面，越接近越靠前；没有截止日期的按收件时间倒序
            .OrderBy(item => string.IsNullOrWhiteSpace(item.DueAt) ? 1 : 0)
            .ThenBy(item => item.DueAt, StringComparer.Ordinal)
            .ThenBy(item => TodoPriority.Order(item.Priority))
            .ThenByDescending(item => item.ReceivedAt ?? item.CreatedAt)
            .Select(item => new TodoRowData(
                item.Id,
                item.Title,
                BuildMeta(item, now),
                TodoStatus.IsClosed(item.Status),
                TodoDraft.NormalizeDueAt(item.DueAt) ?? "",
                (item.ReceivedAt ?? item.CreatedAt).ToLocalTime().ToString("yyyy-MM-dd"),
                item.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd"),
                TodoPriority.Normalize(item.Priority)))
            .ToList();
    }

    private string BuildMeta(TodoItem item, DateTimeOffset now)
    {
        var added = item.CreatedAt.ToLocalTime().ToString("MM-dd");
        var parts = new List<string>
        {
            T("Added") + " " + added,
            StatusLabel(item.Status),
            PriorityLabel(item.Priority),
        };

        if (!string.IsNullOrWhiteSpace(item.DueAt))
            parts.Add((item.IsOverdue(now) ? T("Overdue") + " " : T("Due") + " ") + item.DueAt);

        if (item.Tags.Count > 0)
            parts.Add(string.Join(" / ", item.Tags.Take(2)));

        var description = FirstLine(item.Description, 36);
        if (description.Length > 0) parts.Add(description);

        return string.Join(" · ", parts);
    }

    private void NotifyBoard()
    {
        _boardView?.Reload();
        _workspaceView?.Reload();
    }

    // ──────────────────────────────────────────────
    //  编辑 / 完成 / 删除
    // ──────────────────────────────────────────────

    private async Task ShowEditorAsync(TodoItem? item)
    {
        var host = _host;
        if (host is null) return;

        var view = new TodoEditView(
            item,
            SaveTodoAsync,
            item is null ? null : DeleteTodoAsync,
            T);

        await host.ShowCustomViewAsync(view, null);
        NotifyBoard();

        // 从看板进入编辑器时，看板先关闭避免压住编辑窗；保存/取消后自动回到看板
        if (_boardView is { IsOpen: false }) _boardView = null;
        if (_boardView is null) _ = ShowBoardAsync();
    }

    private Task<bool> SaveTodoAsync(TodoItem item)
    {
        var host = _host;
        if (host is null) return Task.FromResult(false);

        if (string.IsNullOrWhiteSpace(item.Title))
            throw new InvalidOperationException(T("TitleRequired"));

        if (string.IsNullOrWhiteSpace(item.Source)) item.Source = "manual";
        item.ReceivedAt ??= Now;

        var store = GetStore();
        if (store.GetById(item.Id) is null)
        {
            // 新建也走统一的 TodoDraft 入口，保证去重与来源字段一致
            store.AddOrUpdate(new TodoDraft
            {
                Title = item.Title,
                Description = item.Description,
                Status = item.Status,
                Source = item.Source,
                Priority = item.Priority,
                DueAt = item.DueAt,
                Tags = item.Tags,
            }, Now);
        }
        else
        {
            store.Upsert(item, Now);
        }

        NotifyBoard();
        host.ShowReaction("✅");
        host.ShowThought(T("SavedTitle"), string.Format(T("SavedMsg"), item.Title));
        return Task.FromResult(true);
    }

    private async Task<bool> DeleteTodoAsync(TodoItem item)
    {
        var host = _host;
        if (host is null) return false;

        var confirmed = await host.ShowConfirmDialog(
            T("DeleteTitle"),
            string.Format(T("DeleteConfirm"), item.Title));
        if (!confirmed) return false;

        GetStore().Delete(item.Id);
        NotifyBoard();
        host.ShowReaction("🗑");
        return true;
    }

    private async Task DeleteFromBoardAsync(string id)
    {
        var item = GetStore().GetById(id);
        if (item is null) return;
        await DeleteTodoAsync(item);
    }

    private Task ToggleAsync(string id)
    {
        var host = _host;
        if (host is null || string.IsNullOrWhiteSpace(id)) return Task.CompletedTask;

        var store = GetStore();
        var item = store.GetById(id);
        if (item is null) return Task.CompletedTask;

        var next = TodoStatus.IsClosed(item.Status) ? TodoStatus.Open : TodoStatus.Done;
        store.SetStatus(id, next, Now);
        NotifyBoard();
        host.ShowReaction(next == TodoStatus.Done ? "🎉" : "↩️");
        return Task.CompletedTask;
    }

    private Task OpenSourceAsync(string id)
    {
        var host = _host;
        if (host is null) return Task.CompletedTask;

        var item = GetStore().GetById(id);
        var reference = item?.SourceRef ?? "";

        if (string.IsNullOrWhiteSpace(reference))
        {
            host.ShowThought(T("NoSourceTitle"), T("NoSourceMsg"));
            return Task.CompletedTask;
        }

        return OpenUrlAsync(reference, silent: false);
    }

    private Task OpenUrlAsync(string reference, bool silent)
    {
        if (string.IsNullOrWhiteSpace(reference)) return Task.CompletedTask;

        try
        {
            Process.Start(new ProcessStartInfo(reference) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            if (!silent) _host?.ShowThought(T("FailedTitle"), ex.Message);
            Logger.Error($"打开链接失败：{reference}", ex);
        }

        return Task.CompletedTask;
    }

    // ──────────────────────────────────────────────
    //  导入
    // ──────────────────────────────────────────────

    private async Task ImportAsync(bool manual)
    {
        var host = _host;
        if (host is null) return;

        if (!await _importLock.WaitAsync(0))
        {
            if (manual) host.ShowThought(T("BusyTitle"), T("BusyMsg"));
            return;
        }

        try
        {
            var options = TodoOptions.FromConfig(GetConfig);
            SyncOutcome? outcome = null;

            await host.RunWithAnimation(PetAnimation.Running, async token =>
            {
                var emailSource = _sources.FirstOrDefault(candidate => candidate.Id == "outlook-web")
                                  ?? new OutlookWebTodoSource();
                var devopsSource = _sources.OfType<DevopsTicketSource>().FirstOrDefault()
                                   ?? new DevopsTicketSource();

                var sync = new TodoSyncService(
                    GetStore(),
                    GetWorkspaceStore(),
                    () => host.Services.Get<IAiChatService>(),
                    GetConfig,
                    emailSource,
                    devopsSource);

                outcome = await sync.SyncAsync(Now, OnSyncStageAsync, token);
            });

            if (outcome is null) return;

            // 两个来源都不可用：直接把原因告诉用户
            if (!outcome.DevopsAvailable && !outcome.MailAvailable)
            {
                if (manual)
                {
                    var reason = outcome.Warnings.FirstOrDefault()
                                 ?? outcome.DevopsNote
                                 ?? outcome.MailNote
                                 ?? T("FailedTitle");
                    host.ShowThought(T("SyncUnavailableTitle"), reason);
                }
                return;
            }

            var changed = outcome.Added > 0 || outcome.Updated > 0 || outcome.AutoClosed > 0
                          || outcome.Absorbed > 0 || outcome.LinkedCount > 0;
            if (!manual && !changed) return;

            var message = string.Format(
                T("SyncDoneMsg"),
                outcome.TicketCount,
                outcome.MailCount,
                outcome.LinkedCount,
                outcome.Added,
                outcome.Updated,
                outcome.Skipped);
            if (outcome.Absorbed > 0)
                message += "\n" + string.Format(T("SyncAbsorbedLine"), outcome.Absorbed);
            if (outcome.AutoClosed > 0)
                message += "\n" + string.Format(T("AutoClosedLine"), outcome.AutoClosed);
            if (!string.IsNullOrWhiteSpace(outcome.LinkNote))
                message += "\n" + string.Format(T("SyncLinkLine"), outcome.LinkNote);
            if (outcome.Warnings.Count > 0)
                message += "\n" + string.Format(T("WarningsLine"), outcome.Warnings.Count);

            host.ShowThought(T("SyncDoneTitle"), message);
            host.ShowReaction(outcome.Added > 0 ? "📥" : "✅");
            NotifyBoard();
        }
        catch (OperationCanceledException)
        {
            host.ShowThought(T("CanceledTitle"), T("CanceledMsg"));
        }
        catch (Exception ex)
        {
            Logger.Error("同步待办失败", ex);
            host.ShowThought(T("FailedTitle"), ex.Message);
        }
        finally
        {
            _importLock.Release();
        }
    }

    /// <summary>
    /// 分阶段刷新：DevOps 先出列表；邮件和 AI 汇总还在跑时在同步信息里提示进度，
    /// 全部完成后再刷新一次。
    /// </summary>
    private async Task OnSyncStageAsync(SyncStage stage, SyncOutcome progress)
    {
        await InvokeAsync(() =>
        {
            _boardView?.Reload();
            _workspaceView?.Reload();

            if (stage == SyncStage.DevopsReady)
                _workspaceView?.ShowSyncProgress(T("MailSyncInProgress"));
        });
    }

    // ──────────────────────────────────────────────
    //  导出 / 定时
    // ──────────────────────────────────────────────

    private Task ExportDigestAsync()
    {
        var host = _host;
        if (host is null) return Task.CompletedTask;

        try
        {
            var items = GetStore().All;
            if (items.Count == 0)
            {
                host.ShowThought(T("NothingToExportTitle"), T("NothingToExportMsg"));
                return Task.CompletedTask;
            }

            var options = TodoOptions.FromConfig(GetConfig);
            var path = options.GetReportPath(Now);
            TodoDigestRenderer.Write(items, Now, path);

            host.ShowThought(T("ExportDoneTitle"), string.Format(T("ExportDoneMsg"), path));
            host.ShowReaction("📄");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            host.ShowThought(T("FailedTitle"), ex.Message);
        }

        return Task.CompletedTask;
    }

    private void RestartSchedule()
    {
        Scheduler.Unregister(AutoImportJobId);

        var options = TodoOptions.FromConfig(GetConfig);
        if (!options.AutoImport) return;

        try
        {
            Scheduler.Register(
                AutoImportJobId,
                options.Cron,
                () => ImportAsync(manual: false),
                T("AutoImportJobDesc"));
        }
        catch (Exception ex)
        {
            Logger.Error($"注册待办定时导入失败（cron: {options.Cron}）", ex);
        }
    }

    private void OnConfigChanged(object? sender, string key)
    {
        if (key is TodoKeys.AutoImport or TodoKeys.Cron)
            RestartSchedule();

        if (key is TodoKeys.StoreFile or TodoKeys.WorkspaceFile)
        {
            _store = null;
            _storePath = null;
            _workspaceStore = null;
            _workspacePath = null;
            NotifyBoard();
        }
    }

    // ──────────────────────────────────────────────
    //  辅助
    // ──────────────────────────────────────────────

    private TodoStore GetStore()
    {
        var options = TodoOptions.FromConfig(GetConfig);

        if (_store is null || !string.Equals(_storePath, options.StoreFile, StringComparison.OrdinalIgnoreCase))
        {
            _store = new TodoStore(options.StoreFile);
            _storePath = options.StoreFile;
        }

        return _store;
    }

    private WorkspaceStore GetWorkspaceStore()
    {
        var options = TodoOptions.FromConfig(GetConfig);

        if (_workspaceStore is null || !string.Equals(_workspacePath, options.WorkspaceFile, StringComparison.OrdinalIgnoreCase))
        {
            _workspaceStore = new WorkspaceStore(options.WorkspaceFile);
            _workspacePath = options.WorkspaceFile;
        }

        return _workspaceStore;
    }

    private string StatusLabel(string status) => status switch
    {
        TodoStatus.Doing => T("StatusDoing"),
        TodoStatus.Done => T("StatusDone"),
        TodoStatus.Cancelled => T("StatusCancelled"),
        _ => T("StatusOpen"),
    };

    private string PriorityLabel(string priority) => priority switch
    {
        TodoPriority.High => T("PriorityHigh"),
        TodoPriority.Low => T("PriorityLow"),
        _ => T("PriorityNormal"),
    };

    private static string FirstLine(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";

        var line = text.Replace("\r\n", "\n").Split('\n').FirstOrDefault(part => part.Trim().Length > 0) ?? "";
        line = line.Trim();
        return line.Length <= max ? line : line[..max] + "…";
    }
}
