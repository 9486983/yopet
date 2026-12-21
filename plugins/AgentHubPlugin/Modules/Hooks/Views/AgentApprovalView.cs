using Avalonia.Controls;
using yopet.Sdk;

namespace AgentHooksPlugin.Views;

/// <summary>
/// 审批确认弹窗（例如 opencode 的权限请求）。
/// 界面归属 Agent 插件自己（不在宿主 yopet.UI，也不依赖 TKCode.Arc.Special）：
/// 以气泡呈现并保持气泡原始宽度；标题走气泡原生标题行（Options.BubbleTitle），
/// 这里只做配置映射与结果回传。
/// </summary>
public sealed class AgentApprovalView : IDialogView<string?>
{
    private readonly TaskCompletionSource<string?> _result = new();

    public AgentApprovalView(AgentApprovalConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var detail = string.IsNullOrWhiteSpace(config.Description) ? null : config.Description;
        var bubbleTitle = string.IsNullOrWhiteSpace(config.AgentName) ? "Agent" : config.AgentName;

        var card = new AgentApprovalCard();
        card.Configure(detail, config.ApproveLabel, config.AlwaysLabel, config.DenyLabel);
        card.ApproveRequested += (_, _) => _result.TrySetResult(config.OnceValue);
        card.AlwaysRequested += (_, _) => _result.TrySetResult(config.AlwaysValue);
        card.DenyRequested += (_, _) => _result.TrySetResult(config.RejectValue);

        View = card;
        BubbleTitle = bubbleTitle;
        Options = new DialogViewOptions
        {
            ShowClose = false,
            BottomInset = () => 32,
            Presentation = DialogPresentation.Bubble,
            BubbleTitle = BubbleTitle,
        };
    }

    private string BubbleTitle { get; }

    public Control View { get; }

    public DialogViewOptions Options { get; }

    public Task<string?> Result => _result.Task;

    public void Cancel() => _result.TrySetResult(null);
}
