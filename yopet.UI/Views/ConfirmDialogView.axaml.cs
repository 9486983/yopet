using Avalonia.Controls;
using Avalonia.Layout;
using TKCode.Arc.Icons.Lucide;
using yopet.UI.Components;

namespace yopet.Views;

/// <summary>确认框的 ViewModel —— 只放要显示的值，逻辑留在调用方。</summary>
public sealed class ConfirmDialogViewModel
{
    public required string Title { get; init; }
    public required string Description { get; init; }
    public required string ConfirmText { get; init; }
    public required string CancelText { get; init; }
}

/// <summary>
/// 确认框（XAML 版）。
/// 根就是 <see cref="YopetDialogCard"/>：布局在 axaml 里，宿主外壳仍是同一套，
/// 这样「标题行 / 关闭按钮」永远只有一份实现。
/// </summary>
public partial class ConfirmDialogView : YopetDialogCard
{
    private readonly TaskCompletionSource<bool> _result = new();

    public ConfirmDialogView()
    {
        InitializeComponent();
    }

    public ConfirmDialogView(ConfirmDialogViewModel viewModel) : this()
    {
        DataContext = viewModel;

        var cancel = YopetActions.Secondary(viewModel.CancelText, icon: LucideIconKind.X);
        var confirm = YopetActions.Primary(viewModel.ConfirmText, icon: LucideIconKind.Check);

        cancel.Click += (_, _) => _result.TrySetResult(false);
        confirm.Click += (_, _) => _result.TrySetResult(true);

        ActionsHost.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { cancel, confirm },
        };
    }

    public Task<bool> Result => _result.Task;

    /// <summary>弹窗被外部关闭时按「取消」处理。</summary>
    public void Cancel() => _result.TrySetResult(false);
}
