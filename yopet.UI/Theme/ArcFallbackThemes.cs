using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using yopet.UI.Components;

namespace yopet.UI.Theme;

/// <summary>
/// 去掉 <c>FluentTheme</c> 之后，一些**项目里确实在用**的原生控件会失去模板：
/// <list type="bullet">
///   <item><c>ToolTip</c> —— 只剩一个 ContentPresenter，没有背景/边框/内边距（提示框看起来就是裸文字）</item>
///   <item><c>ScrollBar</c> / <c>Thumb</c> —— 滚动条不渲染，ScrollViewer 里的内容滚不动也看不到</item>
///   <item><c>Separator</c> —— 分隔线消失</item>
/// </list>
/// 这里用 Arc 的设计 token 补上最小可用主题：颜色全部走 <see cref="ArcTokens"/>，
/// 主题切换时会跟着变，不是写死的色值。
/// </summary>
public static class ArcFallbackThemes
{
    public static void Install(Application application)
    {
        application.Resources[typeof(ToolTip)] = BuildToolTipTheme();
        application.Resources[typeof(Thumb)] = BuildThumbTheme();
        application.Resources[typeof(ScrollBar)] = BuildScrollBarTheme();
        application.Resources[typeof(Separator)] = BuildSeparatorTheme();

        InstallDialogDensity(application);
    }

    /// <summary>
    /// 弹窗里的表单控件用紧凑尺寸。Arc 的默认尺寸是按全屏页面设计的，
    /// 放进 300 宽的弹窗里，文本框/下拉框比标题还高。
    /// 这里用控件自带的 <c>Size</c>/<c>Height</c>/<c>FontSize</c>，**不用整体缩放变换** ——
    /// 变换会把 overlay 层的下拉列表和触发器错位，表现为列表底部被裁掉。
    /// </summary>
    private static void InstallDialogDensity(Application application)
    {
        application.Styles.Add(DialogStyle<TKCode.Arc.Select>(
            x => x.OfType<YopetDialogCard>().Descendant().OfType<TKCode.Arc.Select>(),
            (TKCode.Arc.Select.SizeProperty, TKCode.Arc.ControlSize.Small)));

        // 输入框/数字框/多行框都继承 Arc 的 Size —— 用它自带的紧凑档，
        // **不要直接改 Height**：这些控件的标签是模板内部的一部分，写死高度会把标签压到框上（实测重叠）。
        application.Styles.Add(DialogStyle<TKCode.Arc.Input>(
            x => x.OfType<YopetDialogCard>().Descendant().OfType<TKCode.Arc.Input>(),
            (TKCode.Arc.Input.SizeProperty, TKCode.Arc.ControlSize.Small)));

        application.Styles.Add(DialogStyle<TKCode.Arc.NumberField>(
            x => x.OfType<YopetDialogCard>().Descendant().OfType<TKCode.Arc.NumberField>(),
            (TKCode.Arc.NumberField.SizeProperty, TKCode.Arc.ControlSize.Small)));

        application.Styles.Add(DialogStyle<TKCode.Arc.Textarea>(
            x => x.OfType<YopetDialogCard>().Descendant().OfType<TKCode.Arc.Textarea>(),
            (TKCode.Arc.Textarea.SizeProperty, TKCode.Arc.ControlSize.Small)));
    }

    private static Style DialogStyle<T>(
        Func<Selector?, Selector> selector,
        params (AvaloniaProperty Property, object Value)[] setters) where T : Control
    {
        var style = new Style(selector);
        foreach (var (property, value) in setters)
            style.Setters.Add(new Setter(property, value));
        return style;
    }

    private static ControlTheme BuildToolTipTheme()
    {
        var theme = new ControlTheme(typeof(ToolTip));

        theme.Setters.Add(new Setter(TemplatedControl.TemplateProperty,
            new FuncControlTemplate<ToolTip>((tip, _) =>
            {
                var presenter = new ContentPresenter();
                presenter.Bind(ContentPresenter.ContentProperty, tip.GetObservable(ToolTip.ContentProperty));
                presenter.Bind(ContentPresenter.ContentTemplateProperty, tip.GetObservable(ToolTip.ContentTemplateProperty));

                var border = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(10, 6),
                    MaxWidth = 380,
                    Child = presenter,
                };

                ArcTokens.Bind(border, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceRaised);
                ArcTokens.Bind(border, Border.BorderBrushProperty, ArcDesignTokenKind.Border);
                ArcTokens.Bind(border, TextElement.ForegroundProperty, ArcDesignTokenKind.Foreground);
                ArcTokens.Bind(border, TextElement.FontSizeProperty, ArcDesignTokenKind.TypeXS);

                return border;
            })));

        return theme;
    }

    private static ControlTheme BuildThumbTheme()
    {
        var theme = new ControlTheme(typeof(Thumb));

        theme.Setters.Add(new Setter(TemplatedControl.TemplateProperty,
            new FuncControlTemplate<Thumb>((_, _) =>
            {
                var border = new Border { CornerRadius = new CornerRadius(4) };
                ArcTokens.Bind(border, Border.BackgroundProperty, ArcDesignTokenKind.TextMuted);
                return border;
            })));

        return theme;
    }

    private static ControlTheme BuildScrollBarTheme()
    {
        var theme = new ControlTheme(typeof(ScrollBar));

        theme.Setters.Add(new Setter(TemplatedControl.TemplateProperty,
            new FuncControlTemplate<ScrollBar>((bar, _) =>
            {
                var thumb = new Thumb();
                var track = new Track { Thumb = thumb };

                track.Bind(Track.OrientationProperty, bar.GetObservable(ScrollBar.OrientationProperty));
                track.Bind(Track.MinimumProperty, bar.GetObservable(ScrollBar.MinimumProperty));
                track.Bind(Track.MaximumProperty, bar.GetObservable(ScrollBar.MaximumProperty));
                track.Bind(Track.ViewportSizeProperty, bar.GetObservable(ScrollBar.ViewportSizeProperty));
                track.Bind(Track.ValueProperty,
                    new Binding(nameof(ScrollBar.Value)) { Source = bar, Mode = BindingMode.TwoWay });

                return track;
            })));

        return theme;
    }

    private static ControlTheme BuildSeparatorTheme()
    {
        var theme = new ControlTheme(typeof(Separator));

        theme.Setters.Add(new Setter(TemplatedControl.TemplateProperty,
            new FuncControlTemplate<Separator>((_, _) =>
            {
                var border = new Border { Height = 1, Margin = new Thickness(0, 6) };
                ArcTokens.Bind(border, Border.BackgroundProperty, ArcDesignTokenKind.Border);
                return border;
            })));

        return theme;
    }
}
