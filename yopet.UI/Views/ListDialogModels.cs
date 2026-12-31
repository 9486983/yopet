using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;

namespace yopet.Views;

/// <summary>列表行：绑定到 XAML 模板，回调由 <see cref="ListDialog"/> 注入。</summary>
public sealed class ListRowViewModel(string title, string subtitle, Action select)
{
    public string Title { get; } = title;
    public string Subtitle { get; } = subtitle;

    /// <summary>点文字区时执行（选中并关闭弹窗）。</summary>
    public Action Select { get; } = select;

    /// <summary>右侧操作区（按钮/下拉菜单，由 YopetActions 构造以套用主题色）。</summary>
    public Control? Actions { get; init; }
}

/// <summary>卡片网格单元。</summary>
public sealed class ListCardViewModel(string title, Action open)
{
    public string Title { get; } = title;
    public Action Open { get; } = open;
    public Control? Media { get; init; }

    /// <summary>右键菜单（Arc 菜单表面），null 表示该卡片没有右键菜单。</summary>
    public MenuSurface? Menu { get; init; }
}

/// <summary>
/// 列表弹窗的 ViewModel：标题、模式、行/卡片集合。
/// 数据变化时只改集合，界面由 XAML 模板自己更新。
/// </summary>
public sealed class ListDialogViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public required string Title { get; init; }
    public required LucideIconKind Icon { get; init; }
    public required double Width { get; init; }
    public required bool IsCardGrid { get; init; }

    public string EmptyTitle { get; init; } = "No items";

    public string EmptyDescription { get; init; } = "There is nothing to show yet.";

    /// <summary>标题行右侧操作（工具栏），为 null 时不显示。</summary>
    public Control? HeaderActions { get; init; }

    public ObservableCollection<ListRowViewModel> Rows { get; } = [];
    public ObservableCollection<ListCardViewModel> Cards { get; } = [];

    private bool _showSkeleton;

    public bool ShowSkeleton
    {
        get => _showSkeleton;
        set
        {
            if (_showSkeleton == value) return;
            _showSkeleton = value;
            Raise();
            Raise(nameof(IsEmpty));
        }
    }

    public bool IsEmpty =>
        !_showSkeleton && Rows.Count == 0 && Cards.Count == 0;

    public void Clear()
    {
        Rows.Clear();
        Cards.Clear();
        Raise(nameof(IsEmpty));
    }

    public void NotifyEmpty() => Raise(nameof(IsEmpty));

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
