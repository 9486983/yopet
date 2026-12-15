using TodoPlugin.Core;
using TodoPlugin.Devops;
using TodoPlugin.Sources;
using yopet.Sdk.Ai;

namespace TodoPlugin.Workspace;

public sealed class SyncOutcome
{
    public int TicketCount { get; set; }

    public int MailCount { get; set; }

    public int LinkedCount { get; set; }

    public int Added { get; set; }

    public int Updated { get; set; }

    public int Skipped { get; set; }

    public int AutoClosed { get; set; }

    public int Absorbed { get; set; }

    public bool DevopsEnabled { get; set; } = true;

    public bool DevopsAvailable { get; set; } = true;

    public bool MailAvailable { get; set; } = true;

    public string DevopsNote { get; set; } = "";

    public string MailNote { get; set; } = "";

    public string LinkNote { get; set; } = "";

    public List<string> Warnings { get; } = new();
}

/// <summary>
/// 一次完整同步：Azure DevOps 票据 + Outlook 邮件 → 语义关联 → 工作区落盘 → 待办清单去重同步。
/// 邮件只是数据来源之一；邮件一旦关联到票据，就以票据为主体，不再在待办/工作区里重复出现。
/// </summary>
public sealed class TodoSyncService
{
    private readonly TodoStore _todoStore;
    private readonly WorkspaceStore _workspaceStore;
    private readonly Func<IAiChatService?> _getAi;
    private readonly Func<string, string?> _getConfig;
    private readonly ITodoSource _emailSource;
    private readonly DevopsTicketSource _devopsSource;

    public TodoSyncService(
        TodoStore todoStore,
        WorkspaceStore workspaceStore,
        Func<IAiChatService?> getAi,
        Func<string, string?> getConfig,
        ITodoSource? emailSource = null,
        DevopsTicketSource? devopsSource = null)
    {
        _todoStore = todoStore ?? throw new ArgumentNullException(nameof(todoStore));
        _workspaceStore = workspaceStore ?? throw new ArgumentNullException(nameof(workspaceStore));
        _getAi = getAi ?? throw new ArgumentNullException(nameof(getAi));
        _getConfig = getConfig ?? throw new ArgumentNullException(nameof(getConfig));
        _emailSource = emailSource ?? new OutlookWebTodoSource();
        _devopsSource = devopsSource ?? new DevopsTicketSource();
    }

    public async Task<SyncOutcome> SyncAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var options = TodoOptions.FromConfig(_getConfig);
        var outcome = new SyncOutcome { DevopsEnabled = options.DevopsEnabled };
        var ai = _getAi();

        var context = new TodoSourceContext
        {
            Options = options,
            Now = now,
            Ai = ai,
            Warn = message =>
            {
                if (!string.IsNullOrWhiteSpace(message))
                    lock (outcome.Warnings) outcome.Warnings.Add(message);
            },
        };

        cancellationToken.ThrowIfCancellationRequested();

        // DevOps 与邮件互不依赖，并行拉取；任一来源不可用都不影响另一个
        var devopsTask = FetchDevopsAsync(options, context, outcome, cancellationToken);
        var mailTask = FetchMailAsync(context, outcome, cancellationToken);
        await Task.WhenAll(devopsTask, mailTask);

        var devopsFetch = await devopsTask;
        var mailResult = await mailTask;

        var state = _workspaceStore.Load();
        if (string.IsNullOrWhiteSpace(state.MyEmail) && !string.IsNullOrWhiteSpace(options.MyEmail))
            state.MyEmail = options.MyEmail.Trim();

        // ── 票据：DevOps 成功时以最新结果为准；失败时保留上次快照 ──
        if (devopsFetch is not null)
        {
            state.Tickets = devopsFetch.Tickets.Select(ticket => ticket.Clone()).ToList();
            if (!string.IsNullOrWhiteSpace(devopsFetch.MyEmail)) state.MyEmail = devopsFetch.MyEmail;

            // 同步失败时不清空旧票据
            outcome.TicketCount = state.Tickets.Count;
            outcome.DevopsNote = devopsFetch.Note;
        }
        else if (options.DevopsEnabled)
        {
            outcome.DevopsAvailable = false;
            outcome.TicketCount = state.Tickets.Count;
        }

        if (string.IsNullOrWhiteSpace(state.MyEmail))
            state.MyEmail = await DevopsAuth.TryGetAzEmailAsync(cancellationToken);

        // ── 邮件：本次读到的汇总 upsert 进工作区 ──
        if (mailResult is { Unavailable: false })
        {
            outcome.MailAvailable = true;
            outcome.MailCount = mailResult.Summaries.Count;

            foreach (var summary in mailResult.Summaries)
            {
                if (summary.Mail.IsMeeting) continue;

                var record = WorkspaceEmail.FromSummary(summary, now);
                var index = state.Emails.FindIndex(existing =>
                    string.Equals(existing.Id, record.Id, StringComparison.OrdinalIgnoreCase));
                if (index >= 0) state.Emails[index] = record;
                else state.Emails.Add(record);
            }

            outcome.MailNote = mailResult.Note;
        }
        else if (mailResult is not null)
        {
            outcome.MailAvailable = false;
            outcome.MailNote = mailResult.Note;
            if (!string.IsNullOrWhiteSpace(mailResult.Note))
                lock (outcome.Warnings) outcome.Warnings.Add(mailResult.Note);
        }

        // 清理过旧且无关联价值的邮件，避免工作区无限增长
        var expiry = now.AddDays(-30);
        var removedEmails = state.Emails.RemoveAll(email => (email.Date ?? email.UpdatedAt) < expiry);
        if (removedEmails > 0)
        {
            var alive = state.Emails.Select(email => email.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            state.Links.RemoveAll(link => !alive.Contains(link.EmailId));
        }

        var aliveTickets = state.Tickets.Select(ticket => ticket.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        state.Links.RemoveAll(link => !aliveTickets.Contains(link.TicketKey));

        // ── 语义关联：每次同步都重跑，DevOps 新出现的票据会自动认领之前独立的邮件 ──
        if (state.Tickets.Count > 0 && state.Emails.Count > 0)
        {
            var linkResult = await TicketEmailLinker.LinkAsync(
                state.Tickets,
                state.Emails,
                ai,
                options.AiProviderId,
                options.AiModel,
                now,
                cancellationToken);

            state.Links = linkResult.Links;
            outcome.LinkedCount = linkResult.Links.Count;
            outcome.LinkNote = linkResult.Note;
        }
        else
        {
            state.Links = new List<TicketEmailLink>();
            outcome.LinkedCount = 0;
            outcome.LinkNote = state.Tickets.Count == 0 ? "暂无票据" : "暂无邮件";
        }

        state.LastSyncAt = now;
        state.LastNote = BuildStateNote(outcome);
        _workspaceStore.Save(state);

        // ── 同步到待办清单：票据为主，已关联票据的邮件不再重复生成待办 ──
        var linkedEmailIds = state.Links
            .Select(link => link.EmailId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        outcome.Absorbed = _todoStore.RemoveActiveBySourceKeys(
            linkedEmailIds.Select(id => "email:" + id),
            now);

        foreach (var ticket in state.Tickets)
        {
            var draft = DevopsTicketDraftFactory.FromTicket(ticket);
            switch (_todoStore.AddOrUpdate(draft, now))
            {
                case TodoDraftResult.Added:
                    outcome.Added++;
                    break;
                case TodoDraftResult.Updated:
                    outcome.Updated++;
                    break;
                default:
                    outcome.Skipped++;
                    break;
            }

            // 票据在 DevOps 里已关闭/移除时，同步把对应待办置为完成/取消
            if (!string.IsNullOrWhiteSpace(draft.Status) && TodoStatus.IsClosed(draft.Status))
            {
                _todoStore.SetStatusBySourceKey(draft.SourceKey, draft.Status, now);
            }
        }

        if (mailResult is { Unavailable: false })
        {
            foreach (var draft in mailResult.Drafts)
            {
                // 已经绑定到票据的邮件：以票据为准，不单独建待办（已有未完成待办已在上面吸收）
                var emailId = draft.SourceKey.StartsWith("email:", StringComparison.OrdinalIgnoreCase)
                    ? draft.SourceKey[6..]
                    : "";
                if (emailId.Length > 0 && linkedEmailIds.Contains(emailId)) continue;

                switch (_todoStore.AddOrUpdate(draft, now))
                {
                    case TodoDraftResult.Added:
                        outcome.Added++;
                        break;
                    case TodoDraftResult.Updated:
                        outcome.Updated++;
                        break;
                    default:
                        outcome.Skipped++;
                        break;
                }
            }

            foreach (var key in mailResult.AutoClosedSourceKeys.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (key.StartsWith("email:", StringComparison.OrdinalIgnoreCase)
                    && linkedEmailIds.Contains(key[6..])) continue;

                if (_todoStore.SetStatusBySourceKey(key, TodoStatus.Done, now)) outcome.AutoClosed++;
            }
        }

        return outcome;
    }

    private async Task<DevopsFetchResult?> FetchDevopsAsync(
        TodoOptions options,
        TodoSourceContext context,
        SyncOutcome outcome,
        CancellationToken cancellationToken)
    {
        if (!options.DevopsEnabled) return null;

        try
        {
            return await _devopsSource.FetchTicketsAsync(context, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            outcome.DevopsAvailable = false;
            outcome.DevopsNote = ex.Message;
            lock (outcome.Warnings) outcome.Warnings.Add("Azure DevOps 同步失败：" + ex.Message);
            return null;
        }
    }

    private async Task<TodoSourceResult?> FetchMailAsync(
        TodoSourceContext context,
        SyncOutcome outcome,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _emailSource.CollectAsync(context, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            outcome.MailAvailable = false;
            outcome.MailNote = ex.Message;
            lock (outcome.Warnings) outcome.Warnings.Add("邮件同步失败：" + ex.Message);
            return null;
        }
    }

    private static string BuildStateNote(SyncOutcome outcome)
    {
        var parts = new List<string>();
        if (outcome.DevopsEnabled)
            parts.Add(outcome.DevopsAvailable ? outcome.DevopsNote : "Azure DevOps：" + outcome.DevopsNote);
        if (!string.IsNullOrWhiteSpace(outcome.MailNote)) parts.Add(outcome.MailNote);
        if (!string.IsNullOrWhiteSpace(outcome.LinkNote)) parts.Add(outcome.LinkNote);
        return string.Join(" · ", parts.Where(part => !string.IsNullOrWhiteSpace(part)));
    }
}
