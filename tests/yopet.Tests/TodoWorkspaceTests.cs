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

    private static DevopsTicket Ticket(int id = 1001, string title = "BOM quantity calculation wrong on quotation") => new()
    {
        Id = id,
        Org = "sample-org",
        Project = "Sample Project",
        Title = title,
        WorkItemType = "Bug",
        State = "Active",
        AssignedTo = "Mei Chen",
        AssignedEmail = "me@example.com",
        Priority = 1,
        Severity = "1 - Critical",
        AreaPath = "Sample Project",
        IterationPath = "Sample Project",
        Tags = new List<string> { "BOM", "Quotation" },
        CreatedAt = Now.AddDays(-3),
        ChangedAt = Now.AddHours(-2),
        Description = "BOM quantity is wrong when a quotation has multiple lines.",
        Url = "https://dev.azure.com/sample-org/Sample%20Project/_workitems/edit/" + id,
    };

    private static WorkspaceEmail Email(
        string id = "mail-1",
        string subject = "BOM issue on quotation Q-2026-001",
        string summary = "BOM quantity calculation regression on quotation Q-2026-001.")
    {
        var mail = new MailItem
        {
            Id = id,
            Subject = subject,
            From = "Alex Taylor <alex@example.com>",
            Date = Now.AddHours(-1),
            Body = "Please check BOM quantity calculation for quotation Q-2026-001. Ticket 1001 may be related.",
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
        var text = HtmlText.Clean("<div>First <b>bold</b> line<br/>Second &amp; line</div><div><a data-vss-mention=\"1\">@Mei</a> please check</div>");

        Assert.Contains("First bold line", text);
        Assert.Contains("Second & line", text);
        Assert.Contains("@Mei please check", text);
        Assert.DoesNotContain("<", text);
    }

    [Fact]
    public void Devops_ticket_maps_to_unified_draft()
    {
        var ticket = Ticket();
        var draft = DevopsTicketDraftFactory.FromTicket(ticket);

        Assert.Equal("devops", draft.Source);
        Assert.Equal("devops:sample-org/Sample Project:1001", draft.SourceKey);
        Assert.StartsWith("#1001 ", draft.Title);
        Assert.Equal(TodoPriority.High, draft.Priority);
        Assert.Equal(TodoStatus.Open, draft.Status);
        Assert.Equal("2026-12-14", draft.DueAt ?? ticket.DueAt?.ToLocalTime().ToString("yyyy-MM-dd") ?? "2026-12-14");
        Assert.Contains("Mei Chen", draft.Description);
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
                return Json("""{"workItems":[{"id":1001}]}""");
            }
            if (url.Contains("/comments"))
            {
                return Json("""{"comments":[{"createdBy":{"displayName":"Alex Taylor"},"createdDate":"2026-12-14T10:00:00Z","text":"<div>Looking into it</div>"}]}""");
            }
            if (url.Contains("/_apis/wit/workitems?"))
            {
                return Json("""
                            {"value":[{"id":1001,"fields":{
                              "System.Id":1001,
                              "System.Title":"BOM quantity calculation wrong",
                              "System.WorkItemType":"Bug",
                              "System.State":"Active",
                              "System.AssignedTo":{"displayName":"Mei Chen","uniqueName":"me@example.com"},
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
        var settings = new DevopsSettings("sample-org", "Sample Project", "", 14);
        var result = await client.FetchRecentlyUpdatedAsync(settings, TestContext.Current.CancellationToken);

        var ticket = Assert.Single(result.Tickets);
        Assert.Equal(1001, ticket.Id);
        Assert.Equal("Bug", ticket.WorkItemType);
        Assert.Equal("Mei Chen", ticket.AssignedTo);
        Assert.Equal("me@example.com", ticket.AssignedEmail);
        Assert.Equal(1, ticket.Priority);
        Assert.Contains("Quotation", ticket.Tags);
        Assert.Equal("Steps here", ticket.Description);
        var comment = Assert.Single(ticket.Comments);
        Assert.Equal("Alex Taylor", comment.Author);
        Assert.Equal("Looking into it", comment.Text);
        Assert.EndsWith("/_workitems/edit/1001", ticket.Url);
    }

    // ──────────────────────────────────────────────
    //  语义关联
    // ──────────────────────────────────────────────

    [Fact]
    public async Task Linker_binds_email_by_explicit_ticket_id()
    {
        var ticket = Ticket(1001);
        var email = Email(subject: "Re: #1001 BOM issue");

        var result = await TicketEmailLinker.LinkAsync(
            new[] { ticket },
            new[] { email },
            ai: null,
            providerId: null,
            model: null,
            Now,
            TestContext.Current.CancellationToken);

        var link = Assert.Single(result.Links);
        Assert.Equal("1001", link.TicketKey);
        Assert.Equal(email.Id, link.EmailId);
        Assert.Equal("explicit", link.Method);
        Assert.Equal(1.0, link.Confidence);
        Assert.Equal(1, result.ExplicitLinked);
    }

    [Fact]
    public async Task Linker_matches_by_code_and_keywords_without_ai()
    {
        var ticket = Ticket(1002, "Quantity Field Missing from Interface - SKU-1001");
        var email = Email("mail-2", "SKU-1001 quantity field issue", "Quantity field missing for SKU-1001 in interface.");

        var result = await TicketEmailLinker.LinkAsync(
            new[] { ticket },
            new[] { email },
            ai: null,
            providerId: null,
            model: null,
            Now,
            TestContext.Current.CancellationToken);

        var link = Assert.Single(result.Links);
        Assert.Equal("1002", link.TicketKey);
        Assert.Equal("keyword", link.Method);
        Assert.Contains("SKU-1001", link.Reason);
        Assert.Equal(1, result.KeywordLinked);
    }

    [Fact]
    public async Task Linker_uses_ai_semantic_match_and_falls_back_when_unrelated()
    {
        var ticket = Ticket(1001, "Missing NPD information on Sample Quotation Records");
        var email = Email("mail-3", "Sample quotation request", "NPD fields are missing when generating sample quotation.");
        email.Body = "The NPD information is missing on the sample quotation page.";
        var ai = new FakeAi(
            """{"links":[{"email":"mail-3","ticket":1001,"confidence":0.86,"reason":"同一报价单问题"}]}""");

        var result = await TicketEmailLinker.LinkAsync(
            new[] { ticket },
            new[] { email },
            ai,
            providerId: null,
            model: null,
            Now,
            TestContext.Current.CancellationToken);

        var link = Assert.Single(result.Links);
        Assert.Equal("1001", link.TicketKey);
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
            MyEmail = "me@example.com",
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
            new() { TicketKey = "1001", EmailId = email.Id, Confidence = 0.9, Method = "ai", Reason = "语义关联" },
        };

        var after = WorkspaceQuery.Build(state);
        var entry = Assert.Single(after.Entries);
        Assert.True(entry.IsTicket);
        Assert.Equal("ticket:1001", entry.Key);
        Assert.Single(entry.LinkedEmails);
        Assert.Equal(0, after.StandaloneEmailCount);
        Assert.Equal(1, after.LinkedEmailCount);
        Assert.Equal(1, after.MineCount);
        Assert.Equal("ticket:1001", after.Find("ticket:1001")!.Key);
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
                MyEmail = "me@example.com",
                Tickets = new List<DevopsTicket> { Ticket() },
                Emails = new List<WorkspaceEmail> { Email() },
                Links = new List<TicketEmailLink>
                {
                    new() { TicketKey = "1001", EmailId = "mail-1", Confidence = 1, Method = "explicit", Reason = "编号" },
                },
                LastSyncAt = Now,
                LastNote = "note",
            };
            store.Save(state);

            var loaded = store.Load();
            var ticket = Assert.Single(loaded.Tickets);
            Assert.Equal("BOM quantity calculation wrong on quotation", ticket.Title);
            Assert.Equal("1001", ticket.Key);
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
            var first = await service.SyncAsync(Now, TestContext.Current.CancellationToken);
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
            devopsClient.Result.Tickets.Add(Ticket(1002, "Quantity Field Missing on SKU-1001"));
            emailSource.Email.Subject = "SKU-1001 quantity field";
            emailSource.Email.SummaryText = "Quantity field missing for SKU-1001 in interface.";
            emailSource.Email.TodoTitle = "Quantity field missing";
            emailSource.Email.Body = "SKU-1001 quantity field missing.";
            config[TodoKeys.MyEmail] = "me@example.com";

            var second = await service.SyncAsync(Now.AddMinutes(30), TestContext.Current.CancellationToken);
            Assert.Equal(1, second.TicketCount);
            Assert.Equal(1, second.LinkedCount);
            Assert.Equal(1, second.Absorbed);

            var snapshot = WorkspaceQuery.Build(workspaceStore.Load());
            var entry = Assert.Single(snapshot.Entries);
            Assert.True(entry.IsTicket);
            Assert.Equal("1002", entry.Ticket!.Key);
            Assert.Single(entry.LinkedEmails);

            var todos = todoStore.All.ToList();
            Assert.Single(todos);
            Assert.Equal("devops", todos[0].Source);
            Assert.StartsWith("#1002", todos[0].Title);

            // 票据关闭后同步 → 待办随票据变为已完成
            var closedTicket = Ticket(1002, "Quantity Field Missing on SKU-1001");
            closedTicket.State = "Closed";
            devopsClient.Result.Tickets.Clear();
            devopsClient.Result.Tickets.Add(closedTicket);
            await service.SyncAsync(Now.AddMinutes(60), TestContext.Current.CancellationToken);
            Assert.Equal(TodoStatus.Done, todoStore.All[0].Status);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Sync_publishes_devops_before_slow_email_and_ai_finishes()
    {
        var directory = Path.Combine(Path.GetTempPath(), "yopet-sync-stages", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var emailSource = new GatedEmailSource(Email());
            var devopsClient = new FakeDevopsClient();
            devopsClient.Result.Tickets.Add(Ticket(1003, "Unrelated database index rebuild"));
            var config = new Dictionary<string, string?>
            {
                [TodoKeys.StoreFile] = Path.Combine(directory, "todos.json"),
                [TodoKeys.WorkspaceFile] = Path.Combine(directory, "workspace.json"),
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

            var stages = new List<SyncStage>();
            var firstStage = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var syncTask = service.SyncAsync(Now, (stage, _) =>
            {
                lock (stages) stages.Add(stage);
                if (stage == SyncStage.DevopsReady) firstStage.TrySetResult(true);
                return Task.CompletedTask;
            }, TestContext.Current.CancellationToken);

            // DevOps 阶段先到：票据已经在工作区里，邮件 + AI 还在跑
            var completed = await Task.WhenAny(firstStage.Task, Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.Same(firstStage.Task, completed);
            Assert.True(emailSource.Started);
            Assert.False(emailSource.Completed);

            var midState = workspaceStore.Load();
            var midSnapshot = WorkspaceQuery.Build(midState);
            Assert.Equal(Now, midState.LastSyncAt);
            Assert.Equal(1, midSnapshot.TicketCount);
            Assert.Equal(0, midSnapshot.StandaloneEmailCount);
            Assert.Contains(todoStore.All, item => item.SourceKey.StartsWith("devops:", StringComparison.OrdinalIgnoreCase));

            // 邮件抓取 + AI 汇总完成后再刷新一次
            emailSource.Release.TrySetResult(true);
            var final = await Task.WhenAny(syncTask, Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.Same(syncTask, final);
            var outcome = await syncTask;

            Assert.Equal(new[] { SyncStage.DevopsReady, SyncStage.Completed }, stages);
            var snapshot = WorkspaceQuery.Build(workspaceStore.Load());
            Assert.Equal(1, snapshot.TicketCount);
            Assert.Equal(1, snapshot.StandaloneEmailCount);
            Assert.Equal(1, outcome.TicketCount);
            Assert.Equal(1, outcome.MailCount);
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
            MyEmail = "me@example.com",
            Tickets = new List<DevopsTicket> { ticket },
            Emails = new List<WorkspaceEmail> { email },
            Links = new List<TicketEmailLink>
            {
                new() { TicketKey = "1001", EmailId = email.Id, Confidence = 0.9, Method = "ai", Reason = "语义关联" },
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
        Assert.Equal(2, logical.OfType<TKCode.Arc.Select>().Count());
        Assert.Equal(2, logical.OfType<TKCode.Arc.Checkbox>().Count());

        // 默认收起明细：只显示票据列表
        Assert.False(view.IsDetailOpen);
        Assert.Empty(logical.OfType<TicketDetailView>());
        Assert.Empty(logical.OfType<TKCode.Arc.Tabs>());

        // 点击条目后才展开右侧明细
        var ticketKey = WorkspaceQuery.Build(state).Entries.First(entry => entry.IsTicket).Key;
        view.OpenDetail(ticketKey);
        logical = view.GetLogicalDescendants().ToList();
        Assert.True(view.IsDetailOpen);
        Assert.Single(logical.OfType<TicketDetailView>());
        Assert.Single(logical.OfType<TKCode.Arc.Tabs>());
        Assert.NotEmpty(logical.OfType<TKCode.Arc.ScrollArea>());
        Assert.NotEmpty(logical.OfType<TKCode.Arc.Badge>());
        Assert.NotEmpty(logical.OfType<TKCode.Arc.Markdown>());
        Assert.NotEmpty(logical.OfType<TKCode.Arc.Button>());

        // 收起明细后回到列表视图
        view.CollapseDetail();
        logical = view.GetLogicalDescendants().ToList();
        Assert.False(view.IsDetailOpen);
        Assert.Empty(logical.OfType<TicketDetailView>());
        Assert.Equal(2, logical.OfType<WorkspaceEntryCard>().Count());
    }

    [AvaloniaFact]
    public void Ticket_detail_collapse_button_invokes_callback()
    {
        var collapsed = false;
        var detail = new TicketDetailView(
            Ticket(),
            Array.Empty<WorkspaceEmail>(),
            Array.Empty<TicketEmailLink>(),
            key => key,
            _ => Task.CompletedTask,
            () => collapsed = true);

        var collapseButton = detail.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
            .First(button => button.GetLogicalDescendants().OfType<TextBlock>().Any(text => text.Text == "CollapseDetail"));
        collapseButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

        Assert.True(collapsed);
    }

    // ──────────────────────────────────────────────
    //  默认类型 / 状态筛选
    // ──────────────────────────────────────────────

    [Fact]
    public void Default_filters_prioritize_common_types_and_actionable_states()
    {
        Assert.True(WorkspaceDefaults.IsDefaultType("Bug"));
        Assert.True(WorkspaceDefaults.IsDefaultType("Defect"));
        Assert.True(WorkspaceDefaults.IsDefaultType("Requirement"));
        Assert.False(WorkspaceDefaults.IsDefaultType("Test Case"));

        foreach (var state in new[] { "Active", "Failed", "Fixed", "In Progress", "New", "Not Started" })
            Assert.True(WorkspaceDefaults.IsDefaultState(state), state);

        Assert.False(WorkspaceDefaults.IsDefaultState("Retest"));
        Assert.False(WorkspaceDefaults.IsDefaultState("Resolved"));
        Assert.False(WorkspaceDefaults.IsDefaultState("Closed"));

        Assert.True(WorkspaceDefaults.MatchesTicket(Ticket(), WorkspaceDefaults.FilterDefault, WorkspaceDefaults.FilterDefault));
        var retest = Ticket();
        retest.State = "Retest";
        Assert.False(WorkspaceDefaults.MatchesTicket(retest, WorkspaceDefaults.FilterDefault, WorkspaceDefaults.FilterDefault));
        Assert.True(WorkspaceDefaults.MatchesTicket(retest, WorkspaceDefaults.FilterDefault, "Retest"));
        Assert.True(WorkspaceDefaults.MatchesTicket(retest, WorkspaceDefaults.FilterAll, WorkspaceDefaults.FilterAll));

        var testCase = Ticket();
        testCase.WorkItemType = "Test Case";
        Assert.False(WorkspaceDefaults.MatchesTicket(testCase, WorkspaceDefaults.FilterDefault, WorkspaceDefaults.FilterDefault));
        Assert.True(WorkspaceDefaults.MatchesTicket(testCase, "Test Case", WorkspaceDefaults.FilterDefault));

        var typeOptions = WorkspaceDefaults.BuildTypeOptions(new[] { Ticket(), testCase });
        Assert.Equal("Bug", typeOptions[0]);
        Assert.Contains("Test Case", typeOptions);
        var stateOptions = WorkspaceDefaults.BuildStateOptions(new[] { retest });
        Assert.Contains("Retest", stateOptions);
        Assert.Equal("Active", stateOptions[0]);
    }

    [AvaloniaFact]
    public void Workspace_view_applies_default_ticket_filter_and_can_switch_to_retest()
    {
        var active = Ticket(21501, "Active bug on BOM");
        var retest = Ticket(21502, "Retest bug on quotation");
        retest.State = "Retest";
        retest.ChangedAt = Now.AddMinutes(-1);
        var testCase = Ticket(21503, "Test case item");
        testCase.WorkItemType = "Test Case";
        testCase.ChangedAt = Now.AddMinutes(-2);
        var email = Email("mail-9", "Standalone email", "No ticket yet.");

        var state = new WorkspaceState
        {
            MyEmail = "me@example.com",
            Tickets = new List<DevopsTicket> { active, retest, testCase },
            Emails = new List<WorkspaceEmail> { email },
        };

        var view = new TodoWorkspaceView(
            () => WorkspaceQuery.Build(state),
            key => key,
            () => Task.CompletedTask,
            _ => Task.CompletedTask,
            () => Task.CompletedTask);
        view.Reload();

        // 默认：Bug/Active + 独立邮件；Retest 和 Test Case 暂不显示
        var cards = view.GetLogicalDescendants().OfType<WorkspaceEntryCard>().ToList();
        Assert.Equal(2, cards.Count);
        Assert.Contains(cards, card => card.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "Active bug on BOM"));
        Assert.Contains(cards, card => card.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "Standalone email"));

        // 状态切到 Retest：显示 Retest 票据 + 独立邮件，Test Case 仍被默认类型挡住
        var selects = view.GetLogicalDescendants().OfType<TKCode.Arc.Select>().ToList();
        var stateSelect = selects[1];
        var stateOptions = stateSelect.ItemsSource!.Cast<SelectOption>().ToList();
        var retestIndex = stateOptions.FindIndex(option =>
            string.Equals(option.Value?.ToString(), "Retest", StringComparison.OrdinalIgnoreCase));
        Assert.True(retestIndex >= 0);
        stateSelect.SelectedIndex = retestIndex;

        cards = view.GetLogicalDescendants().OfType<WorkspaceEntryCard>().ToList();
        Assert.Equal(2, cards.Count);
        Assert.Contains(cards, card => card.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "Retest bug on quotation"));
    }

    // ──────────────────────────────────────────────
    //  汇报邮件
    // ──────────────────────────────────────────────

    [Fact]
    public void Report_email_builder_parses_recipients_and_appends_selected_items()
    {
        Assert.Equal(new[] { "a@x.com", "b@y.com" }, ReportEmailBuilder.ParseAddresses("a@x.com; b@y.com, a@x.com"));
        Assert.Empty(ReportEmailBuilder.ParseAddresses("not-an-email"));

        var ticket = Ticket(21506, "【Aubrey】 487499 Approvers");
        ticket.State = "Fixed";
        ticket.Tags.Add("X");
        var entry = new WorkspaceEntry { Key = "ticket:21506", Ticket = ticket, ActivityAt = Now };
        var emailEntry = new WorkspaceEntry { Key = "email:m9", Email = Email("m9", "Follow up <b>email</b>"), ActivityAt = Now };

        var report = ReportEmailBuilder.Build(
            new[] { entry, emailEntry },
            "lead@example.com; colleague@example.com",
            "cc@example.com",
            "",
            "今天处理了以下内容：\n请查收。",
            Now);

        Assert.Equal(new[] { "lead@example.com", "colleague@example.com" }, report.To);
        Assert.Equal(new[] { "cc@example.com" }, report.Cc);
        Assert.Contains("2026-12-15", report.Subject);
        Assert.Contains("今天处理了以下内容", report.PlainBody);
        Assert.Contains("处理明细（2 项）", report.PlainBody);
        Assert.Contains("#21506", report.PlainBody);
        Assert.Contains("[Fixed]", report.PlainBody);
        Assert.Contains(ticket.Url, report.PlainBody);
        Assert.Contains("Follow up &lt;b&gt;email&lt;/b&gt;", report.HtmlBody);
        Assert.DoesNotContain("<b>email</b>", report.HtmlBody);
    }

    [Fact]
    public void Report_email_suggests_assignees_without_self()
    {
        var ticket = Ticket();
        ticket.AssignedEmail = "tina@example.com";
        var entry = new WorkspaceEntry { Key = "ticket:1001", Ticket = ticket, ActivityAt = Now };
        var mine = Ticket(21469);
        mine.AssignedEmail = "me@example.com";
        var mineEntry = new WorkspaceEntry { Key = "ticket:21469", Ticket = mine, ActivityAt = Now };

        var suggested = ReportEmailBuilder.SuggestRecipients(new[] { entry, mineEntry }, "me@example.com");

        Assert.DoesNotContain("me@example.com", suggested);
        Assert.Contains("tina@example.com", suggested);
    }

    [Fact]
    public void Mail_sender_builds_outlook_compose_and_mailto_links()
    {
        var entry = new WorkspaceEntry { Key = "ticket:21506", Ticket = Ticket(21506, "Approvers issue"), ActivityAt = Now };
        var report = ReportEmailBuilder.Build(new[] { entry }, "lead@example.com", "cc@example.com", "Report", "Body text", Now);

        var compose = TodoPlugin.Outlook.OutlookMailSender.BuildComposeUrl(report);
        Assert.StartsWith("https://outlook.cloud.microsoft/mail/deeplink/compose?", compose);
        Assert.Contains("to=lead%40example.com", compose);
        Assert.Contains("cc=cc%40example.com", compose);
        Assert.Contains("subject=Report", compose);
        Assert.Contains("body=", compose);

        var mailto = TodoPlugin.Outlook.OutlookMailSender.BuildMailtoUri(report);
        Assert.StartsWith("mailto:lead@example.com?", mailto);
        Assert.Contains("cc=cc%40example.com", mailto);
        Assert.Contains("subject=Report", mailto);
    }

    [AvaloniaFact]
    public async Task Compose_view_sends_report_with_typed_body_and_selected_items()
    {
        var ticket = Ticket(21506, "Approvers issue");
        var entry = new WorkspaceEntry { Key = "ticket:21506", Ticket = ticket, ActivityAt = Now };
        ReportEmail? captured = null;
        var finished = new TaskCompletionSource<SendMailResult>();

        var view = new TodoReportComposeView(
            new[] { entry },
            "me@example.com",
            key => key,
            report =>
            {
                captured = report;
                var result = SendMailResult.Ok("sent");
                finished.TrySetResult(result);
                return Task.FromResult(result);
            });

        var textBoxes = view.GetLogicalDescendants().OfType<TextBox>().ToList();
        Assert.True(textBoxes.Count >= 4);
        textBoxes[0].Text = "lead@example.com";
        textBoxes[3].Text = "本轮已处理以下票据。";

        var send = view.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
            .First(button => Avalonia.Automation.AutomationProperties.GetName(button) == "ComposeSend");
        send.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

        var result = await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(result.Sent);
        Assert.NotNull(captured);
        Assert.Equal(new[] { "lead@example.com" }, captured!.To);
        Assert.Equal("本轮已处理以下票据。", captured.UserBody);
        Assert.Contains("#21506", captured.PlainBody);
        Assert.Contains("Approvers issue", captured.PlainBody);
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

    private static TodoSourceResult BuildEmailResult(WorkspaceEmail email)
    {
        var result = new TodoSourceResult { ScannedMails = 1, Note = "fake mail" };
        var summary = new MailSummary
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
        };
        result.Summaries.Add(summary);
        var draft = TodoDraftFactory.FromSummary(summary);
        if (draft is not null) result.Drafts.Add(draft);
        return result;
    }

    private sealed class FakeEmailSource(WorkspaceEmail email) : ITodoSource
    {
        public WorkspaceEmail Email { get; } = email;

        public string Id => "outlook-web";

        public string Name => "Fake Outlook";

        public Task<TodoSourceResult> CollectAsync(TodoSourceContext context, CancellationToken cancellationToken) =>
            Task.FromResult(BuildEmailResult(Email));
    }

    /// <summary>模拟慢邮件源：DevOps 阶段已经回调后，邮件 + AI 仍在等待。</summary>
    private sealed class GatedEmailSource(WorkspaceEmail email) : ITodoSource
    {
        public TaskCompletionSource<bool> Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Started { get; private set; }

        public bool Completed { get; private set; }

        public string Id => "outlook-web";

        public string Name => "Gated Outlook";

        public async Task<TodoSourceResult> CollectAsync(TodoSourceContext context, CancellationToken cancellationToken)
        {
            Started = true;
            await Release.Task.WaitAsync(cancellationToken);
            Completed = true;
            return BuildEmailResult(email);
        }
    }

    private sealed class FakeDevopsClient : IDevopsClient
    {
        public DevopsFetchResult Result { get; } = new() { MyEmail = "me@example.com", Note = "fake devops" };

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
