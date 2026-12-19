using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;
using yopet.Sdk;
using yopet.UI.Animation;

namespace yopet.UI.Components;

/// <summary>
/// 宠物附属弹窗（列表、设置页、右键菜单、插件页面等）的统一窗口外壳。
///
/// 职责：透明无边框独立窗口的尺寸测量与工作区钳制、贴近宠物气泡底部的定位、
/// 可选右上角关闭按钮与顶部拖拽条、打开/缩放时的入场动效与重新对齐。
/// 从 PetWindow.axaml.cs 抽出 —— 窗口怎么长、怎么摆只在这里维护。
/// </summary>
public static class DialogWindowFactory
{
    /// <summary>
    /// 在宠物旁边打开一个页面窗口。
    /// 默认把窗口底部对齐到气泡底部（没有气泡时对齐到宠物头顶），
    /// 这样所有页面看上去都是从同一个位置「长」出来的。
    /// </summary>
    public static Window ShowOn(
        Window owner,
        Control content,
        bool showClose = true,
        Func<double>? bottomInset = null) =>
        CreateDialogWindow(owner, content, showClose, bottomInset);

    private static Window CreateDialogWindow(
        Window owner,
        Control content,
        bool showClose = true,
        Func<double>? bottomInset = null)
    {
        var screen = owner.Screens.ScreenFromWindow(owner);
        var workArea = screen?.WorkingArea;
        var scaling = screen?.Scaling ?? 1.0;
        var maxWidth = (workArea is { } areaW ? areaW.Width - 16 : 1200) / scaling;
        var maxHeight = (workArea is { } areaH ? areaH.Height - 16 : 900) / scaling;
        double width;
        if (!double.IsNaN(content.Width))
        {
            width = Math.Min(content.Width, maxWidth);
        }
        else
        {
            // 内容没写死宽度（页面型弹窗）：按它自己的期望宽度开窗，
            // 否则固定 420 会把「卡片写了 MinWidth」的页面从两侧裁掉
            content.Measure(new Size(maxWidth, maxHeight));
            var desiredWidth = content.DesiredSize.Width;

            // 未挂载的控件量出来可能接近 0（没有主题/模板时），低于下限就按默认宽度开窗，
            // 否则会出现「窗口只有 100 多像素、内容两侧全被裁」的情况
            width = double.IsNaN(desiredWidth) || desiredWidth < yopet.UI.Theme.YopetLayout.DialogMinWidth
                ? yopet.UI.Theme.YopetLayout.DialogWidth
                : Math.Min(desiredWidth, maxWidth);
        }
        var chromeInset = DialogChrome.GetInset(content);
        var showHostDragBar = DialogChrome.GetHostDragBar(content);
        var buttonInset = DialogChrome.GetButtonInset(content);

        // 窗口尺寸会被工作区（距离按当前屏幕 DPI 换算成 DIP）钳制；
        // 内容如果写了比窗口更大的固定宽高，先把内容本身也收到窗口尺寸内，否则会被壳层裁掉。
        if (!double.IsNaN(content.Width) && content.Width > width) content.Width = width;
        if (!double.IsNaN(content.Height) && content.Height > maxHeight) content.Height = maxHeight;

        content.Measure(new Size(width, maxHeight));
        var measuredHeight = content.DesiredSize.Height;
        var estimatedHeight = double.IsNaN(content.Height)
            ? Math.Min(Math.Max(measuredHeight, 160), maxHeight)
            : Math.Min(content.Height, maxHeight);

        var window = new Window
        {
            Width = width,
            MaxWidth = maxWidth,
            MaxHeight = maxHeight,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.Manual,
            WindowDecorations = WindowDecorations.None,
            CanResize = false,
            ShowInTaskbar = false,
            Topmost = true,
            Background = Brushes.Transparent,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
        };

        var shell = new Grid { Width = width };
        shell.Children.Add(content);

        TKCode.Arc.Button? closeButton = null;

        if (showClose)
        {
            if (showHostDragBar)
            {
                var dragBar = new Border
                {
                    Height = 34,
                    Background = Brushes.Transparent,
                    Cursor = new Cursor(StandardCursorType.SizeAll),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(chromeInset, chromeInset, chromeInset, 0),
                };
                dragBar.PointerPressed += (_, e) =>
                {
                    if (!e.GetCurrentPoint(dragBar).Properties.IsLeftButtonPressed) return;
                    window.BeginMoveDrag(e);
                    e.Handled = true;
                };
                dragBar.ZIndex = 90;
                shell.Children.Add(dragBar);
            }

            closeButton = CreateCloseButton();
            closeButton.Margin = new Thickness(
                0, DialogChrome.GetCloseTop(content) + chromeInset, buttonInset + chromeInset, 0);
            closeButton.Click += (_, _) => window.Close();
            shell.Children.Add(closeButton);
        }

        window.Content = shell;

        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                window.Close();
        };

        void Fit()
        {
            if (workArea is not { } bounds) return;
            var actualWidth = (int)Math.Ceiling((window.Bounds.Width <= 1 ? width : window.Bounds.Width) * scaling);
            var actualHeight = (int)Math.Ceiling((window.Bounds.Height <= 1 ? estimatedHeight : window.Bounds.Height) * scaling);
            var x = owner.Position.X + (int)(owner.Bounds.Width * scaling / 2 - actualWidth / 2.0);
            var y = owner.Position.Y - (int)Math.Clamp(actualHeight + 24, 180, bounds.Height - 40);

            // 所有页面统一：底部对齐气泡底部（没有气泡时对齐宠物头顶）
            if (owner is PetWindow pet)
            {
                try
                {
                    // Align with the flat bottom of the bubble body, not the tail tip.
                    var body = pet.BubbleBody;
                    var bubbleBottom = pet.BubbleIsOpen && body is { Bounds.Height: > 0 }
                        ? body.PointToScreen(new Point(0, body.Bounds.Height)).Y
                        : pet.BubbleTarget.PointToScreen(new Point(0, 0)).Y - 26;
                    var inset = (int)Math.Ceiling(bottomInset?.Invoke() ?? 0);
                    y = (int)Math.Ceiling((double)bubbleBottom) - actualHeight + inset;
                }
                catch
                {
                    // The pet visual is not attached during early startup.
                }
            }

            x = Math.Clamp(x, bounds.X + 8, bounds.Right - actualWidth - 8);
            y = Math.Clamp(y, bounds.Y + 8, bounds.Bottom - actualHeight - 8);
            window.Position = new PixelPoint(x, y);
        }

        MotionKit.PrepareReveal(content);
        window.Opened += (_, _) =>
        {
            // 内容挂上去之后才知道它想让关闭按钮对齐到哪一行
            if (closeButton is not null)
            {
                closeButton.Margin = new Thickness(
                    0, DialogChrome.GetCloseTop(content) + chromeInset, buttonInset + chromeInset, 0);
            }

            MotionKit.PlayReveal(content);
            Avalonia.Threading.Dispatcher.UIThread.Post(Fit, Avalonia.Threading.DispatcherPriority.Loaded);
        };
        window.SizeChanged += (_, _) => Fit();
        Fit();

        window.Show();
        return window;
    }

    /// <summary>右上角圆形关闭按钮（X 图标，悬浮幽灵样式）。</summary>
    private static TKCode.Arc.Button CreateCloseButton()
    {
        var closeIcon = new LucideIcon
        {
            Kind = LucideIconKind.X,
            Size = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(closeIcon, ArcGlyph.ForegroundProperty, TKCode.Arc.DesignTokens.ArcDesignTokenKind.Foreground);

        var close = YopetActions.Ghost("");
        close.Content = closeIcon;
        close.Width = 32;
        close.Height = 32;
        close.MinWidth = 0;
        close.MinHeight = 0;
        close.CornerRadius = new CornerRadius(16);   // 32×32 → 正圆悬浮背景
        close.Padding = new Thickness(0);
        close.HorizontalContentAlignment = HorizontalAlignment.Center;
        close.VerticalContentAlignment = VerticalAlignment.Center;
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.VerticalAlignment = VerticalAlignment.Top;
        close.ZIndex = 100;
        return close;
    }
}
