using Avalonia;
using Avalonia.Controls;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace yopet.Views;

/// <summary>
/// 列表的卡片单元（XAML 版）：封面/兜底图标 + 标题，由 DataTemplate 绑定。
/// 左键点击交给 <see cref="OnOpen"/>（`OnCardClick` 返回 false 时不关闭弹窗，这个判断在调用方）；
/// 右键不触发 OnOpen，只打开 <see cref="Menu"/> 指定的右键菜单。
/// </summary>
public partial class ListCardView : UserControl
{
    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<ListCardView, string?>(nameof(Title));

    public static readonly StyledProperty<Control?> MediaProperty =
        AvaloniaProperty.Register<ListCardView, Control?>(nameof(Media));

    public static readonly StyledProperty<Action?> OnOpenProperty =
        AvaloniaProperty.Register<ListCardView, Action?>(nameof(OnOpen));

    public static readonly StyledProperty<MenuSurface?> MenuProperty =
        AvaloniaProperty.Register<ListCardView, MenuSurface?>(nameof(Menu));

    public ListCardView()
    {
        InitializeComponent();

        ArcTokens.Bind(TitleText, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);

        // 整张卡片都可点（和原来一致：点图片区/标题都算），但只有左键才触发「打开」
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            OnOpen?.Invoke();
        };
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>封面（<c>Image</c>）或兜底图标（<c>LucideIcon</c>）。</summary>
    public Control? Media
    {
        get => GetValue(MediaProperty);
        set => SetValue(MediaProperty, value);
    }

    public Action? OnOpen
    {
        get => GetValue(OnOpenProperty);
        set => SetValue(OnOpenProperty, value);
    }

    /// <summary>右键菜单（Arc 菜单表面），null 表示右键不弹菜单。</summary>
    public MenuSurface? Menu
    {
        get => GetValue(MenuProperty);
        set => SetValue(MenuProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == TitleProperty)
            TitleText.Text = change.GetNewValue<string?>() ?? "";
        else if (change.Property == MediaProperty)
            MediaHost.Content = change.GetNewValue<Control?>();
        else if (change.Property == MenuProperty)
            TKCode.Arc.ContextMenu.SetMenu(this, change.GetNewValue<MenuSurface?>());
    }
}
