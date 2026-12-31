using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using yopet.Sdk;
using yopet.UI;
using Avalonia.VisualTree;
using yopet.UI.Animation;
using yopet.UI.Components;

namespace yopet.Views;

/// <summary>Pet 气泡列表，使用 Arc 的卡片、按钮、下拉菜单和空状态。</summary>
public static class ListDialog
{
    public static async Task<Dictionary<string, string>?> ShowAsync(Window owner, ListDialogConfig config)
    {
        var items = config.Items ?? [];
        if (config.DataSource is not null)
            items = await config.DataSource();

        var isCardGrid = config.LayoutMode == ListDialogLayoutMode.CardGrid;

        var viewModel = new ListDialogViewModel
        {
            Title = BuildTitle(config),
            Icon = YopetIcons.Resolve(
                config.Emoji,
                isCardGrid ? LucideIconKind.LayoutGrid : LucideIconKind.List),
            Width = config.Width,
            IsCardGrid = isCardGrid,
            EmptyTitle = string.IsNullOrWhiteSpace(config.EmptyTitle) ? "No items" : config.EmptyTitle,
            EmptyDescription = string.IsNullOrWhiteSpace(config.EmptyDescription)
                ? "There is nothing to show yet."
                : config.EmptyDescription,
            HeaderActions = BuildHeaderActions(config),
        };

        var view = new ListDialogView(viewModel);
        var popup = PetWindow.ShowDialogOn(owner, view);
        var result = new TaskCompletionSource<Dictionary<string, string>?>();
        popup.Closed += (_, _) => result.TrySetResult(null);

        void Close(Dictionary<string, string>? value)
        {
            result.TrySetResult(value);
            popup.Close();
        }

        async Task RebuildAsync()
        {
            // 首次加载：先铺骨架，占位高度和真实行一致，数据回来时窗口不跳
            if (config.ShowSkeleton && viewModel.Rows.Count == 0 && viewModel.Cards.Count == 0
                && config.DataSource is not null && view.Skeleton.Children.Count == 0)
            {
                viewModel.ShowSkeleton = true;
                view.Skeleton.Children.Add(SkeletonPlaceholder.Rows(5, 34));
            }

            if (config.DataSource is not null)
                items = await config.DataSource();

            viewModel.ShowSkeleton = false;
            viewModel.Clear();

            if (items.Count == 0)
            {
                viewModel.NotifyEmpty();   // 空状态由 XAML 的 EmptyState 层负责显示
                return;
            }

            if (isCardGrid)
            {
                foreach (var card in BuildCards(config, items, Close))
                    viewModel.Cards.Add(card);

                Dispatcher.UIThread.Post(
                    () => MotionKit.StaggerReveal(
                        view.GetVisualDescendants().OfType<ListCardView>().Cast<Control>(), 8, 0, 14),
                    DispatcherPriority.Loaded);
            }
            else
            {
                foreach (var row in BuildRows(config, items, Close))
                    viewModel.Rows.Add(row);
            }

            // 集合变了要重新算一次「是否为空」，否则空状态会一直盖在列表上
            viewModel.NotifyEmpty();
        }

        config.DataChanged += OnDataChanged;
        popup.Closed += (_, _) => config.DataChanged -= OnDataChanged;

        async void OnDataChanged(object? _, EventArgs __) => await RebuildAsync();

        await RebuildAsync();
        return await result.Task;
    }

    private static string BuildTitle(ListDialogConfig config) =>
        YopetIcons.DisplayText(config.Title);

    private static Control? BuildHeaderActions(ListDialogConfig config)
    {
        if (config.ToolbarActions.Count == 0) return null;

        var panel = new HorizontalActions();
        foreach (var action in config.ToolbarActions)
            panel.Add(BuildToolbarAction(action));
        return panel;
    }

    private static Control BuildToolbarAction(ListToolbarAction action)
    {
        var kind = YopetIcons.Resolve(action.Emoji, LucideIconKind.Zap);
        var label = YopetIcons.DisplayText(action.Label);

        if (action.Type == ListToolbarActionType.Dropdown && action.Children is { Count: > 0 })
            return BuildToolbarDropdown(action, kind, label);

        var button = CreateHeaderIconButton(kind, label);

        if (action.Type == ListToolbarActionType.InlineInput && action.InlineInput is { Submit: not null } input)
            AttachInlinePrompt(button, input);
        else
            button.Click += async (_, _) =>
                await PluginCallbacks.RunAsync(action.Callback, action.Label);
        return button;
    }

    /// <summary>
    /// 给工具栏按钮挂一个悬浮输入栏（Arc Popover，画在窗口悬浮层上，不占弹窗任何布局）：
    /// 点按钮展开，回车 / 确定提交，取消 / Esc / 点外面收起。
    /// </summary>
    private static void AttachInlinePrompt(TKCode.Arc.Button button, ListInlineInput input)
    {
        var prompt = new ListPromptView(input);
        var popover = new TKCode.Arc.Popover
        {
            Placement = TKCode.Arc.PopoverPlacement.Bottom,
            Alignment = TKCode.Arc.PopoverAlignment.End,
            Content = prompt,
        };
        prompt.Finished += popover.Close;
        popover.Opened += (_, _) => prompt.Reset();
        TKCode.Arc.Popover.SetAttach(button, popover);
    }

    private static Control BuildToolbarDropdown(ListToolbarAction action, LucideIconKind kind, string label)
    {
        var menu = new TKCode.Arc.DropdownMenu
        {
            Label = "",
            Icon = Lucide.Geometry(kind),
        };
        ToolTip.SetTip(menu, label);
        foreach (var child in action.Children ?? [])
        {
            var entry = new TKCode.Arc.MenuEntry
            {
                Header = YopetIcons.DisplayText(child.Label),
                Icon = YopetIcons.Create(
                    YopetIcons.Resolve(child.Emoji, LucideIconKind.Zap),
                    16),
            };
            entry.Click += async (_, _) =>
                await PluginCallbacks.RunAsync(child.Callback, child.Label);
            menu.Items.Add(entry);
        }
        return menu;
    }

    /// <summary>标题行图标按钮：统一 24×24 方形 Ghost，文字进 tooltip（和其他页面的标题行一致）。</summary>
    private static TKCode.Arc.Button CreateHeaderIconButton(LucideIconKind kind, string label)
    {
        var icon = new LucideIcon { Kind = kind, Size = 13 };
        ArcTokens.Bind(icon, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        var button = new TKCode.Arc.Button
        {
            Variant = ButtonVariant.Ghost,
            Content = icon,
            Width = 24,
            Height = 24,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(12),
        };
        ToolTip.SetTip(button, label);
        return button;
    }

    /// <summary>
    /// 紧凑行：主标题 + 次要说明 + 右侧操作，宽度和额度看板一致（默认 320）。
    /// 300 多像素宽放表格只会挤成一团，所以不再画表头。
    /// </summary>
    private static IEnumerable<ListRowViewModel> BuildRows(
        ListDialogConfig config,
        List<Dictionary<string, string>> items,
        Action<Dictionary<string, string>?> close)
    {
        var textColumns = config.Columns.Where(c => c.Type != ListColumnType.Action).ToList();
        var actionColumns = config.Columns.Where(c => c.Type == ListColumnType.Action).ToList();

        foreach (var row in items)
        {
            var titleKey = string.IsNullOrEmpty(config.CardTextKey)
                ? textColumns.FirstOrDefault()?.Key
                : config.CardTextKey;
            var title = titleKey is null ? "" : row.GetValueOrDefault(titleKey, "");

            var subtitle = string.Join(" · ", textColumns
                .Where(column => column.Key != titleKey)
                .Select(column => row.GetValueOrDefault(column.Key, ""))
                .Where(value => !string.IsNullOrWhiteSpace(value)));

            Control? actions = null;
            var actionButtons = actionColumns
                .SelectMany(column => column.RowActions ?? [])
                .Select(action => BuildRowAction(action, row))
                .ToList();

            if (actionButtons.Count > 0)
            {
                var panel = new HorizontalActions { Spacing = 2 };
                foreach (var button in actionButtons) panel.Add(button);
                actions = panel;
            }

            yield return new ListRowViewModel(title, subtitle, () => close(row))
            {
                Actions = actions,
            };
        }
    }

    private static Control BuildRowAction(ListRowAction action, Dictionary<string, string> row)
    {
        var emoji = ResolveRowToken(action.Emoji, row);
        var label = YopetIcons.DisplayText(ResolveRowToken(action.Label, row));
        var kind = YopetIcons.Resolve(emoji, LucideIconKind.Zap);

        if (action.Type == ListRowActionType.Dropdown && action.Children is { Count: > 0 })
        {
            var menu = new TKCode.Arc.DropdownMenu
            {
                Label = action.Compact ? "" : label,
                Icon = Lucide.Geometry(kind),
            };
            if (action.Compact) ToolTip.SetTip(menu, label);
            foreach (var child in action.Children)
            {
                var childEmoji = ResolveRowToken(child.Emoji, row);
                var childLabel = YopetIcons.DisplayText(ResolveRowToken(child.Label, row));
                var entry = new TKCode.Arc.MenuEntry
                {
                    Header = childLabel,
                    Icon = YopetIcons.Create(
                        YopetIcons.Resolve(childEmoji, LucideIconKind.Zap),
                        16),
                };
                entry.Click += async (_, _) =>
                    await PluginCallbacks.RunAsync(
                        child.Callback is null ? null : () => child.Callback(row), child.Label);
                menu.Items.Add(entry);
            }
            return menu;
        }

        if (action.Compact)
        {
            var iconButton = new TKCode.Arc.Button
            {
                Variant = ButtonVariant.Ghost,
                Content = YopetIcons.Create(kind, 14),
                Width = 28,
                Height = 28,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(14),
            };
            ToolTip.SetTip(iconButton, string.IsNullOrWhiteSpace(action.Tooltip) ? label : action.Tooltip);
            iconButton.Click += async (_, _) =>
                await PluginCallbacks.RunAsync(
                    action.Callback is null ? null : () => action.Callback(row), action.Label);
            return iconButton;
        }

        var button = YopetActions.Secondary(label, icon: kind);
        if (!string.IsNullOrWhiteSpace(action.Tooltip))
            ToolTip.SetTip(button, action.Tooltip);
        button.Click += async (_, _) =>
            await PluginCallbacks.RunAsync(
                action.Callback is null ? null : () => action.Callback(row), action.Label);
        return button;
    }

    private static string ResolveRowToken(string? text, Dictionary<string, string> row)
    {
        if (string.IsNullOrEmpty(text) || text[0] != '@') return text ?? "";
        var key = text[1..];
        return row.GetValueOrDefault(key, text);
    }

    private static IEnumerable<ListCardViewModel> BuildCards(
        ListDialogConfig config,
        List<Dictionary<string, string>> items,
        Action<Dictionary<string, string>?> close)
    {
        var textKey = string.IsNullOrWhiteSpace(config.CardTextKey)
            ? config.Columns.FirstOrDefault()?.Key ?? "name"
            : config.CardTextKey;

        foreach (var row in items)
        {
            Control? media = null;
            var imagePath = config.CardImageProvider?.Invoke(row);
            if (!string.IsNullOrWhiteSpace(imagePath) && File.Exists(imagePath))
            {
                try
                {
                    media = new Image
                    {
                        Source = new Bitmap(imagePath),
                        Height = 56,
                        Stretch = Stretch.Uniform,
                    };
                }
                catch { }
            }

            if (media is null)
            {
                var fallbackIcon = YopetIcons.Create(
                    config.CardFallbackEmoji,
                    42,
                    LucideIconKind.Image);
                fallbackIcon.HorizontalAlignment = HorizontalAlignment.Center;
                media = fallbackIcon;
            }

            yield return new ListCardViewModel(row.GetValueOrDefault(textKey, ""), () =>
            {
                _ = OpenCardAsync(config, row, close);
            })
            {
                Media = media,
                Menu = BuildCardMenu(config, row),
            };
        }
    }

    /// <summary>按配置为卡片构造右键菜单；没有菜单项时返回 null（不挂右键菜单）。</summary>
    private static TKCode.Arc.MenuSurface? BuildCardMenu(ListDialogConfig config, Dictionary<string, string> row)
    {
        var actions = config.CardMenuProvider?.Invoke(row);
        if (actions is null) return null;

        var surface = new TKCode.Arc.MenuSurface { Variant = TKCode.Arc.MenuSurfaceVariant.Context };
        foreach (var action in actions)
        {
            var entry = new TKCode.Arc.MenuEntry
            {
                Header = YopetIcons.DisplayText(action.Label),
                Icon = YopetIcons.Create(action.Emoji, 16),
                IsDestructive = action.Danger,
            };
            entry.Click += async (_, _) =>
                await PluginCallbacks.RunAsync(
                    action.Callback is null ? null : () => action.Callback(row), action.Label);
            surface.Items.Add(entry);
        }
        return surface.Items.Count > 0 ? surface : null;
    }

    private static async Task OpenCardAsync(
        ListDialogConfig config,
        Dictionary<string, string> row,
        Action<Dictionary<string, string>?> close)
    {
        if (config.OnCardClick is not null && !await config.OnCardClick(row))
            return;
        close(row);
    }
}
