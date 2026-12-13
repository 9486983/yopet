using System.Diagnostics;
using TodoPlugin.Core;
using TodoPlugin.Report;
using TodoPlugin.Sources;
using TodoPlugin.Views;
using yopet.Core.Models;
using yopet.Sdk;
using yopet.Sdk.Ai;

namespace TodoPlugin;

/// <summary>
/// 个人待办插件 —— 统一收口所有来源（邮件 / 手动 / 以后的 Agent、文件…）的待办，
/// 提供列表展示、描述编辑、完成 / 重新打开、删除和 Markdown 日报导出。
///
/// 数据流：来源 → TodoDraft → TodoStore（去重 + 原子落盘）→ 列表 / 日报。
/// 新增来源只需实现 <see cref="ITodoSource"/>，界面与存储不需要改。
/// </summary>
[Plugin("待办清单", Version = "1.0.0",
    Description = "个人待办：从邮件提取待办，支持展示、编辑描述、完成与日报导出",
    Permissions = PluginPermissions.Filesystem
                  | PluginPermissions.Ui | PluginPermissions.Scheduler | PluginPermissions.Process)]
public sealed class TodoBoardPlugin : PluginBase
{
    private const string AutoImportJobId = "todo_auto_import";

    private readonly SemaphoreSlim _importLock = new(1, 1);

    private IPluginHost? _host;
    private ListDialogConfig? _listConfig;
    private TodoStore? _store;
    private string? _storePath;
    private string _filter = "active";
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

        // 右键只保留一个入口，其余动作收进清单页的工具栏

        // 拖入 .eml / .md / .txt，直接从这些文件提取待办
        host.RegisterAction(new PluginAction
        {
            Name = T("ActionImportFiles"),
            Emoji = "📥",
            Description = T("ActionImportFilesDesc"),
            Target = ActionTarget.RadialMenu,
            AcceptType = ItemType.File,
            FileExtensions = new[] { ".eml", ".msg", ".md", ".txt" },
            CanActivate = true,
            FileCallback = paths => ImportAsync(manual: true, files: paths),
            Display = LocalizedDisplay.Of(
                name: () => T("ActionImportFiles"),
                description: () => T("ActionImportFilesDesc")),
        });
    }

    private void RegisterConfig(IPluginHost host)
    {
        // 面向非技术用户：只暴露 4 项，其余走默认值（高级用户可手动改 config.json）
        host.RegisterConfig(TodoConfigSchema.Create(T), Name);
    }

    // ──────────────────────────────────────────────
    //  列表
    // ──────────────────────────────────────────────

    private async Task ShowBoardAsync()
    {
        var host = _host;
        if (host is null) return;

        if (_listConfig is not null)
        {
            _listConfig.NotifyDataChanged();
            return;
        }

        var options = TodoOptions.FromConfig(GetConfig);
        var config = new ListDialogConfig
        {
            Title = T("BoardTitle"),
            Emoji = "📋",
            Width = 360,
            EmptyTitle = T("BoardEmptyTitle"),
            EmptyDescription = string.Format(T("BoardEmptyDesc"), options.InboxDirectory),
            DataSource = () => Task.FromResult(BuildRows()),
            Columns = new List<ListColumn>
            {
                new() { Key = "title", Header = T("ColTitle") },
                new() { Key = "meta", Header = T("ColMeta") },
                new()
                {
                    Key = "actions",
                    Header = "",
                    Type = ListColumnType.Action,
                    RowActions = new List<ListRowAction>
                    {
                        new()
                        {
                            Label = "@toggleLabel",
                            Emoji = "@toggleEmoji",
                            Callback = row => ToggleAsync(row.GetValueOrDefault("id", "")),
                        },
                        new()
                        {
                            Label = T("Edit"),
                            Emoji = "📝",
                            Callback = row => ShowEditorAsync(GetStore().GetById(row.GetValueOrDefault("id", ""))),
                        },
                        new()
                        {
                            Label = T("More"),
                            Emoji = "⋯",
                            Type = ListRowActionType.Dropdown,
                            Children = new List<ListRowAction>
                            {
                                new()
                                {
                                    Label = T("OpenSource"),
                                    Emoji = "↗",
                                    Callback = row => OpenSourceAsync(row.GetValueOrDefault("id", "")),
                                },
                                new()
                                {
                                    Label = T("Delete"),
                                    Emoji = "🗑",
                                    Callback = row => DeleteFromBoardAsync(row.GetValueOrDefault("id", "")),
                                },
                            },
                        },
                    },
                },
            },
            ToolbarActions = new List<ListToolbarAction>
            {
                new()
                {
                    Label = T("Add"),
                    Emoji = "➕",
                    IsPrimary = true,
                    Callback = () => ShowEditorAsync(null),
                },
                new()
                {
                    Label = T("Import"),
                    Emoji = "📥",
                    Callback = () => ImportAsync(manual: true, files: null),
                },
                new()
                {
                    Label = T("Filter"),
                    Emoji = "🔎",
                    Type = ListToolbarActionType.Dropdown,
                    Children = new List<ListToolbarAction>
                    {
                        new() { Label = T("FilterActive"), Emoji = "⬜", Callback = () => SetFilter("active") },
                        new() { Label = T("FilterAll"), Emoji = "📋", Callback = () => SetFilter("all") },
                        new() { Label = T("FilterDone"), Emoji = "✅", Callback = () => SetFilter("done") },
                    },
                },
                new()
                {
                    Label = T("More"),
                    Emoji = "⋯",
                    Type = ListToolbarActionType.Dropdown,
                    Children = new List<ListToolbarAction>
                    {
                        new()
                        {
                            Label = T("Refresh"),
                            Emoji = "🔄",
                            Callback = () =>
                            {
                                GetStore().Reload();
                                _listConfig?.NotifyDataChanged();
                                return Task.CompletedTask;
                            },
                        },
                        new()
                        {
                            Label = T("BoardExport"),
                            Emoji = "📄",
                            Callback = ExportDigestAsync,
                        },
                        new()
                        {
                            Label = T("BoardInbox"),
                            Emoji = "📂",
                            Callback = OpenInboxAsync,
                        },
                        new()
                        {
                            Label = T("BoardSettings"),
                            Emoji = "⚙️",
                            Callback = () =>
                            {
                                host.ShowConfigDialog("todo");
                                return Task.CompletedTask;
                            },
                        },
                    },
                },
            },
        };

        _listConfig = config;
        await host.ShowListDialog(config);
        _listConfig = null;
    }

    private Task SetFilter(string filter)
    {
        _filter = filter;
        _listConfig?.NotifyDataChanged();
        return Task.CompletedTask;
    }

    /// <summary>打开默认邮件文件夹；目录不存在时先创建，避免用户看到“路径不存在”。</summary>
    private Task OpenInboxAsync()
    {
        var host = _host;
        if (host is null) return Task.CompletedTask;

        var options = TodoOptions.FromConfig(GetConfig);

        try
        {
            Directory.CreateDirectory(options.InboxDirectory);
            Process.Start(new ProcessStartInfo(options.InboxDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            host.ShowThought(T("FailedTitle"), ex.Message);
        }

        return Task.CompletedTask;
    }

    private List<Dictionary<string, string>> BuildRows()
    {
        var now = Now;
        var items = GetStore().All.Where(item => _filter switch
        {
            "all" => true,
            "done" => TodoStatus.IsClosed(item.Status),
            _ => !TodoStatus.IsClosed(item.Status),
        });

        return items.Select(item => new Dictionary<string, string>
        {
            ["id"] = item.Id,
            ["title"] = StatusEmoji(item) + " " + item.Title,
            ["meta"] = BuildMeta(item, now),
            ["toggleLabel"] = TodoStatus.IsClosed(item.Status) ? T("Reopen") : T("Complete"),
            ["toggleEmoji"] = TodoStatus.IsClosed(item.Status) ? "↩️" : "✅",
        }).ToList();
    }

    private string BuildMeta(TodoItem item, DateTimeOffset now)
    {
        var parts = new List<string>
        {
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

    private void NotifyBoard() => _listConfig?.NotifyDataChanged();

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
    }

    private Task<bool> SaveTodoAsync(TodoItem item)
    {
        var host = _host;
        if (host is null) return Task.FromResult(false);

        if (string.IsNullOrWhiteSpace(item.Title))
            throw new InvalidOperationException(T("TitleRequired"));

        if (string.IsNullOrWhiteSpace(item.Source)) item.Source = "manual";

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

        try
        {
            Process.Start(new ProcessStartInfo(reference) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            host.ShowThought(T("FailedTitle"), ex.Message);
        }

        return Task.CompletedTask;
    }

    // ──────────────────────────────────────────────
    //  导入
    // ──────────────────────────────────────────────

    private async Task ImportAsync(bool manual, string[]? files)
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

            if (files is null && !Directory.Exists(options.InboxDirectory))
            {
                if (manual)
                    host.ShowThought(T("NoInboxTitle"), string.Format(T("NoInboxMsg"), options.InboxDirectory));
                return;
            }

            var warnings = new System.Collections.Concurrent.ConcurrentBag<string>();
            var source = _sources.FirstOrDefault(candidate => candidate.Id == "email")
                         ?? new EmailTodoSource();
            var ai = host.Services.Get<IAiChatService>();
            TodoSourceResult? result = null;

            await host.RunWithAnimation(PetAnimation.Running, async token =>
            {
                var context = new TodoSourceContext
                {
                    Options = options,
                    Now = Now,
                    ExplicitFiles = files,
                    Ai = ai,
                    Warn = message => warnings.Add(message),
                };

                result = await source.CollectAsync(context, token);
            });

            if (result is null) return;

            if (result.ScannedMails == 0)
            {
                if (manual)
                    host.ShowThought(T("NoMailsTitle"), string.Format(T("NoMailsMsg"), options.InboxDirectory, options.WindowHours));
                return;
            }

            var now = Now;
            var store = GetStore();
            var added = 0;
            var updated = 0;
            var skipped = 0;

            foreach (var draft in result.Drafts)
            {
                switch (store.AddOrUpdate(draft, now))
                {
                    case TodoDraftResult.Added:
                        added++;
                        break;
                    case TodoDraftResult.Updated:
                        updated++;
                        break;
                    default:
                        skipped++;
                        break;
                }
            }

            if (!manual && added == 0 && updated == 0) return;

            var message = string.Format(T("ImportDoneMsg"), result.ScannedMails, result.Drafts.Count, added, updated, skipped);
            if (!string.IsNullOrWhiteSpace(result.Note))
                message += "\n" + string.Format(T("EngineLine"), result.Note);
            if (warnings.Count > 0)
                message += "\n" + string.Format(T("WarningsLine"), warnings.Count);

            host.ShowThought(T("ImportDoneTitle"), message);
            host.ShowReaction(added > 0 ? "📥" : "✅");
            NotifyBoard();
        }
        catch (OperationCanceledException)
        {
            host.ShowThought(T("CanceledTitle"), T("CanceledMsg"));
        }
        catch (Exception ex)
        {
            Logger.Error("导入待办失败", ex);
            host.ShowThought(T("FailedTitle"), ex.Message);
        }
        finally
        {
            _importLock.Release();
        }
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
                () => ImportAsync(manual: false, files: null),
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

        if (key == TodoKeys.StoreFile)
        {
            _store = null;
            _storePath = null;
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

    private static string StatusEmoji(TodoItem item) => item.Status switch
    {
        TodoStatus.Done => "✅",
        TodoStatus.Cancelled => "🚫",
        TodoStatus.Doing => "🔄",
        _ => "⬜",
    };

    private static string FirstLine(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";

        var line = text.Replace("\r\n", "\n").Split('\n').FirstOrDefault(part => part.Trim().Length > 0) ?? "";
        line = line.Trim();
        return line.Length <= max ? line : line[..max] + "…";
    }
}
