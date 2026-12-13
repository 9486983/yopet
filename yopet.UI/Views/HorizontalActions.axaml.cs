using Avalonia;
using Avalonia.Controls;

namespace yopet.Views;

/// <summary>水平操作条：容器在 XAML（间距/对齐都在那），这里只负责追加子控件。</summary>
public partial class HorizontalActions : UserControl
{
    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<HorizontalActions, double>(nameof(Spacing), 6);

    public HorizontalActions()
    {
        InitializeComponent();
    }

    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    public void Add(Control control) => Panel.Children.Add(control);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == SpacingProperty)
            Panel.Spacing = change.GetNewValue<double>();
    }
}
