using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace yopet.Tests;

/// <summary>
/// 去掉 FluentTheme 后，这些原生控件在 Arc 主题里**没有模板**：
/// ToolTip（提示框只剩裸文字）、ScrollBar/Thumb（滚动条消失）、Separator（分隔线消失）。
/// 它们由 <c>yopet.UI/Theme/ArcFallbackThemes.cs</c> 用 Arc token 补齐，这里守住。
/// </summary>
public class FallbackThemeTests
{
    [AvaloniaFact]
    public void ToolTip_has_background_border()
    {
        var tip = new ToolTip { Content = new TextBlock { Text = "提示" } };
        var window = new Window { Width = 240, Height = 120, Content = tip };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        tip.ApplyTemplate();

        var border = tip.GetVisualDescendants().OfType<Border>().FirstOrDefault();

        window.Close();

        Assert.NotNull(border);
        Assert.True(border!.Background is not null,
            "ToolTip 的背景为空 —— 提示会变成「只有文字、没有底色」");
    }

    [AvaloniaFact]
    public void ScrollBar_and_thumb_have_templates()
    {
        var bar = new ScrollBar { Orientation = Orientation.Vertical };
        var window = new Window { Width = 200, Height = 200, Content = bar };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        bar.ApplyTemplate();

        var thumb = bar.GetVisualDescendants().OfType<Thumb>().FirstOrDefault();
        var thumbBorder = thumb?.GetVisualDescendants().OfType<Border>().FirstOrDefault();

        window.Close();

        Assert.NotNull(bar.Template);
        Assert.NotNull(thumb);
        Assert.NotNull(thumb!.Template);
        Assert.True(thumbBorder?.Background is not null, "滚动条滑块没有背景 → 滚动条不可见");
    }

    [AvaloniaFact]
    public void Separator_has_template()
    {
        var separator = new Separator();
        var window = new Window { Width = 200, Height = 120, Content = separator };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        separator.ApplyTemplate();

        var hasTemplate = separator.Template is not null;
        window.Close();

        Assert.True(hasTemplate, "Separator 没有模板 → 分隔线不可见");
    }

    [AvaloniaFact]
    public void Arc_controls_default_to_the_smallest_size_globally()
    {
        // 控件尺寸全局统一为 Arc 的最小档（Small）：不靠每个控件自己写 Size
        var button = new TKCode.Arc.Button { Content = "OK" };
        var select = new TKCode.Arc.Select();
        var input = new TKCode.Arc.Input();
        var panel = new StackPanel { Children = { button, select, input } };
        var window = new Window { Width = 240, Height = 400, Content = panel };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.Equal(TKCode.Arc.ControlSize.Small, button.Size);
        Assert.Equal(TKCode.Arc.ControlSize.Small, select.Size);
        Assert.Equal(TKCode.Arc.ControlSize.Small, input.Size);

        window.Close();
    }
}
