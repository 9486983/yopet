using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using yopet.Sdk;
using yopet.UI.Components;

namespace AgentHooksPlugin.Views;

/// <summary>
/// 审批确认弹窗（例如 opencode 的权限请求）。
/// 界面归属 Agent 插件自己（不再放进宿主 yopet.UI，也不依赖 TKCode.Arc.Special）：
/// 布局在 <see cref="AgentApprovalCard"/> 的 XAML 里，这里只负责按钮语义、紧凑样式与结果回传。
/// 以 InBubble 方式嵌进宠物气泡，保持气泡原始宽度。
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

        // 紧凑一排：总是允许做成轻量文字按钮（不常用），拒绝/允许一次用小号按钮；不放图标省宽度
        var always = YopetActions.Ghost(config.AlwaysLabel);
        ArcTokens.Bind(always, TemplatedControl.ForegroundProperty, ArcDesignTokenKind.Accent);
        ConfigureCompact(always, horizontalPadding: 0);

        var deny = YopetActions.Secondary(config.DenyLabel);
        ConfigureCompact(deny, horizontalPadding: 4);

        var approve = YopetActions.Primary(config.ApproveLabel);
        ConfigureCompact(approve, horizontalPadding: 4);

        deny.Click += (_, _) => _result.TrySetResult(config.RejectValue);
        always.Click += (_, _) => _result.TrySetResult(config.AlwaysValue);
        approve.Click += (_, _) => _result.TrySetResult(config.OnceValue);

        var card = new AgentApprovalCard();
        card.Apply(agentName, title, detail, deny, always, approve);
        View = card;
    }

    private static void ConfigureCompact(TKCode.Arc.Button button, double horizontalPadding)
    {
        ArcTokens.Bind(button, TemplatedControl.FontSizeProperty, ArcDesignTokenKind.TypeXS);
        button.Height = 26;
        button.MinHeight = 26;
        button.MinWidth = 0;
        button.Padding = new Thickness(horizontalPadding, 0);
        // Arc 按钮模板可能给内容留了额外边距，这里压掉，保证三个操作在 220 宽气泡里放得下
        button.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center;
    }

    public Control View { get; }

    public DialogViewOptions Options { get; } = new()
    {
        ShowClose = false,
        BottomInset = () => 32,
        InBubble = true,
    };

    public Task<string?> Result => _result.Task;

    public void Cancel() => _result.TrySetResult(null);
}
