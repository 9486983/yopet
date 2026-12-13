using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using TKCode.Arc.Icons.Lucide;
using yopet.Sdk;
using yopet.UI.Components;

namespace yopet.Views;

/// <summary>输入框的 ViewModel：标题、占位符、可编辑值。</summary>
public sealed class InputDialogViewModel
{
    public required string Title { get; init; }
    public required string Placeholder { get; init; }

    /// <summary>用户输入的值（与 XAML 里的 Input 双向绑定）。</summary>
    public string Value { get; set; } = "";
}

/// <summary>输入框（XAML 版）。布局在 axaml，外壳仍走 <see cref="YopetDialogCard"/>。</summary>
public partial class InputDialogView : YopetDialogCard
{
    private readonly TaskCompletionSource<string?> _result = new();

    public InputDialogView()
    {
        InitializeComponent();
    }

    public InputDialogView(InputDialogViewModel viewModel) : this()
    {
        DataContext = viewModel;

        var cancel = YopetActions.Secondary(Localization.T("Localization.Dialogs.Cancel"), icon: LucideIconKind.X);
        var ok = YopetActions.Primary(Localization.T("Localization.Dialogs.Confirm"), icon: LucideIconKind.Check);

        cancel.Click += (_, _) => _result.TrySetResult(null);
        ok.Click += (_, _) => _result.TrySetResult(viewModel.Value);

        // 回车提交：输入框内部处理完再冒泡到这里
        ValueInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                _result.TrySetResult(viewModel.Value);
                e.Handled = true;
            }
        };

        ActionsHost.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { cancel, ok },
        };

        AttachedToVisualTree += (_, _) => ValueInput.Focus();
    }

    public Task<string?> Result => _result.Task;

    /// <summary>弹窗被外部关闭时按「取消」处理。</summary>
    public void Cancel() => _result.TrySetResult(null);
}
