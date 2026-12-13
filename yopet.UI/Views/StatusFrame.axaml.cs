using Avalonia.Controls;

namespace yopet.Views;

/// <summary>审批状态条外壳：尺寸与宿主容器在 XAML，内容由调用方注入。</summary>
public partial class StatusFrame : UserControl
{
    public StatusFrame()
    {
        InitializeComponent();
    }

    public Control? Inner
    {
        get => Host.Content as Control;
        set => Host.Content = value;
    }
}
