using Avalonia.Controls;
using Avalonia.Input;

namespace yopet.Views;

/// <summary>
/// 列表的卡片单元（XAML 版）：封面/兜底图标 + 标题。
/// 点击由调用方决定（`OnCardClick` 返回 false 时不关闭弹窗）。
/// </summary>
public partial class ListCardView : UserControl
{
    public ListCardView()
    {
        InitializeComponent();

        // 整张卡片都可点（和原来一致：点图片区/标题都算）
        PointerPressed += (_, e) => Clicked?.Invoke();
    }

    public event Action? Clicked;

    public string Title
    {
        get => Card.Title ?? "";
        set => Card.Title = value;
    }

    /// <summary>封面（<c>Image</c>）或兜底图标（<c>LucideIcon</c>）。</summary>
    public Control? Media
    {
        get => MediaHost.Content as Control;
        set => MediaHost.Content = value;
    }
}
