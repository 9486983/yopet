using Avalonia.Controls;
using yopet.UI.Components;

namespace yopet.Views;

/// <summary>
/// 列表弹窗（XAML 版）：布局、模板、空状态、骨架屏都在 axaml 里，
/// 这里只负责把 <see cref="ListDialogViewModel"/> 挂上去并暴露骨架屏宿主。
/// </summary>
public partial class ListDialogView : YopetDialogCard
{
    public ListDialogView()
    {
        InitializeComponent();
    }

    public ListDialogView(ListDialogViewModel viewModel) : this()
    {
        DataContext = viewModel;
        HeaderHost.Content = viewModel.HeaderActions;
    }

    /// <summary>骨架屏容器（首次加载数据前先铺占位，避免窗口跳动）。</summary>
    public Panel Skeleton => SkeletonHost;
}
