using Avalonia;
using Avalonia.Controls;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace yopet.Views;

/// <summary>
/// 列表行（XAML 版）：排版在 <c>ListRowView.axaml</c>，值由列表弹窗的模板绑定注入。
///
/// 属性都是 <see cref="StyledProperty"/>，否则 DataTemplate 里的 <c>{Binding}</c> 不生效。
/// 点击语义保持不变：**只有文字区**触发选中，点右侧操作按钮不会顺手关掉弹窗。
/// </summary>
public partial class ListRowView : UserControl
{
    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<ListRowView, string?>(nameof(Title));

    public static readonly StyledProperty<string?> SubtitleProperty =
        AvaloniaProperty.Register<ListRowView, string?>(nameof(Subtitle));

    public static readonly StyledProperty<Control?> ActionsProperty =
        AvaloniaProperty.Register<ListRowView, Control?>(nameof(Actions));

    /// <summary>点行时执行的回调（由 ViewModel 提供）。</summary>
    public static readonly StyledProperty<Action?> OnSelectProperty =
        AvaloniaProperty.Register<ListRowView, Action?>(nameof(OnSelect));

    public ListRowView()
    {
        InitializeComponent();

        ArcTokens.Bind(TitleBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
        ArcTokens.Bind(TitleBlock, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeXS);
        ArcTokens.Bind(SubtitleBlock, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
        ArcTokens.Bind(SubtitleBlock, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeXS);

        TextArea.PointerPressed += (_, _) => OnSelect?.Invoke();
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Subtitle
    {
        get => GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public Control? Actions
    {
        get => GetValue(ActionsProperty);
        set => SetValue(ActionsProperty, value);
    }

    public Action? OnSelect
    {
        get => GetValue(OnSelectProperty);
        set => SetValue(OnSelectProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == TitleProperty)
        {
            var title = change.GetNewValue<string?>() ?? "";
            TitleBlock.Text = title;
            ToolTip.SetTip(TitleBlock, string.IsNullOrEmpty(title) ? null : title);
        }
        else if (change.Property == SubtitleProperty)
        {
            var subtitle = change.GetNewValue<string?>();
            SubtitleBlock.Text = subtitle;
            SubtitleBlock.IsVisible = !string.IsNullOrWhiteSpace(subtitle);
        }
        else if (change.Property == ActionsProperty)
        {
            ActionArea.Children.Clear();
            if (change.GetNewValue<Control?>() is { } control)
                ActionArea.Children.Add(control);
        }
    }
}
