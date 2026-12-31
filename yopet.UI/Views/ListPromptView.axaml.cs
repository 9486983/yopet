using Avalonia.Controls;
using Avalonia.Input;
using TKCode.Arc.Icons.Lucide;
using yopet.Sdk;
using yopet.UI;
using yopet.UI.Components;

namespace yopet.Views;

/// <summary>
/// 列表弹窗的内联输入栏内容（悬浮在弹窗之上的小输入框）：
/// 由 <see cref="ListDialog"/> 包进 Arc Popover 并挂在工具栏按钮上，不占用弹窗布局。
/// 回车 / 确定提交（空白不提交），取消 / Esc 收起；两者都经 <see cref="Finished"/> 交给宿主关掉悬浮层。
/// </summary>
public partial class ListPromptView : UserControl
{
    private readonly ListInlineInput? _input;
    private bool _finished;

    /// <summary>无参构造只给 XAML 加载用（InitializeComponent）；配好输入的实例走带参构造。</summary>
    public ListPromptView()
    {
        InitializeComponent();
    }

    public ListPromptView(ListInlineInput input) : this()
    {
        _input = input;
        ValueInput.Label = input.Label;
        ValueInput.Placeholder = input.Placeholder;

        var cancel = YopetActions.Secondary(Localization.T("Localization.Dialogs.Cancel"), icon: LucideIconKind.X);
        var confirm = YopetActions.Primary(Localization.T("Localization.Dialogs.Confirm"), icon: LucideIconKind.Check);
        cancel.Click += (_, _) => Cancel();
        confirm.Click += (_, _) => Submit();
        ActionsPanel.Children.Add(cancel);
        ActionsPanel.Children.Add(confirm);

        ValueInput.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
            {
                Submit();
                args.Handled = true;
            }
            else if (args.Key == Key.Escape)
            {
                // 只收起悬浮输入栏，不关掉下面的弹窗窗口
                Cancel();
                args.Handled = true;
            }
        };
    }

    /// <summary>悬浮层展开时调用：清空上一次的输入与完结状态，并把焦点交给输入框。</summary>
    public void Reset()
    {
        _finished = false;
        ValueInput.Text = "";
        ValueInput.Focus();
    }

    /// <summary>输入栏已完结（提交或取消），宿主据此收起悬浮层。</summary>
    public event Action? Finished;

    /// <summary>提交当前输入：空白不提交（保持悬浮层展开），否则收起并把去掉首尾空白的值交给回调。</summary>
    public void Submit()
    {
        var value = (ValueInput.Text ?? "").Trim();
        if (value.Length == 0) return;

        Finish();
        if (_input is not { } input) return;
        PluginCallbacks.Fire(input.Submit is null ? null : () => input.Submit(value), input.Label);
    }

    /// <summary>放弃输入并收起。</summary>
    public void Cancel() => Finish();

    private void Finish()
    {
        if (_finished) return;
        _finished = true;
        Finished?.Invoke();
    }
}
