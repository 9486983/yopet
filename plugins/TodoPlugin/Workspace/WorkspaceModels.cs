using TodoPlugin.Devops;
using TodoPlugin.Summarization;

namespace TodoPlugin.Workspace;

/// <summary>工作区里持久化的邮件快照（邮件主体 + 汇总结果）。</summary>
public sealed class WorkspaceEmail
{
    public string Id { get; set; } = "";

    public string Subject { get; set; } = "";

    public string From { get; set; } = "";

    public string FromAddress { get; set; } = "";

    public string To { get; set; } = "";

    public string Cc { get; set; } = "";

    public DateTimeOffset? Date { get; set; }

    public string Body { get; set; } = "";

    public string Link { get; set; } = "";

    public bool IsMeeting { get; set; }

    public int AttachmentCount { get; set; }

    // ── 汇总结果 ──
    public string Category { get; set; } = "";

    public bool Focus { get; set; }

    public string FocusReason { get; set; } = "";

    public string NeedMe { get; set; } = "";

    public string Action { get; set; } = "";

    public string SummaryText { get; set; } = "";

    public string Status { get; set; } = "";

    public string StatusNote { get; set; } = "";

    public string OneLine { get; set; } = "";

    public string TodoTitle { get; set; } = "";

    public string DueDate { get; set; } = "";

    public List<string> Tags { get; set; } = new();

    public string Engine { get; set; } = "";

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    public string DisplayDate => Date?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "时间未知";

    public static WorkspaceEmail FromSummary(MailSummary summary, DateTimeOffset now)
    {
        var mail = summary.Mail;
        return new WorkspaceEmail
        {
            Id = mail.Id,
            Subject = mail.Subject,
            From = mail.From,
            FromAddress = mail.FromAddress,
            To = mail.To,
            Cc = mail.Cc,
            Date = mail.Date,
            Body = mail.Body,
            Link = mail.Link,
            IsMeeting = mail.IsMeeting,
            AttachmentCount = mail.AttachmentCount,
            Category = summary.Category,
            Focus = summary.Focus,
            FocusReason = summary.FocusReason,
            NeedMe = summary.NeedMe,
            Action = summary.Action,
            SummaryText = summary.Summary,
            Status = summary.Status,
            StatusNote = summary.StatusNote,
            OneLine = summary.OneLine,
            TodoTitle = summary.TodoTitle,
            DueDate = summary.DueDate,
            Tags = new List<string>(summary.Tags),
            Engine = summary.Engine,
            UpdatedAt = now,
        };
    }

    public WorkspaceEmail Clone() => new()
    {
        Id = Id,
        Subject = Subject,
        From = From,
        FromAddress = FromAddress,
        To = To,
        Cc = Cc,
        Date = Date,
        Body = Body,
        Link = Link,
        IsMeeting = IsMeeting,
        AttachmentCount = AttachmentCount,
        Category = Category,
        Focus = Focus,
        FocusReason = FocusReason,
        NeedMe = NeedMe,
        Action = Action,
        SummaryText = SummaryText,
        Status = Status,
        StatusNote = StatusNote,
        OneLine = OneLine,
        TodoTitle = TodoTitle,
        DueDate = DueDate,
        Tags = new List<string>(Tags),
        Engine = Engine,
        UpdatedAt = UpdatedAt,
    };
}

/// <summary>邮件 ↔ 票据的关联。一个邮件最多一个主关联，一个票据可关联多封邮件。</summary>
public sealed class TicketEmailLink
{
    public string TicketKey { get; set; } = "";

    public string EmailId { get; set; } = "";

    public double Confidence { get; set; }

    /// <summary>explicit / ai / keyword</summary>
    public string Method { get; set; } = "";

    public string Reason { get; set; } = "";

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    public TicketEmailLink Clone() => new()
    {
        TicketKey = TicketKey,
        EmailId = EmailId,
        Confidence = Confidence,
        Method = Method,
        Reason = Reason,
        UpdatedAt = UpdatedAt,
    };
}

/// <summary>工作区持久化状态：票据快照 + 邮件快照 + 关联表。</summary>
public sealed class WorkspaceState
{
    public int Version { get; set; } = 1;

    public string MyEmail { get; set; } = "";

    public List<DevopsTicket> Tickets { get; set; } = new();

    public List<WorkspaceEmail> Emails { get; set; } = new();

    public List<TicketEmailLink> Links { get; set; } = new();

    public DateTimeOffset? LastSyncAt { get; set; }

    public string LastNote { get; set; } = "";

    public void Normalize()
    {
        Tickets ??= new List<DevopsTicket>();
        Emails ??= new List<WorkspaceEmail>();
        Links ??= new List<TicketEmailLink>();
        MyEmail ??= "";
        LastNote ??= "";

        foreach (var ticket in Tickets)
        {
            ticket.Tags ??= new List<string>();
            ticket.Comments ??= new List<DevopsComment>();
        }

        foreach (var email in Emails)
        {
            email.Tags ??= new List<string>();
        }
    }
}

/// <summary>左侧列表的一行：要么是一张票据（带关联邮件），要么是一封未关联的独立邮件。</summary>
public sealed class WorkspaceEntry
{
    public required string Key { get; init; }

    public DevopsTicket? Ticket { get; init; }

    public WorkspaceEmail? Email { get; init; }

    public IReadOnlyList<WorkspaceEmail> LinkedEmails { get; init; } = Array.Empty<WorkspaceEmail>();

    public IReadOnlyList<TicketEmailLink> Links { get; init; } = Array.Empty<TicketEmailLink>();

    public DateTimeOffset ActivityAt { get; init; }

    public bool IsMine { get; init; }

    public bool IsTicket => Ticket is not null;

    public string Title => Ticket is not null ? Ticket.Title : Email?.Subject ?? "";

    public bool IsClosed => Ticket is not null && Ticket.IsClosed;

    public TicketEmailLink? LinkFor(string emailId) =>
        Links.FirstOrDefault(link => string.Equals(link.EmailId, emailId, StringComparison.OrdinalIgnoreCase));
}

public sealed class WorkspaceSnapshot
{
    public IReadOnlyList<WorkspaceEntry> Entries { get; init; } = Array.Empty<WorkspaceEntry>();

    public int TicketCount { get; init; }

    public int StandaloneEmailCount { get; init; }

    public int LinkedEmailCount { get; init; }

    public int MineCount { get; init; }

    public DateTimeOffset? LastSyncAt { get; init; }

    public string LastNote { get; init; } = "";

    public string MyEmail { get; init; } = "";

    public static WorkspaceSnapshot Empty { get; } = new();

    public WorkspaceEntry? Find(string? key) =>
        key is null ? null : Entries.FirstOrDefault(entry => entry.Key == key);
}

/// <summary>从持久化状态构建界面所需的统一列表：邮件一旦绑定票据，就只挂在票据下面，不再单独出现。</summary>
public static class WorkspaceQuery
{
    public static WorkspaceSnapshot Build(WorkspaceState? state)
    {
        if (state is null) return WorkspaceSnapshot.Empty;
        state.Normalize();

        var myEmail = state.MyEmail.Trim();
        var emailById = state.Emails
            .Where(email => !string.IsNullOrWhiteSpace(email.Id))
            .GroupBy(email => email.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        var ticketById = state.Tickets
            .Where(ticket => ticket.Id > 0)
            .GroupBy(ticket => ticket.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        var linksByTicket = new Dictionary<string, List<TicketEmailLink>>(StringComparer.OrdinalIgnoreCase);
        var primaryLinkByEmail = new Dictionary<string, TicketEmailLink>(StringComparer.OrdinalIgnoreCase);

        foreach (var link in state.Links)
        {
            if (!ticketById.ContainsKey(link.TicketKey) || !emailById.TryGetValue(link.EmailId, out var email)) continue;

            if (!linksByTicket.TryGetValue(link.TicketKey, out var list))
            {
                list = new List<TicketEmailLink>();
                linksByTicket[link.TicketKey] = list;
            }
            list.Add(link);

            if (!primaryLinkByEmail.TryGetValue(link.EmailId, out var current) || link.Confidence > current.Confidence)
                primaryLinkByEmail[link.EmailId] = link;
        }

        var entries = new List<WorkspaceEntry>();

        foreach (var ticket in ticketById.Values)
        {
            linksByTicket.TryGetValue(ticket.Key, out var links);
            links ??= new List<TicketEmailLink>();

            var linkedEmails = links
                .Select(link => emailById.GetValueOrDefault(link.EmailId))
                .Where(email => email is not null)
                .Select(email => email!)
                .OrderByDescending(email => email.Date ?? DateTimeOffset.MinValue)
                .ToList();

            var activity = ticket.ChangedAt ?? ticket.CreatedAt ?? DateTimeOffset.MinValue;
            foreach (var email in linkedEmails)
            {
                if (email.Date is { } date && date > activity) activity = date;
            }

            entries.Add(new WorkspaceEntry
            {
                Key = "ticket:" + ticket.Key,
                Ticket = ticket,
                LinkedEmails = linkedEmails,
                Links = links.OrderByDescending(link => link.Confidence).ToList(),
                ActivityAt = activity,
                IsMine = myEmail.Length > 0
                         && string.Equals(ticket.AssignedEmail, myEmail, StringComparison.OrdinalIgnoreCase),
            });
        }

        foreach (var email in emailById.Values)
        {
            if (email.IsMeeting) continue;
            if (primaryLinkByEmail.ContainsKey(email.Id)) continue; // 已绑定票据 → 只作为票据的关联邮件出现

            entries.Add(new WorkspaceEntry
            {
                Key = "email:" + email.Id,
                Email = email,
                ActivityAt = email.Date ?? email.UpdatedAt,
            });
        }

        entries.Sort((a, b) => b.ActivityAt.CompareTo(a.ActivityAt));

        return new WorkspaceSnapshot
        {
            Entries = entries,
            TicketCount = ticketById.Count,
            StandaloneEmailCount = entries.Count(entry => !entry.IsTicket),
            LinkedEmailCount = primaryLinkByEmail.Count,
            MineCount = entries.Count(entry => entry.IsTicket && entry.IsMine),
            LastSyncAt = state.LastSyncAt,
            LastNote = state.LastNote,
            MyEmail = myEmail,
        };
    }
}
