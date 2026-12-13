using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using yopet.Views;
using Xunit;

namespace yopet.Tests;

/// <summary>
/// XAML 弹窗回归：确认「编译型 XAML + ViewModel + 可绑定外壳属性」这条路径能真正跑起来。
/// （外壳属性从 CLR 属性改成 StyledProperty 之前，XAML 里赋值会被静默忽略。）
/// </summary>
public class XamlDialogTests
{
    [AvaloniaFact]
    public void Confirm_dialog_view_renders_title_description_and_two_buttons()
    {
        var view = new ConfirmDialogView(new ConfirmDialogViewModel
        {
            Title = "删除？",
            Description = "这条规则会被移除",
            ConfirmText = "删除",
            CancelText = "取消",
        });

        var window = new Window { Width = 320, Height = 220, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        // 外壳属性真的驱动了内部控件（而不是只存在字段里）
        Assert.Equal("删除？", view.Title);
        Assert.Equal("这条规则会被移除", view.Description);

        var texts = view.GetVisualDescendants().OfType<TextBlock>()
            .Select(t => t.Text).ToArray();
        Assert.Contains("删除？", texts);
        Assert.Contains("这条规则会被移除", texts);

        var buttons = view.GetVisualDescendants().OfType<TKCode.Arc.Button>().ToArray();
        Assert.Equal(2, buttons.Length);

        window.Close();
    }

    [AvaloniaFact]
    public void Input_dialog_view_renders_input_with_bound_value()
    {
        var viewModel = new InputDialogViewModel
        {
            Title = "重命名",
            Placeholder = "输入新名字",
            Value = "旧名字",
        };
        var view = new InputDialogView(viewModel);

        var window = new Window { Width = 380, Height = 240, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.Equal("重命名", view.Title);

        var input = view.GetVisualDescendants().OfType<TKCode.Arc.Input>().Single();
        Assert.Equal("旧名字", input.Text);
        Assert.Equal("输入新名字", input.Placeholder);

        window.Close();
    }

    [AvaloniaFact]
    public void List_dialog_page_loads_card_and_content_host()
    {
        var page = (Control)Avalonia.Markup.Xaml.AvaloniaXamlLoader.Load(
            new Uri("avares://yopet.UI/Views/ListDialogPage.axaml"));

        var window = new Window { Width = 340, Height = 320, Content = page };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var card = page.FindControl<yopet.UI.Components.YopetDialogCard>("Card");
        Assert.NotNull(card);
        Assert.True(card!.Compact);

        var content = page.FindControl<StackPanel>("ContentPanel");
        Assert.NotNull(content);
        Assert.NotNull(page.FindControl<ScrollViewer>("ContentScroll"));

        window.Close();
    }

    [AvaloniaFact]
    public void List_row_view_renders_title_subtitle_and_actions()
    {
        var row = new ListRowView { Title = "开工环境", Subtitle = "每天 09:00" };
        row.AddAction(new TKCode.Arc.Button { Content = "停止" });

        var window = new Window { Width = 320, Height = 120, Content = row };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var texts = row.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
        Assert.Contains("开工环境", texts);
        Assert.Contains("每天 09:00", texts);
        Assert.Single(row.GetVisualDescendants().OfType<TKCode.Arc.Button>());

        window.Close();
    }

    [AvaloniaFact]
    public void List_card_view_renders_media_and_title()
    {
        var card = new ListCardView
        {
            Title = "kirby",
            Media = new TextBlock { Text = "cover" },
        };

        var window = new Window { Width = 360, Height = 240, Content = card };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var texts = card.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
        Assert.Contains("cover", texts);

        window.Close();
    }

    [AvaloniaFact]
    public void Confirm_dialog_result_completes_on_confirm()
    {
        var view = new ConfirmDialogView(new ConfirmDialogViewModel
        {
            Title = "t",
            Description = "d",
            ConfirmText = "OK",
            CancelText = "No",
        });

        var window = new Window { Width = 320, Height = 220, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var confirm = view.GetVisualDescendants().OfType<TKCode.Arc.Button>().Last();
        confirm.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        Assert.True(view.Result.IsCompleted);
        window.Close();
    }
}
