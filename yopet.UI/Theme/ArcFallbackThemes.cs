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

        InstallMiniControlSize(application);
    }

    /// <summary>
    /// 全局控件统一用最小档（Arc 的 <c>ControlSize.Small</c>）：
    /// 按钮、下拉框、输入框、数字框、多行框都在这里一次设定，单个控件上不再写 <c>Size</c>。
    /// 控件自带的紧凑档，**不要直接改 Height** —— 表单控件的标签是模板内部的一部分，
    /// 写死高度会把标签压到框上（实测重叠）。
    /// </summary>
    private static void InstallMiniControlSize(Application application)
    {
        application.Styles.Add(SizeStyle(x => x.OfType<TKCode.Arc.Button>(), TKCode.Arc.Button.SizeProperty));
        application.Styles.Add(SizeStyle(x => x.OfType<TKCode.Arc.Select>(), TKCode.Arc.Select.SizeProperty));
        application.Styles.Add(SizeStyle(x => x.OfType<TKCode.Arc.Input>(), TKCode.Arc.Input.SizeProperty));
        application.Styles.Add(SizeStyle(x => x.OfType<TKCode.Arc.NumberField>(), TKCode.Arc.NumberField.SizeProperty));
        application.Styles.Add(SizeStyle(x => x.OfType<TKCode.Arc.Textarea>(), TKCode.Arc.Textarea.SizeProperty));
    }

    private static Style SizeStyle(Func<Selector?, Selector> selector, AvaloniaProperty sizeProperty)
    {
        var style = new Style(selector);
        style.Setters.Add(new Setter(sizeProperty, ControlSize.Small));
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
