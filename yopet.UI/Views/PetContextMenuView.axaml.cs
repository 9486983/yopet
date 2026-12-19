using Avalonia.Controls;

namespace yopet.Views;

/// <summary>宠物右键菜单内容容器：只负责承载菜单行与滚动高度（见 PetContextMenuView.axaml）。</summary>
public partial class PetContextMenuView : UserControl
{
    public PetContextMenuView()
    {
        InitializeComponent();
    }

    public void SetMaxHeight(double maxHeight) => Scroller.MaxHeight = maxHeight;

    public void AddRow(PetMenuRowView row) => RowsHost.Children.Add(row);
}
