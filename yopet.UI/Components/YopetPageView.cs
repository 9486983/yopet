using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using TKCode.Arc.Icons.Lucide;
using yopet.UI.Theme;

namespace yopet.UI.Components;

/// <summary>
/// 插件页面基类（UserControl 派生）—— 页面尺寸、字体、控件尺寸与 DPI 适配的规范都写在这里。
/// 插件视图继承它即可，不再各自写 <c>Width = 300</c>、图标按钮尺寸之类的魔法数。
///
/// 约定：
/// - 尺寸：默认窗口宽 <see cref="YopetLayout.DialogWidth"/>（300 DIP），高度随内容。
///   需要别的窗口尺寸时重写 <see cref="PageWidth"/> / <see cref="PageHeight"/>（例如撰写页 480、工作区 1120×720）。
///   页面控件自身不设固定宽高，始终拉伸填满外壳卡片内容区 —— 宽高是「窗口/外壳」的事，由宿主通过
///   <c>IDialogPage.PreferredWidth/PreferredHeight</c> 读取后应用到卡片上，这样页面不会和卡片内边距打架。
/// - 字体：家族跟随运行时资源 AppFontFamily（设置中心换字体即时生效）；
///   字号统一走 Arc 字号 token（<see cref="BodyFontToken"/> / <see cref="CaptionFontToken"/>），不写死数字。
/// - 控件尺寸：标题行图标按钮 24×24、图标 13、行距 8/6 等都用这里的常量或 <see cref="CreateIconButton"/>。
/// - DPI：所有尺寸都是 DIP（设备无关像素），系统缩放 125% / 150% / 200% 时 Avalonia 自动等比放大，
///   页面里不要自己乘缩放系数。页面挂到窗口（以及窗口跨屏移动导致缩放比变化）时，
///   会按所在屏幕工作区的 DIP 尺寸钳制最大宽高，保证高缩放下内容不超出屏幕。
/// </summary>
public class YopetPageView : UserControl, IDialogPage
{
    // ── 页面尺寸规范（DIP）──

    /// <summary>默认窗口宽度：与所有看板 / 设置弹窗统一（300 DIP）。</summary>
    public const double DefaultPageWidth = YopetLayout.DialogWidth;

    /// <summary>期望的窗口宽度（DIP）：默认 300；更宽 / 更窄的页面重写它即可，不要给页面控件本身设 Width。</summary>
    protected virtual double PageWidth => DefaultPageWidth;

    /// <summary>期望的窗口高度（DIP）：默认随内容（NaN）；固定高度的页面重写它。</summary>
    protected virtual double PageHeight => double.NaN;

    /// <summary>卡片之间的统一间距。</summary>
    public const double SectionSpacing = YopetLayout.Gap;

    /// <summary>紧凑行（表单、筛选条）的行距。</summary>
    public const double RowSpacing = 6;

    /// <summary>标题行方形图标按钮的边长。</summary>
    public const double IconButtonSize = 24;

    /// <summary>图标按钮里的图标尺寸。</summary>
    public const double IconGlyphSize = 13;

    /// <summary>图标按钮圆角：边长的一半，悬浮背景是正圆。</summary>
    public const double IconButtonRadius = IconButtonSize / 2;

    /// <summary>卡片表面内边距。</summary>
    public const double CardPadding = 10;

    /// <summary>弹窗与屏幕边缘的留白（DIP）：DPI 钳制时从屏幕工作区里扣掉。</summary>
    public const double ScreenMargin = 16;

    // ── 字体规范（Arc 字号 token，别在页面里写死数字）──

    /// <summary>正文 / 卡片标题字号 token。</summary>
    public const ArcDesignTokenKind BodyFontToken = ArcDesignTokenKind.TypeSM;

    /// <summary>说明 / 次要信息字号 token。</summary>
    public const ArcDesignTokenKind CaptionFontToken = ArcDesignTokenKind.TypeXS;

    /// <summary>页面所在屏幕的缩放比例（100% = 1.0；未挂载时为 1.0）。</summary>
    protected double DpiScale { get; private set; } = 1.0;

    /// <summary>当前挂载的顶层；卸载时用它退订缩放事件（此时 GetTopLevel 可能已取不到）。</summary>
    private TopLevel? _attachedTop;

    public YopetPageView()
    {
        // 尺寸：不在页面上写死 Width（那是「窗口宽度」，由 PreferredWidth 交给宿主外壳卡片），
        // 页面自身始终拉伸填满卡片内容区，否则会在带内边距的卡片里两侧溢出被裁。
        HorizontalAlignment = HorizontalAlignment.Stretch;

        // 字体：跟随 AppFontFamily 动态资源，切换字体即时生效
        this.Bind(
            TemplatedControl.FontFamilyProperty,
            this.GetResourceObservable("AppFontFamily",
                value => value is FontFamily family ? family : new FontFamily(ArcUi.DefaultFontFamily)));
    }

    // ── DPI 适配 ──

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TopLevel.GetTopLevel(this) is { } top)
        {
            _attachedTop?.ScalingChanged -= OnTopLevelScalingChanged;
            _attachedTop = top;
            top.ScalingChanged += OnTopLevelScalingChanged;
            ApplyDpiBounds(top);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_attachedTop is { } top)
        {
            top.ScalingChanged -= OnTopLevelScalingChanged;
            _attachedTop = null;
        }
        base.OnDetachedFromVisualTree(e);
    }

    private void OnTopLevelScalingChanged(object? sender, EventArgs e)
    {
        if (sender is TopLevel top) ApplyDpiBounds(top);
    }

    /// <summary>
    /// 按所在屏幕的缩放比例与工作区（DIP）钳制页面最大宽高：
    /// 高 DPI 下工作区的 DIP 尺寸会变小（例如 4K 200% 只有 1920×1080 DIP），
    /// 页面内容必须收进工作区，否则会被裁掉。
    /// </summary>
    private void ApplyDpiBounds(TopLevel top)
    {
        var scaling = top.RenderScaling;
        if (scaling <= 0) return;
        DpiScale = scaling;

        var area = top.Screens?.ScreenFromTopLevel(top)?.WorkingArea;
        if (area is not { } workArea) return;

        var maxWidth = Math.Max(0, workArea.Width / scaling - ScreenMargin);
        var maxHeight = Math.Max(0, workArea.Height / scaling - ScreenMargin);
        if (maxWidth <= 0 || maxHeight <= 0) return;

        MaxWidth = maxWidth;
        MaxHeight = maxHeight;
    }

    // ── IDialogPage：宿主外壳约定（DialogPageHost 读取）──

    public virtual Control? Actions => null;

    public virtual Control? HeaderActions => null;

    public virtual Control? LeadingActions => null;

    public virtual string? Description => null;

    public virtual LucideIconKind? Icon => null;

    public virtual void AttachShell(YopetDialogCard card) { }

    /// <summary>宿主按 <see cref="PageWidth"/> 设置外壳卡片宽度（页面自身不写死宽度）。</summary>
    public double? PreferredWidth => PageWidth;

    /// <summary>宿主按 <see cref="PageHeight"/> 设置外壳卡片高度；默认随内容（null）。</summary>
    public double? PreferredHeight => double.IsNaN(PageHeight) ? null : PageHeight;

    // ── 控件工厂：统一尺寸规范 ──

    /// <summary>标题行 / 列表行用的方形图标按钮（Ghost、24×24、无文字、悬停正圆背景）。</summary>
    protected static TKCode.Arc.Button CreateIconButton(LucideIconKind kind, string tooltip)
    {
        var icon = new LucideIcon { Kind = kind, Size = IconGlyphSize };
        ArcTokens.Bind(icon, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        var button = new TKCode.Arc.Button
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = icon,
            Width = IconButtonSize,
            Height = IconButtonSize,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(IconButtonRadius),
        };
        ToolTip.SetTip(button, tooltip);
        return button;
    }

    /// <summary>正文文字：Arc 字号 token + 颜色 token，字号不写死。</summary>
    protected static TextBlock CreateBodyText(
        string text,
        bool wrap = false,
        bool semibold = false,
        ArcDesignTokenKind colorToken = ArcDesignTokenKind.Foreground,
        ArcDesignTokenKind? sizeToken = null)
    {
        var block = new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
        };
        if (semibold) block.FontWeight = FontWeight.SemiBold;
        ArcTokens.Bind(block, TextBlock.ForegroundProperty, colorToken);
        ArcTokens.Bind(block, TextBlock.FontSizeProperty, sizeToken ?? BodyFontToken);
        return block;
    }

    /// <summary>次要说明文字（弱化色 + 说明字号 token）。</summary>
    protected static TextBlock CreateCaptionText(string text, bool wrap = true) =>
        CreateBodyText(text, wrap: wrap, colorToken: ArcDesignTokenKind.TextMuted, sizeToken: CaptionFontToken);
}
