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
        Assert.False(attribute.Permissions.HasFlag(PluginPermissions.Network),
            "待办插件通过宿主 AI 能力联网，自身不应申请网络权限");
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
    public void Source_registry_finds_email_source()
    {
        var sources = TodoSourceRegistry.Discover();

        Assert.Contains(sources, source => source.Id == "email");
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
        Assert.True(view.GetLogicalDescendants().OfType<TextBox>().Count() >= 4);
        Assert.Equal(2, view.GetLogicalDescendants().OfType<ComboBox>().Count());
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
    public void Eml_reader_decodes_encoded_subject_and_base64_body()
    {
        var subject = Convert.ToBase64String(Encoding.UTF8.GetBytes("测试主题"));
        var body = Convert.ToBase64String(Encoding.UTF8.GetBytes("请修复 BOM 数量问题。\r\nhttps://outlook.cloud.microsoft/mail/inbox/id/xyz"));

        var raw = string.Join("\r\n",
            $"Subject: =?UTF-8?B?{subject}?=",
            "From: Meredith <meredith@example.com>",
            "Date: Wed, 10 Dec 2026 02:27:00 +0800",
            "Message-ID: <abc@example.com>",
            "Content-Type: text/plain; charset=utf-8",
            "Content-Transfer-Encoding: base64",
            "",
            body);

        var mail = EmlReader.Read(Encoding.UTF8.GetBytes(raw), "sample.eml");

        Assert.Equal("测试主题", mail.Subject);
        Assert.Contains("Meredith", mail.From);
        Assert.Contains("BOM", mail.Body);
        Assert.Equal("https://outlook.cloud.microsoft/mail/inbox/id/xyz", mail.Url);
        Assert.Equal(2026, mail.Date?.Year);
    }

    [Fact]
    public void Text_reader_understands_mail_to_markdown_output()
    {
        var directory = Path.Combine(Path.GetTempPath(), "yopet-todo-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var path = Path.Combine(directory, "mail.md");
            File.WriteAllText(path, string.Join("\n",
                "# BOM issue",
                "",
                "- **From**: Meredith <meredith@example.com>",
                "- **Date**: 2026-12-10 02:27:00 +08:00",
                "",
                "请修复 BOM 数量计算问题。"));

            var mail = TextMailReader.Read(path, Now);

            Assert.NotNull(mail);
            Assert.Equal("BOM issue", mail!.Subject);
            Assert.Contains("Meredith", mail.From);
            Assert.Contains("BOM", mail.Body);
            Assert.Equal(10, mail.Date?.Day);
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
