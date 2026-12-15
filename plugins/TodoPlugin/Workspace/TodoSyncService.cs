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

/// <summary>同步阶段：DevOps 先出结果，邮件 + AI 汇总完成后再刷新一次。</summary>
public enum SyncStage
{
    /// <summary>票据已落盘、待办已更新；邮件仍在抓取 / AI 汇总中。</summary>
    DevopsReady,

    /// <summary>邮件内容、AI 汇总与语义关联全部完成。</summary>
    Completed,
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

    public Task<SyncOutcome> SyncAsync(DateTimeOffset now, CancellationToken cancellationToken = default) =>
        SyncAsync(now, null, cancellationToken);

    /// <summary>
    /// 分阶段同步：DevOps 先落盘并回调 <see cref="SyncStage.DevopsReady"/>，
    /// 邮件 + AI 汇总 + 语义关联完成后再落盘并回调 <see cref="SyncStage.Completed"/>。
    /// 邮件抓取从一开始就与 DevOps 并行，避免第一阶段白等。
    /// </summary>
    public async Task<SyncOutcome> SyncAsync(
        DateTimeOffset now,
        Func<SyncStage, SyncOutcome, Task>? onStage,
        CancellationToken cancellationToken = default)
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

        // DevOps 与邮件互不依赖，立即并行拉取；DevOps 先完成就先发布，邮件继续在后台抓取 + AI 汇总
        var devopsTask = FetchDevopsAsync(options, context, outcome, cancellationToken);
        var mailTask = FetchMailAsync(context, outcome, cancellationToken);

        var devopsFetch = await devopsTask;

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

        // ── 第一阶段：先把 DevOps 票据落盘并同步到待办清单，立刻刷新界面 ──
        SyncTicketsToTodoStore(state.Tickets, outcome, now);
        state.LastSyncAt = now;
        state.LastNote = BuildStateNote(outcome);
        _workspaceStore.Save(state);
        await NotifyStageAsync(onStage, SyncStage.DevopsReady, outcome);

        // ── 第二阶段：等邮件抓取 + AI 汇总完成，再更新邮件、关联并刷新 ──
        var mailResult = await mailTask;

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

        var linkedEmailIds = state.Links
            .Select(link => link.EmailId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // 已关联票据的邮件：以票据为准，吸收未完成邮件待办
        outcome.Absorbed = _todoStore.RemoveActiveBySourceKeys(
            linkedEmailIds.Select(id => "email:" + id),
            now);

        SyncEmailsToTodoStore(mailResult, linkedEmailIds, outcome, now);

        await NotifyStageAsync(onStage, SyncStage.Completed, outcome);
        return outcome;
    }

    private void SyncTicketsToTodoStore(
        IReadOnlyList<DevopsTicket> tickets,
        SyncOutcome outcome,
        DateTimeOffset now)
    {
        foreach (var ticket in tickets)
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
                _todoStore.SetStatusBySourceKey(draft.SourceKey, draft.Status, now);
        }
    }

    private void SyncEmailsToTodoStore(
        TodoSourceResult? mailResult,
        HashSet<string> linkedEmailIds,
        SyncOutcome outcome,
        DateTimeOffset now)
    {
        if (mailResult is not { Unavailable: false }) return;

        foreach (var draft in mailResult.Drafts)
        {
            // 已经绑定到票据的邮件：以票据为准，不单独建待办（已有未完成待办已在上方吸收）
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

    private static async Task NotifyStageAsync(
        Func<SyncStage, SyncOutcome, Task>? onStage,
        SyncStage stage,
        SyncOutcome outcome)
    {
        if (onStage is null) return;

        try
        {
            await onStage(stage, outcome);
        }
        catch
        {
            // 界面刷新失败不应中断同步本身
        }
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
