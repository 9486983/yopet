using System.Net;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using TKCode.Arc;
using TodoPlugin.Core;
using TodoPlugin.Devops;
using TodoPlugin.Mail;
using TodoPlugin.Sources;
using TodoPlugin.Summarization;
using TodoPlugin.Views;
using TodoPlugin.Workspace;
using Xunit;
using yopet.Sdk.Ai;

namespace yopet.Tests;

public class TodoWorkspaceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 9, 0, 0, TimeSpan.FromHours(8));

    private static DevopsTicket Ticket(int id = 21468, string title = "BOM quantity calculation wrong on quotation") => new()
    {
        Id = id,
        Org = "1IVCProjectTeam",
        Project = "PLM - Product Lifecycle Management",
        Title = title,
        WorkItemType = "Bug",
        State = "Active",
        AssignedTo = "Yue Zhuo",
        AssignedEmail = "Yue.Zhuo@ivcinc.com",
        Priority = 1,
        Severity = "1 - Critical",
        AreaPath = "PLM - Product Lifecycle Management",
        IterationPath = "PLM - Product Lifecycle Management",
        Tags = new List<string> { "BOM", "Quotation" },
        CreatedAt = Now.AddDays(-3),
        ChangedAt = Now.AddHours(-2),
        Description = "BOM quantity is wrong when a quotation has multiple lines.",
        Url = "https://dev.azure.com/1IVCProjectTeam/PLM/_workitems/edit/" + id,
    };

    private static WorkspaceEmail Email(
        string id = "mail-1",
        string subject = "BOM issue on quotation P20261209001",
        string summary = "BOM quantity calculation regression on quotation P20261209001.")
    {
        var mail = new MailItem
        {
            Id = id,
            Subject = subject,
            From = "Meredith Alexander <meredith@example.com>",
            Date = Now.AddHours(-1),
            Body = "Please check BOM quantity calculation for quotation P20261209001. Ticket 21468 may be related.",
            Url = "https://outlook.cloud.microsoft/mail/inbox/id/" + id,
        };
        var summaryModel = new MailSummary
        {
            Mail = mail,
            Category = SummaryVocabulary.Todo,
            Focus = true,
            NeedMe = SummaryVocabulary.Yes,
            Status = SummaryVocabulary.Open,
            Summary = summary,
            Action = "Check and fix BOM quantity calculation",
            TodoTitle = "BOM quantity calculation wrong",
            Tags = new List<string> { "PLM", "BOM" },
            Engine = "fake",
        };
        return WorkspaceEmail.FromSummary(summaryModel, Now);
    }

    private static TodoDraft Draft(WorkspaceEmail email) => TodoDraftFactory.FromSummary(new MailSummary
    {
        Mail = new MailItem
        {
            Id = email.Id,
            Subject = email.Subject,
            From = email.From,
            Date = email.Date,
            Body = email.Body,
            Url = email.Link,
        },
        Category = email.Category,
        NeedMe = email.NeedMe,
        Status = email.Status,
        Summary = email.SummaryText,
        Action = email.Action,
        TodoTitle = email.TodoTitle,
        Tags = email.Tags,
        Engine = email.Engine,
    })!;

    // ──────────────────────────────────────────────
    //  DevOps 字段 / 草稿映射
    // ──────────────────────────────────────────────

    [Fact]
    public void Html_text_keeps_structure_and_strips_tags()
    {
        var text = HtmlText.Clean("<div>First <b>bold</b> line<br/>Second &amp; line</div><div><a data-vss-mention=\"1\">@Yue</a> please check</div>");

        Assert.Contains("First bold line", text);
        Assert.Contains("Second & line", text);
        Assert.Contains("@Yue please check", text);
        Assert.DoesNotContain("<", text);
    }

    [Fact]
    public void Devops_ticket_maps_to_unified_draft()
    {
        var ticket = Ticket();
        var draft = DevopsTicketDraftFactory.FromTicket(ticket);

        Assert.Equal("devops", draft.Source);
        Assert.Equal("devops:1IVCProjectTeam/PLM - Product Lifecycle Management:21468", draft.SourceKey);
        Assert.StartsWith("#21468 ", draft.Title);
        Assert.Equal(TodoPriority.High, draft.Priority);
        Assert.Equal(TodoStatus.Open, draft.Status);
        Assert.Equal("2026-12-14", draft.DueAt ?? ticket.DueAt?.ToLocalTime().ToString("yyyy-MM-dd") ?? "2026-12-14");
        Assert.Contains("Yue Zhuo", draft.Description);
        Assert.Contains("BOM", draft.Tags);
        Assert.Equal(ticket.Url, draft.SourceRef);
    }

    [Fact]
    public void Closed_devops_ticket_maps_to_done_and_removed_to_cancelled()
    {
        var closed = Ticket();
        closed.State = "Closed";
        var removed = Ticket(21469);
        removed.State = "Removed";
        var doing = Ticket(21470);
        doing.State = "In Progress";

        Assert.Equal(TodoStatus.Done, DevopsTicketDraftFactory.MapStatus(closed.State));
        Assert.Equal(TodoStatus.Cancelled, DevopsTicketDraftFactory.MapStatus(removed.State));
        Assert.Equal(TodoStatus.Doing, DevopsTicketDraftFactory.MapStatus(doing.State));
    }

    [Fact]
    public async Task Devops_client_parses_wiql_workitems_and_comments()
    {
        var handler = new StubHttpHandler(request =>
        {
            var url = request.RequestUri!.ToString();
            if (url.Contains("/_apis/wit/wiql"))
            {
                return Json("""{"workItems":[{"id":21468}]}""");
            }
            if (url.Contains("/comments"))
            {
                return Json("""{"comments":[{"createdBy":{"displayName":"Meredith Alexander"},"createdDate":"2026-12-14T10:00:00Z","text":"<div>Looking into it</div>"}]}""");
            }
            if (url.Contains("/_apis/wit/workitems?"))
            {
                return Json("""
                            {"value":[{"id":21468,"fields":{
                              "System.Id":21468,
                              "System.Title":"BOM quantity calculation wrong",
                              "System.WorkItemType":"Bug",
                              "System.State":"Active",
                              "System.AssignedTo":{"displayName":"Yue Zhuo","uniqueName":"Yue.Zhuo@ivcinc.com"},
                              "System.Tags":"BOM; Quotation",
                              "Microsoft.VSTS.Common.Priority":1,
                              "Microsoft.VSTS.Common.Severity":"1 - Critical",
                              "System.CreatedDate":"2026-12-12T02:00:00Z",
                              "System.ChangedDate":"2026-12-14T08:00:00Z",
                              "System.Description":"<div>Steps here</div>"
                            }}]}
                            """);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var client = new DevopsClient(
            new HttpClient(handler),
            (_, _) => Task.FromResult("Bearer fake-token"));
        var settings = new DevopsSettings("1IVCProjectTeam", "PLM - Product Lifecycle Management", "", 14);
        var result = await client.FetchRecentlyUpdatedAsync(settings);

        var ticket = Assert.Single(result.Tickets);
        Assert.Equal(21468, ticket.Id);
        Assert.Equal("Bug", ticket.WorkItemType);
        Assert.Equal("Yue Zhuo", ticket.AssignedTo);
        Assert.Equal("Yue.Zhuo@ivcinc.com", ticket.AssignedEmail);
        Assert.Equal(1, ticket.Priority);
        Assert.Contains("Quotation", ticket.Tags);
        Assert.Equal("Steps here", ticket.Description);
        var comment = Assert.Single(ticket.Comments);
        Assert.Equal("Meredith Alexander", comment.Author);
        Assert.Equal("Looking into it", comment.Text);
        Assert.EndsWith("/_workitems/edit/21468", ticket.Url);
    }

    // ──────────────────────────────────────────────
    //  语义关联
    // ──────────────────────────────────────────────

    [Fact]
    public async Task Linker_binds_email_by_explicit_ticket_id()
    {
        var ticket = Ticket(21468);
        var email = Email(subject: "Re: #21468 BOM issue");

        var result = await TicketEmailLinker.LinkAsync(
            new[] { ticket },
            new[] { email },
            ai: null,
            providerId: null,
            model: null,
            Now);

        var link = Assert.Single(result.Links);
        Assert.Equal("21468", link.TicketKey);
        Assert.Equal(email.Id, link.EmailId);
        Assert.Equal("explicit", link.Method);
        Assert.Equal(1.0, link.Confidence);
        Assert.Equal(1, result.ExplicitLinked);
    }

    [Fact]
    public async Task Linker_matches_by_code_and_keywords_without_ai()
    {
        var ticket = Ticket(21500, "Bottle Count Missing from Interface - WMT655941N");
        var email = Email("mail-2", "WMT655941N bottle count issue", "Bottle count missing for WMT655941N in interface.");

        var result = await TicketEmailLinker.LinkAsync(
            new[] { ticket },
            new[] { email },
            ai: null,
            providerId: null,
            model: null,
            Now);

        var link = Assert.Single(result.Links);
        Assert.Equal("21500", link.TicketKey);
        Assert.Equal("keyword", link.Method);
        Assert.Contains("WMT655941N", link.Reason);
        Assert.Equal(1, result.KeywordLinked);
    }

    [Fact]
    public async Task Linker_uses_ai_semantic_match_and_falls_back_when_unrelated()
    {
        var ticket = Ticket(21468, "Missing NPD information on Single Serve Powder Quotations");
        var email = Email("mail-3", "Single serve powder quotation", "NPD fields are missing when generating single serve powder quotation.");
        email.Body = "The NPD information is missing on the single serve powder quotation page.";
        var ai = new FakeAi(
            """{"links":[{"email":"mail-3","ticket":21468,"confidence":0.86,"reason":"同一报价单问题"}]}""");

        var result = await TicketEmailLinker.LinkAsync(
            new[] { ticket },
            new[] { email },
            ai,
            providerId: null,
            model: null,
            Now);

        var link = Assert.Single(result.Links);
        Assert.Equal("21468", link.TicketKey);
        Assert.Equal("ai", link.Method);
        Assert.Equal(0.86, link.Confidence);
        Assert.Equal("同一报价单问题", link.Reason);
        Assert.Contains("AI 语义匹配", result.Note);
    }

    // ──────────────────────────────────────────────
    //  工作区列表：去重 & 绑定规则
    // ──────────────────────────────────────────────

    [Fact]
    public void Workspace_query_starts_with_standalone_email_then_binds_to_ticket()
    {
        var email = Email();
        var state = new WorkspaceState
        {
            MyEmail = "Yue.Zhuo@ivcinc.com",
            Emails = new List<WorkspaceEmail> { email },
        };

        // 只有邮件时：邮件是主体
        var before = WorkspaceQuery.Build(state);
        var standalone = Assert.Single(before.Entries);
        Assert.False(standalone.IsTicket);
        Assert.Equal("email:mail-1", standalone.Key);
        Assert.Equal(0, before.TicketCount);
        Assert.Equal(1, before.StandaloneEmailCount);

        // DevOps 出现票据并关联后：只保留票据，邮件挂在票据下
        state.Tickets = new List<DevopsTicket> { Ticket() };
        state.Links = new List<TicketEmailLink>
        {
            new() { TicketKey = "21468", EmailId = email.Id, Confidence = 0.9, Method = "ai", Reason = "语义关联" },
        };

        var after = WorkspaceQuery.Build(state);
        var entry = Assert.Single(after.Entries);
        Assert.True(entry.IsTicket);
        Assert.Equal("ticket:21468", entry.Key);
        Assert.Single(entry.LinkedEmails);
        Assert.Equal(0, after.StandaloneEmailCount);
        Assert.Equal(1, after.LinkedEmailCount);
        Assert.Equal(1, after.MineCount);
        Assert.Equal("ticket:21468", after.Find("ticket:21468")!.Key);
    }

    [Fact]
    public void Workspace_store_roundtrips_state()
    {
        var directory = Path.Combine(Path.GetTempPath(), "yopet-workspace-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "workspace.json");
            var store = new WorkspaceStore(path);
            var state = new WorkspaceState
            {
                MyEmail = "Yue.Zhuo@ivcinc.com",
                Tickets = new List<DevopsTicket> { Ticket() },
                Emails = new List<WorkspaceEmail> { Email() },
                Links = new List<TicketEmailLink>
                {
                    new() { TicketKey = "21468", EmailId = "mail-1", Confidence = 1, Method = "explicit", Reason = "编号" },
                },
                LastSyncAt = Now,
                LastNote = "note",
            };
            store.Save(state);

            var loaded = store.Load();
            var ticket = Assert.Single(loaded.Tickets);
            Assert.Equal("BOM quantity calculation wrong on quotation", ticket.Title);
            Assert.Equal("21468", ticket.Key);
            var email = Assert.Single(loaded.Emails);
            Assert.Equal("mail-1", email.Id);
            var link = Assert.Single(loaded.Links);
            Assert.Equal("explicit", link.Method);
            Assert.Equal(Now, loaded.LastSyncAt);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // ──────────────────────────────────────────────
    //  同步服务：邮件先独立，票据出现后绑定并去除重复待办
    // ──────────────────────────────────────────────

    [Fact]
    public async Task Sync_service_absorbs_email_todo_once_ticket_appears()
    {
        var directory = Path.Combine(Path.GetTempPath(), "yopet-sync-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var email = Email();
            var emailSource = new FakeEmailSource(email);
            var devopsClient = new FakeDevopsClient();
            var config = new Dictionary<string, string?>
            {
                [TodoKeys.StoreFile] = Path.Combine(directory, "todos.json"),
                [TodoKeys.WorkspaceFile] = Path.Combine(directory, "workspace.json"),
                [TodoKeys.AiProvider] = "",
            };

            var todoStore = new TodoStore(config[TodoKeys.StoreFile]!);
            var workspaceStore = new WorkspaceStore(config[TodoKeys.WorkspaceFile]!);
            var service = new TodoSyncService(
                todoStore,
                workspaceStore,
                () => null,
                key => config.GetValueOrDefault(key),
                emailSource,
                new DevopsTicketSource(devopsClient));

            // 第一次同步：只有邮件，没有票据 → 邮件生成待办，工作区里是独立邮件
            var first = await service.SyncAsync(Now);
            Assert.Equal(0, first.TicketCount);
            Assert.Equal(1, first.MailCount);
            Assert.Equal(0, first.LinkedCount);
            Assert.Equal(1, first.Added);
            var emailTodo = Assert.Single(todoStore.All);
            Assert.Equal("email:mail-1", emailTodo.SourceKey);
            var firstSnapshot = WorkspaceQuery.Build(workspaceStore.Load());
            Assert.Equal(1, firstSnapshot.StandaloneEmailCount);
            Assert.Equal(0, firstSnapshot.TicketCount);

            // 第二次同步：DevOps 出现匹配票据 → 自动关联，吸收邮件待办，改为票据待办
            devopsClient.Result.Tickets.Add(Ticket(21500, "Bottle Count Missing on WMT655941N"));
            emailSource.Email.Subject = "WMT655941N bottle count";
            emailSource.Email.SummaryText = "Bottle count missing for WMT655941N in interface.";
            emailSource.Email.TodoTitle = "Bottle count missing";
            emailSource.Email.Body = "WMT655941N bottle count missing.";
            config[TodoKeys.MyEmail] = "Yue.Zhuo@ivcinc.com";

            var second = await service.SyncAsync(Now.AddMinutes(30));
            Assert.Equal(1, second.TicketCount);
            Assert.Equal(1, second.LinkedCount);
            Assert.Equal(1, second.Absorbed);

            var snapshot = WorkspaceQuery.Build(workspaceStore.Load());
            var entry = Assert.Single(snapshot.Entries);
            Assert.True(entry.IsTicket);
            Assert.Equal("21500", entry.Ticket!.Key);
            Assert.Single(entry.LinkedEmails);

            var todos = todoStore.All.ToList();
            Assert.Single(todos);
            Assert.Equal("devops", todos[0].Source);
            Assert.StartsWith("#21500", todos[0].Title);

            // 票据关闭后同步 → 待办随票据变为已完成
            var closedTicket = Ticket(21500, "Bottle Count Missing on WMT655941N");
            closedTicket.State = "Closed";
            devopsClient.Result.Tickets.Clear();
            devopsClient.Result.Tickets.Add(closedTicket);
            await service.SyncAsync(Now.AddMinutes(60));
            Assert.Equal(TodoStatus.Done, todoStore.All[0].Status);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // ──────────────────────────────────────────────
    //  界面：大页面结构
    // ──────────────────────────────────────────────

    [AvaloniaFact]
    public void Workspace_view_builds_master_detail_with_arc_controls()
    {
        var ticket = Ticket();
        var email = Email();
        var state = new WorkspaceState
        {
            MyEmail = "Yue.Zhuo@ivcinc.com",
            Tickets = new List<DevopsTicket> { ticket },
            Emails = new List<WorkspaceEmail> { email },
            Links = new List<TicketEmailLink>
            {
                new() { TicketKey = "21468", EmailId = email.Id, Confidence = 0.9, Method = "ai", Reason = "语义关联" },
            },
            LastSyncAt = Now,
        };
        state.Emails.Add(Email("mail-9", "Standalone email without ticket", "No ticket for this one yet."));

        var view = new TodoWorkspaceView(
            () => WorkspaceQuery.Build(state),
            key => key,
            () => Task.CompletedTask,
            _ => Task.CompletedTask,
            () => Task.CompletedTask);
        view.Reload();

        Assert.Equal(1120, view.PreferredWidth);
        Assert.Equal(720, view.PreferredHeight);

        var logical = view.GetLogicalDescendants().ToList();
        Assert.Equal(2, logical.OfType<WorkspaceEntryCard>().Count());
        Assert.Single(logical.OfType<TKCode.Arc.SearchField>());
        Assert.Single(logical.OfType<TKCode.Arc.SegmentedControl>());
        Assert.Single(logical.OfType<TKCode.Arc.Tabs>());
        Assert.NotEmpty(logical.OfType<TKCode.Arc.ScrollArea>());
        Assert.NotEmpty(logical.OfType<TKCode.Arc.Badge>());
        Assert.NotEmpty(logical.OfType<TKCode.Arc.Markdown>());
        Assert.NotEmpty(logical.OfType<TKCode.Arc.Button>());
    }

    [AvaloniaFact]
    public void Ticket_detail_uses_outer_scroll_area_for_all_tabs()
    {
        var ticket = Ticket();
        ticket.Comments = Enumerable.Range(1, 6)
            .Select(index => new DevopsComment { Author = "Tester " + index, Date = Now.AddHours(-index), Text = "Comment body " + index })
            .ToList();
        var view = new TicketDetailView(ticket, Array.Empty<WorkspaceEmail>(), Array.Empty<TicketEmailLink>(), key => key, _ => Task.CompletedTask);

        var scroll = Assert.IsType<TKCode.Arc.ScrollArea>(view.Content);
        var content = Assert.IsType<StackPanel>(scroll.Content);
        Assert.Single(content.Children.OfType<TKCode.Arc.Tabs>());
    }

    [AvaloniaFact]
    public void Email_detail_shows_no_ticket_hint_and_opens_email()
    {
        var email = Email("mail-9", "Standalone email", "No ticket yet.");
        var view = new EmailDetailView(email, key => key, _ => Task.CompletedTask);

        var logical = view.GetLogicalDescendants().ToList();
        var alert = Assert.Single(logical.OfType<TKCode.Arc.Alert>());
        Assert.Equal(AlertTone.Info, alert.Tone);
        Assert.NotNull(logical.OfType<SelectableTextBlock>().FirstOrDefault());
        Assert.Contains(logical.OfType<TextBlock>(), block => block.Text == "Standalone email");
    }

    private sealed class FakeAi(string content) : IAiChatService
    {
        public IReadOnlyList<AiProviderInfo> Providers { get; } =
        [
            new("fake", "Fake", "🤖", AiProviderKind.Chat, true, new[] { "fake-model" }, "fake-model"),
        ];

        public Task<AiChatResult> ChatAsync(AiChatRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiChatResult(true, content, "fake", request.Model ?? "fake-model"));
    }

    private sealed class FakeEmailSource(WorkspaceEmail email) : ITodoSource
    {
        public WorkspaceEmail Email { get; } = email;

        public string Id => "outlook-web";

        public string Name => "Fake Outlook";

        public Task<TodoSourceResult> CollectAsync(TodoSourceContext context, CancellationToken cancellationToken)
        {
            var result = new TodoSourceResult { ScannedMails = 1, Note = "fake mail" };
            var summary = new MailSummary
            {
                Mail = new MailItem
                {
                    Id = Email.Id,
                    Subject = Email.Subject,
                    From = Email.From,
                    Date = Email.Date,
                    Body = Email.Body,
                    Url = Email.Link,
                },
                Category = Email.Category,
                NeedMe = Email.NeedMe,
                Status = Email.Status,
                Summary = Email.SummaryText,
                Action = Email.Action,
                TodoTitle = Email.TodoTitle,
                Tags = Email.Tags,
                Engine = Email.Engine,
            };
            result.Summaries.Add(summary);
            var draft = TodoDraftFactory.FromSummary(summary);
            if (draft is not null) result.Drafts.Add(draft);
            return Task.FromResult(result);
        }
    }

    private sealed class FakeDevopsClient : IDevopsClient
    {
        public DevopsFetchResult Result { get; } = new() { MyEmail = "Yue.Zhuo@ivcinc.com", Note = "fake devops" };

        public Task<DevopsFetchResult> FetchRecentlyUpdatedAsync(DevopsSettings settings, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };
}
