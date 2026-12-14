using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using TodoPlugin;
using TodoPlugin.Core;
using TodoPlugin.Mail;
using TodoPlugin.Report;
using TodoPlugin.Sources;
using TodoPlugin.Summarization;
using TodoPlugin.Views;
using Xunit;
using yopet.Sdk;
using yopet.Sdk.Ai;
using yopet.UI.Components;

namespace yopet.Tests;

public class TodoPluginTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 9, 0, 0, TimeSpan.FromHours(8));

    private static SummarizeContext Context() => new()
    {
        Options = new TodoOptions(),
        Now = Now,
        WindowStart = Now.AddHours(-24),
    };

    private static MailItem Mail(string subject = "BOM issue") => new()
    {
        Id = "mail-1",
        Subject = subject,
        From = "Meredith <meredith@example.com>",
        Date = Now.AddHours(-2),
        Body = "请修复 BOM 数量计算问题。截止 2026-12-15 前给出方案。",
        Url = "https://outlook.cloud.microsoft/mail/inbox/id/abc",
    };

    [Fact]
    public void Plugin_is_discoverable_with_context_constructor()
    {
        var type = typeof(TodoBoardPlugin);

        var attribute = type.GetCustomAttribute<PluginAttribute>();
        Assert.NotNull(attribute);
        Assert.NotNull(type.GetConstructor(new[] { typeof(PluginContext) }));
        Assert.True(attribute!.Permissions.HasFlag(PluginPermissions.Filesystem));
        Assert.True(attribute.Permissions.HasFlag(PluginPermissions.Network),
            "Edge CDP 通道需要连接本机回环端口");
    }

    [Fact]
    public void Settings_schema_stays_simple_and_has_no_secret_fields()
    {
        var section = TodoConfigSchema.Create(key => key);

        Assert.InRange(section.Fields.Count, 1, 5);
        Assert.DoesNotContain(section.Fields, field => field.Type == PluginConfigFieldType.Password);
        Assert.DoesNotContain(section.Fields, field => field.Key.Contains("key", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Source_registry_finds_outlook_web_source()
    {
        var sources = TodoSourceRegistry.Discover();

        Assert.Contains(sources, source => source.Id == "outlook-web");
        Assert.Contains(sources, source => source.Name.Length > 0);
    }

    [AvaloniaFact]
    public void Editor_view_builds_dialog_card_with_form_controls()
    {
        var view = new TodoEditView(
            null,
            _ => Task.FromResult(true),
            null,
            key => key);

        var card = Assert.IsType<YopetDialogCard>(view.Content);
        Assert.Equal("NewTodoTitle", card.Title);
        var inputs = view.GetLogicalDescendants().OfType<TextBox>().ToList();
        Assert.True(inputs.Count >= 4);
        Assert.All(inputs, input => Assert.False(input.IsReadOnly));
        Assert.Equal(2, view.GetLogicalDescendants().OfType<TKCode.Arc.Select>().Count());
        Assert.Empty(view.GetLogicalDescendants().OfType<ComboBox>());
    }

    [Fact]
    public async Task Ai_chat_summarizer_uses_host_capability_without_keys()
    {
        var payload = """
                      {
                        "category": "待办",
                        "focus": true,
                        "focusReason": "PLM BOM 缺陷",
                        "needMe": "是",
                        "action": "定位并修复",
                        "summary": "BOM 数量计算回归，需要修复。",
                        "status": "未闭环",
                        "todoTitle": "修复 BOM 数量计算",
                        "dueDate": "2026-12-15",
                        "tags": ["PLM"]
                      }
                      """;

        var summarizer = new AiChatSummarizer(new FakeAiChatService(payload), null, null);
        var summary = await summarizer.SummarizeAsync(Mail(), Context(), CancellationToken.None);

        Assert.Equal("待办", summary.Category);
        Assert.True(summary.Focus);
        Assert.Equal("修复 BOM 数量计算", summary.TodoTitle);
        Assert.Equal("2026-12-15", summary.DueDate);
        Assert.Contains("Fake", summary.Engine);
    }

    private sealed class FakeAiChatService(string content) : IAiChatService
    {
        public IReadOnlyList<AiProviderInfo> Providers { get; } =
        [
            new("fake", "Fake", "🤖", AiProviderKind.Chat, true, new[] { "fake-model" }, "fake-model"),
        ];

        public Task<AiChatResult> ChatAsync(AiChatRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiChatResult(true, content, "fake", request.Model ?? "fake-model"));
    }

    [Fact]
    public void Draft_is_created_for_actionable_email()
    {
        var summary = new MailSummary
        {
            Mail = Mail(),
            Category = SummaryVocabulary.Todo,
            Focus = true,
            NeedMe = SummaryVocabulary.Yes,
            Status = SummaryVocabulary.Open,
            Summary = "BOM 数量计算回归，需要修复。",
            Action = "定位并修复 BOM 数量计算。",
            TodoTitle = "修复 BOM 数量计算",
            DueDate = "2026-12-15",
            Tags = new List<string> { "PLM", "BOM" },
        };

        var draft = TodoDraftFactory.FromSummary(summary);

        Assert.NotNull(draft);
        Assert.Equal("修复 BOM 数量计算", draft!.Title);
        Assert.Equal("2026-12-15", draft.DueAt);
        Assert.Equal(TodoPriority.High, draft.Priority);
        Assert.Equal("email:mail-1", draft.SourceKey);
        Assert.Contains("来源：", draft.Description);
    }

    [Fact]
    public void Fyi_focus_without_action_does_not_create_draft()
    {
        var summary = new MailSummary
        {
            Mail = Mail(),
            Category = SummaryVocabulary.Fyi,
            Focus = true,
            NeedMe = SummaryVocabulary.Pending,
            Status = SummaryVocabulary.Open,
            Summary = "知会类邮件，无需本人行动。",
            TodoTitle = "",
        };

        Assert.Null(TodoDraftFactory.FromSummary(summary));
    }

    [Fact]
    public void Meeting_that_needs_me_is_not_turned_into_todo()
    {
        var summary = new MailSummary
        {
            Mail = Mail("Production BOM testing"),
            Category = SummaryVocabulary.Meeting,
            NeedMe = SummaryVocabulary.Yes,
            Status = SummaryVocabulary.Open,
            TodoTitle = "参加 Production BOM testing 会议",
            DueDate = "2026-12-15",
        };

        Assert.Null(TodoDraftFactory.FromSummary(summary));
    }

    [Fact]
    public void Outlook_meeting_row_is_not_turned_into_todo_even_if_model_says_todo()
    {
        var mail = new MailItem
        {
            Id = "meeting-1",
            Subject = "Production BOM testing",
            IsMeeting = true,
        };
        var summary = new MailSummary
        {
            Mail = mail,
            Category = SummaryVocabulary.Todo,
            NeedMe = SummaryVocabulary.Yes,
            Status = SummaryVocabulary.Open,
            TodoTitle = "参加 Production BOM testing 会议",
        };

        Assert.Null(TodoDraftFactory.FromSummary(summary));
    }

    [Fact]
    public void Fyi_that_needs_me_is_not_turned_into_todo()
    {
        var summary = new MailSummary
        {
            Mail = Mail("Notification"),
            Category = SummaryVocabulary.Fyi,
            NeedMe = SummaryVocabulary.Yes,
            Status = SummaryVocabulary.Open,
            TodoTitle = "查看通知",
        };

        Assert.Null(TodoDraftFactory.FromSummary(summary));
    }

    [Fact]
    public void Closed_fyi_email_is_not_turned_into_todo()
    {
        var summary = new MailSummary
        {
            Mail = Mail("Newsletter"),
            Category = SummaryVocabulary.Fyi,
            Focus = false,
            NeedMe = SummaryVocabulary.No,
            Status = SummaryVocabulary.Closed,
        };

        Assert.Null(TodoDraftFactory.FromSummary(summary));
    }

    [Fact]
    public void Store_upserts_by_source_key_and_does_not_resurrect_closed_items()
    {
        var directory = Path.Combine(Path.GetTempPath(), "yopet-todo-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var path = Path.Combine(directory, "todos.json");
            var store = new TodoStore(path);

            var draft = new TodoDraft
            {
                Title = "修复 BOM",
                Description = "第一版描述",
                Source = "email",
                SourceKey = "email:1",
                DueAt = "2026-12-15",
                Priority = TodoPriority.High,
            };

            Assert.Equal(TodoDraftResult.Added, store.AddOrUpdate(draft, Now));
            Assert.Single(store.All);

            var updated = new TodoDraft
            {
                Title = "修复 BOM",
                Description = "第二版描述",
                Source = "email",
                SourceKey = "email:1",
                Priority = TodoPriority.Normal,
            };

            Assert.Equal(TodoDraftResult.Updated, store.AddOrUpdate(updated, Now.AddMinutes(1)));
            var item = Assert.Single(store.All);
            Assert.Equal("第二版描述", item.Description);
            Assert.Equal(TodoPriority.Normal, item.Priority);

            Assert.True(store.SetStatus(item.Id, TodoStatus.Done, Now.AddMinutes(2)));
            Assert.Equal(TodoDraftResult.Skipped, store.AddOrUpdate(draft, Now.AddMinutes(3)));
            Assert.Single(store.All);
            Assert.Equal(TodoStatus.Done, Assert.Single(store.All).Status);

            Assert.True(store.Delete(item.Id));
            Assert.Empty(store.All);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Store_completes_by_source_key_when_a_reply_says_fixed()
    {
        var directory = Path.Combine(Path.GetTempPath(), "yopet-todo-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var store = new TodoStore(Path.Combine(directory, "todos.json"));
            var draft = new TodoDraft
            {
                Title = "修复 BOM",
                Source = "email",
                SourceKey = "email:mail-1",
            };

            Assert.Equal(TodoDraftResult.Added, store.AddOrUpdate(draft, Now));
            Assert.True(store.SetStatusBySourceKey("email:mail-1", TodoStatus.Done, Now.AddMinutes(1)));

            var item = Assert.Single(store.All);
            Assert.Equal(TodoStatus.Done, item.Status);
            Assert.NotNull(item.CompletedAt);

            // 已经完成的不会被重复“自动完成”
            Assert.False(store.SetStatusBySourceKey("email:mail-1", TodoStatus.Done, Now.AddMinutes(2)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Reply_subjects_are_detected_as_thread_followups()
    {
        Assert.True(Mail("Re: BOM issue").IsReply);
        Assert.True(Mail("回复: BOM issue").IsReply);
        Assert.False(Mail("BOM issue").IsReply);
    }

    [Fact]
    public void Store_does_not_create_a_todo_from_a_reply_without_a_parent()
    {
        var directory = Path.Combine(Path.GetTempPath(), "yopet-todo-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var store = new TodoStore(Path.Combine(directory, "todos.json"));
            var reply = new TodoDraft
            {
                Title = "回复：报价已更新",
                Source = "email",
                IsReply = true,
                SourceKey = "email:thread-without-parent",
            };

            Assert.Equal(TodoDraftResult.Skipped, store.AddOrUpdate(reply, Now));
            Assert.Empty(store.All);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Store_keeps_parent_title_and_description_when_a_reply_updates_the_thread()
    {
        var directory = Path.Combine(Path.GetTempPath(), "yopet-todo-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var store = new TodoStore(Path.Combine(directory, "todos.json"));
            var original = new TodoDraft
            {
                Title = "处理 12-11 的报价单",
                Description = "原始描述，不能被回复覆盖",
                Source = "email",
                SourceKey = "email:thread-1",
                Priority = TodoPriority.High,
            };
            Assert.Equal(TodoDraftResult.Added, store.AddOrUpdate(original, Now));

            var reply = new TodoDraft
            {
                Title = "回复：报价单已更新",
                Description = "这是回复内容",
                Source = "email",
                IsReply = true,
                SourceKey = "email:thread-1",
                SourceRef = "https://outlook.cloud.microsoft/mail/inbox/id/thread-1",
                Priority = TodoPriority.Normal,
            };

            Assert.Equal(TodoDraftResult.Updated, store.AddOrUpdate(reply, Now.AddHours(1)));

            var item = Assert.Single(store.All);
            Assert.Equal("处理 12-11 的报价单", item.Title);
            Assert.Equal("原始描述，不能被回复覆盖", item.Description);
            Assert.Equal(TodoPriority.High, item.Priority);
            Assert.Equal("https://outlook.cloud.microsoft/mail/inbox/id/thread-1", item.SourceRef);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Digest_renderer_lists_open_items_and_completed_items()
    {
        var store = new TodoStore(Path.Combine(Path.GetTempPath(), "yopet-todo-tests", Guid.NewGuid().ToString("N"), "todos.json"));
        store.AddOrUpdate(new TodoDraft
        {
            Title = "修复 BOM",
            Description = "第一行描述",
            Source = "manual",
            Priority = TodoPriority.High,
            DueAt = "2026-12-12",
        }, Now);

        var open = Assert.Single(store.All);
        store.SetStatus(open.Id, TodoStatus.Done, Now);

        var markdown = TodoDigestRenderer.Render(store.All, Now);

        Assert.Contains("待办日报 · 2026-12-13", markdown);
        Assert.Contains("近两天完成", markdown);
        Assert.Contains("[x] **高** 修复 BOM", markdown);
    }
}
