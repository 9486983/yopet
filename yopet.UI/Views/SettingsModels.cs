using System.Collections.ObjectModel;
using Avalonia.Controls;
using TKCode.Arc.Icons.Lucide;

namespace yopet.Views;

/// <summary>设置分组：标题 + 若干字段，绑定到 XAML 的 ItemsControl。</summary>
public sealed class SettingsGroupViewModel(string title, string? description, LucideIconKind icon)
{
    /// <summary>未分组字段没有标题，模板里据此隐藏分组标题行。</summary>
    public bool ShowHeader { get; init; } = true;

    public string Title { get; } = title;
    public string? Description { get; } = description;
    public LucideIconKind Icon { get; } = icon;

    public ObservableCollection<SettingsFieldViewModel> Fields { get; } = [];
}

/// <summary>
/// 一个设置字段。编辑器控件仍由调用方按类型构造（每种类型要接不同的宿主行为），
/// 但**排版由 XAML 模板决定**：分组循环、字段循环都不再手工拼。
/// </summary>
public sealed class SettingsFieldViewModel(string key, Control editor)
{
    public string Key { get; } = key;
    public Control Editor { get; } = editor;
}
