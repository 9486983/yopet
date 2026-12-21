using Avalonia.Controls;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using yopet.UI.Components;

namespace yopet.Views;

/// <summary>审批确认卡片的 XAML 视图（布局在 axaml，值由 <see cref="AgentApprovalView"/> 填入）。</summary>
public partial class AgentApprovalCard : UserControl
{
    public AgentApprovalCard()
    {
        InitializeComponent();
        DetailBox.BindCornerRadius(ArcDesignTokenKind.RadiusControl);
    }

    public void Apply(
        string agentName,
        string title,
        string? detail,
        TKCode.Arc.Button deny,
        TKCode.Arc.Button always,
        TKCode.Arc.Button approve)
    {
        AgentText.Text = agentName;
        TitleText.Text = title;
        ToolTip.SetTip(AgentText, agentName);
        ToolTip.SetTip(TitleText, title);

        if (string.IsNullOrEmpty(detail))
        {
            DetailBox.IsVisible = false;
        }
        else
        {
            DetailBox.IsVisible = true;
            DetailText.Text = detail;
            ToolTip.SetTip(DetailBox, detail);
        }

        ActionsPanel.Children.Add(deny);
        ActionsPanel.Children.Add(always);
        ActionsPanel.Children.Add(approve);
    }
}
