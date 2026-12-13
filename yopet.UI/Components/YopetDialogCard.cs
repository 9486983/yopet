using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Layout;
using Avalonia.Media;
using yopet.Sdk;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;

namespace yopet.UI.Components;

/// <summary>Arc 对话框表面：标题、说明、内容和右侧操作区。</summary>
public class YopetDialogCard : YopetSurface
{
    private readonly TextBlock _title;
    private readonly LucideIcon _titleIcon;
    private readonly TextBlock _description;
    private readonly ContentControl _body;
    private readonly ContentControl _actions;
    private readonly ContentControl _headerActions;
    private readonly ContentControl _leadingActions;
    private bool _compact;

    public YopetDialogCard()
    {
        _title = new TextBlock
        {
            FontWeight = FontWeight.SemiBold,
            // 标题永远单行：放不下就省略，不允许换行把标题行撑高
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(_title, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
        ArcTokens.Bind(_title, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeLG);
        _title.VerticalAlignment = VerticalAlignment.Center;

        _titleIcon = new LucideIcon
        {
            Size = 18,
            IsVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(_titleIcon, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.Foreground);

        _description = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
            Margin = new Thickness(0, 6, 0, 0),
        };
        ArcTokens.Bind(_description, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
        ArcTokens.Bind(_description, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeSM);

        _headerActions = new ContentControl
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Height = 24,
            IsVisible = false,
        };

        _leadingActions = new ContentControl
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Height = 24,
            IsVisible = false,
            Margin = new Thickness(0, 0, 8, 0),
        };

        _body = new ContentControl { Margin = new Thickness(0, 16, 0, 0) };
        _actions = new ContentControl
        {
            Height = 56,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Right,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0),
            IsVisible = false,
        };

        // 行高说明：标题行 24 高（图标按钮尺寸），关闭按钮 32 高，两者同心对齐由 SyncChrome 负责
        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto") };
        var titleIcon = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _titleIcon },
        };
        Grid.SetColumn(_leadingActions, 0);
        Grid.SetColumn(titleIcon, 1);
        Grid.SetColumn(_title, 2);

        Grid.SetColumn(_headerActions, 3);

        // 顶部不再放透明拖拽条（会吃掉按钮上半部分的点击），改由标题行拖动窗口
        titleRow.PointerPressed += (_, e) =>
        {
            // 点在标题行右侧按钮（含按钮内部图标/Presenter）上时不拖动窗口
            for (var v = e.Source as Visual; v is not null && v != titleRow; v = v.GetVisualParent())
                if (v is TKCode.Arc.Button) return;
            if (!e.GetCurrentPoint(titleRow).Properties.IsLeftButtonPressed) return;
            if (TopLevel.GetTopLevel(this) is Window window)
            {
                window.BeginMoveDrag(e);
                e.Handled = true;
            }
        };
        titleRow.Children.Add(_leadingActions);
        titleRow.Children.Add(titleIcon);
        titleRow.Children.Add(_title);
        titleRow.Children.Add(_headerActions);

        // 用 Grid 而不是 StackPanel：内容页给了固定高度时（例如电子书阅读器），
        // Body 要吃掉剩余空间；高度自适应时 * 行会退回 Auto，行为和原来的 StackPanel 一致。
        var layout = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"),
        };
        Grid.SetRow(titleRow, 0);
        Grid.SetRow(_description, 1);
        Grid.SetRow(_body, 2);
        Grid.SetRow(_actions, 3);
        layout.Children.Add(titleRow);
        layout.Children.Add(_description);
        layout.Children.Add(_body);
        layout.Children.Add(_actions);

        Child = layout;

        SyncChrome();

        // 卡片挂到窗口后再同步一次（构造时还没有可视树）
        AttachedToVisualTree += (_, _) => SyncChrome();
    }

    /// <summary>
    /// 把宿主关闭按钮和标题行右侧操作区对齐：关闭按钮与图标同高同心，
    /// 操作区右侧让出关闭按钮的位置。内边距变化时自动重算。
    /// </summary>
    private void SyncChrome()
    {
        var pad = Padding;
        // 标题行按钮 24px、中心 = pad.Top + 12；关闭按钮 32px 高 → 顶部 = 中心 - 16
        var closeTop = Math.Max(0, pad.Top - 3);
        // 统一规则：关闭按钮 32×32、距窗口右 6px；标题行按钮与它保持同样的 6px 间隙
        const double closeSize = 32;
        const double closeGap = 6;
        // -1 抵消 Arc 按钮 24px 里的描边取整，实测右侧间隙才正好 6px
        var reservedRight = closeSize + closeGap * 2 - 1;
        DialogChrome.SetCloseTop(this, closeTop);
        // 宿主读的是它塞进窗口的那个根控件（插件页面），父链上每个控件都设一遍最稳
        Control? node = this;
        var guard = 0;
        while (node is not null && guard++ < 16)
        {
            DialogChrome.SetCloseTop(node, closeTop);
            if (node.Parent is Window) break;
            node = node.Parent as Control;
        }
        _headerActions.Margin = new Thickness(0, 0, Math.Max(0, reservedRight - pad.Right), 0);
    }

    // ── 可绑定属性 ──
    //
    // 这些属性必须是 StyledProperty：XAML 里的 `Title="..."`、`{Binding ...}` 只认 StyledProperty，
    // 普通 CLR 属性在 XAML 里赋值会被静默忽略。改成 StyledProperty 之后，
    // 代码侧的 object initializer 写法保持不变（CLR 包装仍在）。

    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<YopetDialogCard, string?>(nameof(Title));

    public static readonly StyledProperty<LucideIconKind?> IconProperty =
        AvaloniaProperty.Register<YopetDialogCard, LucideIconKind?>(nameof(Icon));

    public static readonly StyledProperty<bool> CompactProperty =
        AvaloniaProperty.Register<YopetDialogCard, bool>(nameof(Compact));

    public static readonly StyledProperty<string?> DescriptionProperty =
        AvaloniaProperty.Register<YopetDialogCard, string?>(nameof(Description));

    public static readonly StyledProperty<Control?> BodyProperty =
        AvaloniaProperty.Register<YopetDialogCard, Control?>(nameof(Body));

    public static readonly StyledProperty<Control?> ActionsProperty =
        AvaloniaProperty.Register<YopetDialogCard, Control?>(nameof(Actions));

    public static readonly StyledProperty<Control?> LeadingActionsProperty =
        AvaloniaProperty.Register<YopetDialogCard, Control?>(nameof(LeadingActions));

    public static readonly StyledProperty<Control?> HeaderActionsProperty =
        AvaloniaProperty.Register<YopetDialogCard, Control?>(nameof(HeaderActions));

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public LucideIconKind? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public bool Compact
    {
        get => GetValue(CompactProperty);
        set => SetValue(CompactProperty, value);
    }

    public string? Description
    {
        get => GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public Control? Body
    {
        get => GetValue(BodyProperty);
        set => SetValue(BodyProperty, value);
    }

    /// <summary>标题左侧的操作区（返回按钮等），和标题同一行、同一高度。</summary>
    public Control? LeadingActions
    {
        get => GetValue(LeadingActionsProperty);
        set => SetValue(LeadingActionsProperty, value);
    }

    /// <summary>标题行右侧的紧凑操作区（图标按钮），不占底部空间。</summary>
    public Control? HeaderActions
    {
        get => GetValue(HeaderActionsProperty);
        set => SetValue(HeaderActionsProperty, value);
    }

    public Control? Actions
    {
        get => GetValue(ActionsProperty);
        set => SetValue(ActionsProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        // _title 等子控件在构造函数里创建，属性只会在这之后被设置
        if (change.Property == TitleProperty)
        {
            _title.Text = YopetIcons.DisplayText(change.GetNewValue<string?>());
        }
        else if (change.Property == IconProperty)
        {
            var kind = change.GetNewValue<LucideIconKind?>();
            _titleIcon.IsVisible = kind.HasValue;
            // 只有真显示图标时才给标题让出间距，避免无图标的弹窗标题莫名缩进
            _title.Margin = kind.HasValue ? new Thickness(8, 0, 0, 0) : default;
            if (kind is { } value)
                _titleIcon.Kind = value;
        }
        else if (change.Property == CompactProperty)
        {
            ApplyCompact(change.GetNewValue<bool>());
        }
        else if (change.Property == DescriptionProperty)
        {
            var text = change.GetNewValue<string?>();
            _description.Text = text;
            _description.IsVisible = !string.IsNullOrWhiteSpace(text);
        }
        else if (change.Property == BodyProperty)
        {
            _body.Content = change.GetNewValue<Control?>();
        }
        else if (change.Property == ActionsProperty)
        {
            var actions = change.GetNewValue<Control?>();
            _actions.Content = actions;
            _actions.IsVisible = actions is not null;
        }
        else if (change.Property == LeadingActionsProperty)
        {
            var leading = change.GetNewValue<Control?>();
            _leadingActions.Content = leading;
            _leadingActions.IsVisible = leading is not null;
        }
        else if (change.Property == HeaderActionsProperty)
        {
            var header = change.GetNewValue<Control?>();
            _headerActions.Content = header;
            _headerActions.IsVisible = header is not null;
        }
    }

    private void ApplyCompact(bool compact)
    {
        _compact = compact;
        Padding = new Thickness(compact ? 16 : 20);
        _description.Margin = new Thickness(0, compact ? 4 : 6, 0, 0);
        _description.LineHeight = compact ? 18 : double.NaN;
        _body.Margin = new Thickness(0, compact ? 12 : 16, 0, 0);
        _actions.Height = compact ? 44 : 56;
        _actions.Margin = new Thickness(0, compact ? 4 : 8, 0, 0);
        SyncChrome();
    }
}
