using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Path = Avalonia.Controls.Shapes.Path;

namespace AirPodsPlugin.Views;

/// <summary>
/// 用矢量路径画的 AirPods 外观（两只耳机 + 充电仓），不依赖图片资源，任意 DPI 都清晰。
/// 白色机身 + 淡灰描边 + 柔和投影，浅色气泡上像 iPhone 弹窗里的那张产品图。
/// </summary>
internal static class HardwareArt
{
    private static readonly IBrush BodyFill = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0.15, 0.0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0.85, 1.0, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.Parse("#FFFFFFFF"), 0.0),
            new GradientStop(Color.Parse("#FFF7F8FA"), 0.45),
            new GradientStop(Color.Parse("#FFE8EBEF"), 1.0),
        },
    };

    private static readonly IBrush BodyStroke = new SolidColorBrush(Color.Parse("#FFD2D7DE"));

    private static readonly IBrush DetailDark = new SolidColorBrush(Color.Parse("#FF33353A"));
    private static readonly IBrush DetailSoft = new SolidColorBrush(Color.Parse("#FFD5D9DF"));
    private static readonly IBrush DetailFaint = new SolidColorBrush(Color.Parse("#FFE9ECEF"));

    private const double BudWidth = 46;
    private const double BudHeight = 76;

    /// <summary>两只耳机的组合图。里面按左右镜像摆放。</summary>
    public static Control CreateEarbuds()
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto"),
            ColumnSpacing = 4,
            Width = 96,
            Height = BudHeight,
        };

        var left = CreateBud(mirror: false);
        Grid.SetColumn(left, 0);

        var right = CreateBud(mirror: true);
        Grid.SetColumn(right, 1);

        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    private static Control CreateBud(bool mirror)
    {
        // ── 耳机头：椭圆 ──
        var headRect = new Rect(12, 4, 30, 33);
        var head = new EllipseGeometry(headRect);

        // ── 耳机柄：圆角矩形（在耳机头下方，略靠外侧） ──
        var stemRect = new Rect(13.5, 18, 10.5, 52);
        var stem = new RectangleGeometry(stemRect, 5.25, 5.25);

        var bodyGeometry = new CombinedGeometry(GeometryCombineMode.Union, head, stem);

        var body = new Path
        {
            Data = bodyGeometry,
            Fill = BodyFill,
            Stroke = BodyStroke,
            StrokeThickness = 1,
            Effect = new DropShadowEffect
            {
                BlurRadius = 7,
                OffsetX = 0,
                OffsetY = 1.5,
                Color = Colors.Black,
                Opacity = 0.16,
            },
        };

        // 顶部泄压孔（黑色细长孔，朝内侧）
        var vent = new Ellipse
        {
            Width = 4.0,
            Height = 9.2,
            Fill = DetailDark,
            RenderTransform = new RotateTransform(13),
            RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
        };
        Canvas.SetLeft(vent, 35.4);
        Canvas.SetTop(vent, 11.0);

        // 耳机柄下端的扬声器网罩（浅灰小横条）
        var speaker = new Border
        {
            Width = 4.6,
            Height = 1.7,
            CornerRadius = new CornerRadius(0.85),
            Background = DetailSoft,
        };
        Canvas.SetLeft(speaker, 16.4);
        Canvas.SetTop(speaker, 65.2);

        // 柄内侧的一条淡淡的高光
        var highlight = new Border
        {
            Width = 1.1,
            Height = 30,
            CornerRadius = new CornerRadius(0.55),
            Background = new SolidColorBrush(Color.Parse("#FFFFFFFF")),
            Opacity = 0.9,
        };
        Canvas.SetLeft(highlight, 15.2);
        Canvas.SetTop(highlight, 30);

        var canvas = new Canvas
        {
            Width = BudWidth,
            Height = BudHeight,
            ClipToBounds = false,
        };
        canvas.Children.Add(body);
        canvas.Children.Add(vent);
        canvas.Children.Add(speaker);
        canvas.Children.Add(highlight);

        // 微微向外倾斜：耳机头朝中间靠，柄向外撇一点
        var transform = new TransformGroup();
        if (mirror)
            transform.Children.Add(new ScaleTransform(-1, 1));
        transform.Children.Add(new RotateTransform(mirror ? -6 : 6));

        canvas.RenderTransform = transform;
        canvas.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);

        return canvas;
    }

    /// <summary>充电仓（圆角方形盒子）。</summary>
    public static Control CreateCase()
    {
        var bodyGeometry = new RectangleGeometry(new Rect(1, 1, 60, 56), 18, 18);

        var body = new Path
        {
            Data = bodyGeometry,
            Fill = BodyFill,
            Stroke = BodyStroke,
            StrokeThickness = 1,
            Effect = new DropShadowEffect
            {
                BlurRadius = 9,
                OffsetX = 0,
                OffsetY = 2,
                Color = Colors.Black,
                Opacity = 0.16,
            },
        };

        // 盖子的合缝线
        var seam = new Border
        {
            Width = 55,
            Height = 1,
            Background = DetailFaint,
            CornerRadius = new CornerRadius(0.5),
            Opacity = 0.95,
        };
        Canvas.SetLeft(seam, 3.5);
        Canvas.SetTop(seam, 16.5);

        // 合缝上方的铰链凹槽（横向小药丸）
        var hinge = new Border
        {
            Width = 23,
            Height = 4.2,
            CornerRadius = new CornerRadius(2.1),
            Background = new SolidColorBrush(Color.Parse("#FFEDF0F3")),
            BorderBrush = DetailSoft,
            BorderThickness = new Thickness(0.8),
        };
        Canvas.SetLeft(hinge, 19.5);
        Canvas.SetTop(hinge, 6.6);

        // 正面的指示灯
        var led = new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Color.Parse("#FFF9FAFB")),
            BorderBrush = DetailSoft,
            BorderThickness = new Thickness(0.9),
        };
        Canvas.SetLeft(led, 27);
        Canvas.SetTop(led, 31);

        var canvas = new Canvas
        {
            Width = 62,
            Height = 58,
            ClipToBounds = false,
        };
        canvas.Children.Add(body);
        canvas.Children.Add(seam);
        canvas.Children.Add(hinge);
        canvas.Children.Add(led);
        return canvas;
    }
}

