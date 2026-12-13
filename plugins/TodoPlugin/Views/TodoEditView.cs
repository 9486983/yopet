using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TodoPlugin.Core;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using yopet.UI.Components;

namespace TodoPlugin.Views;

/// <summary>新增 / 编辑待办的表单页。保存和删除由插件主体处理，页面只负责收集输入。</summary>
public sealed class TodoEditView : UserControl
{
    private readonly TodoItem? _existing;
    private readonly Func<TodoItem, Task<bool>> _save;
    private readonly Func<TodoItem, Task<bool>>? _delete;
    private readonly Func<string, string> _t;

    private readonly TKCode.Arc.Input _title;
    private readonly TextBox _description;
    private readonly TKCode.Arc.Select _status;
    private readonly TKCode.Arc.Select _priority;
    private readonly TKCode.Arc.Input _due;
    private readonly TKCode.Arc.Input _tags;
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

        Width = 300;

        _title = new TKCode.Arc.Input
        {
            Label = _t("FieldTitle"),
            Placeholder = _t("EditTitlePlaceholder"),
            Text = existing?.Title ?? "",
        };
        AutomationProperties.SetName(_title, _t("FieldTitle"));

        _description = new TextBox
        {
            Text = existing?.Description ?? "",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 104,
            PlaceholderText = _t("EditDescriptionPlaceholder"),
            IsReadOnly = false,
            Focusable = true,
            IsEnabled = true,
            Padding = new Thickness(9, 7, 9, 7),
        };
        ArcTokens.Bind(_description, TextBox.ForegroundProperty, ArcDesignTokenKind.Foreground);
        ArcTokens.Bind(_description, TextBox.BackgroundProperty, ArcDesignTokenKind.SurfaceRaised);
        ArcTokens.Bind(_description, TextBox.BorderBrushProperty, ArcDesignTokenKind.Border);
        AutomationProperties.SetName(_description, _t("FieldDescription"));

        _status = new TKCode.Arc.Select
        {
            Label = _t("FieldStatus"),
            ItemsSource = new[]
            {
                new SelectOption(TodoStatus.Open, _t("StatusOpen")),
                new SelectOption(TodoStatus.Doing, _t("StatusDoing")),
                new SelectOption(TodoStatus.Done, _t("StatusDone")),
                new SelectOption(TodoStatus.Cancelled, _t("StatusCancelled")),
            },
            SelectedValue = TodoStatus.Normalize(existing?.Status),
        };

        _priority = new TKCode.Arc.Select
        {
            Label = _t("FieldPriority"),
            ItemsSource = new[]
            {
                new SelectOption(TodoPriority.High, _t("PriorityHigh")),
                new SelectOption(TodoPriority.Normal, _t("PriorityNormal")),
                new SelectOption(TodoPriority.Low, _t("PriorityLow")),
            },
            SelectedValue = TodoPriority.Normalize(existing?.Priority),
        };

        _due = new TKCode.Arc.Input
        {
            Label = _t("FieldDue"),
            Placeholder = "yyyy-MM-dd",
            Text = existing?.DueAt ?? "",
        };
        AutomationProperties.SetName(_due, _t("FieldDue"));

        _tags = new TKCode.Arc.Input
        {
            Label = _t("FieldTags"),
            Placeholder = _t("EditTagsPlaceholder"),
            Text = existing is null ? "" : string.Join(", ", existing.Tags),
        };
        AutomationProperties.SetName(_tags, _t("FieldTags"));

        _error = new TextBlock
        {
            IsVisible = false,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
        };
        ArcTokens.Bind(_error, TextBlock.ForegroundProperty, ArcDesignTokenKind.Danger);

        var form = new StackPanel { Spacing = 10 };
        form.Children.Add(_title);
        form.Children.Add(Field(_t("FieldDescription"), _description));

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*") };
        Grid.SetColumn(_status, 0);
        Grid.SetColumn(_priority, 2);
        row.Children.Add(_status);
        row.Children.Add(_priority);
        form.Children.Add(row);

        form.Children.Add(_due);
        form.Children.Add(_tags);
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
                Height = yopet.UI.Theme.YopetLayout.DialogBodyHeight,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            },
            Actions = actions,
        };

        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(
            () =>
            {
                if (TopLevel.GetTopLevel(this) is Window window)
                {
                    window.Activate();
                    _title.Focus();
                }
            },
            DispatcherPriority.Loaded);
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
        item.Status = TodoStatus.Normalize(_status.SelectedValue?.ToString());
        item.Priority = TodoPriority.Normalize(_priority.SelectedValue?.ToString());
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
}
