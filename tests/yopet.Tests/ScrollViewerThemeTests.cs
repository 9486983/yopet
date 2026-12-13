using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;

namespace yopet.Tests;

/// <summary>
/// 全项目唯一用到的原生可模板化控件是 ScrollViewer（TextBox/ComboBox/Button 用量为 0）。
/// 如果它在「只注册 Arc」下能拿到模板，就可以真正删掉 FluentTheme。
/// </summary>
public class ScrollViewerThemeTests
{
    [AvaloniaFact]
    public void ScrollViewer_gets_template_with_arc_only()
    {
        var scroll = new ScrollViewer { Content = new TextBlock { Text = "x" } };
        var window = new Window { Width = 240, Height = 240, Content = scroll };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        scroll.ApplyTemplate();

        Assert.True(scroll.Template is not null,
            "ScrollViewer 在 Arc 主题下没有模板 → 还需要为它补一份本地 ControlTheme");

        window.ApplyTemplate();
        Assert.True(window.Template is not null, "Window 在 Arc 主题下没有模板");
        Assert.True(scroll.IsEffectivelyVisible, "ScrollViewer 应当参与布局并可见");

        window.Close();
    }
}
