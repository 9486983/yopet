using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;
using Xunit;
using yopet.Sdk;
using yopet.Views;

namespace yopet.Tests;

/// <summary>
/// 列表弹窗交互回归：
/// 1. 卡片右键不触发左键的「打开」（复现：右键点卡片会把弹窗关掉），右键挂的菜单能弹出；
/// 2. 工具栏的内联输入栏挂在 Arc Popover 上：点按钮才展开悬浮层，提交/取消收回，空白不提交。
/// </summary>
public class ListDialogInteractionTests
{
    private static ListInlineInput NewInput(Action<string>? onSubmit = null) => new()
    {
        Label = "安装宠物",
        Placeholder = "宠物名...",
        Submit = value =>
        {
            onSubmit?.Invoke(value);
            return Task.CompletedTask;
        },
    };

    private static Window ShowInWindow(Control content)
    {
        var window = new Window { Width = 360, Height = 420, Content = content };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return window;
    }

    private static void Click(Window window, Point point, MouseButton button = MouseButton.Left)
    {
        window.MouseDown(point, button);
        Dispatcher.UIThread.RunJobs();
        window.MouseUp(point, button);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Card_right_click_does_not_open_but_left_click_does()
    {
        var opened = 0;
        var card = new ListCardView { Title = "kirby", OnOpen = () => opened++ };
        var window = ShowInWindow(card);
        var center = new Point(180, 210);

        Click(window, center, MouseButton.Right);
        Assert.Equal(0, opened);

        Click(window, center, MouseButton.Left);
        Assert.Equal(1, opened);

        window.Close();
    }

    [AvaloniaFact]
    public void Card_right_click_opens_the_attached_context_menu()
    {
        var opened = 0;
        var menu = new MenuSurface { Variant = MenuSurfaceVariant.Context };
        menu.Items.Add(new MenuEntry { Header = "卸载宠物" });
        var card = new ListCardView { Title = "kirby", Menu = menu, OnOpen = () => opened++ };
        var window = ShowInWindow(card);
        var center = new Point(180, 210);

        Click(window, center, MouseButton.Right);

        Assert.Equal(0, opened);
        Assert.True(menu.IsOpen);

        menu.Close();
        window.Close();
    }

    [AvaloniaFact]
    public void List_dialog_template_wires_card_menu_so_right_click_opens_it()
    {
        // 回归：ListDialogView 的卡片模板必须把 ViewModel.Menu 绑到 ListCardView.Menu，
        // 否则卡片右键菜单（卸载宠物）会像没挂一样弹不出来。
        var menu = new MenuSurface { Variant = MenuSurfaceVariant.Context };
        menu.Items.Add(new MenuEntry { Header = "卸载宠物" });
        var opened = 0;
        var vm = new ListDialogViewModel
        {
            Title = "Petdex",
            Icon = LucideIconKind.LayoutGrid,
            Width = 300,
            IsCardGrid = true,
        };
        vm.Cards.Add(new ListCardViewModel("kirby", () => opened++)
        {
            Media = new TextBlock { Text = "cover" },
            Menu = menu,
        });

        var view = new ListDialogView(vm);
        var window = ShowInWindow(view);

        var card = view.GetVisualDescendants().OfType<ListCardView>().Single();
        var center = card.TranslatePoint(new Point(card.Bounds.Width / 2, card.Bounds.Height / 2), window)!.Value;

        Click(window, center, MouseButton.Right);

        Assert.True(menu.IsOpen);
        Assert.Equal(0, opened);

        menu.Close();
        window.Close();
    }

    [AvaloniaFact]
    public void Card_with_a_menu_still_opens_on_left_click_only()
    {
        var opened = 0;
        var menu = new MenuSurface { Variant = MenuSurfaceVariant.Context };
        menu.Items.Add(new MenuEntry { Header = "卸载宠物" });
        var card = new ListCardView { Title = "kirby", Menu = menu, OnOpen = () => opened++ };
        var window = ShowInWindow(card);

        Click(window, new Point(180, 210));

        Assert.Equal(1, opened);
        Assert.False(menu.IsOpen);

        window.Close();
    }

    [AvaloniaFact]
    public void Prompt_view_fills_label_placeholder_and_submits_trimmed_value()
    {
        string? submitted = null;
        var view = new ListPromptView(NewInput(value => submitted = value));
        var finished = 0;
        view.Finished += () => finished++;
        var window = ShowInWindow(view);

        var input = view.GetVisualDescendants().OfType<Input>().Single();
        Assert.Equal("安装宠物", input.Label);
        Assert.Equal("宠物名...", input.Placeholder);

        input.Text = "  kirby ";
        var confirm = view.GetVisualDescendants().OfType<TKCode.Arc.Button>().Last();
        // 确定按钮 = ✓ 图标 + 文字（要去的只是文案里的 ✅ emoji，按钮图标保留）
        var confirmContent = Assert.IsAssignableFrom<Control>(confirm.Content);
        var confirmIcon = confirmContent.GetVisualDescendants().OfType<LucideIcon>().FirstOrDefault();
        Assert.True(confirmIcon?.Kind == LucideIconKind.Check, "确定按钮应保留 ✓ 图标");
        confirm.RaiseEvent(new RoutedEventArgs(TKCode.Arc.Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("kirby", submitted);
        Assert.Equal(1, finished);

        window.Close();
    }

    [AvaloniaFact]
    public void Prompt_view_ignores_blank_input_and_cancel_closes_without_submitting()
    {
        var submitted = 0;
        var view = new ListPromptView(NewInput(_ => submitted++));
        var finished = 0;
        view.Finished += () => finished++;
        var window = ShowInWindow(view);
        var input = view.GetVisualDescendants().OfType<Input>().Single();

        input.Text = "   ";
        view.Submit();
        Assert.Equal(0, submitted);
        Assert.Equal(0, finished);

        view.Cancel();
        Assert.Equal(0, submitted);
        Assert.Equal(1, finished);

        window.Close();
    }

    [AvaloniaFact]
    public void Inline_input_lives_in_a_popover_attached_to_the_toolbar_button()
    {
        string? submitted = null;
        var button = new TKCode.Arc.Button { Content = "安装" };
        var prompt = new ListPromptView(NewInput(value => submitted = value));
        var popover = new Popover
        {
            Placement = PopoverPlacement.Bottom,
            Alignment = PopoverAlignment.End,
            Content = prompt,
        };
        prompt.Finished += popover.Close;
        Popover.SetAttach(button, popover);

        var window = new Window { Width = 360, Height = 420, Content = button };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var center = new Point(180, 210);
        var sizeBefore = window.Bounds.Size;

        Click(window, center);

        // 点工具栏按钮 → 悬浮层展开，弹窗自身尺寸不变（输入栏不占布局）
        Assert.True(popover.IsOpen);
        Assert.Equal(sizeBefore, window.Bounds.Size);

        var input = prompt.GetVisualDescendants().OfType<Input>().Single();
        input.Text = "kirby";
        prompt.Submit();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("kirby", submitted);
        Assert.False(popover.IsOpen);

        window.Close();
    }

    [AvaloniaFact]
    public void Inline_input_popover_leaves_a_left_margin_in_a_narrow_dialog()
    {
        // 弹窗宽 300、工具栏按钮靠右（右边距 12）：悬浮层右对齐到按钮后，左侧不能贴着窗体
        var button = new TKCode.Arc.Button
        {
            Content = "安装",
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 12, 0),
        };
        var prompt = new ListPromptView(NewInput(_ => { }));
        var popover = new Popover
        {
            Placement = PopoverPlacement.Bottom,
            Alignment = PopoverAlignment.End,
            Content = prompt,
        };
        Popover.SetAttach(button, popover);

        var window = new Window { Width = 300, Height = 420, Content = button };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Click(window, new Point(270, 210));
        Assert.True(popover.IsOpen);

        var surfaceWidth = popover.Surface!.Bounds.Width;
        var buttonRight = button.Bounds.X + button.Bounds.Width;
        var leftGap = buttonRight - surfaceWidth;
        Assert.True(
            leftGap >= 16,
            $"悬浮层左侧应留出呼吸空间，实际只有 {leftGap:0.##}（悬浮层宽 {surfaceWidth:0.##}，按钮右缘 {buttonRight:0.##}）");

        window.Close();
    }
}
