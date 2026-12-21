using Avalonia.Controls;
using TKCode.Arc.Icons.Lucide;
using yopet.Sdk;
using yopet.UI.Components;

namespace AgentHooksPlugin.Views;

/// <summary>
/// 审批确认弹窗（例如 opencode 的权限请求）。
/// 界面归属 Agent 插件自己（不再放进宿主 yopet.UI，也不依赖 TKCode.Arc.Special）：
/// 布局在 <see cref="AgentApprovalCard"/> 的 XAML 里，这里只负责按钮语义与结果回传。
/// </summary>
public sealed class AgentApprovalView : IDialogView<string?>
{
    private readonly TaskCompletionSource<string?> _result = new();

    public AgentApprovalView(AgentApprovalConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var title = string.IsNullOrWhiteSpace(config.Title) ? config.Activity : config.Title;
        var detail = string.IsNullOrWhiteSpace(config.Description) ? null : config.Description;
        var agentName = string.IsNullOrWhiteSpace(config.AgentName) ? "Agent" : config.AgentName;

        var deny = YopetActions.Danger(config.DenyLabel, icon: LucideIconKind.X);
        var always = YopetActions.Secondary(config.AlwaysLabel, icon: LucideIconKind.CheckCheck);
        var approve = YopetActions.Primary(config.ApproveLabel, icon: LucideIconKind.Check);

        deny.Click += (_, _) => _result.TrySetResult(config.RejectValue);
        always.Click += (_, _) => _result.TrySetResult(config.AlwaysValue);
        approve.Click += (_, _) => _result.TrySetResult(config.OnceValue);

        var card = new AgentApprovalCard();
        card.Apply(agentName, title, detail, deny, always, approve);
        View = card;
    }

    public Control View { get; }

    public DialogViewOptions Options { get; } = new()
    {
        ShowClose = false,
        BottomInset = () => 32,
    };

    public Task<string?> Result => _result.Task;

    public void Cancel() => _result.TrySetResult(null);
}
