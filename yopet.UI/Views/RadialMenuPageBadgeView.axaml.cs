using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace yopet.Views;

/// <summary>翻页提示圆点（XAML 版）：圆形底框 + 高亮层 + 方向箭头。</summary>
public partial class RadialMenuPageBadgeView : UserControl
{
    private double _arrowDegrees;

    public RadialMenuPageBadgeView()
    {
        InitializeComponent();

        ArcTokens.Bind(Frame, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceRaised);
        ArcTokens.Bind(Frame, Border.BorderBrushProperty, ArcDesignTokenKind.Border);
        ArcTokens.Bind(Highlight, Border.BackgroundProperty, ArcDesignTokenKind.AccentSubtle);
        ArcTokens.Bind(Chevron, Avalonia.Controls.Shapes.Shape.StrokeProperty, ArcDesignTokenKind.Foreground);

        // 旋转/缩放轴心都显式设为相对中心（XAML 里 0.5,0.5 会被当作绝对坐标，导致偏到左上角）
        var centerOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
        this.RenderTransformOrigin = centerOrigin;
        ArrowBox.RenderTransformOrigin = centerOrigin;

        Opacity = 0;
        RenderTransform = new ScaleTransform(0.6, 0.6);
        Transitions = new Transitions
        {
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(140) },
        };
    }

    /// <summary>箭头沿圆弧切线的旋转角度（度）。</summary>
    public double ArrowDegrees
    {
        get => _arrowDegrees;
        set
        {
            _arrowDegrees = value;
            ArrowBox.RenderTransform = new RotateTransform(value);
        }
    }

    /// <summary>按是否可翻页 / 是否悬停更新显隐、高亮与缩放。</summary>
    public void SetVisual(bool visible, bool hover)
    {
        Opacity = visible ? 1 : 0;
        Highlight.Opacity = visible && hover ? 1 : 0;
        var s = visible ? (hover ? 1.14 : 1.0) : 0.6;
        RenderTransform = new ScaleTransform(s, s);
    }
}
