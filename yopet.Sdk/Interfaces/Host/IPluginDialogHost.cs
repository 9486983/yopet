using Avalonia.Controls;
using yopet.Core.Models;

namespace yopet.Sdk;

/// <summary>
/// 宿主提供的弹窗能力 —— 气泡风格对话框、列表弹窗、插件自定义页面。
/// 只做 UI 的插件可以只依赖本接口。
/// </summary>
public interface IPluginDialogHost
{
    /// <summary>弹出输入框让用户输入文本（返回 null 表示取消）</summary>
    Task<string?> ShowInputDialog(string title, string placeholder, string? initialValue = null);

    /// <summary>弹出确认对话框（气泡样式），返回 true=确认 false=取消</summary>
    Task<bool> ShowConfirmDialog(string title, string text);

    /// <summary>弹出选项/输入对话框，返回选中的选项或自定义输入；null 表示取消</summary>
    Task<IReadOnlyList<string>?> ShowPromptDialog(PromptDialogConfig config);

    /// <summary>显示自定义交互视图并等待结果。</summary>
    Task<T?> ShowDialogAsync<T>(IDialogView<T> dialog);

    /// <summary>弹出列表弹窗（气泡样式），支持自定义数据、操作列、编辑、工具栏</summary>
    Task ShowListDialog(ListDialogConfig config);

    /// <summary>
    /// 在宿主弹窗中显示插件自定义页面（编译型 XAML 或代码构建的 Control）。
    /// 使用方式与约束见 docs/plugin-custom-ui-guideline.md。
    /// </summary>
    Task ShowCustomViewAsync(Control view, string? title = null);
}
