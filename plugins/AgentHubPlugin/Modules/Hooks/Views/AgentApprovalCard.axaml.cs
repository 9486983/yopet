using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using yopet.UI.Components;

namespace AgentHooksPlugin.Views;

/// <summary>
/// 审批确认内容的 XAML 视图。
/// 标题由气泡原生标题行负责；这里只负责填充文案、结果事件，以及
/// 「始终允许」按钮折叠成图标、悬浮/聚焦时缓慢展开完整文字并收拢右侧两个按钮的动效。
/// </summary>
public partial class AgentApprovalCard : UserControl
{
    private const double AlwaysCollapsedWidth = 26;
    private const double AlwaysHorizontalPadding = 5;
    private const double AlwaysIconSize = 13;
    private const double AlwaysGap = 3;
    private const double AlwaysTextBuffer = 4;
    private const int HoverAnimationMs = 260;

    private double _alwaysLabelWidth;
    private double _alwaysExpandedWidth = AlwaysCollapsedWidth;
    private double _othersExpandedWidth = double.NaN;
    private bool _metricsReady;
    private bool _expanded;

    public event EventHandler? ApproveRequested;
    public event EventHandler? AlwaysRequested;
    public event EventHandler? DenyRequested;

    public AgentApprovalCard()
    {
        InitializeComponent();
        DetailBox.BindCornerRadius(ArcDesignTokenKind.RadiusControl);
        YopetActions.ApplyPrimary(ApproveButton);
    }

    /// <summary>填充状态与按钮文案；点击通过事件抛出，结果由视图层回传。</summary>
    public void Configure(string? detail, string approveLabel, string alwaysLabel, string denyLabel)
    {
        if (string.IsNullOrWhiteSpace(detail))
        {
            DetailBox.IsVisible = false;
        }
        else
        {
            DetailBox.IsVisible = true;
            DetailText.Text = detail;
            ToolTip.SetTip(DetailBox, detail);
        }

        ApproveButton.Content = approveLabel;
        DenyButton.Content = denyLabel;
        AlwaysLabel.Text = alwaysLabel;
        AutomationProperties.SetName(AlwaysButton, alwaysLabel);

        ApproveButton.Click += (_, _) => ApproveRequested?.Invoke(this, EventArgs.Empty);
        DenyButton.Click += (_, _) => DenyRequested?.Invoke(this, EventArgs.Empty);
        AlwaysButton.Click += (_, _) => AlwaysRequested?.Invoke(this, EventArgs.Empty);
        AlwaysButton.PointerEntered += (_, _) => SetExpanded(true);
        AlwaysButton.PointerExited += (_, _) => SetExpanded(false);
        AlwaysButton.GotFocus += (_, _) => SetExpanded(true);
        AlwaysButton.LostFocus += (_, _) => SetExpanded(false);

        // 宽度 + 透明度同时缓动：展开时图标旁的完整文字显现、右侧两个按钮淡出收拢，收起时反向
        var duration = TimeSpan.FromMilliseconds(HoverAnimationMs);
        var easing = new CubicEaseOut();
        var width = new DoubleTransition { Property = WidthProperty, Duration = duration, Easing = easing };
        var opacity = new DoubleTransition { Property = OpacityProperty, Duration = duration, Easing = easing };

        AlwaysButton.Transitions = new Transitions { width };
        AlwaysLabel.Transitions = new Transitions { width, opacity };
        OtherActions.Transitions = new Transitions { width, opacity };
    }

    /// <summary>
    /// 首次交互（控件已挂到可视树、字体继承生效）时量出文字与右侧按钮组的自然宽度，
    /// 并给右侧按钮组显式初值让首次过渡也能平滑动画。
    /// </summary>
    private void EnsureMetrics()
    {
        if (_metricsReady) return;

        AlwaysLabel.Width = double.NaN;
        AlwaysLabel.Measure(Size.Infinity);
        // 测量值按字体 advance 取整可能偏紧，额外留一点余量防止末尾字符被裁掉
        _alwaysLabelWidth = Math.Ceiling(AlwaysLabel.DesiredSize.Width) + AlwaysTextBuffer;
        AlwaysLabel.Width = 0;
        _alwaysExpandedWidth = Math.Ceiling(
            AlwaysHorizontalPadding * 2 + AlwaysIconSize + AlwaysGap + _alwaysLabelWidth);

        OtherActions.Measure(Size.Infinity);
        _othersExpandedWidth = Math.Ceiling(OtherActions.DesiredSize.Width);
        if (!_expanded)
            OtherActions.Width = _othersExpandedWidth;

        _metricsReady = true;
    }

    private void SetExpanded(bool expanded)
    {
        if (_expanded == expanded) return;

        EnsureMetrics();
        _expanded = expanded;
        AlwaysLabel.Opacity = expanded ? 1 : 0;
        AlwaysLabel.Width = expanded ? _alwaysLabelWidth : 0;
        AlwaysButton.Width = expanded ? _alwaysExpandedWidth : AlwaysCollapsedWidth;
        OtherActions.Width = expanded ? 0 : _othersExpandedWidth;
        OtherActions.Opacity = expanded ? 0 : 1;
        OtherActions.IsHitTestVisible = !expanded;
    }
}
