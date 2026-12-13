using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TodoPlugin.Core;
using yopet.UI.Components;

namespace TodoPlugin.Views;

/// <summary>新增 / 编辑待办的表单页。保存和删除由插件主体处理，页面只负责收集输入。</summary>
public sealed class TodoEditView : UserControl
{
    private readonly TodoItem? _existing;
    private readonly Func<TodoItem, Task<bool>> _save;
    private readonly Func<TodoItem, Task<bool>>? _delete;
    private readonly Func<string, string> _t;

    private readonly TextBox _title;
    private readonly TextBox _description;
    private readonly ComboBox _status;
    private readonly ComboBox _priority;
    private readonly TextBox _due;
    private readonly TextBox _tags;
    private readonly TextBlock _error;

    public TodoEditView(
        TodoItem? existing,
        Func<TodoItem, Task<bool>> save,
        Func<TodoItem, Task<bool>>? delete,
        Func<string, string> localize)
    {
        _existing = existing;
        _save = save ?? throw new ArgumentNullException(nameof(save));
        _delete = delete;
        _t = localize ?? throw new ArgumentNullException(nameof(localize));

        Width = 320;

        _title = new TextBox
        {
            Text = existing?.Title ?? "",
            PlaceholderText = _t("EditTitlePlaceholder"),
        };
        AutomationProperties.SetName(_title, _t("FieldTitle"));

        _description = new TextBox
        {
            Text = existing?.Description ?? "",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 104,
            PlaceholderText = _t("EditDescriptionPlaceholder"),
        };
        AutomationProperties.SetName(_description, _t("FieldDescription"));

        _status = new ComboBox
        {
            ItemsSource = new[] { _t("StatusOpen"), _t("StatusDoing"), _t("StatusDone"), _t("StatusCancelled") },
            SelectedIndex = StatusIndex(existing?.Status),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        _priority = new ComboBox
        {
            ItemsSource = new[] { _t("PriorityHigh"), _t("PriorityNormal"), _t("PriorityLow") },
            SelectedIndex = PriorityIndex(existing?.Priority),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        _due = new TextBox
        {
            Text = existing?.DueAt ?? "",
            PlaceholderText = "yyyy-MM-dd",
        };
        AutomationProperties.SetName(_due, _t("FieldDue"));

        _tags = new TextBox
        {
            Text = existing is null ? "" : string.Join(", ", existing.Tags),
            PlaceholderText = _t("EditTagsPlaceholder"),
        };
        AutomationProperties.SetName(_tags, _t("FieldTags"));

        _error = new TextBlock
        {
            IsVisible = false,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.IndianRed,
            FontSize = 11,
        };

        var form = new StackPanel { Spacing = 8 };
        form.Children.Add(Field(_t("FieldTitle"), _title));
        form.Children.Add(Field(_t("FieldDescription"), _description));

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*") };
        var statusField = Field(_t("FieldStatus"), _status);
        var priorityField = Field(_t("FieldPriority"), _priority);
        Grid.SetColumn(statusField, 0);
        Grid.SetColumn(priorityField, 2);
        row.Children.Add(statusField);
        row.Children.Add(priorityField);
        form.Children.Add(row);

        form.Children.Add(Field(_t("FieldDue"), _due));
        form.Children.Add(Field(_t("FieldTags"), _tags));
        form.Children.Add(_error);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        var cancel = YopetActions.Ghost(_t("Cancel"));
        cancel.Click += (_, _) => CloseSelf();
        actions.Children.Add(cancel);

        if (existing is not null && _delete is not null)
        {
            var remove = YopetActions.Danger(_t("Delete"));
            remove.Click += async (_, _) =>
            {
                if (await _delete(existing)) CloseSelf();
            };
            actions.Children.Add(remove);
        }

        var saveButton = YopetActions.Primary(_t("Save"));
        saveButton.Click += async (_, _) => await SaveAsync();
        actions.Children.Add(saveButton);

        Content = new YopetDialogCard
        {
            Title = existing is null ? _t("NewTodoTitle") : _t("EditTodoTitle"),
            Compact = true,
            Body = new ScrollViewer
            {
                Content = form,
                MaxHeight = 380,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            },
            Actions = actions,
        };
    }

    private static Control Field(string label, Control input)
    {
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11,
            Opacity = 0.7,
        });
        panel.Children.Add(input);
        return panel;
    }

    private async Task SaveAsync()
    {
        var title = (_title.Text ?? "").Trim();
        if (title.Length == 0)
        {
            ShowError(_t("TitleRequired"));
            return;
        }

        var item = _existing?.Clone() ?? new TodoItem();
        item.Title = title;
        item.Description = (_description.Text ?? "").Trim();
        item.Status = MapStatus(_status.SelectedIndex);
        item.Priority = MapPriority(_priority.SelectedIndex);
        item.DueAt = TodoDraft.NormalizeDueAt(_due.Text);
        item.Tags = (_tags.Text ?? "")
            .Split(new[] { ',', '，', ';', '；', '、' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(6)
            .ToList();

        try
        {
            if (await _save(item)) CloseSelf();
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private void ShowError(string message)
    {
        _error.Text = message;
        _error.IsVisible = true;
    }

    private void CloseSelf()
    {
        if (TopLevel.GetTopLevel(this) is Window window) window.Close();
    }

    private int StatusIndex(string? status) => TodoStatus.Normalize(status) switch
    {
        TodoStatus.Doing => 1,
        TodoStatus.Done => 2,
        TodoStatus.Cancelled => 3,
        _ => 0,
    };

    private string MapStatus(int index) => index switch
    {
        1 => TodoStatus.Doing,
        2 => TodoStatus.Done,
        3 => TodoStatus.Cancelled,
        _ => TodoStatus.Open,
    };

    private int PriorityIndex(string? priority) => TodoPriority.Normalize(priority) switch
    {
        TodoPriority.High => 0,
        TodoPriority.Low => 2,
        _ => 1,
    };

    private string MapPriority(int index) => index switch
    {
        0 => TodoPriority.High,
        2 => TodoPriority.Low,
        _ => TodoPriority.Normal,
    };
}
