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
    public void Radial_menu_item_renders_name_and_highlight()
    {
        var item = new RadialMenuItemView
        {
            Width = 56,
            Height = 56,
            ItemName = "发送到",
            Icon = new TextBlock { Text = "📤" },
        };
        item.IsHighlighted = true;

        var window = new Window { Width = 220, Height = 220, Content = item };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var texts = item.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
        Assert.Contains("发送到", texts);
        Assert.Contains("📤", texts);

        window.Close();
    }

    [AvaloniaFact]
    public void Radial_menu_item_reveals_detail_when_expanded()
    {
        const string detailText = "自动识别：文件夹/文件/文本预览";
        var item = new RadialMenuItemView
        {
            Width = 88,
            Height = 32,
            CollapsedWidth = 88,
            ItemName = "查看详情",
            Detail = detailText,
            Icon = new TextBlock { Text = "doc" },
        };

        var window = new Window { Width = 360, Height = 120, Content = item };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var detail = item.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == detailText);
        Assert.False(detail.IsVisible);              // 折叠态不显示描述
        Assert.True(item.MeasureDetailWidth() > 40); // 能真实量出描述文字宽度

        // 悬停拉宽态：描述显示出来；向左拉宽时描述换到核心区左侧
        item.Width = 280;
        item.ShowDetail = true;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.True(detail.IsVisible);

        item.DetailOnLeft = true;
        Assert.Equal(0, Grid.GetColumn(detail));

        window.Close();
    }

    [AvaloniaFact]
    public void Dialog_scaffold_hosts_content_and_actions()
    {
        var scaffold = new DialogScaffoldView(maxBodyHeight: 280, contentSpacing: 10, rightPadding: 12);
        scaffold.Title = "配置";
        scaffold.ContentHost.Children.Add(new TextBlock { Text = "字段一" });
        scaffold.ActionsHost.Children.Add(new TKCode.Arc.Button { Content = "保存" });

        var window = new Window { Width = 420, Height = 360, Content = scaffold };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var texts = scaffold.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
        Assert.Contains("字段一", texts);
        Assert.NotEmpty(scaffold.GetVisualDescendants().OfType<TKCode.Arc.Button>());

        var scroller = scaffold.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        Assert.NotNull(scroller);
        Assert.Equal(280, scroller!.MaxHeight);

        window.Close();
    }

    [AvaloniaFact]
    public void List_dialog_view_renders_rows_from_view_model()
    {
        var selected = "";
        var viewModel = new yopet.Views.ListDialogViewModel
        {
            Title = "选择项目",
            Icon = TKCode.Arc.Icons.Lucide.LucideIconKind.List,
            Width = 320,
            IsCardGrid = false,
        };
        viewModel.Rows.Add(new yopet.Views.ListRowViewModel("开工环境", "每天 09:00", () => selected = "开工环境"));
        viewModel.Rows.Add(new yopet.Views.ListRowViewModel("收工", "每天 21:00", () => selected = "收工"));

        var view = new yopet.Views.ListDialogView(viewModel);
        var window = new Window { Width = 360, Height = 420, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.Equal("选择项目", view.Title);

        var texts = view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
        Assert.Contains("开工环境", texts);
        Assert.Contains("每天 21:00", texts);
        Assert.Equal(2, view.GetVisualDescendants().OfType<yopet.Views.ListRowView>().Count());

        // 有数据时不能还盖着空状态
        var emptyState = view.GetVisualDescendants().OfType<TKCode.Arc.EmptyState>().FirstOrDefault();
        Assert.True(emptyState is null || !emptyState.IsVisible, "有数据时空状态不应可见");

        // 行绑定真的接上了回调
        view.GetVisualDescendants().OfType<yopet.Views.ListRowView>().First().OnSelect!.Invoke();
        Assert.Equal("开工环境", selected);

        window.Close();
    }

    [AvaloniaFact]
    public void List_dialog_view_shows_empty_state_when_there_are_no_rows()
    {
        var viewModel = new yopet.Views.ListDialogViewModel
        {
            Title = "空",
            Icon = TKCode.Arc.Icons.Lucide.LucideIconKind.List,
            Width = 320,
            IsCardGrid = false,
        };

        var view = new yopet.Views.ListDialogView(viewModel);
        var window = new Window { Width = 360, Height = 420, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var empty = view.GetVisualDescendants().OfType<TKCode.Arc.EmptyState>().FirstOrDefault();
        Assert.NotNull(empty);
        Assert.True(empty!.IsVisible, "没有数据时应当显示空状态");

        window.Close();
    }

    [AvaloniaFact]
    public void List_row_view_renders_title_subtitle_and_actions()
    {
        var selected = 0;
        var row = new ListRowView
        {
            Title = "开工环境",
            Subtitle = "每天 09:00",
            Actions = new TKCode.Arc.Button { Content = "停止" },
            OnSelect = () => selected++,
        };

        var window = new Window { Width = 320, Height = 120, Content = row };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var texts = row.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
        Assert.Contains("开工环境", texts);
        Assert.Contains("每天 09:00", texts);
        Assert.Single(row.GetVisualDescendants().OfType<TKCode.Arc.Button>());

        row.OnSelect!.Invoke();
        Assert.Equal(1, selected);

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
