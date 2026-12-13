using Avalonia;
using Avalonia.Controls;
using yopet.UI.Components;

namespace yopet.Views;

/// <summary>
/// 弹窗通用骨架（XAML 定义）：卡片 + 可滚动内容区 + 底部操作条。
/// 调用方只需要设标题、往 <see cref="Content"/> 追加内容、往 <see cref="ActionsHost"/> 追加按钮。
/// </summary>
public partial class DialogScaffoldView : YopetDialogCard
{
    /// <summary>内容区最大高度（不同弹窗给的预算不同）。</summary>
    public static readonly StyledProperty<double> MaxBodyHeightProperty =
        AvaloniaProperty.Register<DialogScaffoldView, double>(nameof(MaxBodyHeight), 300);

    public static readonly StyledProperty<double> RightPaddingProperty =
        AvaloniaProperty.Register<DialogScaffoldView, double>(nameof(RightPadding), 8);

    public DialogScaffoldView()
    {
        InitializeComponent();
    }

    public DialogScaffoldView(double maxBodyHeight, double contentSpacing = 6, double rightPadding = 8) : this()
    {
        MaxBodyHeight = maxBodyHeight;
        RightPadding = rightPadding;
        ContentHost.Spacing = contentSpacing;
    }

    public StackPanel ContentHost => ContentPanel;

    public StackPanel ActionsHost => ActionsPanel;

    public double MaxBodyHeight
    {
        get => GetValue(MaxBodyHeightProperty);
        set => SetValue(MaxBodyHeightProperty, value);
    }

    public double RightPadding
    {
        get => GetValue(RightPaddingProperty);
        set => SetValue(RightPaddingProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == MaxBodyHeightProperty)
            Scroller.MaxHeight = change.GetNewValue<double>();
        else if (change.Property == RightPaddingProperty)
            ContentBorder.Padding = new Thickness(0, 0, change.GetNewValue<double>(), 0);
    }
}
