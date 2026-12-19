using Avalonia;
using Avalonia.Controls;
using TKCode.Arc.Icons.Lucide;
using yopet.Core.Models;
using yopet.Sdk;
using yopet.UI.Components;
using yopet.ViewModels;

namespace yopet.Views;

/// <summary>
/// 宠物右键菜单的内容装配：会话/激活状态行、内置入口（宠物图鉴、刷新插件）、
/// 插件注册的右键动作分组（待办分组挪到窗口置顶分组之后）、关闭入口。
/// 每一行的视觉由 XAML 视图（<see cref="PetMenuRowView"/> / <see cref="PetContextMenuView"/>）负责，
/// 窗口外壳由 <see cref="DialogWindowFactory"/> 创建，这里只决定「菜单里有什么、点了做什么」。
/// </summary>
public static class PetContextMenu
{
    private static string T(string key) => Localization.T(key);

    /// <summary>
    /// 构建并显示右键菜单窗口。返回的窗口由调用方持有（用于关闭/防重复打开）。
    /// </summary>
    public static Window Show(PetWindow owner, PetViewModel vm, Action closePetWindow)
    {
        var content = new PetContextMenuView();
        content.SetMaxHeight(Math.Min(440, (owner.Screens.ScreenFromWindow(owner)?.WorkingArea.Height ?? 800) - 48));

        Window? actionWindow = null;

        void AddRow(
            string header,
            Action invoke,
            bool danger = false,
            LucideIconKind? icon = null)
        {
            var row = new PetMenuRowView();
            row.ConfigureAction(header, icon, danger, () =>
            {
                actionWindow?.Close();
                invoke();
            });
            content.AddRow(row);
        }

        void AddHeading(string text, LucideIconKind? icon = null)
        {
            var row = new PetMenuRowView();
            row.ConfigureHeading(text, icon);
            content.AddRow(row);
        }

        void AddSeparator()
        {
            var row = new PetMenuRowView();
            row.ConfigureSeparator();
            content.AddRow(row);
        }

        // ── 会话 / 激活态 ──
        if (vm.IsSessionActive)
        {
            var session = vm.CurrentSession;
            var title = session?.Title ?? T("Localization.PetWindow.Session");
            var status = session?.Status ?? "";
            var statusSuffix = string.IsNullOrEmpty(status) ? "" : $"（{status}）";
            AddRow(string.Format(
                    T("Localization.PetWindow.MenuEndSession"), title, statusSuffix),
                () => vm.EndSessionCallback?.Invoke(),
                icon: LucideIconKind.CircleStop);
            AddSeparator();
        }
        else if (vm.IsActivated)
        {
            var name = vm.ActivatedFileAction?.Name ?? "";
            AddRow(string.Format(
                    T("Localization.PetWindow.MenuUnlock"), name),
                () => vm.DeactivateAction(),
                icon: LucideIconKind.LockOpen);
            AddSeparator();
        }

        // ── 内置入口 ──
        AddRow(T("Localization.PetWindow.MenuPetdex"),
            () => _ = PetdexLauncher.OpenAsync(owner, vm),
            icon: LucideIconKind.BookOpen);
        AddRow(T("Localization.PetWindow.ReloadPlugins"),
            () => vm.ReloadPluginsCallback?.Invoke(),
            icon: LucideIconKind.RefreshCw);
        AddSeparator();

        // ── 插件注册的动作 ──
        vm.RefreshActionsCallback?.Invoke();
        if (vm.Actions.Count > 0)
        {
            var groups = vm.Actions
                .GroupBy(a => string.IsNullOrEmpty(a.Display?.Group?.Invoke() ?? a.Group)
                    ? ""
                    : (a.Display?.Group?.Invoke() ?? a.Group))
                .Select(group => new
                {
                    Key = group.Key,
                    Actions = group.ToList(),
                })
                .ToList();

            // 整个待办分组（待办清单 + 导入邮件）移动到窗口置顶分组之后
            var todoGroup = groups.FirstOrDefault(group =>
                IsTodoText(group.Key) || group.Actions.Any(IsTodoAction));
            var pinnedGroup = groups.FirstOrDefault(group =>
                IsPinnedText(group.Key) || group.Actions.Any(IsPinnedAction));

            if (todoGroup is not null
                && pinnedGroup is not null
                && !ReferenceEquals(todoGroup, pinnedGroup))
            {
                groups.Remove(todoGroup);
                var index = groups.IndexOf(pinnedGroup);
                if (index >= 0) groups.Insert(index + 1, todoGroup);
            }

            foreach (var group in groups)
            {
                if (!string.IsNullOrEmpty(group.Key) && group.Actions.Count > 1)
                    AddHeading(group.Key, LucideIconKind.Puzzle);

                foreach (var action in group.Actions)
                {
                    var name = YopetIcons.DisplayText(
                        action.Display?.Name?.Invoke() ?? action.Name);
                    AddRow(name,
                        () => vm.PerformActionCommand.Execute(action),
                        icon: YopetIcons.Resolve(action.Emoji, LucideIconKind.Puzzle));
                }
            }
            AddSeparator();
        }

        AddRow(T("Localization.PetWindow.MenuClose"), closePetWindow,
            danger: true, icon: LucideIconKind.Power);

        var surface = new YopetSurface
        {
            Width = 212,
            Padding = new Thickness(5, 3, 2, 3),
            Child = content,
        };

        actionWindow = DialogWindowFactory.ShowOn(owner, surface, showClose: false);
        actionWindow.Deactivated += (_, _) => actionWindow.Close();
        return actionWindow;
    }

    // ── 分组识别（按显示文本匹配，兼容多语言） ──

    private static string ActionText(PetActionConfig action) => string.Join(
        " ",
        new[]
        {
            action.Name,
            action.Group,
            action.Display?.Name?.Invoke(),
            action.Display?.Group?.Invoke(),
        }.Where(text => !string.IsNullOrWhiteSpace(text)));

    private static bool IsTodoText(string text) =>
        text.Contains("待办", StringComparison.Ordinal)
        || text.Contains("Todo", StringComparison.OrdinalIgnoreCase);

    private static bool IsTodoAction(PetActionConfig action) => IsTodoText(ActionText(action));

    private static bool IsPinnedText(string text) =>
        text.Contains("Pinned", StringComparison.OrdinalIgnoreCase)
        || text.Contains("PinTop", StringComparison.OrdinalIgnoreCase)
        || text.Contains("置顶", StringComparison.Ordinal)
        || text.Contains("窗口", StringComparison.Ordinal);

    private static bool IsPinnedAction(PetActionConfig action) => IsPinnedText(ActionText(action));
}
