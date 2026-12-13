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

        var content = new StackPanel { Spacing = 6 };
        var body = new ScrollViewer
        {
            Content = new Border
            {
                Padding = new Thickness(0, 0, 8, 0),
                Child = content,
            },
            MaxHeight = 300,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };

        var card = new YopetDialogCard
        {
            Title = BuildTitle(config),
            Icon = YopetIcons.Resolve(
                config.Emoji,
                config.LayoutMode == ListDialogLayoutMode.CardGrid
                    ? LucideIconKind.LayoutGrid
                    : LucideIconKind.List),
            Compact = true,
            Width = config.Width,
            HeaderActions = BuildHeaderActions(config),
            Body = body,
        };

        var popup = PetWindow.ShowDialogOn(owner, card);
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
            if (config.ShowSkeleton && content.Children.Count == 0 && config.DataSource is not null)
                content.Children.Add(SkeletonPlaceholder.Rows(5, 34));

            if (config.DataSource is not null)
                items = await config.DataSource();

            content.Children.Clear();

            if (items.Count == 0)
            {
                content.Children.Add(new TKCode.Arc.EmptyState
                {
                    Title = "No items",
                    Description = "There is nothing to show yet.",
                });
                return;
            }

            var listView = config.LayoutMode == ListDialogLayoutMode.CardGrid
                ? BuildCardGrid(config, items, Close)
                : BuildRows(config, items, Close);
            content.Children.Add(listView);

            if (config.LayoutMode == ListDialogLayoutMode.CardGrid && listView is Panel panel)
            {
                Dispatcher.UIThread.Post(
                    () => MotionKit.StaggerReveal(panel.Children.OfType<Control>(), 8, 0, 14),
                    DispatcherPriority.Loaded);
            }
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

        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };

        foreach (var action in config.ToolbarActions)
            panel.Children.Add(BuildToolbarAction(action));
        return panel;
    }

    private static Control BuildToolbarAction(ListToolbarAction action)
    {
        var kind = YopetIcons.Resolve(action.Emoji, LucideIconKind.Zap);
        var label = YopetIcons.DisplayText(action.Label);

        if (action.Type == ListToolbarActionType.Dropdown && action.Children is { Count: > 0 })
        {
            var menu = new TKCode.Arc.DropdownMenu
            {
                Label = "",
                Icon = Lucide.Geometry(kind),
            };
            ToolTip.SetTip(menu, label);
            foreach (var child in action.Children)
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

        // 标题行按钮统一 24×24 方形 Ghost，文字进 tooltip（和其他页面的标题行一致）
        var icon = new LucideIcon { Kind = kind, Size = 13 };
        ArcTokens.Bind(icon, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        var button = new TKCode.Arc.Button
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = icon,
            Width = 24,
            Height = 24,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(12),
        };
        ToolTip.SetTip(button, label);
        button.Click += async (_, _) =>
            await PluginCallbacks.RunAsync(action.Callback, action.Label);
        return button;
    }

    /// <summary>
    /// 紧凑行：主标题 + 次要说明 + 右侧操作，宽度和额度看板一致（默认 320）。
    /// 300 多像素宽放表格只会挤成一团，所以不再画表头。
    /// </summary>
    private static Control BuildRows(
        ListDialogConfig config,
        List<Dictionary<string, string>> items,
        Action<Dictionary<string, string>?> close)
    {
        var rows = new StackPanel { Spacing = 6 };

        var textColumns = config.Columns.Where(c => c.Type != ListColumnType.Action).ToList();
        var actionColumns = config.Columns.Where(c => c.Type == ListColumnType.Action).ToList();

        foreach (var row in items)
        {
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center,
            };
            foreach (var column in actionColumns)
                foreach (var action in column.RowActions ?? [])
                    actions.Children.Add(BuildRowAction(action, row));

            var titleKey = string.IsNullOrEmpty(config.CardTextKey)
                ? textColumns.FirstOrDefault()?.Key
                : config.CardTextKey;
            var title = titleKey is null ? "" : row.GetValueOrDefault(titleKey, "");

            var subtitle = string.Join(" · ", textColumns
                .Where(column => column.Key != titleKey)
                .Select(column => row.GetValueOrDefault(column.Key, ""))
                .Where(value => !string.IsNullOrWhiteSpace(value)));

            var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };

            var titleBlock = new TextBlock
            {
                Text = title,
                FontWeight = FontWeight.Medium,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ArcTokens.Bind(titleBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
            ArcTokens.Bind(titleBlock, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeSM);
            text.Children.Add(titleBlock);
            if (!string.IsNullOrEmpty(title)) ToolTip.SetTip(titleBlock, title);

            if (!string.IsNullOrWhiteSpace(subtitle))
            {
                var sub = new TextBlock
                {
                    Text = subtitle,
                    TextWrapping = TextWrapping.NoWrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                ArcTokens.Bind(sub, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
                ArcTokens.Bind(sub, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeXS);
                text.Children.Add(sub);
            }

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            Grid.SetColumn(text, 0);
            Grid.SetColumn(actions, 1);
            grid.Children.Add(text);
            grid.Children.Add(actions);

            // 只有点文字区才「选中」，避免点操作按钮时顺手关掉弹窗
            text.PointerPressed += (_, _) => close(row);

            rows.Children.Add(new YopetSurface
            {
                Padding = new Thickness(10, 7),
                MinHeight = 46,
                Child = grid,
            });
        }

        return rows;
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
                Label = label,
                Icon = Lucide.Geometry(kind),
            };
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

    private static Control BuildCardGrid(
        ListDialogConfig config,
        List<Dictionary<string, string>> items,
        Action<Dictionary<string, string>?> close)
    {
        var grid = new Avalonia.Controls.Primitives.UniformGrid
        {
            Columns = 3,
            ColumnSpacing = 10,
            RowSpacing = 10,
        };
        var textKey = string.IsNullOrWhiteSpace(config.CardTextKey)
            ? config.Columns.FirstOrDefault()?.Key ?? "name"
            : config.CardTextKey;

        foreach (var row in items)
        {
            var card = new TKCode.Arc.Card
            {
                Title = row.GetValueOrDefault(textKey, ""),
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };

            var imagePath = config.CardImageProvider?.Invoke(row);
            if (!string.IsNullOrWhiteSpace(imagePath) && File.Exists(imagePath))
            {
                try
                {
                    card.Media = new Image
                    {
                        Source = new Bitmap(imagePath),
                        Height = 110,
                        Stretch = Stretch.Uniform,
                    };
                }
                catch { }
            }
            else
            {
                var fallbackIcon = YopetIcons.Create(
                    config.CardFallbackEmoji,
                    42,
                    LucideIconKind.Image);
                fallbackIcon.HorizontalAlignment = HorizontalAlignment.Center;
                card.Media = fallbackIcon;
            }

            card.PointerPressed += async (_, _) =>
            {
                if (config.OnCardClick is not null && !await config.OnCardClick(row))
                    return;
                close(row);
            };
            grid.Children.Add(card);
        }

        return grid;
    }
}
